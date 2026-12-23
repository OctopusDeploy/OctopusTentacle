using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Core.Services.Scripts.Util;

namespace Octopus.Tentacle.Core.Services.Scripts.Locking
{
    /// <summary>
    /// Lets Octopus Server drain this Tentacle before upgrading it, through the Tentacle upgrade service.
    /// Every script passes through the gate before it starts, and holds its pass until it finishes.
    /// A drain closes the gate, so new scripts wait without starting.
    /// The drain then waits for every running script to finish.
    /// Once drained, the gate stays closed until the Tentacle restarts with the new version, or the drain is released.
    /// Scripts from the task that is draining always pass, so the upgrade itself can run.
    /// Only one task drains at a time, so only one task upgrades the Tentacle.
    /// Octopus Server can start more than one upgrade of the same Tentacle, such as from two upgrade tasks at once.
    /// The other tasks are told another task is draining, and their scripts wait for that upgrade like any other script.
    /// </summary>
    public class TentacleUpgradeGate
    {
        // Waiting scripts and drains check the gate again this often.
        // Drains are rare, so polling is simpler than signalling every change, and the delay doesn't matter.
        static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

        readonly object sync = new();
        GateClosure? activeGateClosure;
        readonly HashSet<ScriptPass> activeScriptPasses = new();

        public async Task<IDisposable> EnterScriptAsync(string taskId, TimeSpan timeout, Action<string> taskLog, ILog log, CancellationToken cancellationToken)
        {
            var lastWaitMessage = default(string);
            var waited = Stopwatch.StartNew();

            while (true)
            {
                string drainingTaskId;
                lock (sync)
                {
                    if (activeGateClosure == null || activeGateClosure.TaskId == taskId)
                    {
                        var pass = new ScriptPass(this, taskId);
                        activeScriptPasses.Add(pass);
                        if (lastWaitMessage != null)
                        {
                            taskLog("The Tentacle is no longer being upgraded. Starting the script.");
                        }

                        return pass;
                    }

                    drainingTaskId = activeGateClosure.TaskId;
                }

                var waitMessage = $"This Tentacle is being upgraded by task {TaskLink(drainingTaskId)}. This script will start when the upgrade ends.";
                if (lastWaitMessage != waitMessage)
                {
                    lastWaitMessage = waitMessage;
                    log.Info($"[{taskId}] {waitMessage}");
                    taskLog.WriteWait(waitMessage);
                }

                if (HasTimedOut(timeout, waited))
                {
                    taskLog($"This script waited more than {Describe(timeout)} for a Tentacle upgrade to finish, and timed out.");
                    throw new TimeoutException($"Timed out waiting for a Tentacle upgrade to finish. {waitMessage}");
                }

                await Task.Delay(PollInterval, cancellationToken);
            }
        }

        /// <summary>
        /// Closes the gate, unless another task is already draining. Then call <see cref="GateClosure.WaitForRunningScriptsAsync"/> to wait for running scripts to finish.
        /// Returns null if another task is draining, and gives its ID in <paramref name="drainingTaskId"/>. The gate is left as it is.
        /// </summary>
        public GateClosure? TryClose(string taskId, ILog log, out string? drainingTaskId)
        {
            var newGateClosure = new GateClosure(this, taskId);
            lock (sync)
            {
                if (activeGateClosure != null && activeGateClosure.TaskId != taskId)
                {
                    drainingTaskId = activeGateClosure.TaskId;
                    return null;
                }

                activeGateClosure = newGateClosure;
            }

            drainingTaskId = null;
            log.Info($"[{taskId}] Draining scripts before the Tentacle is upgraded.");
            return newGateClosure;
        }

        async Task WaitForRunningScriptsAsync(GateClosure gateClosure, TimeSpan timeout, Action<string> taskLog, ILog log, CancellationToken cancellationToken)
        {
            try
            {
                await WaitForRunningScripts(gateClosure.TaskId, timeout, Stopwatch.StartNew(), taskLog, cancellationToken, log);
            }
            catch (Exception e)
            {
                // Otherwise new scripts would wait until the Tentacle restarts
                Reopen(gateClosure);
                if (e is OperationCanceledException)
                {
                    taskLog("The Tentacle upgrade was canceled before all scripts finished. New scripts can start again.");
                }

                throw;
            }
        }

