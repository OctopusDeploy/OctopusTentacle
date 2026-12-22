using System;
using System.Collections.Generic;
using System.Linq;

namespace Octopus.Tentacle.Core.Services.Scripts.Locking
{
    /// <summary>
    /// Every Tentacle instance on a host shares the same binaries, so upgrading one restarts them all.
    /// This lets the Tentacle that was asked to drain ask the other instances on the host to drain too.
    /// </summary>
    public interface IHostUpgradeDrain
    {
        IHostUpgradeDrainRequest Begin(string taskId, TimeSpan holdAfterDrain);
    }

    public interface IHostUpgradeDrainRequest
    {
        /// <summary>
        /// Identifies this drain to the other instances on the host.
        /// When two drains on the host overlap, the one with the lower id carries on.
        /// </summary>
        string Id { get; }

        /// <summary>
        /// Where the other instances on the host have got to.
        /// Every call returns any problems found since the last call, so each one is only logged once.
        /// </summary>
        HostUpgradeDrainProgress GetProgress();

        /// <summary>
        /// Every instance has drained, and the upgrade is about to restart them.
        /// The other instances keep holding new scripts back until they restart, or until the hold ends.
        /// </summary>
        void Drained();

        /// <summary>
        /// The drain timed out, was canceled, or the upgrade never restarted the Tentacle.
        /// The other instances can start new scripts again.
        /// </summary>
        void Abandon();
    }

    public class HostUpgradeDrainProgress
    {
        public HostUpgradeDrainProgress(IReadOnlyList<BusyNeighbour> busyNeighbours, IReadOnlyList<string> newMessages, bool stillChecking = false)
        {
            BusyNeighbours = busyNeighbours;
            NewMessages = newMessages;
            StillChecking = stillChecking;
        }

        /// <summary>
        /// The other instances on the host haven't been checked since the drain began, so we don't know whether they are busy yet.
        /// </summary>
        public bool StillChecking { get; }

        public IReadOnlyList<BusyNeighbour> BusyNeighbours { get; }

        /// <summary>
        /// Things the task log should show, such as which instances will restart, or an instance we can't see.
        /// </summary>
        public IReadOnlyList<string> NewMessages { get; }

        public bool AllDrained => !StillChecking && BusyNeighbours.Count == 0;
    }

    public class BusyNeighbour
    {
        public BusyNeighbour(string instanceName, IReadOnlyList<string> runningTaskIds)
        {
            InstanceName = instanceName;
            RunningTaskIds = runningTaskIds;
        }

        public string InstanceName { get; }

        /// <summary>
        /// Empty when the instance hasn't responded to the drain yet.
        /// </summary>
        public IReadOnlyList<string> RunningTaskIds { get; }
    }

    /// <summary>
    /// Used where there are no other instances to coordinate with, such as in tests and the Kubernetes agent.
    /// </summary>
    public class NoHostUpgradeDrain : IHostUpgradeDrain
    {
        public IHostUpgradeDrainRequest Begin(string taskId, TimeSpan holdAfterDrain) => new Request();

        class Request : IHostUpgradeDrainRequest
        {
            static readonly HostUpgradeDrainProgress Nothing = new(Array.Empty<BusyNeighbour>(), Array.Empty<string>());

            public string Id { get; } = Guid.NewGuid().ToString("N");

            public HostUpgradeDrainProgress GetProgress() => Nothing;

            public void Drained()
            {
            }

            public void Abandon()
            {
            }
        }
    }
}
