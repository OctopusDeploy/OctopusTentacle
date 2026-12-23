using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Core.Services.Scripts.Locking;
using Octopus.Tentacle.Services.Upgrade;

namespace Octopus.Tentacle.Core.Services.Upgrade
{
    /// <summary>
    /// Lets Octopus Server drain this Tentacle before it upgrades it. See <see cref="TentacleUpgradeGate"/>.
    /// A drain can take a long time, so it runs in the background, and Octopus Server polls for its status.
    /// </summary>
    [Service(typeof(ITentacleUpgradeServiceV1))]
    public class TentacleUpgradeServiceV1 : IAsyncTentacleUpgradeServiceV1
    {
        static readonly TimeSpan DefaultHoldAfterDrain = TimeSpan.FromMinutes(10);
        static readonly TimeSpan WaitForReleaseToFinish = TimeSpan.FromSeconds(30);

        readonly TentacleUpgradeGate gate;
        readonly ISystemLog log;

        // Starting a drain checks for an existing one, then closes the gate. Both happen under this lock, so retries of the same call don't race.
        readonly object sync = new();

        DrainOperation? currentDrainOperation;

        public TentacleUpgradeServiceV1(TentacleUpgradeGate gate, ISystemLog log)
        {
            this.gate = gate;
            this.log = log;
        }

        public Task<UpgradeDrainStatusResponseV1> StartDrainAsync(StartUpgradeDrainCommandV1 command, CancellationToken cancellationToken)
        {
            var holdAfterDrain = command.HoldAfterDrain > TimeSpan.Zero ? command.HoldAfterDrain : DefaultHoldAfterDrain;

            lock (sync)
            {
                // Starting again while the drain is in progress, such as when Octopus Server retries the call, returns the same drain.
                // A drain that has ended can be started again, such as when Octopus Server comes back to a busy Tentacle.
                if (GetDrainIfForTask(command.TaskId) is { HasEnded: false } existing)
                {
                    return Task.FromResult(existing.Status(0));
                }

                var gateClosure = gate.TryClose(command.TaskId, log, out var drainingTaskId);
                if (gateClosure == null)
                {
                    // Only one task upgrades the Tentacle. This task's scripts wait for that upgrade like any other script.
                    var message = $"This Tentacle is already being upgraded by task {TentacleUpgradeGate.TaskLink(drainingTaskId!)}, so this task won't upgrade it.";
                    log.Info($"[{command.TaskId}] {message}");
                    return Task.FromResult(new UpgradeDrainStatusResponseV1(command.TaskId, UpgradeDrainState.AnotherDrainingInProgress, new List<string> { message }, 1));
                }

                currentDrainOperation = DrainOperation.Start(gateClosure, log, command.TaskId, command.DrainTimeout, holdAfterDrain);
                return Task.FromResult(currentDrainOperation.Status(0));
            }
        }

        public async Task<UpgradeDrainStatusResponseV1> GetDrainStatusAsync(UpgradeDrainStatusRequestV1 request, CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            
            var drain = GetDrainIfForTask(request.TaskId);
            if (drain is null)
            {
                return NotFound(request.TaskId, request.LastLogSequence);
            }
            
            return drain.Status(request.LastLogSequence);
        }

        public async Task<UpgradeDrainStatusResponseV1> ReleaseDrainAsync(ReleaseUpgradeDrainCommandV1 command, CancellationToken cancellationToken)
        {
            var drain = GetDrainIfForTask(command.TaskId);
            if (drain == null)
            {
                return NotFound(command.TaskId, command.LastLogSequence);
            }

            await drain.Release(WaitForReleaseToFinish);
            return drain.Status(command.LastLogSequence);
        }

        DrainOperation? GetDrainIfForTask(string taskId)
        {
            lock (sync)
            {
                return currentDrainOperation is { } drain && drain.TaskId == taskId ? drain : null;
            }
        }

        static UpgradeDrainStatusResponseV1 NotFound(string taskId, long lastLogSequence)
            => new(taskId, UpgradeDrainState.NotFound, new List<string>(), lastLogSequence);
    }
}
