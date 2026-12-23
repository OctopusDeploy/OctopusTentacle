using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Core.Services.Scripts.Locking;

namespace Octopus.Tentacle.Tests.Scripts
{
    [TestFixture]
    public class TentacleUpgradeGateFixture
    {
        static readonly TimeSpan NoTimeout = ScriptIsolationMutex.NoTimeout;

        // Longer than the gate's poll interval, so a waiting script or drain has had a chance to go through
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
        public async Task ADrainWaitsForRunningScriptsThenHoldsNewScriptsBackUntilItIsDisposed()
        {
            var runningScript = await EnterScript("ServerTasks-1");

            var gateClosure = CloseGate("ServerTasks-Upgrade");
            var waitForScripts = gateClosure.WaitForRunningScriptsAsync(NoTimeout, new TaskLog().Write, log, cancellationToken);
            var heldBackScript = EnterScriptAsync("ServerTasks-2");

            await Task.Delay(LongerThanAPoll, cancellationToken);
            waitForScripts.IsCompleted.Should().BeFalse("the drain waits for the running script");
            heldBackScript.IsCompleted.Should().BeFalse("new scripts wait while the Tentacle drains");

            runningScript.Dispose();
            await waitForScripts;

            using (await EnterScript("ServerTasks-Upgrade"))
            {
                // Scripts from the upgrade task run during the drain
            }

            await ShouldStillBeHeldBack(heldBackScript);

            gateClosure.Dispose();
            (await heldBackScript).Dispose();
        }

        [Test]
        public async Task OnlyOneTaskCanDrainAtATime()
        {
            var runningScript = await EnterScript("ServerTasks-1");
            using var firstDrain = CloseGate("ServerTasks-UpgradeA");

            var secondDrain = gate.TryClose("ServerTasks-UpgradeB", log, out var drainingTaskId);

            secondDrain.Should().BeNull("another task is already draining the Tentacle");
            drainingTaskId.Should().Be("ServerTasks-UpgradeA");

            // The first drain still owns the gate
            await ShouldStillBeHeldBack(EnterScriptAsync("ServerTasks-UpgradeB"));
            (await EnterScript("ServerTasks-UpgradeA")).Dispose();
            runningScript.Dispose();
        }

        [Test]
        public async Task TheSameTaskCannotCloseTheGateAgainWhileItIsClosed()
        {
            using var firstDrain = CloseGate("ServerTasks-Upgrade");

            var secondDrain = gate.TryClose("ServerTasks-Upgrade", log, out var drainingTaskId);

            secondDrain.Should().BeNull("the gate is already closed, so its closure holds until it is disposed");
            drainingTaskId.Should().Be("ServerTasks-Upgrade");

            // The first closure still owns the gate
            await ShouldStillBeHeldBack(EnterScriptAsync("ServerTasks-1"));
        }

        [Test]
        public async Task ScriptsFromATaskThatCouldNotDrainWaitForTheOtherUpgradeToEnd()
        {
            var firstDrain = CloseGate("ServerTasks-UpgradeA");
            await firstDrain.WaitForRunningScriptsAsync(NoTimeout, new TaskLog().Write, log, cancellationToken);
            gate.TryClose("ServerTasks-UpgradeB", log, out _).Should().BeNull();

            // Such as the script that checks whether the other upgrade has upgraded the Tentacle
            var scriptLog = new TaskLog();
            var versionCheck = gate.EnterScriptAsync("ServerTasks-UpgradeB", NoTimeout, scriptLog.Write, log, cancellationToken);
            await ShouldStillBeHeldBack(versionCheck);

            firstDrain.Dispose();
            (await versionCheck).Dispose();
            scriptLog.Messages.Should().Contain("The Tentacle is no longer being upgraded. Starting the script.");
        }

