using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Core.Services.Scripts.Locking;
using Octopus.Tentacle.Core.Services.Upgrade;

namespace Octopus.Tentacle.Tests.Upgrade
{
    /// <summary>
    /// Draining is tested end to end in TentacleUpgradeDrainTests. These are edge cases that can't be reached reliably from there.
    /// </summary>
    public class TentacleUpgradeServiceV1Tests
    {
        static readonly TimeSpan LongTime = TimeSpan.FromMinutes(10);

        [Test]
        public async Task StartingTheSameDrainAgainAtOnceReturnsTheSameDrain()
        {
            var service = new TentacleUpgradeServiceV1(new TentacleUpgradeGate(), Substitute.For<ISystemLog>());
            var cancellationToken = new CancellationTokenSource(TimeSpan.FromMinutes(1)).Token;

            // Such as when Octopus Server retries the call. A retry must never be told its own drain is another upgrade.
            var starts = await Task.WhenAll(Enumerable.Range(0, 20)
                .Select(_ => Task.Run(() => service.StartDrainAsync(new StartUpgradeDrainCommandV1("ServerTasks-Upgrade", LongTime, LongTime), cancellationToken), cancellationToken)));

            starts.Select(s => s.State).Should().OnlyContain(state => state == UpgradeDrainState.Draining || state == UpgradeDrainState.Drained);
            await WaitUntilDrained(service, "ServerTasks-Upgrade", cancellationToken);
        }

        static async Task WaitUntilDrained(TentacleUpgradeServiceV1 service, string taskId, CancellationToken cancellationToken)
        {
            // Nothing is running, so the drain finishes straight away
            while ((await Status(service, taskId, cancellationToken)).State == UpgradeDrainState.Draining)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
            }

            (await Status(service, taskId, cancellationToken)).State.Should().Be(UpgradeDrainState.Drained);
        }

        static Task<UpgradeDrainStatusResponseV1> Status(TentacleUpgradeServiceV1 service, string taskId, CancellationToken cancellationToken)
            => service.GetDrainStatusAsync(new UpgradeDrainStatusRequestV1(taskId, 0), cancellationToken);
    }
}
