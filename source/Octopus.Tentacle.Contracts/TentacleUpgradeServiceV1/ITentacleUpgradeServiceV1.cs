using System;

namespace Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1
{
    /// <summary>
    /// Lets Octopus Server drain a Tentacle before upgrading it.
    /// A drain holds new scripts back and waits for running scripts to finish, on this Tentacle and on the other Tentacle instances on its host.
    /// Octopus Server still runs the upgrade itself. Scripts from the task that started the drain always run.
    /// Only one task drains a Tentacle, or any of the Tentacle instances on its host, at a time, so only one task upgrades them.
    /// Octopus Server can start more than one upgrade of the same Tentacle, such as from two upgrade tasks at once.
    /// The others get <see cref="UpgradeDrainState.AnotherDrainingInProgress"/>, and their scripts wait for that upgrade to end.
    /// </summary>
    public interface ITentacleUpgradeServiceV1
    {
        /// <summary>
        /// Starts draining, and returns straight away. Starting a drain that is already in progress for the same task returns its status.
        /// If another task is draining the Tentacle, or another instance on its host is being drained, returns <see cref="UpgradeDrainState.AnotherDrainingInProgress"/> and doesn't start a drain.
        /// </summary>
        UpgradeDrainStatusResponseV1 StartDrain(StartUpgradeDrainCommandV1 command);

        UpgradeDrainStatusResponseV1 GetDrainStatus(UpgradeDrainStatusRequestV1 request);

        /// <summary>
        /// Stops draining, or ends the hold after a drain, so new scripts can start again.
        /// </summary>
        UpgradeDrainStatusResponseV1 ReleaseDrain(ReleaseUpgradeDrainCommandV1 command);
    }
}
