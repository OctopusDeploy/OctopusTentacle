using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Octopus.Tentacle.Client.Upgrade;
using Octopus.Tentacle.Tests.Integration.Support;

namespace Octopus.Tentacle.Tests.Integration.UpgradeDrain
{
    /// <summary>
    /// Octopus Server drains a Tentacle before upgrading it, so the upgrade doesn't stop scripts part way through.
    /// </summary>
    [IntegrationTestTimeout]
    public class TentacleUpgradeDrainTests : IntegrationTest
    {
        const string UpgradeTaskId = "ServerTasks-Upgrade";

        [Test]
        [TentacleConfigurations]
        public async Task ADrainWaitsForRunningScriptsThenHoldsNewScriptsBackUntilItIsReleased(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            await using var clientAndTentacle = await tentacleConfigurationTestCase.CreateBuilder().WithQuickPolling().Build(CancellationToken);

            var runningScript = clientAndTentacle.StartLongRunningScript("ServerTasks-1", CancellationToken);
            await runningScript.WaitUntilStarted("the first script starts", CancellationToken);

            var drainLog = new RecordingTaskLog();
            var drain = clientAndTentacle.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken, drainLog);
            await UpgradeDrainTestSupport.WaitUntil(
                () => drainLog.Contains("Waiting for scripts in task [ServerTasks-1](~/app#/tasks/ServerTasks-1)"),
                "the drain starts waiting for the running script",
                CancellationToken);
            drain.IsCompleted.Should().BeFalse("the drain should wait for the running script");

