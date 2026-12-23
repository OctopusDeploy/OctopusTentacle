using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Core.Services.Scripts.Locking;

namespace Octopus.Tentacle.Tests.Scripts
{
    /// <summary>
    /// Each <see cref="HostUpgradeLock"/> stands in for a Tentacle instance on the same host.
    /// File locks belong to the handle that took them, so they work the same within one process as between processes.
    /// </summary>
    [TestFixture]
    public class HostUpgradeLockFixture
    {
        const string UpgradeTaskId = "ServerTasks-Upgrade";
        static readonly TimeSpan Hold = TimeSpan.FromMinutes(10);

        readonly ISystemLog log = Substitute.For<ISystemLog>();
        string directory = null!;
        DateTimeOffset now;

        [SetUp]
        public void SetUp()
        {
            directory = Path.Combine(Path.GetTempPath(), "HostUpgradeLockFixture-" + Guid.NewGuid().ToString("N"));
            now = DateTimeOffset.UtcNow;
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public void ADrainWaitsForScriptsOnAnotherInstance()
        {
            using var upgraded = Instance("Upgraded");
            using var other = Instance("Other");

            var firstScript = other.TryEnterScript(out _)!;
            var secondScript = other.TryEnterScript(out _)!;

            var drain = BeginDrain(upgraded);
            drain.OtherInstancesHaveNoRunningScripts().Should().BeFalse();

            firstScript.Dispose();
            drain.OtherInstancesHaveNoRunningScripts().Should().BeFalse("the other instance still has a script running");

            secondScript.Dispose();
            drain.OtherInstancesHaveNoRunningScripts().Should().BeTrue();
        }

        [Test]
        public void ADrainHoldsNewScriptsBackOnOtherInstancesUntilItIsReleased()
        {
            using var upgraded = Instance("Upgraded");
            using var other = Instance("Other");

            var drain = BeginDrain(upgraded);

            other.TryEnterScript(out var upgrade).Should().BeNull();
            upgrade!.InstanceName.Should().Be("Upgraded");
            upgrade.TaskId.Should().Be(UpgradeTaskId);
            drain.OtherInstancesHaveNoRunningScripts().Should().BeTrue("a script that is held back isn't running");

            drain.Drained(Hold);
            other.TryEnterScript(out _).Should().BeNull();

            drain.Release();
            other.TryEnterScript(out _).Should().NotBeNull();
        }

        [Test]
        public void OnlyOneInstanceOnAHostDrainsAtATime()
        {
            using var upgraded = Instance("Upgraded");
            using var other = Instance("Other");

            var drain = BeginDrain(upgraded);

            other.TryBeginDrain("ServerTasks-AnotherUpgrade", out var upgrade).Should().BeNull();
            upgrade!.InstanceName.Should().Be("Upgraded");
            upgrade.TaskId.Should().Be(UpgradeTaskId);

            drain.Release();
            BeginDrain(other).Release();
        }

        [Test]
        public void ScriptsFromTheUpgradeRunOnTheInstanceThatIsDraining()
        {
            using var upgraded = Instance("Upgraded");
            using var other = Instance("Other");

            var drain = BeginDrain(upgraded);
            var upgradeScript = upgraded.TryEnterScript(out _);

            upgradeScript.Should().NotBeNull();
            drain.OtherInstancesHaveNoRunningScripts().Should().BeTrue("the drain shouldn't wait for its own upgrade");

            // Once the drain is released, the script counts like any other
            drain.Release();
            BeginDrain(other).OtherInstancesHaveNoRunningScripts().Should().BeFalse();
        }

        [Test]
        public void ScriptsRunningWhenTheInstanceStartsDrainingDoNotHoldItsOwnDrainBack()
        {
            using var upgraded = Instance("Upgraded");

            // The gate waits for these itself
            using var runningScript = upgraded.TryEnterScript(out _);
            var drain = BeginDrain(upgraded);

            drain.OtherInstancesHaveNoRunningScripts().Should().BeTrue();
        }

        [Test]
        public void OtherInstancesStartScriptsAgainWhenTheUpgradingInstanceStopsPartWayThroughADrain()
        {
            var upgraded = Instance("Upgraded");
            using var other = Instance("Other");

            BeginDrain(upgraded);
            other.TryEnterScript(out _).Should().BeNull();

            upgraded.Dispose();

            other.TryEnterScript(out _).Should().NotBeNull();
        }

        [Test]
        public void OtherInstancesKeepHoldingScriptsBackOnceTheUpgradeStopsTheUpgradingInstance()
        {
            var upgraded = Instance("Upgraded");
            using var other = Instance("Other");

            BeginDrain(upgraded).Drained(Hold);
            upgraded.Dispose();

            other.TryEnterScript(out var upgrade).Should().BeNull("the upgrade is about to restart this instance too");
            upgrade!.InstanceName.Should().Be("Upgraded");
            other.TryBeginDrain("ServerTasks-AnotherUpgrade", out _).Should().BeNull("an upgrade of the host is already under way");

            // The hold ends if the upgrade never restarts the instance
            now += Hold + TimeSpan.FromSeconds(1);
            other.TryEnterScript(out _).Should().NotBeNull();
        }

        [Test]
        public void AnInstanceThatTheUpgradeHasRestartedStartsScripts()
        {
            var upgraded = Instance("Upgraded");
            using var other = Instance("Other");

            BeginDrain(upgraded).Drained(Hold);
            upgraded.Dispose();

            // On Linux the upgrade restarts the instances one at a time
            using var upgradedAfterRestart = Instance("Upgraded");
            upgradedAfterRestart.TryEnterScript(out _).Should().NotBeNull();
            other.TryEnterScript(out _).Should().BeNull("this instance hasn't restarted yet");
        }

        [Test]
        public void AnInstanceThatHasStoppedIsNotWaitedFor()
        {
            using var upgraded = Instance("Upgraded");
            var other = Instance("Other");

            other.TryEnterScript(out _).Should().NotBeNull();
            var drain = BeginDrain(upgraded);
            drain.OtherInstancesHaveNoRunningScripts().Should().BeFalse();

            other.Dispose();

            drain.OtherInstancesHaveNoRunningScripts().Should().BeTrue();
        }

        [Test]
        public void AnInstanceThatCannotUseTheFilesCarriesOnWithoutCoordinating()
        {
            var notADirectory = Path.Combine(Path.GetTempPath(), "HostUpgradeLockFixture-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(notADirectory, "");
            try
            {
                using var instance = new HostUpgradeLock(Path.Combine(notADirectory, "Upgrade"), () => "Instance", log);

                instance.TryEnterScript(out _).Should().NotBeNull();
                var drain = instance.TryBeginDrain(UpgradeTaskId, out _);
                drain.Should().NotBeNull();
                drain!.OtherInstancesHaveNoRunningScripts().Should().BeTrue();
                log.Received(1).Warn(Arg.Is<string>(m => m.Contains("can't coordinate upgrades with the other Tentacle instances on this host")));
            }
            finally
            {
                File.Delete(notADirectory);
            }
        }

        [Test]
        public async Task TheGateHoldsScriptsBackWhileAnotherInstanceIsUpgradedAndTheDrainWaitsForItsScripts()
        {
            var cancellationToken = new CancellationTokenSource(TimeSpan.FromMinutes(1)).Token;
            using var upgradedLock = Instance("Upgraded");
            using var otherLock = Instance("Other");
            var upgraded = new TentacleUpgradeGate(upgradedLock);
            var other = new TentacleUpgradeGate(otherLock);

            var runningScript = await other.EnterScriptAsync("ServerTasks-1", ScriptIsolationMutex.NoTimeout, _ => { }, log, cancellationToken);

            var gateClosure = upgraded.TryClose(UpgradeTaskId, log, out _)!;
            var drainLog = "";
            var drain = gateClosure.WaitForRunningScriptsAsync(ScriptIsolationMutex.NoTimeout, m => drainLog += m, log, cancellationToken);

            var heldBackLog = "";
            var heldBackScript = other.EnterScriptAsync("ServerTasks-2", ScriptIsolationMutex.NoTimeout, m => heldBackLog += m, log, cancellationToken);
            other.TryClose("ServerTasks-AnotherUpgrade", log, out var alreadyUpgrading).Should().BeNull();
            alreadyUpgrading.Should().Be($"The Tentacle instance Upgraded on this host is being upgraded by task {UpgradeTaskId}. That upgrade restarts this Tentacle too, so this task won't upgrade it.");

            await Task.Delay(TimeSpan.FromSeconds(2.5), cancellationToken);
            drain.IsCompleted.Should().BeFalse("a script is still running on the other instance");
            heldBackScript.IsCompleted.Should().BeFalse("the other instance is being upgraded too");
            drainLog.Should().Contain("Waiting for scripts on the other Tentacle instances on this host to finish before the Tentacle is upgraded.");
            heldBackLog.Should().Contain($"The Tentacle instance Upgraded on this host is being upgraded by task {UpgradeTaskId}.");

            runningScript.Dispose();
            await drain;
            gateClosure.MarkDrained(Hold);

            gateClosure.Reopen();
            (await heldBackScript).Dispose();
        }

        HostUpgradeLock Instance(string instanceName) => new(directory, () => instanceName, log, () => now);

        static IHostUpgradeDrain BeginDrain(HostUpgradeLock instance)
        {
            var drain = instance.TryBeginDrain(UpgradeTaskId, out var upgrade);
            drain.Should().NotBeNull($"no other instance should be upgrading, but {upgrade?.InstanceName} is");
            return drain!;
        }
    }
}
