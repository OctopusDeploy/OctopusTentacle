using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Core.Services.Scripts.Locking;

namespace Octopus.Tentacle.Core.Services.Upgrade
{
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