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
    [TestFixture]
    public class TentacleUpgradeServiceV1Fixture
    {
        static readonly TimeSpan LongTime = TimeSpan.FromMinutes(10);

        TentacleUpgradeServiceV1 service = null!;
        CancellationToken cancellationToken;

        [SetUp]
        public void SetUp()
        {
            service = new TentacleUpgradeServiceV1(new TentacleUpgradeGate(), Substitute.For<ISystemLog>());
            cancellationToken = new CancellationTokenSource(TimeSpan.FromMinutes(1)).Token;
        }

        [Test]
        public async Task ASecondTaskIsToldAnotherDrainingIsInProgress()
        {
            await StartAndWaitUntilDrained("ServerTasks-UpgradeA");

            var second = await service.StartDrainAsync(new StartUpgradeDrainCommandV1("ServerTasks-UpgradeB", LongTime, LongTime), cancellationToken);

            second.State.Should().Be(UpgradeDrainState.AnotherDrainingInProgress);
            second.Logs.Should().Equal("This Tentacle is already being upgraded by task [ServerTasks-UpgradeA](~/app#/tasks/ServerTasks-UpgradeA), so this task won't upgrade it.");

            // The second task has no drain to poll or release, and releasing it doesn't release the first task's drain
            (await Status("ServerTasks-UpgradeB")).State.Should().Be(UpgradeDrainState.NotFound);
            (await service.ReleaseDrainAsync(new ReleaseUpgradeDrainCommandV1("ServerTasks-UpgradeB", 0), cancellationToken)).State.Should().Be(UpgradeDrainState.NotFound);
            (await Status("ServerTasks-UpgradeA")).State.Should().Be(UpgradeDrainState.Drained);
        }

        [Test]
        public async Task AnotherTaskCanDrainOnceTheFirstDrainIsReleased()
        {
            await StartAndWaitUntilDrained("ServerTasks-UpgradeA");
            (await service.ReleaseDrainAsync(new ReleaseUpgradeDrainCommandV1("ServerTasks-UpgradeA", 0), cancellationToken)).State.Should().Be(UpgradeDrainState.Released);

            await StartAndWaitUntilDrained("ServerTasks-UpgradeB");
        }

        [Test]
        public async Task StartingTheSameDrainAgainAtOnceReturnsTheSameDrain()
        {
            // Such as when Octopus Server retries the call. A retry must never be told its own drain is another upgrade.
            var starts = await Task.WhenAll(Enumerable.Range(0, 20)
                .Select(_ => Task.Run(() => service.StartDrainAsync(new StartUpgradeDrainCommandV1("ServerTasks-Upgrade", LongTime, LongTime), cancellationToken), cancellationToken)));

            starts.Select(s => s.State).Should().OnlyContain(state => state == UpgradeDrainState.Draining || state == UpgradeDrainState.Drained);
            await WaitUntilDrained("ServerTasks-Upgrade");
        }

        async Task StartAndWaitUntilDrained(string taskId)
        {
            var start = await service.StartDrainAsync(new StartUpgradeDrainCommandV1(taskId, LongTime, LongTime), cancellationToken);
            start.State.Should().BeOneOf(UpgradeDrainState.Draining, UpgradeDrainState.Drained);
            await WaitUntilDrained(taskId);
        }

        async Task WaitUntilDrained(string taskId)
        {
            // Nothing is running, so the drain finishes straight away
            while ((await Status(taskId)).State == UpgradeDrainState.Draining)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
            }

            (await Status(taskId)).State.Should().Be(UpgradeDrainState.Drained);
        }

        Task<UpgradeDrainStatusResponseV1> Status(string taskId)
            => service.GetDrainStatusAsync(new UpgradeDrainStatusRequestV1(taskId, 0), cancellationToken);
    }
}
