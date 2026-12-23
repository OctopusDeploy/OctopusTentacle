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
    /// A drain therefore also waits for the other instances on the host, through <see cref="IHostUpgradeDrain"/>.
    /// When another instance is being upgraded, this gate is closed on its behalf with <see cref="CloseForNeighbour"/>,
    /// and a drain on this instance is told another task is draining.
    /// </summary>
    public class TentacleUpgradeGate
    {
        // Waiting scripts and drains check the gate again this often.
        // Drains are rare, so polling is simpler than signalling every change, and the delay doesn't matter.
        static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

        readonly IHostUpgradeDrain hostDrain;
        readonly object sync = new();
        GateClosure? activeGateClosure;
        readonly HashSet<ScriptPass> activeScriptPasses = new();
        readonly Dictionary<string, NeighbourUpgrade> neighbourClosures = new();

        public TentacleUpgradeGate() : this(new NoHostUpgradeDrain())
        {
        }

        public TentacleUpgradeGate(IHostUpgradeDrain hostDrain)
        {
            this.hostDrain = hostDrain;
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
                    if (WhyScriptMustWaitNoLock(taskId) is not { } reason)
                    {
                        var pass = new ScriptPass(this, taskId);
                        activeScriptPasses.Add(pass);
                        if (lastWaitMessage != null)
                        {
                            taskLog("The Tentacle is no longer being upgraded. Starting the script.");
                        }

                        return pass;
                    }

                    waitMessage = reason;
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

        /// <summary>
        /// Closes the gate for <paramref name="taskId"/>'s drain, and tells the other instances on the host to drain too.
        /// Returns null when this instance, or another instance on the host, is already being upgraded.
        /// <paramref name="alreadyBeingUpgraded"/> then says by which task.
        /// </summary>
        public GateClosure? TryClose(string taskId, TimeSpan holdAfterDrain, ILog log, out string? alreadyBeingUpgraded)
        {
            lock (sync)
            {
                alreadyBeingUpgraded = WhyDrainCannotStartNoLock(taskId);
                if (alreadyBeingUpgraded != null)
                {
                    return null;
                }

                activeGateClosure = new GateClosure(this, taskId, hostDrain.Begin(taskId, holdAfterDrain));
            }

            log.Info($"[{taskId}] Draining scripts before the Tentacle is upgraded.");
            return activeGateClosure;
        }

        /// <summary>
        /// Holds new scripts back because another instance on this host is being upgraded.
        /// Scripts from the task doing that upgrade still pass.
        /// Call it again as the other instance's upgrade progresses, to keep the gate up to date.
        /// </summary>
        public void CloseForNeighbour(string key, NeighbourUpgrade upgrade)
        {
            lock (sync)
            {
                neighbourClosures[key] = upgrade;
            }
        }

        public void ReopenForNeighbour(string key)
        {
            lock (sync)
            {
                neighbourClosures.Remove(key);
            }
        }

        /// <summary>
        /// The tasks with scripts running on this instance, other than <paramref name="exceptTaskId"/>.
        /// </summary>
        public IReadOnlyList<string> RunningTaskIds(string? exceptTaskId = null)
        {
            lock (sync)
            {
                return activeScriptPasses
                    .Select(p => p.TaskId)
                    .Where(id => id != exceptTaskId)
                    .Distinct()
                    .OrderBy(id => id)
                    .ToArray();
            }
        }

        async Task WaitForRunningScriptsAsync(GateClosure gateClosure, TimeSpan timeout, Action<string> taskLog, ILog log, CancellationToken cancellationToken)
        {
            var drainingTaskId = gateClosure.TaskId;
            var hostRequest = gateClosure.HostRequest;
            var waited = Stopwatch.StartNew();
            var lastReported = default(string);

            while (true)
            {
                var progress = hostRequest.GetProgress();
                foreach (var message in progress.NewMessages)
                {
                    log.Info($"[{drainingTaskId}] {message}");
                    taskLog(message);
                }

                if (!progress.StillChecking && OverlappingDrainThatGoesFirst(hostRequest.Id) is { } first)
                {
                    // Two instances on the host started draining before either saw the other
                    var message = DescribeNeighbourUpgrade(drainingTaskId, first);
                    log.Info($"[{drainingTaskId}] {message}");
                    throw new AnotherUpgradeOnTheHostException(message);
                }

                var otherTaskIds = RunningTaskIds(exceptTaskId: drainingTaskId);
                if (otherTaskIds.Count == 0 && progress.AllDrained)
                {
                    hostRequest.Drained();
                    return;
                }

                var report = DescribeWhatWeAreWaitingFor(otherTaskIds, progress);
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

        /// <summary>
        /// Both instances apply the same rule, so exactly one carries on.
        /// A drain that has already finished goes first. Otherwise the drain with the lower id goes first.
        /// </summary>
        NeighbourUpgrade? OverlappingDrainThatGoesFirst(string ownRequestId)
        {
            lock (sync)
            {
                return neighbourClosures.Values
                    .Where(n => n.Drained || string.CompareOrdinal(n.RequestId, ownRequestId) < 0)
                    .OrderBy(n => n.Owner, StringComparer.Ordinal)
                    .FirstOrDefault();
            }
        }

        string? WhyScriptMustWaitNoLock(string taskId)
        {
            if (activeGateClosure != null && activeGateClosure.TaskId != taskId)
            {
                return $"This Tentacle is being upgraded by task {TaskLink(activeGateClosure.TaskId)}. This script will start when the upgrade ends.";
            }

            return neighbourClosures.Values
                .Where(c => c.TaskId != taskId)
                .Select(c => c.Message)
                .OrderBy(m => m, StringComparer.Ordinal)
                .FirstOrDefault();
        }

        string? WhyDrainCannotStartNoLock(string taskId)
        {
            if (activeGateClosure != null)
            {
                return $"This Tentacle is already being upgraded by task {TaskLink(activeGateClosure.TaskId)}, so this task won't upgrade it.";
            }

            var other = neighbourClosures.Values.OrderBy(n => n.Owner, StringComparer.Ordinal).FirstOrDefault();
            if (other == null)
            {
                return null;
            }

            return DescribeNeighbourUpgrade(taskId, other);
        }

        static string DescribeNeighbourUpgrade(string taskId, NeighbourUpgrade neighbour)
            => neighbour.TaskId == taskId
                ? $"This task is already upgrading the Tentacle instance {neighbour.Owner} on this host. That upgrade restarts this instance too, so this task won't upgrade it again."
                : $"The Tentacle instance {neighbour.Owner} on this host is being upgraded by task {TaskLink(neighbour.TaskId)}. That upgrade restarts this instance too, so this task won't upgrade it.";

        static string DescribeWhatWeAreWaitingFor(IReadOnlyList<string> localTaskIds, HostUpgradeDrainProgress progress)
        {
            var parts = new List<string>();
            if (localTaskIds.Count > 0)
            {
                parts.Add($"Waiting for scripts in {(localTaskIds.Count == 1 ? "task" : "tasks")} {localTaskIds.Select(TaskLink).ReadableJoin()} to finish before the Tentacle is upgraded.");
            }

            foreach (var neighbour in progress.BusyNeighbours.OrderBy(n => n.InstanceName))
            {
                parts.Add(neighbour.RunningTaskIds.Count == 0
                    ? $"Waiting for the Tentacle instance {neighbour.InstanceName} on this host to stop starting new scripts."
                    : $"Waiting for scripts in {(neighbour.RunningTaskIds.Count == 1 ? "task" : "tasks")} {neighbour.RunningTaskIds.Select(TaskLink).ReadableJoin()} on the Tentacle instance {neighbour.InstanceName}, which shares this host and will restart too.");
            }

            if (progress.StillChecking)
            {
                parts.Add("Checking the other Tentacle instances on this host.");
            }

            return string.Join(" ", parts);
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
            // The other instances on the host can start new scripts again
            gateClosure.HostRequest.Abandon();

            lock (sync)
            {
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

        public sealed class GateClosure
        {
            readonly TentacleUpgradeGate gate;

            internal GateClosure(TentacleUpgradeGate gate, string taskId, IHostUpgradeDrainRequest hostRequest)
            {
                this.gate = gate;
                TaskId = taskId;
                HostRequest = hostRequest;
            }

            public string TaskId { get; }

            internal IHostUpgradeDrainRequest HostRequest { get; }

            /// <exception cref="TimeoutException">Scripts were still running after <paramref name="timeout"/>.</exception>
            /// <exception cref="AnotherUpgradeOnTheHostException">Another instance on the host started draining at the same time, and goes first.</exception>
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

    /// <summary>
    /// Another Tentacle instance on this host started draining at the same time as this one, and its upgrade goes first.
    /// </summary>
    public class AnotherUpgradeOnTheHostException : Exception
    {
        public AnotherUpgradeOnTheHostException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// A drain on another Tentacle instance on this host.
    /// </summary>
    public class NeighbourUpgrade
    {
        public NeighbourUpgrade(string owner, string requestId, string taskId, bool drained, string message)
        {
            Owner = owner;
            RequestId = requestId;
            TaskId = taskId;
            Drained = drained;
            Message = message;
        }

        /// <summary>
        /// The instance being upgraded.
        /// </summary>
        public string Owner { get; }

        public string RequestId { get; }

        public string TaskId { get; }

        /// <summary>
        /// The other instance has finished draining, and its upgrade is about to restart the host's instances.
        /// </summary>
        public bool Drained { get; }

        /// <summary>
        /// Why new scripts on this instance are waiting.
        /// </summary>
        public string Message { get; }
    }
}
