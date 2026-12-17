using System;
using System.IO;
using System.Security.Cryptography;
using System.Xml.Linq;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Tests.Support;
using Octopus.Tentacle.Util;

namespace Octopus.Tentacle.Tests.Configuration
{
    class MyNestedObject
    {
        public int Id { get; set; }
    }

    enum SomeEnum
    {
        SomeEnumValue,
        SomeOtherEnumValue
    }

    class MyObject
    {
        public bool BooleanField { get; set; }
        public int IntField { get; set; }
        public SomeEnum EnumField { get; set; }
        public MyNestedObject[] ArrayField { get; set; }
    }

    public class XmlFileKeyValueStoreTests : UnitTest
    {
        [Test]
        public void WritesSortedXmlUsingCorrectTypes()
        {
            var configurationFile = Path.GetTempFileName();
            var fileSystem = new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>());
            fileSystem.OverwriteFile(configurationFile, @"<?xml version='1.0' encoding='UTF-8' ?><octopus-settings></octopus-settings>");

            var settings = new XmlFileKeyValueStore(fileSystem, configurationFile, encryptor: TestMachineKeyEncryptor.Current);
            settings.Set("group1.setting2", 123);
            settings.Set("group1.setting1", true);
            settings.Set<string>("group2.setting3", "a string");

            settings.Save();

            var fileContents = XDocument.Parse(fileSystem.ReadAllText(configurationFile));

            //we want to write bools to the file as lowercase, so its backwards compatible

            var expected = XDocument.Parse(
                @"<?xml version=""1.0"" encoding=""utf-8""?>
<octopus-settings xmlns:xsd=""http://www.w3.org/2001/XMLSchema"" xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"">
  <set key=""group1.setting1"">true</set>
  <set key=""group1.setting2"">123</set>
  <set key=""group2.setting3"">a string</set>
</octopus-settings>");
            fileContents.Should().BeEquivalentTo(expected);
        }

