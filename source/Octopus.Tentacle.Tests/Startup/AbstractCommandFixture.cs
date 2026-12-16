using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using Octopus.Tentacle.Internals.Options;
using Octopus.Tentacle.Startup;

namespace Octopus.Tentacle.Tests.Startup
{
    [TestFixture]
    public class AbstractCommandFixture
    {
        [Test]
        public async Task StoppingTheCommandCancelsItsWorkAndReportsAControlledFailure()
        {
            var command = new WaitUntilStoppedCommand();
            ICommand commandInterface = command;

            var running = Task.Run(() => commandInterface.Start(Array.Empty<string>(), Substitute.For<ICommandRuntime>(), new OptionSet()));
            command.Started.Wait(TimeSpan.FromSeconds(30)).Should().BeTrue("the command should have started");

            commandInterface.Stop();

            var thrown = await FluentActions.Awaiting(() => running).Should().ThrowAsync<ControlledFailureException>();
            thrown.WithInnerException<OperationCanceledException>();
            command.StopWasCalled.Should().BeTrue();
        }

        class WaitUntilStoppedCommand : AbstractCommand
        {
            public WaitUntilStoppedCommand() : base(Substitute.For<ILogFileOnlyLogger>())
            {
            }

            public ManualResetEventSlim Started { get; } = new();
            public bool StopWasCalled { get; private set; }

            protected override void Start()
            {
                Started.Set();
                Task.Delay(Timeout.Infinite, StoppingToken).GetAwaiter().GetResult();
            }

            protected override void Stop()
            {
                StopWasCalled = true;
            }
        }
    }
}
