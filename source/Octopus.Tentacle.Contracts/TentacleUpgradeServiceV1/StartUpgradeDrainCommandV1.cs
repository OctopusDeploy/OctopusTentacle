using System;

namespace Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1
{
    public class StartUpgradeDrainCommandV1
    {
        public StartUpgradeDrainCommandV1(string taskId, TimeSpan drainTimeout, TimeSpan holdAfterDrain)
        {
            TaskId = taskId;
            DrainTimeout = drainTimeout;
            HoldAfterDrain = holdAfterDrain;
        }

        /// <summary>
        /// The upgrade task. Its scripts keep running while new scripts from other tasks are held back.
        /// </summary>
        public string TaskId { get; }

        /// <summary>
        /// How long to wait for running scripts to finish. After that, the drain times out and new scripts can start again.
        /// </summary>
        public TimeSpan DrainTimeout { get; }

        /// <summary>
        /// How long to keep holding new scripts back after the drain, if the Tentacle doesn't restart and the drain isn't released.
        /// </summary>
        public TimeSpan HoldAfterDrain { get; }
    }
}
