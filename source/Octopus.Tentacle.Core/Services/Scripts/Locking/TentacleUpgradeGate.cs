using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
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
    /// If neither happens, the gate reopens after a while, so scripts aren't held forever.
    /// Scripts from the task that is draining always pass, so the upgrade itself can run.
    /// </summary>
    public class TentacleUpgradeGate
    {
        public static readonly TimeSpan DefaultHoldAfterDrain = TimeSpan.FromMinutes(10);
        static readonly TimeSpan ProgressInterval = TimeSpan.FromMinutes(1);

        readonly object sync = new();
        readonly Dictionary<string, int> passesByTaskId = new();
        string? drainingTaskId;
        int gateVersion;
        Timer? holdTimer;

        public IDisposable EnterScript(string taskId, TimeSpan timeout, Action<string> taskLog, CancellationToken cancellationToken, ILog log)
        {
            var lastWaitMessage = default(string);
            var waited = Stopwatch.StartNew();

            using (cancellationToken.Register(WakeWaiters))
            {
                lock (sync)
                {
                    while (WhyScriptMustWaitNoLock(taskId) is { } waitMessage)
                    {
                        if (lastWaitMessage != waitMessage)
                        {
                            lastWaitMessage = waitMessage;
                            log.Info($"[{taskId}] {waitMessage}");
                            taskLog.WriteWait(waitMessage);
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        var remaining = Remaining(timeout, waited);
                        if (remaining <= TimeSpan.Zero)
                        {
                            taskLog($"This script waited more than {Describe(timeout)} for a Tentacle upgrade to finish, and timed out.");
                            throw new TimeoutException($"Timed out waiting for a Tentacle upgrade to finish. {waitMessage}");
                        }

                        Monitor.Wait(sync, Min(remaining, ProgressInterval));
                    }

                    passesByTaskId.TryGetValue(taskId, out var count);
                    passesByTaskId[taskId] = count + 1;
                }
            }

            if (lastWaitMessage != null)
            {
                taskLog("The Tentacle upgrade has finished. Starting the script.");
            }

            return new Releaser(() => ReleasePass(taskId));
        }

        /// <summary>
        /// Closes the gate and waits for running scripts to finish.
        /// Once drained, the gate stays closed until the returned handle is disposed, or <paramref name="holdAfterDrain"/> passes.
        /// </summary>
        /// <exception cref="TimeoutException">Scripts were still running after <paramref name="timeout"/>. The gate has reopened.</exception>
        /// <exception cref="OperationCanceledException">The drain was canceled. The gate has reopened.</exception>
        public IDisposable Drain(string taskId, TimeSpan timeout, TimeSpan holdAfterDrain, Action<string> taskLog, CancellationToken cancellationToken, ILog log)
        {
            int drainedVersion;
            var waited = Stopwatch.StartNew();

            using (cancellationToken.Register(WakeWaiters))
            {
                lock (sync)
                {
                    WaitForAnotherUpgradeOfThisTentacleNoLock(taskId, timeout, waited, taskLog, cancellationToken, log);

                    drainingTaskId = taskId;
                    gateVersion++;
                    log.Info($"[{taskId}] Draining scripts before the Tentacle is upgraded.");

                    WaitForRunningScriptsNoLock(taskId, timeout, waited, taskLog, cancellationToken, log);

                    drainedVersion = gateVersion;
                    ReopenAfterHoldNoLock(taskId, drainedVersion, holdAfterDrain);
                }
            }

            var drainedMessage = $"All scripts have finished. New scripts will wait until the Tentacle restarts with the new version, or for {Describe(holdAfterDrain)} if it doesn't restart.";
            log.Info($"[{taskId}] {drainedMessage}");
            taskLog(drainedMessage);

            return new Releaser(() => ReopenIfStillHeld(taskId, drainedVersion));
        }

        void WaitForAnotherUpgradeOfThisTentacleNoLock(string taskId, TimeSpan timeout, Stopwatch waited, Action<string> taskLog, CancellationToken cancellationToken, ILog log)
        {
            var loggedWait = false;
            while (drainingTaskId != null && drainingTaskId != taskId)
            {
                if (!loggedWait)
                {
                    loggedWait = true;
                    var waitMessage = $"This Tentacle is already being upgraded by task {TaskLink(drainingTaskId)}. This task will wait for that upgrade to finish.";
                    log.Info($"[{taskId}] {waitMessage}");
                    taskLog(waitMessage);
                }

                WaitOrGiveUp(taskId,
                    timeout,
                    waited,
                    taskLog,
                    cancellationToken,
                    false,
                    $"Another upgrade of this Tentacle, in task {TaskLink(drainingTaskId)}, was still in progress. This task will not upgrade the Tentacle.");
            }
        }

        void WaitForRunningScriptsNoLock(string taskId, TimeSpan timeout, Stopwatch waited, Action<string> taskLog, CancellationToken cancellationToken, ILog log)
        {
            var lastReported = default(string);
            var nextReport = TimeSpan.Zero;

            while (true)
            {
                var otherTaskIds = passesByTaskId.Keys.Where(id => id != taskId).OrderBy(id => id).ToArray();
                if (otherTaskIds.Length == 0)
                {
                    return;
                }

                var report = $"Waiting for scripts in {(otherTaskIds.Length == 1 ? "task" : "tasks")} {otherTaskIds.Select(TaskLink).ReadableJoin()} to finish before the Tentacle is upgraded.";
                if (report != lastReported || waited.Elapsed >= nextReport)
                {
                    lastReported = report;
                    nextReport = waited.Elapsed + ProgressInterval;
                    var message = $"{report} New scripts will wait until the upgrade finishes.";
                    log.Info($"[{taskId}] {message}");
                    taskLog.WriteWait(message);
                }

                WaitOrGiveUp(taskId,
                    timeout,
                    waited,
                    taskLog,
                    cancellationToken,
                    true,
                    $"Scripts were still running after waiting {Describe(timeout)}, so the Tentacle has not been upgraded. New scripts can start again.");
            }
        }

        string? WhyScriptMustWaitNoLock(string taskId)
            => drainingTaskId != null && drainingTaskId != taskId
                ? $"This Tentacle is being upgraded by task {TaskLink(drainingTaskId)}. This script will start after the upgrade finishes."
                : null;

        void WaitOrGiveUp(string taskId,
            TimeSpan timeout,
            Stopwatch waited,
            Action<string> taskLog,
            CancellationToken cancellationToken,
            bool reopenGate,
            string timedOutMessage)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                if (reopenGate)
                {
                    ReopenNoLock(taskId);
                }

                taskLog("The Tentacle upgrade was canceled before all scripts finished. New scripts can start again.");
                throw new OperationCanceledException(cancellationToken);
            }

            var remaining = Remaining(timeout, waited);
            if (remaining <= TimeSpan.Zero)
            {
                if (reopenGate)
                {
                    ReopenNoLock(taskId);
                }

                taskLog(timedOutMessage);
                throw new TimeoutException(timedOutMessage);
            }

            Monitor.Wait(sync, Min(remaining, ProgressInterval));
        }

        void ReleasePass(string taskId)
        {
            lock (sync)
            {
                if (passesByTaskId.TryGetValue(taskId, out var count))
                {
                    if (count > 1)
                    {
                        passesByTaskId[taskId] = count - 1;
                    }
                    else
                    {
                        passesByTaskId.Remove(taskId);
                    }
                }

                Monitor.PulseAll(sync);
            }
        }

        void ReopenAfterHoldNoLock(string taskId, int drainedVersion, TimeSpan holdAfterDrain)
        {
            // Keep a reference to the timer, otherwise it can be garbage collected before it fires
            holdTimer?.Dispose();
            holdTimer = new Timer(_ => ReopenIfStillHeld(taskId, drainedVersion), null, holdAfterDrain, Timeout.InfiniteTimeSpan);
        }

        void ReopenIfStillHeld(string taskId, int drainedVersion)
        {
            lock (sync)
            {
                // A later drain owns the gate now, so leave it alone
                if (gateVersion != drainedVersion)
                {
                    return;
                }

                holdTimer?.Dispose();
                holdTimer = null;
                ReopenNoLock(taskId);
            }
        }

        void ReopenNoLock(string taskId)
        {
            if (drainingTaskId == taskId)
            {
                drainingTaskId = null;
                gateVersion++;
            }

            Monitor.PulseAll(sync);
        }

        void WakeWaiters()
        {
            lock (sync)
            {
                Monitor.PulseAll(sync);
            }
        }

        static TimeSpan Remaining(TimeSpan timeout, Stopwatch waited)
            => timeout == ScriptIsolationMutex.NoTimeout ? ScriptIsolationMutex.NoTimeout : timeout - waited.Elapsed;

        static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

        static string Describe(TimeSpan duration)
            => duration < TimeSpan.FromMinutes(1)
                ? $"{duration.TotalSeconds:N0} seconds"
                : $"{duration.TotalMinutes:N0} minutes";

        static string TaskLink(string taskId) => $"[{taskId}](~/app#/tasks/{taskId})";

        class Releaser : IDisposable
        {
            readonly Action release;
            int released;

            public Releaser(Action release)
            {
                this.release = release;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref released, 1) == 0)
                {
                    release();
                }
            }
        }
    }
}
