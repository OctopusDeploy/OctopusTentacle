using System;
using System.IO;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Tests.Support;
using Octopus.Tentacle.Util;

namespace Octopus.Tentacle.Tests.Configuration
{
    static class XmlConfigurationFile
    {
        public static string Create(TemporaryDirectory directory)
        {
            var configurationFile = Path.Combine(directory.DirectoryPath, "settings.config");
            File.WriteAllText(configurationFile, @"<?xml version='1.0' encoding='UTF-8' ?><octopus-settings></octopus-settings>");
            return configurationFile;
        }

        public static XmlFileKeyValueStore Open(IOctopusFileSystem fileSystem, string configurationFile)
            => new(fileSystem, configurationFile, encryptor: TestMachineKeyEncryptor.Current);
    }
}
