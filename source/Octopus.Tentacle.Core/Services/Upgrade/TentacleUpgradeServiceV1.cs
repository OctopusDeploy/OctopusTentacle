using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Core.Services.Scripts.Locking;
using Octopus.Tentacle.Services.Upgrade;

namespace Octopus.Tentacle.Core.Services.Upgrade
{
    /// <summary>
    /// Lets Octopus Server drain this Tentacle before it upgrades it. See <see cref="TentacleUpgradeGate"/>.
    /// A drain can take a long time, so it runs in the background, and Octopus Server polls for its status.
    /// </summary>
    [Service(typeof(ITentacleUpgradeServiceV1))]
    public class TentacleUpgradeServiceV1 : IAsyncTentacleUpgradeServiceV1
    {
        static readonly TimeSpan WaitForReleaseToFinish = TimeSpan.FromSeconds(30);

        readonly TentacleUpgradeGate gate;
        readonly ISystemLog log;
        readonly ConcurrentDictionary<string, DrainOperation> drainsByTaskId = new();

        public TentacleUpgradeServiceV1(TentacleUpgradeGate gate, ISystemLog log)
        {
            this.gate = gate;
            this.log = log;
        }

        public Task<UpgradeDrainStatusResponseV1> StartDrainAsync(StartUpgradeDrainCommandV1 command, CancellationToken cancellationToken)
        {
            var holdAfterDrain = command.HoldAfterDrain > TimeSpan.Zero ? command.HoldAfterDrain : TentacleUpgradeGate.DefaultHoldAfterDrain;

            var drain = drainsByTaskId.AddOrUpdate(command.TaskId,
                _ => DrainOperation.Start(gate, log, command.TaskId, command.DrainTimeout, holdAfterDrain),
                // Starting again while the drain is in progress, such as when Octopus Server retries the call, returns the same drain.
                // A drain that has ended can be started again, such as when Octopus Server comes back to a busy Tentacle.
                (_, existing) => existing.HasEnded
                    ? DrainOperation.Start(gate, log, command.TaskId, command.DrainTimeout, holdAfterDrain)
                    : existing);

            return Task.FromResult(drain.Status(0));
        }

        public Task<UpgradeDrainStatusResponseV1> GetDrainStatusAsync(UpgradeDrainStatusRequestV1 request, CancellationToken cancellationToken)
        {
            return Task.FromResult(drainsByTaskId.TryGetValue(request.TaskId, out var drain)
                ? drain.Status(request.LastLogSequence)
                : NotFound(request.TaskId, request.LastLogSequence));
        }

        public async Task<UpgradeDrainStatusResponseV1> ReleaseDrainAsync(ReleaseUpgradeDrainCommandV1 command, CancellationToken cancellationToken)
        {
            if (!drainsByTaskId.TryGetValue(command.TaskId, out var drain))
            {
                return NotFound(command.TaskId, command.LastLogSequence);
            }

            await drain.Release(WaitForReleaseToFinish);
            return drain.Status(command.LastLogSequence);
        }

        static UpgradeDrainStatusResponseV1 NotFound(string taskId, long lastLogSequence)
            => new(taskId, UpgradeDrainState.NotFound, new List<string>(), lastLogSequence);

        class DrainOperation
        {
            readonly object sync = new();
            readonly List<string> logs = new();
            readonly CancellationTokenSource cancel = new();
            readonly string taskId;
            readonly TimeSpan holdAfterDrain;
            Task running = Task.CompletedTask;
            UpgradeDrainState state = UpgradeDrainState.Draining;
            IDisposable? drained;
            DateTimeOffset holdEnds;
            bool releaseRequested;

            DrainOperation(string taskId, TimeSpan holdAfterDrain)
            {
                this.taskId = taskId;
                this.holdAfterDrain = holdAfterDrain;
            }

            public static DrainOperation Start(TentacleUpgradeGate gate, ISystemLog log, string taskId, TimeSpan drainTimeout, TimeSpan holdAfterDrain)
            {
                var drain = new DrainOperation(taskId, holdAfterDrain);
                drain.running = Task.Factory.StartNew(() => drain.Run(gate, log, drainTimeout), TaskCreationOptions.LongRunning);
                return drain;
            }

            public bool HasEnded
            {
                get
                {
                    lock (sync)
                    {
                        EndHoldIfDueNoLock();
                        return state is not (UpgradeDrainState.Draining or UpgradeDrainState.Drained);
                    }
                }
            }

            void Run(TentacleUpgradeGate gate, ISystemLog log, TimeSpan drainTimeout)
            {
                try
                {
                    var handle = gate.Drain(taskId, drainTimeout, holdAfterDrain, WriteLog, cancel.Token, log);
                    lock (sync)
                    {
                        if (releaseRequested)
                        {
                            handle.Dispose();
                            EndNoLock(UpgradeDrainState.Released, "The drain was released. New scripts can start again.");
                            return;
                        }

                        drained = handle;
                        holdEnds = DateTimeOffset.UtcNow + holdAfterDrain;
                        state = UpgradeDrainState.Drained;
                    }
                }
                catch (TimeoutException)
                {
                    // The gate has already logged why, and reopened
                    lock (sync)
                    {
                        state = UpgradeDrainState.TimedOut;
                    }
                }
                catch (OperationCanceledException)
                {
                    lock (sync)
                    {
                        state = UpgradeDrainState.Released;
                    }
                }
                catch (Exception e)
                {
                    log.Error(e, $"[{taskId}] Draining scripts before the Tentacle upgrade failed.");
                    lock (sync)
                    {
                        EndNoLock(UpgradeDrainState.Failed, $"Draining scripts before the Tentacle upgrade failed. New scripts can start again. {e.Message}");
                    }
                }
            }

            public async Task Release(TimeSpan waitForDrainToStop)
            {
                Task toWaitFor;
                lock (sync)
                {
                    releaseRequested = true;
                    if (state == UpgradeDrainState.Drained)
                    {
                        drained?.Dispose();
                        EndNoLock(UpgradeDrainState.Released, "The drain was released. New scripts can start again.");
                        return;
                    }

                    if (state != UpgradeDrainState.Draining)
                    {
                        return;
                    }

                    cancel.Cancel();
                    toWaitFor = running;
                }

                // The gate notices the cancellation straight away, and reopens
                await Task.WhenAny(toWaitFor, Task.Delay(waitForDrainToStop));
            }

            public UpgradeDrainStatusResponseV1 Status(long lastLogSequence)
            {
                lock (sync)
                {
                    EndHoldIfDueNoLock();

                    var from = (int)Math.Max(0, Math.Min(lastLogSequence, logs.Count));
                    return new UpgradeDrainStatusResponseV1(taskId, state, logs.Skip(from).ToList(), logs.Count);
                }
            }

            void EndHoldIfDueNoLock()
            {
                // The gate reopens itself when the hold ends. This just keeps the status in step with it.
                if (state == UpgradeDrainState.Drained && DateTimeOffset.UtcNow >= holdEnds)
                {
                    drained = null;
                    EndNoLock(UpgradeDrainState.Released, "The Tentacle didn't restart before the hold ended, so new scripts can start again.");
                }
            }

            void EndNoLock(UpgradeDrainState endState, string message)
            {
                state = endState;
                logs.Add(message);
            }

            void WriteLog(string line)
            {
                // The gate writes service messages for script logs, such as ##octopus[stdout-wait]. Only keep the text.
                if (line.StartsWith("##octopus[", StringComparison.Ordinal))
                {
                    return;
                }

                lock (sync)
                {
                    logs.Add(line);
                }
            }
        }
    }
}
