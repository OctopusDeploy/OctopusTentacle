using System;
using NSubstitute;
using NUnit.Framework;
using Octopus.Tentacle.Certificates;
using Octopus.Tentacle.Commands;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Configuration.Instances;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Startup;
using Octopus.Tentacle.Tests.Commands.Support;
using Octopus.Tentacle.Tests.Support;

namespace Octopus.Tentacle.Tests.Commands
{
    public class NewCertificateCommandTests
    {
        [Test]
        public void ShouldCreateNewCertificateAndWriteThumbprintToStdout()
        {
            var log = Substitute.For<ISystemLog>();
            var configuration = new StubTentacleConfiguration();
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Selector, configuration, log);

            command.StartWith();

            Assert.That(configuration.TentacleCertificate, Is.Not.Null);

            log.Received().Info(configuration.TentacleCertificate.Thumbprint);
        }

        static NewCertificateCommand CreateCommand(IApplicationInstanceSelector selector, StubTentacleConfiguration configuration, ISystemLog log)
        {
            return new NewCertificateCommand(new Lazy<IWritableTentacleConfiguration>(() => configuration),
                log,
                selector,
                new Lazy<ICertificateGenerator>(() => Substitute.For<ICertificateGenerator>()),
                Substitute.For<ILogFileOnlyLogger>());
        }
    }
}
