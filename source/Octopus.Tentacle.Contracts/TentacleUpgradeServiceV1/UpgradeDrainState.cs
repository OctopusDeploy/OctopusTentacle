using System;

namespace Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1
{
    public enum UpgradeDrainState
    {
        /// <summary>
        /// Waiting for running scripts to finish. New scripts are held back.
        /// </summary>
        Draining,

        /// <summary>
        /// No scripts are running, and new scripts are held back until the Tentacle restarts, the drain is released, or the hold ends.
        /// </summary>
        Drained,

        /// <summary>
        /// Scripts were still running when the drain timed out. New scripts can start again.
        /// </summary>
        TimedOut,

        /// <summary>
        /// The drain was released. New scripts can start again.
        /// </summary>
        Released,

        /// <summary>
        /// This Tentacle doesn't know about a drain for the task, usually because it has restarted since.
        /// </summary>
        NotFound,

        /// <summary>
        /// The drain failed unexpectedly. The logs say why. New scripts can start again.
        /// </summary>
        Failed,

        /// <summary>
        /// Another task is already draining the Tentacle to upgrade it, so this task's drain didn't start, and there is nothing to release.
        /// This task's scripts wait until that upgrade ends, so a script that checks the Tentacle's version runs once it has.
        /// The logs name the other task.
        /// </summary>
        AnotherDrainingInProgress
    }
}
