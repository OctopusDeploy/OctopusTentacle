using System;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using Octopus.Tentacle.Certificates;
using Octopus.Tentacle.Commands;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Configuration.Instances;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Diagnostics;
using Octopus.Tentacle.Startup;
using Octopus.Tentacle.Tests.Commands.Support;
using Octopus.Tentacle.Tests.Support;

namespace Octopus.Tentacle.Tests.Commands
{
    public class ImportCertificateCommandTests
    {
        [Test]
        public void ShouldThrowExceptionWhenNoCertificateIsSpecified()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Selector);

            var exception = Assert.Throws<ControlledFailureException>(() => command.StartWith());
            exception.Message.Should().Be("Please specify the certificate to import.");
        }

        [Test]
        public void ShouldThrowExceptionWhenMultipleCertificatesAreSpecified()
        {
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Selector);

            var exception = Assert.Throws<ControlledFailureException>(() => command.StartWith("-r", "-b qwerty"));
            exception.Message.Should().Be("Please specify only one of either from-registry or from-file or from-base64");
        }

        [Test]
        public void ShouldImportCertificateFromBase64()
        {
            var configuration = Substitute.For<IWritableTentacleConfiguration>();
            using var tentacle = new TentacleConfigurationBuilder().Build();
            var command = CreateCommand(tentacle.Selector, configuration);

            var mockCert = new CertificateGenerator(new NullLog()).GenerateNew("CN=Hello");
            var base64Cert = Convert.ToBase64String(mockCert.RawData);
            command.StartWith($"-b {base64Cert}");

            configuration.Received().ImportCertificate(Arg.Is<X509Certificate2>(cert => cert.Thumbprint == mockCert.Thumbprint));
        }

        static ImportCertificateCommand CreateCommand(IApplicationInstanceSelector selector, IWritableTentacleConfiguration? configuration = null)
        {
            configuration ??= Substitute.For<IWritableTentacleConfiguration>();
            return new ImportCertificateCommand(new Lazy<IWritableTentacleConfiguration>(() => configuration),
                Substitute.For<ISystemLog>(),
                selector,
                Substitute.For<ILogFileOnlyLogger>());
        }
    }
}
