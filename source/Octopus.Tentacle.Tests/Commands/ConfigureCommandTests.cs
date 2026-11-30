using System;
using System.Linq;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using Octopus.Client.Model;
using Octopus.Tentacle.Commands;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Configuration.Instances;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Startup;
using Octopus.Tentacle.Tests.Commands.Support;
using Octopus.Tentacle.Tests.Support;
using Octopus.Tentacle.Util;

namespace Octopus.Tentacle.Tests.Commands
{
    public class ConfigureCommandTests
    {
        [Test]
        public void ShouldSetPort()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            command.StartWith("--port=90210");
            Assert.That(tentacle.Configuration.ServicesPortNumber, Is.EqualTo(90210));
        }

        [Test]
        public void ShouldSetPollingConnectionCount()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            command.StartWith("--pollingConnectionCount=7");
            tentacle.Configuration.PollingConnectionCount.Should().Be(7);
        }

        [Test]
        public void ShouldRejectAPollingConnectionCountLessThanOne()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            Action start = () => command.StartWith("--pollingConnectionCount=0");
            start.Should().Throw<ControlledFailureException>();
            tentacle.Configuration.PollingConnectionCount.Should().BeNull();
        }

        [Test]
        public void ShouldRejectAPollingConnectionCountThatIsNotANumber()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            Action start = () => command.StartWith("--pollingConnectionCount=notanumber");
            start.Should().Throw<ControlledFailureException>().WithMessage("*not a valid whole number*");
            tentacle.Configuration.PollingConnectionCount.Should().BeNull();
        }

        [Test]
        public void ShouldSetApplicationDirectory()
        {
            var fileSystem = Substitute.For<IOctopusFileSystem>();
            fileSystem.GetFullPath(Arg.Any<string>()).Returns("C:\\Apps");
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector, fileSystem);

            command.StartWith("--appdir=Apps");
            Assert.That(tentacle.Configuration.ApplicationDirectory, Is.EqualTo("C:\\Apps"));
        }

        [Test]
        public void ShouldResetTrust()
        {
            using var tentacle = new TentacleConfigurationBuilder().WithTrustedOctopusServers("ABC123", "DEF456").Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            command.StartWith("--reset-trust");
            CollectionAssert.AreEqual(tentacle.Configuration.TrustedOctopusThumbprints, new string[0]);
        }

        [Test]
        public void ShouldAddAndRemoveTrust()
        {
            using var tentacle = new TentacleConfigurationBuilder().WithTrustedOctopusServers("ABC123", "DEF456").Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            command.StartWith("--trust=GHI789", "--remove-trust=ABC123");
            CollectionAssert.AreEqual(tentacle.Configuration.TrustedOctopusThumbprints, new[] { "DEF456", "GHI789" });
        }

        [Test]
        public void ShouldSetCommunicationStyleToPassiveByDefault()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            command.StartWith("--trust=GHI789");
            tentacle.Configuration.TrustedOctopusServers.First().CommunicationStyle.Should().Be(CommunicationStyle.TentaclePassive);
        }

        [Test]
        public void ShouldSetCommunicationStyleToPassiveIfNoListenIsFalse()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            command.StartWith("--noListen=false", "--trust=GHI789");
            tentacle.Configuration.TrustedOctopusServers.First().CommunicationStyle.Should().Be(CommunicationStyle.TentaclePassive);
        }

        [Test]
        public void ShouldSetCommunicationStyleToActiveIfNoListenIsTrue()
        {
            var configuration = new StubTentacleConfiguration();
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(configuration, tentacle.Selector);

            command.StartWith("--noListen=true", "--trust=GHI789");
            configuration.TrustedOctopusServers.First().CommunicationStyle.Should().Be(CommunicationStyle.TentacleActive);
        }

        static ConfigureCommand CreateCommand(IWritableTentacleConfiguration configuration, IApplicationInstanceSelector selector, IOctopusFileSystem? fileSystem = null)
        {
            return new ConfigureCommand(new Lazy<IWritableTentacleConfiguration>(() => configuration),
                new Lazy<IWritableHomeConfiguration>(() => new StubHomeConfiguration()),
                fileSystem ?? Substitute.For<IOctopusFileSystem>(),
                Substitute.For<ISystemLog>(),
                selector,
                Substitute.For<ILogFileOnlyLogger>());
        }
    }
}
