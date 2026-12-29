using System;
using System.Collections.Generic;

namespace Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1
{
    public class UpgradeDrainStatusResponseV1
    {
        public UpgradeDrainStatusResponseV1(string taskId, UpgradeDrainState state, List<string> logs, long nextLogSequence)
        {
            TaskId = taskId;
            State = state;
            Logs = logs;
            NextLogSequence = nextLogSequence;
        }

        public string TaskId { get; }

        public UpgradeDrainState State { get; }

        /// <summary>
        /// Messages for the task log, written since the last status.
        /// </summary>
        public List<string> Logs { get; }

        public long NextLogSequence { get; }
    }
}