            var heldBackScript = clientAndTentacle.StartScript("ServerTasks-2", CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("new scripts should wait while the Tentacle drains");

            runningScript.Finish();
            var (result, log) = await drain;
            result.Should().Be(UpgradeDrainResult.Drained);
            log.Messages.Should().Contain(m => m.Contains("Waiting for scripts in task [ServerTasks-1](~/app#/tasks/ServerTasks-1) to finish before the Tentacle is upgraded"));
            log.Messages.Should().Contain(m => m.Contains("All scripts have finished."));

            await heldBackScript.ShouldStillBeHeldBack("new scripts should keep waiting until the Tentacle restarts, or the drain is released");

            var upgradeScript = clientAndTentacle.StartScript(UpgradeTaskId, CancellationToken);
            await upgradeScript.WaitUntilStarted("scripts from the upgrade task run while the Tentacle is drained", CancellationToken);
            await upgradeScript.ShouldSucceed();

            await clientAndTentacle.Release(UpgradeTaskId, CancellationToken);
            await heldBackScript.WaitUntilStarted("releasing the drain lets new scripts start again", CancellationToken);
            await heldBackScript.ShouldSucceed();
            await runningScript.ShouldSucceed();
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task ADrainThatTimesOutLetsNewScriptsStartAgain(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            await using var clientAndTentacle = await tentacleConfigurationTestCase.CreateBuilder().WithQuickPolling().Build(CancellationToken);

            var runningScript = clientAndTentacle.StartLongRunningScript("ServerTasks-1", CancellationToken);
            await runningScript.WaitUntilStarted("the first script starts", CancellationToken);

            var (result, log) = await clientAndTentacle.Drain(UpgradeTaskId, TimeSpan.FromSeconds(3), UpgradeDrainTestSupport.LongTime, CancellationToken);

            result.Should().Be(UpgradeDrainResult.NotDrained);
            log.Messages.Should().Contain(m => m.Contains("Scripts were still running after waiting 3 seconds, so the Tentacle has not been upgraded. New scripts can start again."));

            var newScript = clientAndTentacle.StartScript("ServerTasks-2", CancellationToken);
            await newScript.WaitUntilStarted("a drain that timed out lets new scripts start again", CancellationToken);

            runningScript.Finish();
            await runningScript.ShouldSucceed();
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task ABusyTentacleCanBeDrainedAgainLater(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            await using var clientAndTentacle = await tentacleConfigurationTestCase.CreateBuilder().WithQuickPolling().Build(CancellationToken);

            var runningScript = clientAndTentacle.StartLongRunningScript("ServerTasks-1", CancellationToken);
            await runningScript.WaitUntilStarted("the first script starts", CancellationToken);

            // Octopus Server first checks quickly, then comes back to busy Tentacles once it has upgraded the others
            var (firstTry, _) = await clientAndTentacle.Drain(UpgradeTaskId, TimeSpan.FromSeconds(2), UpgradeDrainTestSupport.LongTime, CancellationToken);
            firstTry.Should().Be(UpgradeDrainResult.NotDrained);

            runningScript.Finish();
            await runningScript.ShouldSucceed();

            var (secondTry, _) = await clientAndTentacle.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);
            secondTry.Should().Be(UpgradeDrainResult.Drained);

            await clientAndTentacle.Release(UpgradeTaskId, CancellationToken);
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task CancelingADrainLetsNewScriptsStartAgain(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            await using var clientAndTentacle = await tentacleConfigurationTestCase.CreateBuilder().WithQuickPolling().Build(CancellationToken);

            var runningScript = clientAndTentacle.StartLongRunningScript("ServerTasks-1", CancellationToken);
            await runningScript.WaitUntilStarted("the first script starts", CancellationToken);

            using var cancelDrain = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
            var drainLog = new RecordingTaskLog();
            var drain = clientAndTentacle.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, cancelDrain.Token, drainLog);
            await UpgradeDrainTestSupport.WaitUntil(
                () => drainLog.Contains("Waiting for scripts in task [ServerTasks-1](~/app#/tasks/ServerTasks-1)"),
                "the drain starts waiting for the running script",
                CancellationToken);

            var heldBackScript = clientAndTentacle.StartScript("ServerTasks-2", CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("new scripts should wait while the Tentacle drains");

            cancelDrain.Cancel();
            Func<Task> waitForDrain = async () => await drain;
            await waitForDrain.Should().ThrowAsync<OperationCanceledException>();

            await heldBackScript.WaitUntilStarted("canceling the drain lets new scripts start again", CancellationToken);

            runningScript.Finish();
            await runningScript.ShouldSucceed();
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task NewScriptsStartAgainWhenTheHoldEndsWithoutARestart(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            await using var clientAndTentacle = await tentacleConfigurationTestCase.CreateBuilder().WithQuickPolling().Build(CancellationToken);

            var (result, _) = await clientAndTentacle.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, TimeSpan.FromSeconds(10), CancellationToken);
            result.Should().Be(UpgradeDrainResult.Drained);

            var heldBackScript = clientAndTentacle.StartScript("ServerTasks-1", CancellationToken);
            await heldBackScript.ShouldStillBeHeldBack("new scripts should wait while the Tentacle is drained");

            await heldBackScript.WaitUntilStarted("the hold ends when the Tentacle doesn't restart", CancellationToken);
            await heldBackScript.ShouldSucceed();
        }

        [Test]
        [TentacleConfigurations(testPolling: false)]
        public async Task AScriptHeldBackByTheDrainRunsAfterTheTentacleRestarts(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            await using var clientAndTentacle = await tentacleConfigurationTestCase.CreateBuilder().WithQuickPolling().Build(CancellationToken);

            var (result, _) = await clientAndTentacle.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);
            result.Should().Be(UpgradeDrainResult.Drained);

            // Calamari gets sensitive values through its arguments, which the Tentacle only keeps in memory
            var heldBackScript = clientAndTentacle.StartScript("ServerTasks-1", CancellationToken, "only-kept-in-memory");
            await heldBackScript.ShouldStillBeHeldBack("new scripts should wait while the Tentacle is drained");

            // The upgrade restarts the Tentacle. The script was accepted, but never started.
            await clientAndTentacle.RunningTentacle.Restart(CancellationToken);

            await heldBackScript.WaitUntilStarted("the client sends the script again after the Tentacle restarts", CancellationToken);
            await heldBackScript.ShouldSucceed();
            (await heldBackScript.Output()).Should().Contain("Argument: only-kept-in-memory");
        }

        [Test]
        [TentacleConfigurations(testCapabilitiesServiceVersions: true, testPolling: false)]
        public async Task OlderTentaclesSayTheyCannotDrain(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            await using var clientAndTentacle = await tentacleConfigurationTestCase.CreateBuilder().WithQuickPolling().Build(CancellationToken);

            var (result, _) = await clientAndTentacle.Drain(UpgradeTaskId, UpgradeDrainTestSupport.LongTime, UpgradeDrainTestSupport.LongTime, CancellationToken);

            result.Should().Be(tentacleConfigurationTestCase.Version.HasTentacleUpgradeServiceV1() ? UpgradeDrainResult.Drained : UpgradeDrainResult.NotSupported);

            if (result == UpgradeDrainResult.Drained)
            {
                await clientAndTentacle.Release(UpgradeTaskId, CancellationToken);
            }
        }
    }
}
