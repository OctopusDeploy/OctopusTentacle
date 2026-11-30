using System;
using Autofac;
using FluentAssertions;
using Halibut;
using NUnit.Framework;
using Octopus.Tentacle.Communications;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Core.Util;
using Octopus.Tentacle.Tests.Support;

namespace Octopus.Tentacle.Tests.Communications
{
    public class TentacleCommunicationsModuleFixture
    {
        [Test]
        [NonParallelizable]
        public void HalibutTcpKeepAlivesShouldBeEnabledByDefault()
        {
            using var tentacle = BuildTentacle();
            var container = BuildContainer(tentacle);

            var halibutRuntime = container.Resolve<HalibutRuntime>();

            halibutRuntime.TimeoutsAndLimits.TcpKeepAliveEnabled.Should().BeTrue();
        }

        [Test]
        [NonParallelizable]
        public void HalibutTcpKeepAlivesCanBeDisabledWithAnEnvironmentVariable()
        {
            try
            {
                Environment.SetEnvironmentVariable(EnvironmentVariables.TentacleTcpKeepAliveEnabled, "False");

                using var tentacle = BuildTentacle();
            var container = BuildContainer(tentacle);

                var halibutRuntime = container.Resolve<HalibutRuntime>();

                halibutRuntime.TimeoutsAndLimits.TcpKeepAliveEnabled.Should().BeFalse();
            }
            finally
            {
                Environment.SetEnvironmentVariable(EnvironmentVariables.TentacleTcpKeepAliveEnabled, "");
            }
        } 
        
        [Test]
        [NonParallelizable]
        public void AnEmptyHalibutTcpKeepAlivesEnvironmentVariableIsIgnored()
        {
            Environment.SetEnvironmentVariable(EnvironmentVariables.TentacleTcpKeepAliveEnabled, "");

            using var tentacle = BuildTentacle();
            var container = BuildContainer(tentacle);

            var halibutRuntime = container.Resolve<HalibutRuntime>();

            halibutRuntime.TimeoutsAndLimits.TcpKeepAliveEnabled.Should().BeTrue();
        } 

        [Test]
        [NonParallelizable]
        public void AnInvalidHalibutTcpKeepAlivesEnvironmentVariableIsIgnored()
        {
            try
            {
                Environment.SetEnvironmentVariable(EnvironmentVariables.TentacleTcpKeepAliveEnabled, "NOTABOOL");

                using var tentacle = BuildTentacle();
            var container = BuildContainer(tentacle);

                var halibutRuntime = container.Resolve<HalibutRuntime>();

                halibutRuntime.TimeoutsAndLimits.TcpKeepAliveEnabled.Should().BeTrue();
            }
            finally
            {
                Environment.SetEnvironmentVariable(EnvironmentVariables.TentacleTcpKeepAliveEnabled, "");
            }
        } 

        static TemporaryTentacleConfiguration BuildTentacle()
        {
            return new TentacleConfigurationBuilder().WithNewCertificate().WithTrustedOctopusServers("NOPE").Build();
        }

        static IContainer BuildContainer(TemporaryTentacleConfiguration tentacle)
        {
            var builder = new ContainerBuilder();
            builder.RegisterInstance(tentacle.Configuration).As<ITentacleConfiguration>();
            builder.RegisterModule<TentacleCommunicationsModule>();
            var container = builder.Build();
            return container;
        }
    }
}
