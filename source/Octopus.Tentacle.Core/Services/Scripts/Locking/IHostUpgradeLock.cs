using System;

namespace Octopus.Tentacle.Core.Services.Scripts.Locking
{
    /// <summary>
    /// Every Tentacle instance on a host shares the same binaries, so upgrading one restarts them all.
    /// This lets the instance that is being upgraded hold new scripts back on the other instances, and wait for their running scripts.
    /// </summary>
    public interface IHostUpgradeLock
    {
        /// <summary>
        /// Tells the other instances on the host that this instance is running a script, until the result is disposed.
        /// Returns null when another instance is being upgraded, so the script must wait.
        /// </summary>
        IDisposable? TryEnterScript(out HostUpgrade? upgradeInProgress);

        /// <summary>
        /// Holds new scripts back on the other instances on the host.
        /// Returns null when another instance is already being upgraded. Only one instance on a host drains at a time.
        /// </summary>
        IHostUpgradeDrain? TryBeginDrain(string taskId, out HostUpgrade? upgradeInProgress);
    }

    public interface IHostUpgradeDrain
    {
        bool OtherInstancesHaveNoRunningScripts();

        /// <summary>
        /// Every instance has drained, and the upgrade is about to restart them.
        /// The other instances keep holding new scripts back until they restart, or until <paramref name="holdAfterDrain"/> passes.
        /// </summary>
        void Drained(TimeSpan holdAfterDrain);

        /// <summary>
        /// The other instances can start new scripts again.
        /// </summary>
        void Release();
    }

    /// <summary>
    /// An upgrade of another Tentacle instance on this host.
    /// </summary>
    public class HostUpgrade
    {
        public HostUpgrade(string? instanceName, string? taskId)
        {
            InstanceName = instanceName;
            TaskId = taskId;
        }

        /// <summary>
        /// Null when we can tell an instance is being upgraded, but not which one.
        /// </summary>
        public string? InstanceName { get; }

        public string? TaskId { get; }
    }

    /// <summary>
    /// Used where there are no other instances to coordinate with, such as in tests and the Kubernetes agent.
    /// </summary>
    public class NoHostUpgradeLock : IHostUpgradeLock
    {
        public IDisposable? TryEnterScript(out HostUpgrade? upgradeInProgress)
        {
            upgradeInProgress = null;
            return NoScriptPass.Instance;
        }

        public IHostUpgradeDrain? TryBeginDrain(string taskId, out HostUpgrade? upgradeInProgress)
        {
            upgradeInProgress = null;
            return NoDrain.Instance;
        }

        class NoScriptPass : IDisposable
        {
            public static readonly NoScriptPass Instance = new();

            public void Dispose()
            {
            }
        }

        internal class NoDrain : IHostUpgradeDrain
        {
            public static readonly NoDrain Instance = new();

            public bool OtherInstancesHaveNoRunningScripts() => true;

            public void Drained(TimeSpan holdAfterDrain)
            {
            }

            public void Release()
            {
            }
        }
    }
}