        [Test]
        public void ReturnsNiceExceptionOnInvalidData()
        {
            var configurationFile = Path.GetTempFileName();
            var fileSystem = new OctopusPhysicalFileSystem(Substitute.For<ISystemLog>());
            fileSystem.OverwriteFile(configurationFile, @"<?xml version='1.0' encoding='UTF-8' ?><octopus-settings></octopus-settings>");

            var settings = new XmlFileKeyValueStore(fileSystem, configurationFile, encryptor: TestMachineKeyEncryptor.Current);
            settings.Set<string>("Int.Setting", "NotAnInt");
            settings.Set<string>("Bool.Setting", "NotABool");
            settings.Set<string>("Encrypted.Int.Setting", "NotAnInt", ProtectionLevel.MachineKey);
            settings.Set<string>("Encrypted.Bool.Setting", "NotABool", ProtectionLevel.MachineKey);

            settings.Save();

            var reloadedSettings = new XmlFileKeyValueStore(fileSystem, configurationFile, encryptor: TestMachineKeyEncryptor.Current);

            reloadedSettings.Invoking(x => x.Get("Int.Setting", 1))
                .Should()
                .Throw<FormatException>()
                .WithMessage("Unable to parse configuration key 'Int.Setting' as a 'Int32'. Value was 'NotAnInt'.");
            reloadedSettings.Invoking(x => x.Get("Bool.Setting", true))
                .Should()
                .Throw<FormatException>()
                .WithMessage("Unable to parse configuration key 'Bool.Setting' as a 'Boolean'. Value was 'NotABool'.");
            reloadedSettings.Invoking(x => x.Get("Encrypted.Int.Setting", 1, ProtectionLevel.MachineKey))
                .Should()
                .Throw<FormatException>()
                .WithMessage("Unable to parse configuration key 'Encrypted.Int.Setting' as a 'Int32'.");
            reloadedSettings.Invoking(x => x.Get("Encrypted.Bool.Setting", true, ProtectionLevel.MachineKey))
                .Should()
                .Throw<FormatException>()
                .WithMessage("Unable to parse configuration key 'Encrypted.Bool.Setting' as a 'Boolean'.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsBooleanValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set("group1.setting1", true);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get("group1.setting1", false).Should().BeTrue();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsIntValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set("group1.setting2", 123);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get("group1.setting2", 1).Should().Be(123);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsStringValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set<string>("group2.setting3", "a string");
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get("group2.setting3", "").Should().Be("a string");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsNestedObjectValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set("group3.setting4", ConfigurationObject());
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            var nestedObject = store.Get<MyObject>("group3.setting4");
            nestedObject.IntField.Should().Be(10);
            nestedObject.BooleanField.Should().BeTrue();
            nestedObject.EnumField.Should().Be(SomeEnum.SomeOtherEnumValue);
            nestedObject.ArrayField.Length.Should().Be(3);
            nestedObject.ArrayField[0].Id.Should().Be(1);
            nestedObject.ArrayField[1].Id.Should().Be(2);
            nestedObject.ArrayField[2].Id.Should().Be(3);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsNullStringValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set<string>("group4.setting5", null);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get<string>("group4.setting5").Should().Be(null);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsNullObjectValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set<MyObject>("group4.setting6", null);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get<MyObject>("group4.setting6").Should().Be(null);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsEncryptedBooleanValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set("group5.setting1", true, ProtectionLevel.MachineKey);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get("group5.setting1", false, ProtectionLevel.MachineKey).Should().BeTrue();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsEncryptedIntValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set("group5.setting2", 123, ProtectionLevel.MachineKey);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get("group5.setting2", 1, ProtectionLevel.MachineKey).Should().Be(123);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsEncryptedStringValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set<string>("group5.setting3", "a string", ProtectionLevel.MachineKey);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get("group5.setting3", "", ProtectionLevel.MachineKey).Should().Be("a string");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsEncryptedNestedObjectValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set("group5.setting4", ConfigurationObject(), ProtectionLevel.MachineKey);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            var nestedObject = store.Get<MyObject>("group5.setting4", null, ProtectionLevel.MachineKey);
            nestedObject.IntField.Should().Be(10);
            nestedObject.BooleanField.Should().BeTrue();
            nestedObject.EnumField.Should().Be(SomeEnum.SomeOtherEnumValue);
            nestedObject.ArrayField.Length.Should().Be(3);
            nestedObject.ArrayField[0].Id.Should().Be(1);
            nestedObject.ArrayField[1].Id.Should().Be(2);
            nestedObject.ArrayField[2].Id.Should().Be(3);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsEncryptedNullStringValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set<string>("group5.setting5", null, ProtectionLevel.MachineKey);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get<string>("group5.setting5", null, ProtectionLevel.MachineKey).Should().Be(null);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsEncryptedNullObjectValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set<MyObject>("group5.setting6", null, ProtectionLevel.MachineKey);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get<MyObject>("group5.setting6", null, ProtectionLevel.MachineKey).Should().Be(null);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsEncryptedByteArrayValue(bool reloadFromFile)
        {
            var encryptedValue = RandomBytes();
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set("secretthing", encryptedValue);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get<byte[]>("secretthing").Should().BeEquivalentTo(encryptedValue);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsMachineEncryptedByteArrayValue(bool reloadFromFile)
        {
            var encryptedValue = RandomBytes();
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set("secretmachinething", encryptedValue, ProtectionLevel.MachineKey);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get<byte[]>("secretmachinething", null, ProtectionLevel.MachineKey).Should().BeEquivalentTo(encryptedValue);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsEnumValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set("group4.setting7", SomeEnum.SomeOtherEnumValue);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get<SomeEnum>("group4.setting7").Should().Be(SomeEnum.SomeOtherEnumValue);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsNullableEnumValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set<SomeEnum?>("group4.setting8", null);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get<SomeEnum?>("group4.setting8").Should().BeNull();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsEncryptedEnumValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set("group5.setting7", SomeEnum.SomeOtherEnumValue, ProtectionLevel.MachineKey);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get("group5.setting7", SomeEnum.SomeEnumValue, ProtectionLevel.MachineKey).Should().Be(SomeEnum.SomeOtherEnumValue);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadsEncryptedNullableEnumValue(bool reloadFromFile)
        {
            using var directory = this.TemporaryDirectory();
            var configurationFile = XmlConfigurationFile.Create(directory);
            var store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);
            store.Set<SomeEnum?>("group5.setting8", null, ProtectionLevel.MachineKey);
            store.Save();

            if (reloadFromFile)
                store = XmlConfigurationFile.Open(this.OctopusFileSystemFileSystem(), configurationFile);

            store.Get<SomeEnum?>("group5.setting8", null, ProtectionLevel.MachineKey).Should().BeNull();
        }

        internal static MyObject ConfigurationObject()
            => new()
            {
                IntField = 10,
                BooleanField = true,
                EnumField = SomeEnum.SomeOtherEnumValue,
                ArrayField = new[]
                {
                    new MyNestedObject { Id = 1 },
                    new MyNestedObject { Id = 2 },
                    new MyNestedObject { Id = 3 }
                }
            };

        static byte[] RandomBytes()
        {
            var bytes = new byte[16];
            using var random = RandomNumberGenerator.Create();
            random.GetBytes(bytes);
            return bytes;
        }
    }
}
