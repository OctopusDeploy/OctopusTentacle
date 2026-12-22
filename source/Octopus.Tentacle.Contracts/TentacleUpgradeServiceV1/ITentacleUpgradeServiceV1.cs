using System;

namespace Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1
{
    /// <summary>
    /// Lets Octopus Server drain a Tentacle before upgrading it.
    /// A drain holds new scripts back and waits for running scripts to finish.
    /// Octopus Server still runs the upgrade itself. Scripts from the task that started the drain always run.
    /// </summary>
    public interface ITentacleUpgradeServiceV1
    {
        /// <summary>
        /// Starts draining, and returns straight away. Starting a drain that is already in progress for the same task returns its status.
        /// </summary>
        UpgradeDrainStatusResponseV1 StartDrain(StartUpgradeDrainCommandV1 command);

        UpgradeDrainStatusResponseV1 GetDrainStatus(UpgradeDrainStatusRequestV1 request);

        /// <summary>
        /// Stops draining, or ends the hold after a drain, so new scripts can start again.
        /// </summary>
        UpgradeDrainStatusResponseV1 ReleaseDrain(ReleaseUpgradeDrainCommandV1 command);
    }
}
