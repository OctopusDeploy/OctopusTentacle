using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Octopus.Tentacle.Background;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Core.Services.Scripts.Locking;

namespace Octopus.Tentacle.Upgrade
{
    /// <summary>
    /// Keeps the Tentacle instances on a host in step when one of them is upgraded.
    /// Every few seconds it reads the other instances' status files and publishes this instance's own.
    /// When another instance is draining, this instance joins in by holding its own new scripts back,
    /// and reports when its running scripts have finished.
    /// </summary>
    class HostUpgradeDrainTask : BackgroundTask
    {
        public static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(2);
        public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);

        readonly HostUpgradeDrainState state;
        readonly TentacleUpgradeGate gate;
        readonly ITentacleInstancesOnHost instances;
        readonly Func<DateTimeOffset> clock;
        readonly Dictionary<string, JoinedDrain> joined = new();
        readonly Dictionary<string, HostUpgradeDrainStatus> lastGoodStatus = new();
        readonly HashSet<string> loggedProblems = new();
        readonly int processId = Process.GetCurrentProcess().Id;
        string? lastPublishedContent;
        DateTimeOffset lastPublishedAt;

        public HostUpgradeDrainTask(HostUpgradeDrainState state, TentacleUpgradeGate gate, ITentacleInstancesOnHost instances, ISystemLog log)
            : this(state, gate, instances, log, () => DateTimeOffset.UtcNow)
        {
        }

        internal HostUpgradeDrainTask(HostUpgradeDrainState state,
            TentacleUpgradeGate gate,
            ITentacleInstancesOnHost instances,
            ISystemLog log,
            Func<DateTimeOffset> clock)
            : base(log, TimeSpan.FromSeconds(2))
        {
            this.state = state;
            this.gate = gate;
            this.instances = instances;
            this.clock = clock;
        }

        protected override Task RunTask(CancellationToken cancellationToken)
        {
            if (instances.OwnStatusFilePath == null)
            {
                Log.Warn("This Tentacle has no home directory, so it can't coordinate upgrades with the other Tentacle instances on this host.");
                return Task.CompletedTask;
            }

            CarryForwardOwnRequest();

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    Tick();
                }
                catch (Exception e)
                {
                    Log.Warn(e, "Couldn't coordinate upgrade drains with the other Tentacle instances on this host.");
                }

