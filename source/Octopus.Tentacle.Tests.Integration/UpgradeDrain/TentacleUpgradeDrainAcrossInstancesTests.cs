using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Newtonsoft.Json;
using NUnit.Framework;
using Octopus.Tentacle.Client.Upgrade;
using Octopus.Tentacle.CommonTestUtils;
using Octopus.Tentacle.Tests.Integration.Support;

namespace Octopus.Tentacle.Tests.Integration.UpgradeDrain
{
    /// <summary>
    /// Every Tentacle instance on a host shares the same binaries, so upgrading one restarts them all.
    /// A drain therefore waits for the other instances on the host too, and they hold their new scripts back until they restart.
    /// Some of these tests wait for an instance to stop responding, which takes 30 seconds.
    /// </summary>
    [IntegrationTestTimeout(300)]
    public class TentacleUpgradeDrainAcrossInstancesTests : IntegrationTest
    {
        const string UpgradeTaskId = "ServerTasks-Upgrade";

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task ADrainWaitsForScriptsOnTheOtherInstancesThenHoldsTheirNewScriptsBackUntilItIsReleased(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var instanceRegistry = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);
            await using var neighbour = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);

            var runningScript = neighbour.StartLongRunningScript("ServerTasks-1", CancellationToken);
            await runningScript.WaitUntilStarted("the script on the other instance starts", CancellationToken);

