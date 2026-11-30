using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using Octopus.Client.Model;
using Octopus.Tentacle.Commands;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Configuration.Instances;
using Octopus.Tentacle.Internals.Options;
using Octopus.Tentacle.Startup;
using Octopus.Tentacle.Tests.Support;

namespace Octopus.Tentacle.Tests.Commands
{
    public class ServerCommsCommandTest
    {
        const string Thumb1 = "Thumbprint1";
        const string Thumb2 = "Thumbprint2";

        static ICommand CreateCommand(IWritableTentacleConfiguration configuration, IApplicationInstanceSelector selector)
        {
            return new ServerCommsCommand(
                new Lazy<IWritableTentacleConfiguration>(() => configuration),
                new InMemoryLog(),
                selector,
                Substitute.For<ILogFileOnlyLogger>()
                );
        }

        static void Execute(ICommand command, string thumbprint, CommunicationStyle style, string? host = null, string? port = null)
        {
            var parameters = new List<string>
            {
                $"--thumbprint={thumbprint}",
                $"--style={style}"
            };

            if (host != null)
                parameters.Add($"--host={host}");
            if (port != null)
                parameters.Add($"--port={port}");

            command.Start(
                parameters.ToArray(),
                Substitute.For<ICommandRuntime>(),
                new OptionSet()
            );
        }

        static void Assert(OctopusServerConfiguration server, string thumbprint, CommunicationStyle style, Uri address)
        {
            server.Thumbprint.Should().Be(thumbprint);
            server.CommunicationStyle.Should().Be(style);
            server.Address.Should().Be(address);

            if (style == CommunicationStyle.TentacleActive)
                server.SubscriptionId.Should().NotBeEmpty();
        }


