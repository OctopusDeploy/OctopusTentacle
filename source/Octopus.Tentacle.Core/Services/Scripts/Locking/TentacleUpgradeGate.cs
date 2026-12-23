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
    ///
    /// Every Tentacle instance on a host shares the same binaries, so upgrading one restarts them all.
    /// A drain therefore also holds new scripts back on the other instances, and waits for their running scripts, through <see cref="IHostUpgradeLock"/>.
    /// Only one instance on a host drains at a time. Every script on the other instances waits, including scripts from the task that is draining.
    /// </summary>
    public class TentacleUpgradeGate
    {
        // Waiting scripts and drains check the gate again this often.
        // Drains are rare, so polling is simpler than signalling every change, and the delay doesn't matter.
        static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

        readonly IHostUpgradeLock hostLock;
        readonly object sync = new();
        GateClosure? activeGateClosure;
        readonly HashSet<ScriptPass> activeScriptPasses = new();

        public TentacleUpgradeGate() : this(new NoHostUpgradeLock())
        {
        }

        public TentacleUpgradeGate(IHostUpgradeLock hostLock)
        {
            this.hostLock = hostLock;
        }

        public async Task<IDisposable> EnterScriptAsync(string taskId, TimeSpan timeout, Action<string> taskLog, ILog log, CancellationToken cancellationToken)
        {
            var lastWaitMessage = default(string);
            var waited = Stopwatch.StartNew();

            while (true)
            {
                string waitMessage;
                lock (sync)
                {
                    if (activeGateClosure == null || activeGateClosure.TaskId == taskId)
                    {
                        var hostPass = hostLock.TryEnterScript(out var hostUpgrade);
                        if (hostPass != null)
                        {
                            var pass = new ScriptPass(this, taskId, hostPass);
                            activeScriptPasses.Add(pass);
                            if (lastWaitMessage != null)
                            {
                                taskLog("The Tentacle is no longer being upgraded. Starting the script.");
                            }

                            return pass;
                        }

                        waitMessage = $"{Describe(hostUpgrade!)} The upgrade restarts every Tentacle instance on the host, so this script will start when the upgrade ends.";
                    }
                    else
                    {
                        waitMessage = $"This Tentacle is being upgraded by task {TaskLink(activeGateClosure.TaskId)}. This script will start when the upgrade ends.";
                    }
                }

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

        /// <returns>Null when this Tentacle, or another instance on its host, is already being upgraded. <paramref name="alreadyUpgrading"/> says which.</returns>
        public GateClosure? TryClose(string taskId, ILog log, out string? alreadyUpgrading)
        {
            GateClosure newGateClosure;
            lock (sync)
            {
                if (activeGateClosure != null)
                {
                    alreadyUpgrading = $"This Tentacle is already being upgraded by task {TaskLink(activeGateClosure.TaskId)}, so this task won't upgrade it.";
                    return null;
                }

                var hostDrain = hostLock.TryBeginDrain(taskId, out var hostUpgrade);
                if (hostDrain == null)
                {
                    alreadyUpgrading = $"{Describe(hostUpgrade!)} That upgrade restarts this Tentacle too, so this task won't upgrade it.";
                    return null;
                }

                newGateClosure = new GateClosure(this, taskId, hostDrain);
                activeGateClosure = newGateClosure;
            }

            alreadyUpgrading = null;
            log.Info($"[{taskId}] Draining scripts before the Tentacle is upgraded.");
            return newGateClosure;
        }

        async Task WaitForRunningScriptsAsync(GateClosure gateClosure, TimeSpan timeout, Action<string> taskLog, ILog log, CancellationToken cancellationToken)
        {
            var drainingTaskId = gateClosure.TaskId;
            var waited = Stopwatch.StartNew();
            var lastReported = default(string);

            while (true)
            {
                var otherTaskIds = GetActiveScriptTaskIdsForOtherTasks(drainingTaskId);
                string report;
                if (otherTaskIds.Length > 0)
                {
                    report = $"Waiting for scripts in {(otherTaskIds.Length == 1 ? "task" : "tasks")} {otherTaskIds.Select(TaskLink).ReadableJoin()} to finish before the Tentacle is upgraded.";
                }
                else if (!gateClosure.HostDrain.OtherInstancesHaveNoRunningScripts())
                {
                    report = "Waiting for scripts on the other Tentacle instances on this host to finish before the Tentacle is upgraded. The upgrade restarts every Tentacle instance on the host.";
                }
                else
                {
                    return;
                }

                if (report != lastReported)
                {
                    lastReported = report;
                    var message = $"{report} New scripts will wait until the upgrade finishes.";
                    log.Info($"[{drainingTaskId}] {message}");
                    taskLog.WriteWait(message);
                }

                if (HasTimedOut(timeout, waited))
                {
                    var timedOutMessage = $"Scripts were still running after waiting {Describe(timeout)}, so the Tentacle has not been upgraded.";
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
                pass.HostPass.Dispose();
            }
        }

        void Reopen(GateClosure gateClosure)
        {
            lock (sync)
            {
                gateClosure.HostDrain.Release();

                // Only a closure reopened twice can be stale: the gate was reopened and a later drain has closed it again, so leave it alone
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

        static string Describe(HostUpgrade upgrade)
        {
            if (upgrade.InstanceName == null)
            {
                return "Another Tentacle instance on this host is being upgraded.";
            }

            // The other instance can belong to another Octopus Server, so the task may not be one this Octopus Server knows
            return upgrade.TaskId == null
                ? $"The Tentacle instance {upgrade.InstanceName} on this host is being upgraded."
                : $"The Tentacle instance {upgrade.InstanceName} on this host is being upgraded by task {upgrade.TaskId}.";
        }

        public sealed class GateClosure
        {
            readonly TentacleUpgradeGate gate;

            internal GateClosure(TentacleUpgradeGate gate, string taskId, IHostUpgradeDrain hostDrain)
            {
                this.gate = gate;
                TaskId = taskId;
                HostDrain = hostDrain;
            }

            public string TaskId { get; }

            internal IHostUpgradeDrain HostDrain { get; }

            /// <summary>
            /// The other instances on the host keep holding new scripts back while the upgrade restarts them, for up to <paramref name="holdAfterDrain"/>.
            /// </summary>
            public void MarkDrained(TimeSpan holdAfterDrain) => HostDrain.Drained(holdAfterDrain);

            public Task WaitForRunningScriptsAsync(TimeSpan timeout, Action<string> taskLog, ILog log, CancellationToken cancellationToken)
                => gate.WaitForRunningScriptsAsync(this, timeout, taskLog, log, cancellationToken);

            public void Reopen()
            {
                gate.Reopen(this);
            }
        }

        class ScriptPass : IDisposable
        {
            readonly TentacleUpgradeGate gate;

            public ScriptPass(TentacleUpgradeGate gate, string taskId, IDisposable hostPass)
            {
                this.gate = gate;
                TaskId = taskId;
                HostPass = hostPass;
            }

            public string TaskId { get; }

            public IDisposable HostPass { get; }

            public void Dispose()
            {
                gate.RemoveScriptPass(this);
            }
        }
    }
}