        async Task WaitForRunningScripts(string drainingTaskId, TimeSpan timeout, Stopwatch waited, Action<string> taskLog, CancellationToken cancellationToken, ILog log)
        {
            var lastReported = default(string);

            while (true)
            {
                var otherTaskIds = GetActiveScriptTaskIdsForOtherTasks(drainingTaskId);
                if (otherTaskIds.Length == 0)
                {
                    return;
                }

                var report = $"Waiting for scripts in {(otherTaskIds.Length == 1 ? "task" : "tasks")} {otherTaskIds.Select(TaskLink).ReadableJoin()} to finish before the Tentacle is upgraded.";
                if (report != lastReported)
                {
                    lastReported = report;
                    var message = $"{report} New scripts will wait until the upgrade finishes.";
                    log.Info($"[{drainingTaskId}] {message}");
                    taskLog.WriteWait(message);
                }

                if (HasTimedOut(timeout, waited))
                {
                    var timedOutMessage = $"Scripts were still running after waiting {Describe(timeout)}, so the Tentacle has not been upgraded. New scripts can start again.";
                    taskLog(timedOutMessage);
                    throw new TimeoutException(timedOutMessage);
                }

                await Task.Delay(PollInterval, cancellationToken);
            }
        }

        string[] GetActiveScriptTaskIdsForOtherTasks(string taskId)
        {
            lock (sync)
            {
                return activeScriptPasses
                    .Select(p => p.TaskId)
                    .Where(id => id != taskId)
                    .Distinct()
                    .OrderBy(id => id)
                    .ToArray();
            }
        }

        void RemoveScriptPass(ScriptPass pass)
        {
            lock (sync)
            {
                activeScriptPasses.Remove(pass);
            }
        }

        void Reopen(GateClosure gateClosure)
        {
            lock (sync)
            {
                // A later drain may have closed the gate again, so leave it alone
                if (activeGateClosure == gateClosure)
                {
                    activeGateClosure = null;
                }
            }
        }

        static bool HasTimedOut(TimeSpan timeout, Stopwatch waited)
            => timeout != ScriptIsolationMutex.NoTimeout && waited.Elapsed >= timeout;

        internal static string Describe(TimeSpan duration)
            => duration < TimeSpan.FromMinutes(1)
                ? $"{duration.TotalSeconds:N0} seconds"
                : $"{duration.TotalMinutes:N0} minutes";

        internal static string TaskLink(string taskId) => $"[{taskId}](~/app#/tasks/{taskId})";

        /// <summary>
        /// One task's drain closing the gate. Disposing it reopens the gate.
        /// </summary>
        // A class, so a stale one can tell that a later drain has closed the gate again.
        // Disposing it again does nothing, because the gate is already open or closed by a later drain.
        public sealed class GateClosure : IDisposable
        {
            readonly TentacleUpgradeGate gate;

            internal GateClosure(TentacleUpgradeGate gate, string taskId)
            {
                this.gate = gate;
                TaskId = taskId;
            }

            public string TaskId { get; }

            /// <summary>
            /// Waits for running scripts from other tasks to finish. Once they have, the gate stays closed until this is disposed.
            /// If the wait times out, is canceled or fails, the gate reopens.
            /// </summary>
            public Task WaitForRunningScriptsAsync(TimeSpan timeout, Action<string> taskLog, ILog log, CancellationToken cancellationToken)
                => gate.WaitForRunningScriptsAsync(this, timeout, taskLog, log, cancellationToken);

            public void Dispose()
            {
                gate.Reopen(this);
            }
        }

        // A class, so each script's pass is distinct even when a task runs several scripts at once.
        // Disposing it again does nothing, because the pass has already left the set.
        class ScriptPass : IDisposable
        {
            readonly TentacleUpgradeGate gate;

            public ScriptPass(TentacleUpgradeGate gate, string taskId)
            {
                this.gate = gate;
                TaskId = taskId;
            }

            public string TaskId { get; }

            public void Dispose()
            {
                gate.RemoveScriptPass(this);
            }
        }
    }
}
