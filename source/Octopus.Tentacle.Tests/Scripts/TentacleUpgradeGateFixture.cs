using System;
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
    /// Draining is tested end to end in TentacleUpgradeDrainTests. These are edge cases that can't be reached reliably from there.
    /// </summary>
    [TestFixture]
    public class TentacleUpgradeGateFixture
    {
        // Longer than the gate's poll interval, so a waiting script has had a chance to go through
        static readonly TimeSpan LongerThanAPoll = TimeSpan.FromSeconds(2.5);

        readonly ILog log = Substitute.For<ISystemLog>();
        TentacleUpgradeGate gate = null!;
        CancellationToken cancellationToken;

        [SetUp]
        public void SetUp()
        {
            gate = new TentacleUpgradeGate();
            cancellationToken = new CancellationTokenSource(TimeSpan.FromMinutes(1)).Token;
        }

        [Test]
        public async Task ReopeningWithAStaleGateClosureDoesNothing()
        {
            var firstDrain = CloseGate("ServerTasks-UpgradeA");
            firstDrain.Reopen();

            var secondDrain = CloseGate("ServerTasks-UpgradeB");
            firstDrain.Reopen();

            // The second drain still owns the gate
            var heldBackScript = gate.EnterScriptAsync("ServerTasks-1", ScriptIsolationMutex.NoTimeout, _ => { }, log, cancellationToken);
            await Task.Delay(LongerThanAPoll, cancellationToken);
            heldBackScript.IsCompleted.Should().BeFalse("the script should be held back by the second drain");

            secondDrain.Reopen();
            (await heldBackScript).Dispose();
        }

        TentacleUpgradeGate.GateClosure CloseGate(string taskId)
        {
            var gateClosure = gate.TryClose(taskId, log, out var alreadyUpgrading);
            gateClosure.Should().NotBeNull($"no task should be draining, but: {alreadyUpgrading}");
            return gateClosure!;
        }
    }
}
