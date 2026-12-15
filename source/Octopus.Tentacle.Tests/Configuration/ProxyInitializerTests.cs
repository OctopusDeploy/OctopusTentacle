using System;
using System.Net;
using NSubstitute;
using NUnit.Framework;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Tests.Support;

namespace Octopus.Tentacle.Tests.Configuration
{
    [TestFixture]
    [Support.TestAttributes.WindowsTest]
    public class ProxyInitializerTests
    {
        [Test]
        public void UseDefaultProxyShouldSetTheDefaultWebProxy()
        {
            WebRequest.DefaultWebProxy = null;

            var initializer = BuildProxyInitializer(true,
                null,
                null,
                null,
                0);

            initializer.InitializeProxy();

            Assert.That(WebRequest.DefaultWebProxy, Is.Not.Null);
        }

        [Test]
        public void DoNotUseDefaultProxyShouldClearTheDefaultWebProxy()
        {
            WebRequest.DefaultWebProxy = new WebProxy();

            var initializer = BuildProxyInitializer(false,
                null,
                null,
                null,
                0);

            initializer.InitializeProxy();

            Assert.That(WebRequest.DefaultWebProxy, Is.Null);
        }

        [Test]
        public void SettingUsernameAndPasswordShouldSetProxyCredentials()
        {
            WebRequest.DefaultWebProxy = null;

            var initializer = BuildProxyInitializer(true,
                "username",
                "password",
                null,
                0);

            initializer.InitializeProxy();

            var credentials = (NetworkCredential)WebRequest.DefaultWebProxy.Credentials;

            Assert.That(credentials.Password, Is.EqualTo("password"));
            Assert.That(credentials.UserName, Is.EqualTo("username"));
        }

        [Test]
        public void ProvidingAHostAndPortShouldSetProxyIfUseDefaultIsFalse()
        {
            WebRequest.DefaultWebProxy = null;

            var initializer = BuildProxyInitializer(false,
                null,
                null,
                "127.0.0.1",
                8888);

            initializer.InitializeProxy();

            var proxyUri = WebRequest.DefaultWebProxy.GetProxy(new Uri("http://google.com"));

            Assert.That(proxyUri.Host, Is.EqualTo("127.0.0.1"));
            Assert.That(proxyUri.Port, Is.EqualTo(8888));
        }

        [Test]
        public void NoCredentialsWithACustomProxySetsCredentialsToEmpty()
        {
            WebRequest.DefaultWebProxy = null;

            var initializer = BuildProxyInitializer(false,
                null,
                null,
                "127.0.0.1",
                8888);

            initializer.InitializeProxy();

            var credentials = (NetworkCredential)WebRequest.DefaultWebProxy.Credentials;

            Assert.That(credentials.Password, Is.EqualTo(""));
            Assert.That(credentials.UserName, Is.EqualTo(""));
        }

        ProxyInitializer BuildProxyInitializer(bool useDefaultProxy,
            string username,
            string password,
            string host,
            int port)
        {
            var config = new StubProxyConfiguration(useDefaultProxy,
                username,
                password,
                host,
                port);
            var parser = new ProxyConfigParser();
            return new ProxyInitializer(config, parser, Substitute.For<ISystemLog>());
        }

        class StubProxyConfiguration : IProxyConfiguration
        {
            public StubProxyConfiguration(bool useDefaultProxy,
                string customProxyUsername,
                string customProxyPassword,
                string customProxyHost,
                int customProxyPort)
            {
                UseDefaultProxy = useDefaultProxy;
                CustomProxyUsername = customProxyUsername;
                CustomProxyPassword = customProxyPassword;
                CustomProxyHost = customProxyHost;
                CustomProxyPort = customProxyPort;
            }

            public bool UseDefaultProxy { get; }
            public string CustomProxyUsername { get; }
            public string CustomProxyPassword { get; }
            public string CustomProxyHost { get; }
            public int CustomProxyPort { get; }

            public void Save()
            {
                throw new NotImplementedException();
            }
        }
    }
}