            var drainLog = new RecordingTaskLog();
            var drain = upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, drainLog, CancellationToken);
            await UpgradeDrainTestSupport.WaitUntil(
                () => drainLog.Contains($"Waiting for scripts in task [ServerTasks-1](~/app#/tasks/ServerTasks-1) on the Tentacle instance {neighbour.RunningTentacle.InstanceName}"),
                "the drain reports it is waiting for the script on the other instance",
                CancellationToken);

            var heldBackScript = neighbour.StartScript("ServerTasks-2", CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("the other instance should hold new scripts back while the drain waits");
            drain.IsCompleted.Should().BeFalse("the drain should wait for the script on the other instance");

            runningScript.Finish();
            var (result, _) = await drain;
            result.Should().Be(UpgradeDrainResult.Drained);
            drainLog.Messages.Should().Contain(m => m.Contains($"The Tentacle instance {neighbour.RunningTentacle.InstanceName} shares this host and will restart during the upgrade."));

            var upgradeScript = neighbour.StartScript(UpgradeTaskId, CancellationToken);
            await upgradeScript.WaitUntilStarted("scripts from the upgrade task still run on the other instances", CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("the other instance should keep holding new scripts back until the upgrade restarts it");

            await upgraded.Release(UpgradeTaskId, CancellationToken);
            await heldBackScript.WaitUntilStarted("releasing the drain lets the other instances start new scripts again", CancellationToken);
            await heldBackScript.ShouldSucceed();
            (await heldBackScript.Output()).Should().Contain($"The Tentacle instance {upgraded.RunningTentacle.InstanceName} on this host is being upgraded by task [{UpgradeTaskId}]");
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task AnInstanceThatHasStoppedIsNotWaitedFor(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var instanceRegistry = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);
            await using var stopped = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);
            await stopped.RunningTentacle.Stop(CancellationToken);

            var (result, log) = await upgraded.Drain(UpgradeTaskId, TimeSpan.FromMinutes(3), UpgradeDrainTestSupport.LongTime, CancellationToken);

            result.Should().Be(UpgradeDrainResult.Drained);
            // The stopped instance may not have written its status before it stopped, so either reason can be logged.
            log.Messages.Should().Contain(m => m.Contains($"The Tentacle instance {stopped.RunningTentacle.InstanceName} on this host") && m.Contains("The upgrade won't wait for it."));
            await upgraded.Release(UpgradeTaskId, CancellationToken);
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task AnInstanceThatCannotBeCheckedIsLoggedAndNotWaitedFor(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var instanceRegistry = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);
            RegisterInstanceWithAMissingConfigurationFile(instanceRegistry, "Broken");

            var (result, log) = await upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);

            result.Should().Be(UpgradeDrainResult.Drained);
            log.Messages.Should().Contain(m => m.Contains("Couldn't check the Tentacle instance Broken on this host, so the upgrade won't wait for its scripts."));
            await upgraded.Release(UpgradeTaskId, CancellationToken);
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task OtherInstancesStartNewScriptsAgainWhenTheUpgradingInstanceStopsPartWayThroughADrain(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var instanceRegistry = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, instanceRegistry, b => b.WithRetriesDisabled());
            await using var neighbour = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);

            var runningScript = neighbour.StartLongRunningScript("ServerTasks-1", CancellationToken);
            await runningScript.WaitUntilStarted("the script on the other instance starts", CancellationToken);

            var drainLog = new RecordingTaskLog();
            _ = upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, drainLog, CancellationToken);
            await UpgradeDrainTestSupport.WaitUntil(
                () => drainLog.Contains($"on the Tentacle instance {neighbour.RunningTentacle.InstanceName}"),
                "the other instance joins the drain",
                CancellationToken);

            var heldBackScript = neighbour.StartScript("ServerTasks-2", CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("the other instance should hold new scripts back while the drain waits");

            // The upgrading instance dies part way through its drain
            await upgraded.RunningTentacle.Stop(CancellationToken);

            await UpgradeDrainTestSupport.WaitUntil(() => heldBackScript.HasStarted,
                "the other instance notices the upgrading instance has stopped responding",
                CancellationToken,
                TimeSpan.FromMinutes(2));

            runningScript.Finish();
            await runningScript.ShouldSucceed();
            await heldBackScript.ShouldSucceed();
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task AnInstanceThatRestartsAfterTheDrainStartsNewScripts(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var instanceRegistry = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);
            await using var neighbour = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);

            var (result, _) = await upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);
            result.Should().Be(UpgradeDrainResult.Drained);

            // The upgrade restarts every instance on the host. The other instance's new process never joined the drain.
            await neighbour.RunningTentacle.Restart(CancellationToken);

            var newScript = neighbour.StartScript("ServerTasks-1", CancellationToken);
            await newScript.WaitUntilStarted("a restarted instance doesn't hold scripts back", CancellationToken);
            await newScript.ShouldSucceed();

            await upgraded.Release(UpgradeTaskId, CancellationToken);
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task OtherInstancesKeepHoldingScriptsBackWhileTheUpgradedInstanceRestarts(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var instanceRegistry = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);
            await using var neighbour = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);

            var (result, _) = await upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, TimeSpan.FromSeconds(45), CancellationToken);
            result.Should().Be(UpgradeDrainResult.Drained);

            var heldBackScript = neighbour.StartScript("ServerTasks-1", CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("the other instance should hold new scripts back once the drain finishes");

            // On Linux the upgrade restarts the instances one at a time. The upgraded instance can come back before the others restart.
            await upgraded.RunningTentacle.Restart(CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("the other instance should keep holding scripts back until it restarts too");

            await UpgradeDrainTestSupport.WaitUntil(() => heldBackScript.HasStarted,
                "the hold ends when the other instance is never restarted",
                CancellationToken,
                TimeSpan.FromMinutes(2));
            await heldBackScript.ShouldSucceed();
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task WhenOneTaskDrainsTwoInstancesOnAHostAtOnceOnlyOneOfThemDrains(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var instanceRegistry = new TemporaryDirectory();
            await using var first = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);
            await using var second = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);

            // Octopus Server upgrades several machines at once
            var drains = await Task.WhenAll(
                first.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken),
                second.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken));

            drains.Should().ContainSingle(d => d.Result == UpgradeDrainResult.Drained, "upgrading one instance restarts them all, so only one should drain");
            var (drained, other) = drains[0].Result == UpgradeDrainResult.Drained ? (first, drains[1]) : (second, drains[0]);
            other.Result.Should().Be(UpgradeDrainResult.AnotherDrainingInProgress);
            other.Log.Messages.Should().Contain(m => m.Contains($"This task is already upgrading the Tentacle instance {drained.RunningTentacle.InstanceName} on this host."));

            await drained.Release(UpgradeTaskId, CancellationToken);
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task WhenTwoTasksDrainInstancesOnAHostAtOnceOnlyOneUpgradesThem(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var instanceRegistry = new TemporaryDirectory();
            await using var first = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);
            await using var second = await Tentacle(tentacleConfigurationTestCase, instanceRegistry);
            const string firstTaskId = "ServerTasks-Upgrade-1";
            const string secondTaskId = "ServerTasks-Upgrade-2";

            var drains = await Task.WhenAll(
                first.Drain(firstTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken),
                second.Drain(secondTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken));

            drains.Should().ContainSingle(d => d.Result == UpgradeDrainResult.Drained, "upgrading one instance restarts them all, so only one task should upgrade them");
            var (winner, winnerTaskId, loser, loserTaskId, losingDrain) = drains[0].Result == UpgradeDrainResult.Drained
                ? (first, firstTaskId, second, secondTaskId, drains[1])
                : (second, secondTaskId, first, firstTaskId, drains[0]);
            losingDrain.Result.Should().Be(UpgradeDrainResult.AnotherDrainingInProgress);
            losingDrain.Log.Messages.Should().Contain(m => m.Contains($"The Tentacle instance {winner.RunningTentacle.InstanceName} on this host is being upgraded by task [{winnerTaskId}]"));

            // Such as the script that checks whether the other upgrade has upgraded the Tentacle
            var loserScript = loser.StartScript(loserTaskId, CancellationToken);
            await loserScript.ShouldStillBeHeldBack("the other task's scripts wait for the upgrade, like any other script");

            // The other task's drain mustn't hold the upgrade back
            var upgradeScript = winner.StartScript(winnerTaskId, CancellationToken);
            await upgradeScript.WaitUntilStarted("the upgrade of the instance that drained should run", CancellationToken);
            await upgradeScript.ShouldSucceed();

            await winner.Release(winnerTaskId, CancellationToken);
            await loserScript.WaitUntilStarted("ending the upgrade lets the other task's scripts start", CancellationToken);
            await loserScript.ShouldSucceed();
        }

        async Task<ClientAndTentacle> Tentacle(TentacleConfigurationTestCase tentacleConfigurationTestCase,
            TemporaryDirectory instanceRegistry,
            Func<ClientAndTentacleBuilder, ClientAndTentacleBuilder>? configure = null)
        {
            var builder = tentacleConfigurationTestCase.CreateBuilder().WithQuickPolling().OnSharedHost(instanceRegistry);
            return await (configure?.Invoke(builder) ?? builder).Build(CancellationToken);
        }

        static void RegisterInstanceWithAMissingConfigurationFile(TemporaryDirectory instanceRegistry, string instanceName)
        {
            var instances = Path.Combine(instanceRegistry.DirectoryPath, "Tentacle", "Instances");
            Directory.CreateDirectory(instances);
            File.WriteAllText(Path.Combine(instances, instanceName.ToLowerInvariant() + ".config"),
                JsonConvert.SerializeObject(new { Name = instanceName, ConfigurationFilePath = Path.Combine(instanceRegistry.DirectoryPath, "missing", "missing.config") }));
        }
    }
}
