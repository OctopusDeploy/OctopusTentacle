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
            if (!await TryWaitForRunningScripts(log, drainTimeout))
            {
                return;
            }

            if (!TryMarkAsDrained(log))
            {
                return;
            }

            await ReopenGateWhenHoldEnds();
        }

        async Task<bool> TryWaitForRunningScripts(ISystemLog log, TimeSpan drainTimeout)
        {
            try
            {
                await gateClosure.WaitForRunningScriptsAsync(drainTimeout, WriteLog, log, cancel.Token);
                return true;
            }
            catch (AnotherUpgradeOnTheHostException e)
            {
                ReopenGate(UpgradeDrainState.AnotherDrainingInProgress, e.Message);
            }
            catch (TimeoutException)
            {
                ReopenGate(UpgradeDrainState.TimedOut, "New scripts can start again.");
            }
            catch (OperationCanceledException)
            {
                ReopenGate(UpgradeDrainState.Released, "The drain was released before all scripts finished. New scripts can start again.");
            }
            catch (Exception e)
            {
                log.Error(e, $"[{TaskId}] Draining scripts before the Tentacle upgrade failed.");
                ReopenGate(UpgradeDrainState.Failed, $"Draining scripts before the Tentacle upgrade failed. New scripts can start again. {e.Message}");
            }

            return false;
        }

        bool TryMarkAsDrained(ISystemLog log)
        {
            lock (sync)
            {
                // Release arrived after the last script finished but before we could mark the drain as drained
                if (releaseRequested)
                {
                    ReopenGate(UpgradeDrainState.Released, "The drain was released. New scripts can start again.");
                    return false;
                }

                var drainedMessage = $"All scripts have finished. New scripts will wait until the Tentacle restarts with the new version, or for {TentacleUpgradeGate.Describe(holdAfterDrain)} if it doesn't restart.";
                log.Info($"[{TaskId}] {drainedMessage}");
                logs.Add(drainedMessage);
                state = UpgradeDrainState.Drained;
                return true;
            }
        }

        async Task ReopenGateWhenHoldEnds()
        {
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
                    ReopenGate(UpgradeDrainState.Released, "The Tentacle didn't restart before the hold ended, so new scripts can start again.");
                }
            }
        }

        public async Task Release(TimeSpan waitForDrainToStop)
        {
            Task toWaitFor;
            lock (sync)
            {
                releaseRequested = true;
                
                // Drained is special, as that's the state where we are waiting for a restart from tentacle during an upgrade. If we're giving up on that, mark as "Released".
                if (state == UpgradeDrainState.Drained)
                {
                    cancel.Cancel();
                    ReopenGate(UpgradeDrainState.Released, "The drain was released. New scripts can start again.");
                    return;
                }

                // All other states are final states, so there is nothing more to do for them.
                if (state != UpgradeDrainState.Draining)
                {
                    return;
                }

                // If we are Draining, cancel what we're doing, stop holding the lock, and wait till we're finished. 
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

        void ReopenGate(UpgradeDrainState endState, string message)
        {
            lock (sync)
            {
                gateClosure.Reopen();
                state = endState;
                logs.Add(message);
            }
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