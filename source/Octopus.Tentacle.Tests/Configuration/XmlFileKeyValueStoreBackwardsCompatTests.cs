using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
using FluentAssertions;
using Newtonsoft.Json;
using NSubstitute;
using NUnit.Framework;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Tests.Support;
using Octopus.Tentacle.Util;
using Formatting = System.Xml.Formatting;

namespace Octopus.Tentacle.Tests.Configuration
{
    class XmlFileKeyValueStoreBackwardsCompatTests
    {
        [Test]
        public void ReadsBooleanValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set("group1.setting1", true);
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            store.Get("group1.setting1", false).Should().BeTrue();
        }

        [Test]
        public void ReadsIntValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set("group1.setting2", 123);
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            store.Get("group1.setting2", 1).Should().Be(123);
        }

        [Test]
        public void ReadsStringValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set<string>("group2.setting3", "a string");
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            store.Get("group2.setting3", "").Should().Be("a string");
        }

        [Test]
        public void ReadsNestedObjectValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set("group3.setting4", XmlFileKeyValueStoreTests.ConfigurationObject());
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            var nestedObject = store.Get<MyObject>("group3.setting4");
            nestedObject.IntField.Should().Be(10);
            nestedObject.BooleanField.Should().BeTrue();
            nestedObject.EnumField.Should().Be(SomeEnum.SomeOtherEnumValue);
            nestedObject.ArrayField.Length.Should().Be(3);
            nestedObject.ArrayField[0].Id.Should().Be(1);
            nestedObject.ArrayField[1].Id.Should().Be(2);
            nestedObject.ArrayField[2].Id.Should().Be(3);
        }

        [Test]
        public void ReadsNullStringValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set<string>("group4.setting5", null);
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            store.Get<string>("group4.setting5").Should().Be(null);
        }

        [Test]
        public void ReadsNullObjectValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set<MyObject>("group4.setting6", null);
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            store.Get<MyObject>("group4.setting6").Should().Be(null);
        }

        [Test]
        public void ReadsEncryptedBooleanValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set("group5.setting1", true, ProtectionLevel.MachineKey);
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            store.Get("group5.setting1", false, ProtectionLevel.MachineKey).Should().BeTrue();
        }

        [Test]
        public void ReadsEncryptedIntValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set("group5.setting2", 123, ProtectionLevel.MachineKey);
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            store.Get("group5.setting2", 1, ProtectionLevel.MachineKey).Should().Be(123);
        }

        [Test]
        public void ReadsEncryptedStringValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set<string>("group5.setting3", "a string", ProtectionLevel.MachineKey);
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            store.Get("group5.setting3", "", ProtectionLevel.MachineKey).Should().Be("a string");
        }

        [Test]
        public void ReadsEncryptedNestedObjectValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set("group5.setting4", XmlFileKeyValueStoreTests.ConfigurationObject(), ProtectionLevel.MachineKey);
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            var nestedObject = store.Get<MyObject>("group5.setting4", null, ProtectionLevel.MachineKey);
            nestedObject.IntField.Should().Be(10);
            nestedObject.BooleanField.Should().BeTrue();
            nestedObject.EnumField.Should().Be(SomeEnum.SomeOtherEnumValue);
            nestedObject.ArrayField.Length.Should().Be(3);
            nestedObject.ArrayField[0].Id.Should().Be(1);
            nestedObject.ArrayField[1].Id.Should().Be(2);
            nestedObject.ArrayField[2].Id.Should().Be(3);
        }

        [Test]
        public void ReadsEncryptedNullStringValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set<string>("group5.setting5", null, ProtectionLevel.MachineKey);
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            store.Get<string>("group5.setting5", null, ProtectionLevel.MachineKey).Should().Be(null);
        }

        [Test]
        public void ReadsEncryptedNullObjectValue()
        {
            using var directory = new TemporaryDirectory(new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>()));
            var configurationFile = XmlFileKeyValueStoreTests.NewConfigurationFile(directory);
            var oldStore = new OldXmlKeyValueStore(configurationFile);
            oldStore.Set<MyObject>("group5.setting6", null, ProtectionLevel.MachineKey);
            oldStore.Save();

            var store = XmlFileKeyValueStoreTests.OpenStore(configurationFile);

            store.Get<MyObject>("group5.setting6", null, ProtectionLevel.MachineKey).Should().Be(null);
        }

        /// <summary>
        /// A rough copy of the implementation from around https://github.com/OctopusDeploy/OctopusShared/tree/fac3c1dbdb51d3cf71ec5513f2c24d76b18568ee
        /// </summary>
        class OldXmlKeyValueStore
        {
            readonly string configurationFile;
            readonly IDictionary<string, object?> settings = new Dictionary<string, object?>();

            public OldXmlKeyValueStore(string configurationFile)
            {
                this.configurationFile = configurationFile;
            }

            public void Set<TData>(string name, TData value, ProtectionLevel protectionLevel = ProtectionLevel.None)
            {
                var serialized = typeof(TData) == typeof(string)
                    ? (string?)(object?)value
                    : JsonConvert.SerializeObject(value);

                if (string.IsNullOrWhiteSpace(serialized))
                {
                    settings[name] = null;
                    return;
                }

                settings[name] = protectionLevel == ProtectionLevel.MachineKey
                    ? TestMachineKeyEncryptor.Current.Encrypt(serialized)
                    : serialized;
            }

            public void Save()
            {
                var root = new XmlSettingsRoot();
                foreach (var key in settings.Keys.OrderBy(k => k))
                    root.Settings.Add(new XmlSetting { Key = key, Value = settings[key]?.ToString() });

                var serializer = new XmlSerializer(typeof(XmlSettingsRoot));
                using var stream = new FileStream(configurationFile, FileMode.OpenOrCreate, FileAccess.Write);
                stream.SetLength(0);
                using var streamWriter = new StreamWriter(stream, Encoding.UTF8);
                using var xmlWriter = new XmlTextWriter(streamWriter);
                xmlWriter.Formatting = Formatting.Indented;
                serializer.Serialize(xmlWriter, root);
            }
        }
    }
}
