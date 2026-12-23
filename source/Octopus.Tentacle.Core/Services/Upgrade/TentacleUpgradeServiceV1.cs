using System;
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
        static readonly TimeSpan DefaultHoldAfterDrain = TimeSpan.FromMinutes(10);
        static readonly TimeSpan WaitForReleaseToFinish = TimeSpan.FromSeconds(30);

        readonly TentacleUpgradeGate gate;
        readonly ISystemLog log;

        // Starting a drain checks for an existing one, then closes the gate. Both happen under this lock, so retries of the same call don't race.
        readonly object sync = new();

        DrainOperation? currentDrain;

        public TentacleUpgradeServiceV1(TentacleUpgradeGate gate, ISystemLog log)
        {
            this.gate = gate;
            this.log = log;
        }

        public Task<UpgradeDrainStatusResponseV1> StartDrainAsync(StartUpgradeDrainCommandV1 command, CancellationToken cancellationToken)
        {
            var holdAfterDrain = command.HoldAfterDrain > TimeSpan.Zero ? command.HoldAfterDrain : DefaultHoldAfterDrain;

            lock (sync)
            {
                // Starting again while the drain is in progress, such as when Octopus Server retries the call, returns the same drain.
                // A drain that has ended can be started again, such as when Octopus Server comes back to a busy Tentacle.
                if (FindDrainNoLock(command.TaskId) is { HasEnded: false } existing)
                {
                    return Task.FromResult(existing.Status(0));
                }

                var gateClosure = gate.TryClose(command.TaskId, log, out var drainingTaskId);
                if (gateClosure == null)
                {
                    // Only one task upgrades the Tentacle. This task's scripts wait for that upgrade like any other script.
                    var message = $"This Tentacle is already being upgraded by task {TentacleUpgradeGate.TaskLink(drainingTaskId!)}, so this task won't upgrade it.";
                    log.Info($"[{command.TaskId}] {message}");
                    return Task.FromResult(new UpgradeDrainStatusResponseV1(command.TaskId, UpgradeDrainState.AnotherDrainingInProgress, new List<string> { message }, 1));
                }

                currentDrain = DrainOperation.Start(gateClosure, log, command.TaskId, command.DrainTimeout, holdAfterDrain);
                return Task.FromResult(currentDrain.Status(0));
            }
        }

        public Task<UpgradeDrainStatusResponseV1> GetDrainStatusAsync(UpgradeDrainStatusRequestV1 request, CancellationToken cancellationToken)
        {
            var drain = FindDrain(request.TaskId);
            return Task.FromResult(drain != null
                ? drain.Status(request.LastLogSequence)
                : NotFound(request.TaskId, request.LastLogSequence));
        }

        public async Task<UpgradeDrainStatusResponseV1> ReleaseDrainAsync(ReleaseUpgradeDrainCommandV1 command, CancellationToken cancellationToken)
        {
            var drain = FindDrain(command.TaskId);
            if (drain == null)
            {
                return NotFound(command.TaskId, command.LastLogSequence);
            }

            await drain.Release(WaitForReleaseToFinish);
            return drain.Status(command.LastLogSequence);
        }

        DrainOperation? FindDrain(string taskId)
        {
            lock (sync)
            {
                return FindDrainNoLock(taskId);
            }
        }

        DrainOperation? FindDrainNoLock(string taskId)
            => currentDrain is { } drain && drain.TaskId == taskId ? drain : null;

        static UpgradeDrainStatusResponseV1 NotFound(string taskId, long lastLogSequence)
            => new(taskId, UpgradeDrainState.NotFound, new List<string>(), lastLogSequence);

        class DrainOperation
        {
            readonly object sync = new();
            readonly List<string> logs = new();
            readonly CancellationTokenSource cancel = new();
            readonly TentacleUpgradeGate.GateClosure gateClosure;
            readonly TimeSpan holdAfterDrain;
            Task running = Task.CompletedTask;
            UpgradeDrainState state = UpgradeDrainState.Draining;
            bool releaseRequested;

            DrainOperation(TentacleUpgradeGate.GateClosure gateClosure, string taskId, TimeSpan holdAfterDrain)
            {
                this.gateClosure = gateClosure;
                TaskId = taskId;
                this.holdAfterDrain = holdAfterDrain;
            }

            public static DrainOperation Start(TentacleUpgradeGate.GateClosure gateClosure, ISystemLog log, string taskId, TimeSpan drainTimeout, TimeSpan holdAfterDrain)
            {
                var drain = new DrainOperation(gateClosure, taskId, holdAfterDrain);
                drain.running = Task.Run(() => drain.Run(log, drainTimeout));
                return drain;
            }

            public string TaskId { get; }

            public bool HasEnded
            {
                get
                {
                    lock (sync)
                    {
                        return state is not (UpgradeDrainState.Draining or UpgradeDrainState.Drained);
                    }
                }
            }

            async Task Run(ISystemLog log, TimeSpan drainTimeout)
            {
                try
                {
                    await gateClosure.WaitForRunningScriptsAsync(drainTimeout, WriteLog, log, cancel.Token);
                }
                catch (TimeoutException)
                {
                    // The gate has already logged why
                    lock (sync)
                    {
                        gateClosure.Dispose();
                        EndNoLock(UpgradeDrainState.TimedOut, "New scripts can start again.");
                    }

                    return;
                }
                catch (OperationCanceledException)
                {
                    lock (sync)
                    {
                        gateClosure.Dispose();
                        EndNoLock(UpgradeDrainState.Released, "The drain was released before all scripts finished. New scripts can start again.");
                    }

                    return;
                }
                catch (Exception e)
                {
                    log.Error(e, $"[{TaskId}] Draining scripts before the Tentacle upgrade failed.");
                    lock (sync)
                    {
                        gateClosure.Dispose();
                        EndNoLock(UpgradeDrainState.Failed, $"Draining scripts before the Tentacle upgrade failed. New scripts can start again. {e.Message}");
                    }

                    return;
                }

                lock (sync)
                {
                    if (releaseRequested)
                    {
                        gateClosure.Dispose();
                        EndNoLock(UpgradeDrainState.Released, "The drain was released. New scripts can start again.");
                        return;
                    }

                    var drainedMessage = $"All scripts have finished. New scripts will wait until the Tentacle restarts with the new version, or for {TentacleUpgradeGate.Describe(holdAfterDrain)} if it doesn't restart.";
                    log.Info($"[{TaskId}] {drainedMessage}");
                    logs.Add(drainedMessage);
                    state = UpgradeDrainState.Drained;
                }

                // Don't hold scripts back forever if the Tentacle doesn't restart and Octopus Server doesn't release the drain.
                // Release cancels this wait.
                try
                {
                    await Task.Delay(holdAfterDrain, cancel.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                lock (sync)
                {
                    if (state == UpgradeDrainState.Drained)
                    {
                        gateClosure.Dispose();
                        EndNoLock(UpgradeDrainState.Released, "The Tentacle didn't restart before the hold ended, so new scripts can start again.");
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
                        gateClosure.Dispose();
                        cancel.Cancel();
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

                // The drain notices the cancellation straight away, and reopens the gate
                await Task.WhenAny(toWaitFor, Task.Delay(waitForDrainToStop));
            }

            public UpgradeDrainStatusResponseV1 Status(long lastLogSequence)
            {
                lock (sync)
                {
                    var from = (int)Math.Max(0, Math.Min(lastLogSequence, logs.Count));
                    return new UpgradeDrainStatusResponseV1(TaskId, state, logs.Skip(from).ToList(), logs.Count);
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