                WaitHandle.WaitAny(new[] { state.Changed, cancellationToken.WaitHandle }, ScanInterval);
            }

            return Task.CompletedTask;
        }

        internal void CarryForwardOwnRequest()
        {
            if (instances.OwnStatusFilePath is not { } ownStatusFilePath)
            {
                return;
            }

            try
            {
                state.CarryForward(HostUpgradeDrainStatus.TryRead(ownStatusFilePath)?.Request);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                Log.Warn(e, $"Couldn't read {ownStatusFilePath}. Starting without it.");
            }
        }

        internal void Tick()
        {
            var now = clock();
            var neighbours = ReadNeighbours();
            // Join first. A drain on this instance that sees this check must also see what it joined,
            // so it can tell when it overlaps with a drain on another instance.
            JoinOrLeaveNeighbourDrains(neighbours, now);
            state.UpdateNeighbours(neighbours);
            Publish(now);
        }

        IReadOnlyList<NeighbourView> ReadNeighbours()
        {
            var views = new List<NeighbourView>();
            foreach (var instance in instances.Others())
            {
                if (instance.StatusFilePath == null)
                {
                    LogProblemOnce(instance.InstanceName, instance.Problem);
                    views.Add(new NeighbourView(instance.InstanceName, null, instance.Problem));
                    continue;
                }

                try
                {
                    var status = HostUpgradeDrainStatus.TryRead(instance.StatusFilePath);
                    if (status == null)
                    {
                        lastGoodStatus.Remove(instance.InstanceName);
                    }
                    else
                    {
                        lastGoodStatus[instance.InstanceName] = status;
                    }

                    views.Add(new NeighbourView(instance.InstanceName, status, null));
                }
                catch (UnauthorizedAccessException e)
                {
                    var problem = $"This instance doesn't have permission to read {instance.StatusFilePath}: {e.Message}";
                    LogProblemOnce(instance.InstanceName, problem);
                    views.Add(new NeighbourView(instance.InstanceName, null, problem));
                }
                catch (Exception e) when (e is IOException or JsonException)
                {
                    // Usually the other instance replacing the file as we read it. Use what we read last time.
                    // If this keeps happening, the last good status goes stale and the instance is no longer waited for.
                    lastGoodStatus.TryGetValue(instance.InstanceName, out var previous);
                    var problem = previous == null ? $"Couldn't read {instance.StatusFilePath}: {e.Message}" : null;
                    LogProblemOnce(instance.InstanceName, problem);
                    views.Add(new NeighbourView(instance.InstanceName, previous, problem));
                }
            }

            return views;
        }

        void JoinOrLeaveNeighbourDrains(IReadOnlyList<NeighbourView> neighbours, DateTimeOffset now)
        {
            var wanted = new Dictionary<string, JoinedDrain>();
            foreach (var neighbour in neighbours)
            {
                if (neighbour.Status?.Request is not { } request)
                {
                    continue;
                }

                var key = $"{neighbour.InstanceName}/{request.Id}";
                var join = new JoinedDrain(neighbour.InstanceName, request.Id, request.TaskId, request.State == HostUpgradeDrainRequestState.Upgrading);

                switch (request.State)
                {
                    // Hold scripts back while the owner is alive. If it dies part way through, let them go.
                    case HostUpgradeDrainRequestState.Draining when neighbour.Status.IsFresh(now, HostUpgradeDrainState.StaleAfter):
                        wanted[key] = join;
                        break;

                    // The upgrade is restarting every instance. Keep holding scripts back until this process restarts.
                    // A fresh process never joined, so it ignores the request. That includes a process that
                    // restarted without being upgraded, such as after the host rebooted.
                    case HostUpgradeDrainRequestState.Upgrading when joined.ContainsKey(key) && request.DeadlineUtc > now:
                        wanted[key] = join;
                        break;
                }
            }

            foreach (var key in joined.Keys.Except(wanted.Keys).ToArray())
            {
                var drain = joined[key];
                gate.ReopenForNeighbour(key);
                joined.Remove(key);
                Log.Info($"The Tentacle instance {drain.Owner} is no longer being upgraded by task {drain.TaskId}. New scripts can start again.");
            }

            foreach (var pair in wanted)
            {
                var drain = pair.Value;
                // Called every time, so the gate learns when the other instance finishes draining
                gate.CloseForNeighbour(pair.Key,
                    new NeighbourUpgrade(drain.Owner,
                        drain.RequestId,
                        drain.TaskId,
                        drain.Drained,
                        $"The Tentacle instance {drain.Owner} on this host is being upgraded by task [{drain.TaskId}](~/app#/tasks/{drain.TaskId}). The upgrade restarts every Tentacle instance on the host, so this script will start after the upgrade finishes."));

                if (joined.ContainsKey(pair.Key))
                {
                    continue;
                }

                joined[pair.Key] = drain;
                Log.Info($"The Tentacle instance {drain.Owner} on this host is being upgraded by task {drain.TaskId}. New scripts will wait until the upgrade finishes.");
            }
        }

        void Publish(DateTimeOffset now)
        {
            var status = new HostUpgradeDrainStatus
            {
                InstanceName = instances.OwnInstanceName,
                ProcessId = processId,
                HeartbeatUtc = now,
                Request = state.CurrentRequest(),
                Joined = joined.Values
                    .Select(j =>
                    {
                        var running = gate.RunningTaskIds(exceptTaskId: j.TaskId).ToList();
                        return new JoinedHostUpgradeDrain
                        {
                            Owner = j.Owner,
                            RequestId = j.RequestId,
                            Drained = running.Count == 0,
                            RunningTaskIds = running
                        };
                    })
                    .OrderBy(j => j.Owner)
                    .ToList()
            };

            var content = status.ContentWithoutHeartbeat();
            if (content == lastPublishedContent && now - lastPublishedAt < HeartbeatInterval)
            {
                return;
            }

            if (instances.OwnStatusFilePath is not { } ownStatusFilePath)
            {
                return;
            }

            try
            {
                status.Write(ownStatusFilePath);
                lastPublishedContent = content;
                lastPublishedAt = now;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn(e, $"Couldn't write {ownStatusFilePath}. The other Tentacle instances on this host may not wait for this one during an upgrade.");
            }
        }

        void LogProblemOnce(string instanceName, string? problem)
        {
            if (problem != null && loggedProblems.Add($"{instanceName}:{problem}"))
            {
                Log.Warn($"Couldn't check the Tentacle instance {instanceName} on this host. If it is upgraded, scripts on this instance may be stopped part way through. {problem}");
            }
        }

        class JoinedDrain
        {
            public JoinedDrain(string owner, string requestId, string taskId, bool drained)
            {
                Owner = owner;
                RequestId = requestId;
                TaskId = taskId;
                Drained = drained;
            }

            public string Owner { get; }
            public string RequestId { get; }
            public string TaskId { get; }

            /// <summary>
            /// The other instance has finished draining, and its upgrade is about to restart the host's instances.
            /// </summary>
            public bool Drained { get; }
        }
    }
}