        [Test]
        public void NoTrusts()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);
            Action action = () => Execute(command, Thumb1, CommunicationStyle.TentaclePassive);
            action.Should().Throw<ControlledFailureException>()
                .WithMessage("Before server communications can be modified, trust must be established with the configure command");
        }

        [Test]
        public void AddPassive()
        {
            using var tentacle = new TentacleConfigurationBuilder().WithTrustedOctopusServers(Thumb1).Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            Execute(command, Thumb1, CommunicationStyle.TentaclePassive);

            tentacle.Configuration.TrustedOctopusServers.Should().HaveCount(1);
            var server = tentacle.Configuration.TrustedOctopusServers.First();
            Assert(server, Thumb1, CommunicationStyle.TentaclePassive, null);
        }

        [Test]
        public void AddActiveNoHost()
        {
            using var tentacle = new TentacleConfigurationBuilder().WithTrustedOctopusServers(Thumb1).Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            Action action = () => Execute(command, Thumb1, CommunicationStyle.TentacleActive, null, "1234");
            action.Should().Throw<ControlledFailureException>()
                .WithMessage("Please provide either the server hostname or websocket address, e.g. --host=OCTOPUS");
        }

        [Test]
        public void AddActiveNoPort()
        {
            var configuration = new StubTentacleConfiguration { TrustedOctopusThumbprints = new[] { Thumb1 } };
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(configuration, tentacle.Selector);

            Execute(command, Thumb1, CommunicationStyle.TentacleActive, "example.com", null);

            configuration.TrustedOctopusServers.Should().HaveCount(1);
            var server = configuration.TrustedOctopusServers.First();
            Assert(server, Thumb1, CommunicationStyle.TentacleActive, new Uri("https://example.com:10943"));
        }

        [Test]
        public void AddActive()
        {
            var configuration = new StubTentacleConfiguration { TrustedOctopusThumbprints = new[] { Thumb1 } };
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(configuration, tentacle.Selector);

            Execute(command, Thumb1, CommunicationStyle.TentacleActive, "example.com", "1234");

            configuration.TrustedOctopusServers.Should().HaveCount(1);
            var server = configuration.TrustedOctopusServers.First();
            Assert(server, Thumb1, CommunicationStyle.TentacleActive, new Uri("https://example.com:1234"));
        }

        [Test]
        public void AddPassive1ThenActive1()
        {
            using var tentacle = new TentacleConfigurationBuilder().WithTrustedOctopusServers(Thumb1).Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            Execute(command, Thumb1, CommunicationStyle.TentaclePassive);
            Execute(command, Thumb1, CommunicationStyle.TentacleActive, "example.com", "1234");

            var servers = tentacle.Configuration.TrustedOctopusServers.ToArray();
            servers.Should().HaveCount(2);
            Assert(servers[0], Thumb1, CommunicationStyle.TentaclePassive, null);
            Assert(servers[1], Thumb1, CommunicationStyle.TentacleActive, new Uri("https://example.com:1234"));
        }

        [Test]
        public void AddActive1ThenPassive1()
        {
            using var tentacle = new TentacleConfigurationBuilder().WithTrustedOctopusServers(Thumb1).Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            Execute(command, Thumb1, CommunicationStyle.TentacleActive, "example.com", "1234");
            Execute(command, Thumb1, CommunicationStyle.TentaclePassive);

            var servers = tentacle.Configuration.TrustedOctopusServers.ToArray();
            servers.Should().HaveCount(2);
            Assert(servers[0], Thumb1, CommunicationStyle.TentacleActive, new Uri("https://example.com:1234"));
            Assert(servers[1], Thumb1, CommunicationStyle.TentaclePassive, null);
        }

        [Test]
        public void AddPassive1ThenActive2()
        {
            var configuration = new StubTentacleConfiguration { TrustedOctopusThumbprints = new[] { Thumb1, Thumb2 } };
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(configuration, tentacle.Selector);

            Execute(command, Thumb1, CommunicationStyle.TentaclePassive);
            Execute(command, Thumb2, CommunicationStyle.TentacleActive, "example.com", "1234");

            var servers = configuration.TrustedOctopusServers.ToArray();
            servers.Should().HaveCount(2);
            Assert(servers[0], Thumb1, CommunicationStyle.TentaclePassive, null);
            Assert(servers[1], Thumb2, CommunicationStyle.TentacleActive, new Uri("https://example.com:1234"));
        }

        [Test]
        public void AddPassive1ThenPassive2()
        {
            using var tentacle = new TentacleConfigurationBuilder().WithTrustedOctopusServers(Thumb1, Thumb2).Build();
            var command = CreateCommand(tentacle.Configuration, tentacle.Selector);

            Execute(command, Thumb1, CommunicationStyle.TentaclePassive);
            Execute(command, Thumb2, CommunicationStyle.TentaclePassive);

            var servers = tentacle.Configuration.TrustedOctopusServers.ToArray();
            servers.Should().HaveCount(2);
            Assert(servers[0], Thumb1, CommunicationStyle.TentaclePassive, null);
            Assert(servers[1], Thumb2, CommunicationStyle.TentaclePassive, null);
        }

        [Test]
        public void AddActive1ThenActive2()
        {
            var configuration = new StubTentacleConfiguration { TrustedOctopusThumbprints = new[] { Thumb1, Thumb2 } };
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(configuration, tentacle.Selector);

            Execute(command, Thumb1, CommunicationStyle.TentacleActive, "example.com", "1234");
            Execute(command, Thumb2, CommunicationStyle.TentacleActive, "foo.com", "1234");

            var servers = configuration.TrustedOctopusServers.ToArray();
            servers.Should().HaveCount(2);
            Assert(servers[0], Thumb1, CommunicationStyle.TentacleActive, new Uri("https://example.com:1234"));
            Assert(servers[1], Thumb2, CommunicationStyle.TentacleActive, new Uri("https://foo.com:1234"));
        }

        [Test]
        public void AddActive1ThenActive1SameAddress()
        {
            var configuration = new StubTentacleConfiguration { TrustedOctopusThumbprints = new[] { Thumb1 } };
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(configuration, tentacle.Selector);

            Execute(command, Thumb1, CommunicationStyle.TentacleActive, "example.com", "1234");
            Execute(command, Thumb1, CommunicationStyle.TentacleActive, "EXAMPLE.cOm", "1234");

            configuration.TrustedOctopusServers.Should().HaveCount(1);
            var server = configuration.TrustedOctopusServers.First();
            Assert(server, Thumb1, CommunicationStyle.TentacleActive, new Uri("https://example.com:1234"));
        }

        [Test]
        public void AddActive1ThenActive1DifferentAddress()
        {
            var configuration = new StubTentacleConfiguration { TrustedOctopusThumbprints = new[] { Thumb1 } };
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(configuration, tentacle.Selector);

            Execute(command, Thumb1, CommunicationStyle.TentacleActive, "example.com", "1234");
            Execute(command, Thumb1, CommunicationStyle.TentacleActive, "foo.com", "1234");

            var servers = configuration.TrustedOctopusServers.ToArray();
            servers.Should().HaveCount(2);
            Assert(servers[0], Thumb1, CommunicationStyle.TentacleActive, new Uri("https://example.com:1234"));
            Assert(servers[1], Thumb1, CommunicationStyle.TentacleActive, new Uri("https://foo.com:1234"));
        }
    }
}