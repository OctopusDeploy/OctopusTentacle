using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using Octopus.Client;
using Octopus.Client.Model;
using Octopus.Tentacle.Certificates;
using Octopus.Tentacle.Commands;
using Octopus.Tentacle.Commands.OptionSets;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Configuration.Instances;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Diagnostics;
using Octopus.Tentacle.Startup;
using Octopus.Tentacle.Tests.Support;

namespace Octopus.Tentacle.Tests.Commands
{
    [TestFixture]
    public class DeregisterMachineCommandFixture : CommandFixture<DeregisterMachineCommand>
    {
        ISystemLog log;
        IProxyConfigParser proxyConfig;
        IOctopusSpaceAsyncRepository asyncRepository;
        IApplicationInstanceSelector selector;

        [SetUp]
        public override void SetUp()
        {
            base.SetUp();
            asyncRepository = Substitute.For<IOctopusSpaceAsyncRepository>();
            proxyConfig = Substitute.For<IProxyConfigParser>();
            log = Substitute.For<ISystemLog>();
            selector = Substitute.For<IApplicationInstanceSelector>();
            selector.Current.Returns(new ApplicationInstanceConfiguration("my-instance", "myconfig.config", Substitute.For<IKeyValueStore>(), Substitute.For<IWritableKeyValueStore>(), null));
        }

        [Test]
        public async Task ShouldNotContinueIfMultipleMatchesButAllowMultipleIsNotSupplied()
        {
            const string expectedThumbPrint1 = "ABCDEFGHIJKLMNOP";
            const string expectedThumbPrint2 = "1234124123412344";

            var configuration = new StubTentacleConfiguration
            {
                TrustedOctopusThumbprints = new List<string> { "NON-MATCHING-THUMBPRINT" },
                TentacleCertificate = new CertificateGenerator(new NullLog()).GenerateNew($"CN={Guid.NewGuid()}")
            };
            Command = new DeregisterMachineCommand(new Lazy<ITentacleConfiguration>(() => configuration),
                                                   log,
                                                   selector,
                                                   proxyConfig,
                                                   Substitute.For<IOctopusClientInitializer>(),
                                                   new SpaceRepositoryFactory(),
                                                   Substitute.For<ILogFileOnlyLogger>());

            var matchingMachines = new List<MachineResource>
            {
                new MachineResource { Name = "m1", Thumbprint = expectedThumbPrint1 },
                new MachineResource { Name = "m2", Thumbprint = expectedThumbPrint2 }
            };
            asyncRepository.Machines.FindByThumbprint(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .ReturnsForAnyArgs(matchingMachines.AsTask());

            Func<Task> exec = () => Command.Deregister(asyncRepository);
            await exec.Should().ThrowAsync<ControlledFailureException>().WithMessage(DeregisterMachineCommand.MultipleMatchErrorMsg);
        }

        [Test]
        public async Task ShouldDeregisterIfServerExistsIndependOfTentacleConfiguration()
        {
            const string expectedThumbPrint = "ABCDEFGHIJKLMNOP";
            var configuration = new StubTentacleConfiguration
            {
                TrustedOctopusThumbprints = new List<string> { "NON-MATCHING-THUMBPRINT" },
                TentacleCertificate = new CertificateGenerator(new NullLog()).GenerateNew($"CN={Guid.NewGuid()}")
            };

            Command = new DeregisterMachineCommand(new Lazy<ITentacleConfiguration>(() => configuration),
                                                   log,
                                                   selector,
                                                   proxyConfig,
                                                   Substitute.For<IOctopusClientInitializer>(),
                                                   new SpaceRepositoryFactory(),
                                                   Substitute.For<ILogFileOnlyLogger>());

            asyncRepository.Certificates.GetOctopusCertificate(Arg.Any<CancellationToken>())
                .ReturnsForAnyArgs(new CertificateConfigurationResource { Thumbprint = expectedThumbPrint }.AsTask());

            const string machineName = "MachineToBeDeleted";
            var matchingMachines = new List<MachineResource>
            {
                new MachineResource { Name = machineName, Thumbprint = expectedThumbPrint }
            };
            asyncRepository.Machines.FindByThumbprint(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .ReturnsForAnyArgs(matchingMachines.AsTask());

            await Command.Deregister(asyncRepository);

            log.Received().Info($"Deleting machine '{machineName}' from the Octopus Server...");
        }

        [Test]
        public async Task ShouldDeleteWhenMatchesThumbprint()
        {
            const string expectedThumbPrint = "ABCDEFGHIJKLMNOP";
            var configuration = new StubTentacleConfiguration
            {
                TrustedOctopusThumbprints = new List<string> { expectedThumbPrint },
                TentacleCertificate = new CertificateGenerator(new NullLog()).GenerateNew($"CN={Guid.NewGuid()}")
            };

            Command = new DeregisterMachineCommand(new Lazy<ITentacleConfiguration>(() => configuration),
                                                   log,
                                                   selector,
                                                   proxyConfig,
                                                   Substitute.For<IOctopusClientInitializer>(),
                                                   new SpaceRepositoryFactory(),
                                                   Substitute.For<ILogFileOnlyLogger>());

            asyncRepository.Certificates.GetOctopusCertificate(Arg.Any<CancellationToken>())
                .ReturnsForAnyArgs(new CertificateConfigurationResource { Thumbprint = expectedThumbPrint }.AsTask());

            const string machineName = "MachineToBeDeleted";
            var matchingMachines = new List<MachineResource>
            {
                new MachineResource { Name = machineName, Thumbprint = expectedThumbPrint }
            };
            asyncRepository.Machines.FindByThumbprint(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .ReturnsForAnyArgs(matchingMachines.AsTask());

            await Command.Deregister(asyncRepository);

            log.Received().Info($"Deleting machine '{machineName}' from the Octopus Server...");
            log.Received().Info(DeregisterMachineCommand.DeregistrationSuccessMsg);
        }
    }
}
