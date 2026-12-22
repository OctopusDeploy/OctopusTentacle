using System;

namespace Octopus.Tentacle.Client.Upgrade
{
    public enum UpgradeDrainResult
    {
        /// <summary>
        /// No scripts are running on the Tentacle, and new scripts are held back.
        /// The Tentacle can be upgraded.
        /// </summary>
        Drained,

        /// <summary>
        /// Scripts were still running when the drain timed out, or the drain ended for another reason. New scripts can start again.
        /// The Tentacle should not be upgraded yet.
        /// </summary>
        NotDrained,

        /// <summary>
        /// This version of Tentacle can't drain. Upgrading it stops any scripts that are running.
        /// </summary>
        NotSupported
    }
}
