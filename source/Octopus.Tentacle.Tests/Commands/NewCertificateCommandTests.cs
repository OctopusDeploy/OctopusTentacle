using System;
using NSubstitute;
using NUnit.Framework;
using Octopus.Tentacle.Certificates;
using Octopus.Tentacle.Commands;
using Octopus.Tentacle.Configuration;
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
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle, log);

            command.StartWith();

            Assert.That(tentacle.Configuration.TentacleCertificate, Is.Not.Null);

            log.Received().Info(tentacle.Configuration.TentacleCertificate.Thumbprint);
        }

        static NewCertificateCommand CreateCommand(TemporaryTentacleConfiguration tentacle, ISystemLog log)
        {
            return new NewCertificateCommand(new Lazy<IWritableTentacleConfiguration>(() => tentacle.Configuration),
                log,
                tentacle.Selector,
                new Lazy<ICertificateGenerator>(() => Substitute.For<ICertificateGenerator>()),
                Substitute.For<ILogFileOnlyLogger>());
        }
    }
}
