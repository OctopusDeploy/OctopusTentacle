using System;
using System.IO;
using System.Linq;
using NSubstitute;
using Octopus.Tentacle.Certificates;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Configuration.Instances;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Diagnostics;
using Octopus.Tentacle.Kubernetes.Configuration;
using Octopus.Tentacle.Util;

namespace Octopus.Tentacle.Tests.Support
{
    class TentacleConfigurationBuilder
    {
        string settings = "";
        string[] trustedThumbprints = Array.Empty<string>();
        bool generateCertificate;

        public TentacleConfigurationBuilder WithCertificateThumbprint(string thumbprint)
        {
            settings += $"<set key=\"Tentacle.CertificateThumbprint\">{thumbprint}</set>";
            return this;
        }

        public TentacleConfigurationBuilder WithTrustedOctopusServers(params string[] thumbprints)
        {
            trustedThumbprints = thumbprints;
            return this;
        }

        public TentacleConfigurationBuilder WithNewCertificate()
        {
            generateCertificate = true;
            return this;
        }

        public TemporaryTentacleConfiguration Build()
        {
            var fileSystem = new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>());
            var directory = new TemporaryDirectory(fileSystem);
            var configFile = Path.Combine(directory.DirectoryPath, "Tentacle.config");
            File.WriteAllText(configFile, $"<?xml version=\"1.0\" encoding=\"utf-8\"?><octopus-settings>{settings}</octopus-settings>");

            var log = Substitute.For<ISystemLog>();
            var selector = new ApplicationInstanceSelector(
                ApplicationName.Tentacle,
                new ApplicationInstanceStore(ApplicationName.Tentacle, log, fileSystem, new NullRegistryApplicationInstanceStore()),
                new StartUpConfigFileInstanceRequest(configFile),
                Array.Empty<IApplicationConfigurationContributor>(),
                new Lazy<ConfigMapKeyValueStore>(() => throw new InvalidOperationException("A config file instance does not use a ConfigMap")),
                fileSystem,
                log);

            var configuration = new WritableTentacleConfiguration(
                selector,
                Substitute.For<IHomeConfiguration>(),
                new CertificateGenerator(new NullLog()),
                Substitute.For<IProxyConfiguration>(),
                Substitute.For<IPollingProxyConfiguration>(),
                Substitute.For<ISystemLog>());

            if (trustedThumbprints.Any())
                configuration.SetTrustedOctopusServers(trustedThumbprints.Select(t => new OctopusServerConfiguration(t)));

            if (generateCertificate)
                configuration.GenerateNewCertificate();

            return new TemporaryTentacleConfiguration(directory, configuration, selector);
        }
    }

    class TemporaryTentacleConfiguration : IDisposable
    {
        readonly TemporaryDirectory directory;

        public TemporaryTentacleConfiguration(TemporaryDirectory directory, WritableTentacleConfiguration configuration, IApplicationInstanceSelector selector)
        {
            this.directory = directory;
            Configuration = configuration;
            Selector = selector;
        }

        public WritableTentacleConfiguration Configuration { get; }
        public IApplicationInstanceSelector Selector { get; }

        public void Dispose() => directory.Dispose();
    }
}
