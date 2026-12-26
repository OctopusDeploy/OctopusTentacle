using System;

namespace Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1
{
    public class UpgradeDrainStatusRequestV1
    {
        public UpgradeDrainStatusRequestV1(string taskId, long lastLogSequence)
        {
            TaskId = taskId;
            LastLogSequence = lastLogSequence;
        }

        public string TaskId { get; }

        public long LastLogSequence { get; }
    }
}
