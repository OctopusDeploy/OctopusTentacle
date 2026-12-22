using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Octopus.Tentacle.Core.Services.Scripts.Locking;

namespace Octopus.Tentacle.Upgrade
{
    /// <summary>
    /// What this instance knows about drains on its host.
    /// The gate asks it about the other instances. <see cref="HostUpgradeDrainTask"/> keeps it up to date.
    /// It never calls the gate, so the two can't deadlock.
    /// </summary>
    public class HostUpgradeDrainState : IHostUpgradeDrain
    {
        /// <summary>
        /// Instances write their status every <see cref="HostUpgradeDrainTask.HeartbeatInterval"/>.
        /// Missing a few in a row means the instance has stopped or is stuck.
        /// </summary>
        public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(30);

        readonly object sync = new();
        readonly Func<DateTimeOffset> clock;
        readonly AutoResetEvent changed = new(false);
        HostUpgradeDrainRequestStatus? ownRequest;
        IReadOnlyList<NeighbourView> neighbours = Array.Empty<NeighbourView>();
        long neighbourChecks;

        public HostUpgradeDrainState() : this(() => DateTimeOffset.UtcNow)
        {
        }

        public HostUpgradeDrainState(Func<DateTimeOffset> clock)
        {
            this.clock = clock;
        }

        /// <summary>
        /// Signaled when this instance's own request changes, so it can be published straight away.
        /// </summary>
        public WaitHandle Changed => changed;

        public IHostUpgradeDrainRequest Begin(string taskId, TimeSpan holdAfterDrain)
        {
            lock (sync)
            {
                ownRequest = new HostUpgradeDrainRequestStatus
                {
                    Id = Guid.NewGuid().ToString("N"),
                    TaskId = taskId,
                    State = HostUpgradeDrainRequestState.Draining
                };
                changed.Set();
                return new Request(this, ownRequest.Id, holdAfterDrain, neighbourChecks);
            }
        }

        /// <summary>
        /// This instance's own request, as it should be published. Null when there isn't one, or it has expired.
        /// </summary>
        public HostUpgradeDrainRequestStatus? CurrentRequest()
        {
            lock (sync)
            {
                if (ownRequest?.DeadlineUtc is { } deadline && clock() >= deadline)
                {
                    ownRequest = null;
                }

                return ownRequest;
            }
        }

        /// <summary>
        /// Picks up a request from before this process restarted.
        /// An upgrade restarts the instances one at a time on Linux, so we keep telling the instances
        /// that haven't restarted yet to hold their scripts back.
        /// A request that was still draining means this instance stopped part way through, so it is dropped.
        /// </summary>
        public void CarryForward(HostUpgradeDrainRequestStatus? previousRequest)
        {
            lock (sync)
            {
                if (previousRequest is { State: HostUpgradeDrainRequestState.Upgrading, DeadlineUtc: { } deadline } && clock() < deadline)
                {
                    ownRequest = previousRequest;
                }
            }
        }

        public void UpdateNeighbours(IReadOnlyList<NeighbourView> latest)
        {
            lock (sync)
            {
                neighbours = latest;
                neighbourChecks++;
            }
        }

        HostUpgradeDrainProgress GetProgress(string requestId, long neighbourChecksAtBegin, HashSet<string> alreadyReported)
        {
            lock (sync)
            {
                if (ownRequest?.Id != requestId)
                {
                    return new HostUpgradeDrainProgress(Array.Empty<BusyNeighbour>(), Array.Empty<string>());
                }

                // Wait for the other instances to be checked after the drain began, rather than trusting what we saw before.
                // Otherwise a drain that starts as this instance starts would miss them all.
                if (neighbourChecks == neighbourChecksAtBegin)
                {
                    return new HostUpgradeDrainProgress(Array.Empty<BusyNeighbour>(), Array.Empty<string>(), stillChecking: true);
                }

                var now = clock();
                var busy = new List<BusyNeighbour>();
                var messages = new List<string>();

                void ReportOnce(string key, string message)
                {
                    if (alreadyReported.Add(key))
                    {
                        messages.Add(message);
                    }
                }

                foreach (var neighbour in neighbours.OrderBy(n => n.InstanceName))
                {
                    var name = neighbour.InstanceName;
                    if (neighbour.Problem != null)
                    {
                        ReportOnce($"{name}:problem",
                            $"Couldn't check the Tentacle instance {name} on this host, so the upgrade won't wait for its scripts. {neighbour.Problem}");
                        continue;
                    }

                    if (neighbour.Status == null)
                    {
                        ReportOnce($"{name}:missing",
                            $"The Tentacle instance {name} on this host isn't running, or hasn't started since it was last upgraded. The upgrade won't wait for it.");
                        continue;
                    }

                    if (!neighbour.Status.IsFresh(now, StaleAfter))
                    {
                        ReportOnce($"{name}:stale",
                            $"The Tentacle instance {name} on this host hasn't responded since {neighbour.Status.HeartbeatUtc:u}, so it doesn't seem to be running. The upgrade won't wait for it.");
                        continue;
                    }

                    ReportOnce($"{name}:sharing",
                        $"The Tentacle instance {name} shares this host and will restart during the upgrade. The upgrade will wait for its scripts to finish too.");

                    var joined = neighbour.Status.Joined.FirstOrDefault(j => j.RequestId == requestId);
                    if (joined is not { Drained: true })
                    {
                        busy.Add(new BusyNeighbour(name, joined?.RunningTaskIds ?? new List<string>()));
                    }
                    else
                    {
                        ReportOnce($"{name}:drained", $"The scripts on the Tentacle instance {name} have finished.");
                    }
                }

                return new HostUpgradeDrainProgress(busy, messages);
            }
        }

        void Drained(string requestId, TimeSpan holdAfterDrain)
        {
            lock (sync)
            {
                if (ownRequest?.Id == requestId)
                {
                    ownRequest = new HostUpgradeDrainRequestStatus
                    {
                        Id = ownRequest.Id,
                        TaskId = ownRequest.TaskId,
                        State = HostUpgradeDrainRequestState.Upgrading,
                        DeadlineUtc = clock() + holdAfterDrain
                    };
                    changed.Set();
                }
            }
        }

        void Abandon(string requestId)
        {
            lock (sync)
            {
                if (ownRequest?.Id == requestId)
                {
                    ownRequest = null;
                    changed.Set();
                }
            }
        }

        class Request : IHostUpgradeDrainRequest
        {
            readonly HostUpgradeDrainState state;
            readonly string id;
            readonly TimeSpan holdAfterDrain;
            readonly long neighbourChecksAtBegin;
            readonly HashSet<string> alreadyReported = new();

            public Request(HostUpgradeDrainState state, string id, TimeSpan holdAfterDrain, long neighbourChecksAtBegin)
            {
                this.state = state;
                this.id = id;
                this.holdAfterDrain = holdAfterDrain;
                this.neighbourChecksAtBegin = neighbourChecksAtBegin;
            }

            public string Id => id;

            public HostUpgradeDrainProgress GetProgress() => state.GetProgress(id, neighbourChecksAtBegin, alreadyReported);

            public void Drained() => state.Drained(id, holdAfterDrain);

            public void Abandon() => state.Abandon(id);
        }
    }

    public class NeighbourView
    {
        public NeighbourView(string instanceName, HostUpgradeDrainStatus? status, string? problem)
        {
            InstanceName = instanceName;
            Status = status;
            Problem = problem;
        }

        public string InstanceName { get; }

        /// <summary>
        /// Null when the instance has never written a status file.
        /// </summary>
        public HostUpgradeDrainStatus? Status { get; }

        public string? Problem { get; }
    }
}
