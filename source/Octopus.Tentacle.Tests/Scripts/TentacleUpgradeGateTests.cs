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
    public class TentacleUpgradeGateTests
    {
        // Longer than the gate's poll interval, so a waiting script has had a chance to go through
        static readonly TimeSpan LongerThanAPoll = TimeSpan.FromSeconds(2.5);

        [Test]
        public async Task ReopeningWithAStaleGateClosureDoesNothing()
        {
            var gate = new TentacleUpgradeGate();
            var log = Substitute.For<ISystemLog>();
            var cancellationToken = new CancellationTokenSource(TimeSpan.FromMinutes(1)).Token;

            var firstDrain = CloseGate(gate, "ServerTasks-UpgradeA", log);
            firstDrain.Reopen();

            var secondDrain = CloseGate(gate, "ServerTasks-UpgradeB", log);
            firstDrain.Reopen();

            // The second drain still owns the gate
            var heldBackScript = gate.EnterScriptAsync("ServerTasks-1", ScriptIsolationMutex.NoTimeout, _ => { }, log, cancellationToken);
            await Task.Delay(LongerThanAPoll, cancellationToken);
            heldBackScript.IsCompleted.Should().BeFalse("the script should be held back by the second drain");

            secondDrain.Reopen();
            (await heldBackScript).Dispose();
        }

        static TentacleUpgradeGate.GateClosure CloseGate(TentacleUpgradeGate gate, string taskId, ILog log)
        {
            var gateClosure = gate.TryClose(taskId, log, out var drainingTaskId);
            gateClosure.Should().NotBeNull($"no task should be draining, but {drainingTaskId} is");
            return gateClosure!;
        }
    }
}