        [Test]
        public async Task ADrainWaitsForScriptsFromATaskThatCouldNotDrain()
        {
            // Started before the drain, so the upgrade must not stop it
            var otherUpgradeScript = await EnterScript("ServerTasks-UpgradeB");

            using var firstDrain = CloseGate("ServerTasks-UpgradeA");
            var waitForScripts = firstDrain.WaitForRunningScriptsAsync(NoTimeout, new TaskLog().Write, log, cancellationToken);
            gate.TryClose("ServerTasks-UpgradeB", log, out _).Should().BeNull();

            await Task.Delay(LongerThanAPoll, cancellationToken);
            waitForScripts.IsCompleted.Should().BeFalse("the drain waits for scripts from every other task");

            otherUpgradeScript.Dispose();
            await waitForScripts;
        }

        [Test]
        public async Task AnotherTaskCanDrainOnceADrainHasTimedOut()
        {
            var runningScript = await EnterScript("ServerTasks-1");

            var firstLog = new TaskLog();
            var firstDrain = CloseGate("ServerTasks-UpgradeA");
            Func<Task> waitForScripts = () => firstDrain.WaitForRunningScriptsAsync(TimeSpan.FromSeconds(1), firstLog.Write, log, cancellationToken);
            await waitForScripts.Should().ThrowAsync<TimeoutException>();
            firstLog.Messages.Should().Contain("Scripts were still running after waiting 1 seconds, so the Tentacle has not been upgraded.");

            var heldBackScript = EnterScriptAsync("ServerTasks-2");
            await ShouldStillBeHeldBack(heldBackScript);

            firstDrain.Dispose();
            (await heldBackScript).Dispose();

            using var secondDrain = CloseGate("ServerTasks-UpgradeB");
            runningScript.Dispose();
            await secondDrain.WaitForRunningScriptsAsync(NoTimeout, new TaskLog().Write, log, cancellationToken);
        }

        [Test]
        public async Task CancelingTheDrainLeavesTheGateClosedUntilItIsDisposed()
        {
            var runningScript = await EnterScript("ServerTasks-1");

            using var cancelDrain = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var gateClosure = CloseGate("ServerTasks-Upgrade");
            var waitForScripts = gateClosure.WaitForRunningScriptsAsync(NoTimeout, new TaskLog().Write, log, cancelDrain.Token);

            var heldBackScript = EnterScriptAsync("ServerTasks-2");
            await ShouldStillBeHeldBack(heldBackScript);

            cancelDrain.Cancel();
            Func<Task> waitForDrain = () => waitForScripts;
            await waitForDrain.Should().ThrowAsync<OperationCanceledException>();
            await ShouldStillBeHeldBack(heldBackScript);

            gateClosure.Dispose();
            (await heldBackScript).Dispose();
            runningScript.Dispose();
        }

        [Test]
        public async Task DisposingAGateClosureAgainDoesNothing()
        {
            var firstDrain = CloseGate("ServerTasks-UpgradeA");
            firstDrain.Dispose();

            using var secondDrain = CloseGate("ServerTasks-UpgradeB");
            firstDrain.Dispose();

            // The second drain still owns the gate
            await ShouldStillBeHeldBack(EnterScriptAsync("ServerTasks-1"));
        }

        TentacleUpgradeGate.GateClosure CloseGate(string taskId)
        {
            var gateClosure = gate.TryClose(taskId, log, out var drainingTaskId);
            gateClosure.Should().NotBeNull($"no task should be draining, but {drainingTaskId} is");
            return gateClosure!;
        }

        Task<IDisposable> EnterScriptAsync(string taskId)
            => gate.EnterScriptAsync(taskId, NoTimeout, new TaskLog().Write, log, cancellationToken);

        async Task<IDisposable> EnterScript(string taskId)
        {
            var enter = EnterScriptAsync(taskId);
            enter.IsCompleted.Should().BeTrue($"a script from {taskId} should pass the gate straight away");
            return await enter;
        }

        async Task ShouldStillBeHeldBack(Task<IDisposable> enter)
        {
            await Task.Delay(LongerThanAPoll, cancellationToken);
            enter.IsCompleted.Should().BeFalse("the script should be held back by the drain");
        }

        class TaskLog
        {
            readonly List<string> messages = new();

            public IReadOnlyList<string> Messages
            {
                get
                {
                    lock (messages)
                    {
                        return messages.ToList();
                    }
                }
            }

            public void Write(string message)
            {
                lock (messages)
                {
                    messages.Add(message);
                }
            }
        }
    }
}
