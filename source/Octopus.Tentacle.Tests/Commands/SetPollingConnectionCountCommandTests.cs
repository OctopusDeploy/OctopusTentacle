using System;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using Octopus.Tentacle.Commands;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Startup;
using Octopus.Tentacle.Tests.Commands.Support;
using Octopus.Tentacle.Tests.Support;

namespace Octopus.Tentacle.Tests.Commands
{
    public class SetPollingConnectionCountCommandTests
    {
        [Test]
        public void ShouldSetThePollingConnectionCount()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle);

            command.StartWith("--pollingConnectionCount=5");
            tentacle.Configuration.PollingConnectionCount.Should().Be(5);
        }

        [Test]
        public void ShouldFailWhenNoCountProvided()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle);

            Action start = () => command.StartWith();
            start.Should().Throw<ControlledFailureException>();
            tentacle.Configuration.PollingConnectionCount.Should().BeNull();
        }

        [Test]
        public void ShouldFailWhenCountIsLessThanOne()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle);

            Action start = () => command.StartWith("--pollingConnectionCount=0");
            start.Should().Throw<ControlledFailureException>();
            tentacle.Configuration.PollingConnectionCount.Should().BeNull();
        }

        [Test]
        public void ShouldFailWithAFriendlyErrorWhenCountIsNotANumber()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle);

            Action start = () => command.StartWith("--pollingConnectionCount=notanumber");
            start.Should().Throw<ControlledFailureException>().WithMessage("*not a valid whole number*");
            tentacle.Configuration.PollingConnectionCount.Should().BeNull();
        }

        static SetPollingConnectionCountCommand CreateCommand(TemporaryTentacleConfiguration tentacle)
        {
            return new SetPollingConnectionCountCommand(new Lazy<IWritableTentacleConfiguration>(() => tentacle.Configuration),
                tentacle.Selector,
                Substitute.For<ISystemLog>(),
                Substitute.For<ILogFileOnlyLogger>());
        }
    }
}
