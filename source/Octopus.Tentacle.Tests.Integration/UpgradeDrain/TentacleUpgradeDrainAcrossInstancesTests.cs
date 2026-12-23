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
    /// </summary>
    [IntegrationTestTimeout(300)]
    public class TentacleUpgradeDrainAcrossInstancesTests : IntegrationTest
    {
        const string UpgradeTaskId = "ServerTasks-Upgrade";

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task ADrainWaitsForScriptsOnTheOtherInstancesThenHoldsTheirNewScriptsBackUntilItIsReleased(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host);
            await using var other = await Tentacle(tentacleConfigurationTestCase, host);

            var runningScript = other.StartLongRunningScript("ServerTasks-1", CancellationToken);
            await runningScript.WaitUntilStarted("the script on the other instance starts", CancellationToken);

            var drainLog = new RecordingTaskLog();
            var drain = upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, drainLog, CancellationToken);
            await UpgradeDrainTestSupport.WaitUntil(
                () => drainLog.Contains("Waiting for scripts on the other Tentacle instances on this host to finish before the Tentacle is upgraded."),
                "the drain reports it is waiting for the script on the other instance",
                CancellationToken);

            var heldBackScript = other.StartScript("ServerTasks-2", CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("the other instance should hold new scripts back while the drain waits");
            drain.IsCompleted.Should().BeFalse("the drain should wait for the script on the other instance");

            runningScript.Finish();
            var (result, _) = await drain;
            result.Should().Be(UpgradeDrainResult.Drained);

            var upgradeScript = upgraded.StartScript(UpgradeTaskId, CancellationToken);
            await upgradeScript.WaitUntilStarted("scripts from the upgrade task run on the instance that drained", CancellationToken);
            await upgradeScript.ShouldSucceed();
            await heldBackScript.ShouldStillBeHeldBack("the other instance should keep holding new scripts back until the upgrade restarts it");

            // The upgrade is about to restart the other instance, so nothing should start there, whichever task it is from
            var upgradeTaskScriptOnOtherInstance = other.StartScript(UpgradeTaskId, CancellationToken);
            await upgradeTaskScriptOnOtherInstance.ShouldStillBeHeldBack("only the instance that drained runs the upgrade");

            await upgraded.Release(UpgradeTaskId, CancellationToken);
            await heldBackScript.WaitUntilStarted("releasing the drain lets the other instances start new scripts again", CancellationToken);
            await heldBackScript.ShouldSucceed();
            await upgradeTaskScriptOnOtherInstance.ShouldSucceed();
            (await heldBackScript.Output()).Should().Contain($"The Tentacle instance {upgraded.RunningTentacle.InstanceName} on this host is being upgraded by task {UpgradeTaskId}.");
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task AnInstanceThatHasStoppedIsNotWaitedFor(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host);
            await using var stopped = await Tentacle(tentacleConfigurationTestCase, host);
            await stopped.RunningTentacle.Stop(CancellationToken);

            var (result, _) = await upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);

            result.Should().Be(UpgradeDrainResult.Drained);
            await upgraded.Release(UpgradeTaskId, CancellationToken);
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task OtherInstancesStartNewScriptsAgainWhenTheUpgradingInstanceStopsPartWayThroughADrain(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host, b => b.WithRetriesDisabled());
            await using var other = await Tentacle(tentacleConfigurationTestCase, host);

            var runningScript = other.StartLongRunningScript("ServerTasks-1", CancellationToken);
            await runningScript.WaitUntilStarted("the script on the other instance starts", CancellationToken);

            var drainLog = new RecordingTaskLog();
            _ = upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, drainLog, CancellationToken);
            await UpgradeDrainTestSupport.WaitUntil(
                () => drainLog.Contains("Waiting for scripts on the other Tentacle instances on this host"),
                "the drain waits for the other instance",
                CancellationToken);

            var heldBackScript = other.StartScript("ServerTasks-2", CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("the other instance should hold new scripts back while the drain waits");

            // The upgrading instance dies part way through its drain
            await upgraded.RunningTentacle.Stop(CancellationToken);

            await heldBackScript.WaitUntilStarted("the upgrading instance has stopped, so nothing is being upgraded", CancellationToken);
            runningScript.Finish();
            await runningScript.ShouldSucceed();
            await heldBackScript.ShouldSucceed();
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task AnInstanceThatRestartsAfterTheDrainStartsNewScripts(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host);
            await using var other = await Tentacle(tentacleConfigurationTestCase, host);

            var (result, _) = await upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);
            result.Should().Be(UpgradeDrainResult.Drained);

            // The upgrade restarts every instance on the host. On Linux it restarts them one at a time.
            await upgraded.RunningTentacle.Restart(CancellationToken);
            await other.RunningTentacle.Restart(CancellationToken);

            var newScript = other.StartScript("ServerTasks-1", CancellationToken);
            await newScript.WaitUntilStarted("an instance that the upgrade has restarted doesn't hold scripts back", CancellationToken);
            await newScript.ShouldSucceed();
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task OtherInstancesKeepHoldingScriptsBackWhileTheUpgradedInstanceRestarts(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host);
            await using var other = await Tentacle(tentacleConfigurationTestCase, host);

            var (result, _) = await upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, TimeSpan.FromSeconds(40), CancellationToken);
            result.Should().Be(UpgradeDrainResult.Drained);

            var heldBackScript = other.StartScript("ServerTasks-1", CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("the other instance should hold new scripts back once the drain finishes");

            // The upgraded instance can come back before the others restart
            await upgraded.RunningTentacle.Restart(CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("the other instance should keep holding scripts back until it restarts too");

            await heldBackScript.WaitUntilStarted("the hold ends when the other instance is never restarted", CancellationToken);
            await heldBackScript.ShouldSucceed();
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task AnInstanceThatRestartsBeforeTheUpgradedInstanceHoldsScriptsBackUntilTheUpgradedInstanceRestarts(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host);
            await using var other = await Tentacle(tentacleConfigurationTestCase, host);

            var (result, _) = await upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);
            result.Should().Be(UpgradeDrainResult.Drained);

            // On Linux the upgrade restarts the instances one at a time, and the upgraded instance can be the last
            await other.RunningTentacle.Restart(CancellationToken);
            var heldBackScript = other.StartScript("ServerTasks-1", CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("the upgrade is still restarting the instances on the host");

            await upgraded.RunningTentacle.Restart(CancellationToken);
            await heldBackScript.WaitUntilStarted("the upgrade has restarted every instance", CancellationToken);
            await heldBackScript.ShouldSucceed();
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task AnInstanceThatIsRegisteredButCannotRunIsNotWaitedFor(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host);
            RegisterInstanceWithAMissingConfigurationFile(host, "Broken");

            var (result, _) = await upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);

            result.Should().Be(UpgradeDrainResult.Drained);
            await upgraded.Release(UpgradeTaskId, CancellationToken);
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task WhenOneTaskDrainsTwoInstancesOnAHostAtOnceOnlyOneOfThemDrains(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var first = await Tentacle(tentacleConfigurationTestCase, host);
            await using var second = await Tentacle(tentacleConfigurationTestCase, host);

            // Octopus Server upgrades several machines at once
            var drains = await Task.WhenAll(
                first.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken),
                second.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken));

            drains.Should().ContainSingle(d => d.Result == UpgradeDrainResult.Drained, "upgrading one instance restarts them all, so only one should drain");
            var (drained, notDrained) = drains[0].Result == UpgradeDrainResult.Drained ? (first, drains[1]) : (second, drains[0]);
            notDrained.Result.Should().Be(UpgradeDrainResult.AnotherDrainingInProgress);
            notDrained.Log.Messages.Should().Contain(m => m.Contains($"The Tentacle instance {drained.RunningTentacle.InstanceName} on this host is being upgraded by task {UpgradeTaskId}. That upgrade restarts this Tentacle too, so this task won't upgrade it."));

            await drained.Release(UpgradeTaskId, CancellationToken);
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task WhenTwoTasksDrainInstancesOnAHostAtOnceTheyUpgradeOneAtATime(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            const string firstTaskId = "ServerTasks-Upgrade-1";
            const string secondTaskId = "ServerTasks-Upgrade-2";
            using var host = new TemporaryDirectory();
            await using var first = await Tentacle(tentacleConfigurationTestCase, host);
            await using var second = await Tentacle(tentacleConfigurationTestCase, host);

            var drains = await Task.WhenAll(
                first.Drain(firstTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken),
                second.Drain(secondTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken));

            drains.Should().ContainSingle(d => d.Result == UpgradeDrainResult.Drained);
            var (winner, winnerTaskId, loser, loserTaskId, losingDrain) = drains[0].Result == UpgradeDrainResult.Drained
                ? (first, firstTaskId, second, secondTaskId, drains[1])
                : (second, secondTaskId, first, firstTaskId, drains[0]);
            losingDrain.Result.Should().Be(UpgradeDrainResult.AnotherDrainingInProgress);
            losingDrain.Log.Messages.Should().Contain(m => m.Contains($"The Tentacle instance {winner.RunningTentacle.InstanceName} on this host is being upgraded by task {winnerTaskId}."));

            // The other task's drain mustn't hold the upgrade back
            var upgradeScript = winner.StartScript(winnerTaskId, CancellationToken);
            await upgradeScript.WaitUntilStarted("the upgrade of the instance that drained should run", CancellationToken);
            await upgradeScript.ShouldSucceed();

            // The other task's scripts wait for the upgrade, like any other script
            var losingTaskScript = loser.StartScript(loserTaskId, CancellationToken);
            await losingTaskScript.ShouldStillBeHeldBack("the other instance is about to be restarted by the first upgrade");

            await winner.Release(winnerTaskId, CancellationToken);
            await losingTaskScript.ShouldSucceed();
            var (result, _) = await loser.Drain(loserTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);
            result.Should().Be(UpgradeDrainResult.Drained, "the other instance can drain once the first upgrade has finished");
            await loser.Release(loserTaskId, CancellationToken);
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task AnInstanceCannotDrainWhileTheUpgradeOfAnotherInstanceIsRestartingTheHost(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host);
            await using var other = await Tentacle(tentacleConfigurationTestCase, host);

            var (result, _) = await upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);
            result.Should().Be(UpgradeDrainResult.Drained);

            // The upgrade stops the upgraded instance first. The other instance is still waiting to be restarted.
            await upgraded.RunningTentacle.Stop(CancellationToken);

            var (otherResult, otherLog) = await other.Drain("ServerTasks-AnotherUpgrade", UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);
            otherResult.Should().Be(UpgradeDrainResult.AnotherDrainingInProgress, "a second upgrade mustn't start while the first is restarting the host");
            otherLog.Messages.Should().Contain(m => m.Contains($"The Tentacle instance {upgraded.RunningTentacle.InstanceName} on this host is being upgraded by task {UpgradeTaskId}."));
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task WhenADrainTimesOutWaitingForAnotherInstanceTheOtherInstanceStartsNewScriptsAgain(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host);
            await using var other = await Tentacle(tentacleConfigurationTestCase, host);

            var runningScript = other.StartLongRunningScript("ServerTasks-1", CancellationToken);
            await runningScript.WaitUntilStarted("the script on the other instance starts", CancellationToken);

            var (result, log) = await upgraded.Drain(UpgradeTaskId, TimeSpan.FromSeconds(5), UpgradeDrainTestSupport.LongTime, CancellationToken);

            result.Should().Be(UpgradeDrainResult.NotDrained);
            log.Messages.Should().Contain(m => m.Contains("Waiting for scripts on the other Tentacle instances on this host to finish before the Tentacle is upgraded."));

            var newScript = other.StartScript("ServerTasks-2", CancellationToken);
            await newScript.WaitUntilStarted("the drain gave up, so the other instance isn't being upgraded", CancellationToken);
            await newScript.ShouldSucceed();
            var newScriptOnUpgraded = upgraded.StartScript("ServerTasks-3", CancellationToken);
            await newScriptOnUpgraded.ShouldSucceed();

            runningScript.Finish();
            await runningScript.ShouldSucceed();
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task AScriptHeldBackOnAnotherInstanceTimesOutWhenTheUpgradeTakesTooLong(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host);
            await using var other = await Tentacle(tentacleConfigurationTestCase, host);

            var (result, _) = await upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);
            result.Should().Be(UpgradeDrainResult.Drained);

            var heldBackScript = other.StartScript("ServerTasks-1", TimeSpan.FromSeconds(5), CancellationToken);

            await heldBackScript.ShouldTimeOut();
            heldBackScript.HasStarted.Should().BeFalse();
            (await heldBackScript.Output()).Should().Contain($"The Tentacle instance {upgraded.RunningTentacle.InstanceName} on this host is being upgraded by task {UpgradeTaskId}.");
            await upgraded.Release(UpgradeTaskId, CancellationToken);
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task ADrainWaitsForScriptsOnEveryOtherInstance(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host);
            await using var firstOther = await Tentacle(tentacleConfigurationTestCase, host);
            await using var secondOther = await Tentacle(tentacleConfigurationTestCase, host);

            var firstScript = firstOther.StartLongRunningScript("ServerTasks-1", CancellationToken);
            var secondScript = secondOther.StartLongRunningScript("ServerTasks-2", CancellationToken);
            await firstScript.WaitUntilStarted("the script on the first other instance starts", CancellationToken);
            await secondScript.WaitUntilStarted("the script on the second other instance starts", CancellationToken);

            var drain = upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);

            firstScript.Finish();
            await firstScript.ShouldSucceed();
            await Task.Delay(TimeSpan.FromSeconds(3), CancellationToken);
            drain.IsCompleted.Should().BeFalse("a script is still running on the second other instance");

            secondScript.Finish();
            var (result, _) = await drain;
            result.Should().Be(UpgradeDrainResult.Drained);
            await upgraded.Release(UpgradeTaskId, CancellationToken);
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task ADrainOnOneHostDoesNotAffectInstancesOnAnotherHost(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            using var host = new TemporaryDirectory();
            using var anotherHost = new TemporaryDirectory();
            await using var upgraded = await Tentacle(tentacleConfigurationTestCase, host);
            await using var onAnotherHost = await Tentacle(tentacleConfigurationTestCase, anotherHost);

            var runningScript = onAnotherHost.StartLongRunningScript("ServerTasks-1", CancellationToken);
            await runningScript.WaitUntilStarted("the script on the other host starts", CancellationToken);

            var (result, _) = await upgraded.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);
            result.Should().Be(UpgradeDrainResult.Drained, "the drain shouldn't wait for a script on another host");

            var newScript = onAnotherHost.StartScript("ServerTasks-2", CancellationToken);
            await newScript.ShouldSucceed();

            runningScript.Finish();
            await runningScript.ShouldSucceed();
            await upgraded.Release(UpgradeTaskId, CancellationToken);
        }

        async Task<ClientAndTentacle> Tentacle(TentacleConfigurationTestCase tentacleConfigurationTestCase,
            TemporaryDirectory host,
            Func<ClientAndTentacleBuilder, ClientAndTentacleBuilder>? configure = null)
        {
            var builder = tentacleConfigurationTestCase.CreateBuilder().WithQuickPolling().OnSharedHost(host);
            return await (configure?.Invoke(builder) ?? builder).Build(CancellationToken);
        }

        static void RegisterInstanceWithAMissingConfigurationFile(TemporaryDirectory host, string instanceName)
        {
            var instances = Path.Combine(host.DirectoryPath, "Tentacle", "Instances");
            Directory.CreateDirectory(instances);
            File.WriteAllText(Path.Combine(instances, instanceName.ToLowerInvariant() + ".config"),
                JsonConvert.SerializeObject(new { Name = instanceName, ConfigurationFilePath = Path.Combine(host.DirectoryPath, "missing", "missing.config") }));
        }
    }
}
