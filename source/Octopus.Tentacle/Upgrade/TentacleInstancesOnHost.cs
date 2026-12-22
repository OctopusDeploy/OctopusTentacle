using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Octopus.Tentacle.Configuration;
using Octopus.Tentacle.Configuration.Instances;
using Octopus.Tentacle.Util;

namespace Octopus.Tentacle.Upgrade
{
    public class TentacleInstanceOnHost
    {
        public TentacleInstanceOnHost(string instanceName, string? statusFilePath, string? problem)
        {
            InstanceName = instanceName;
            StatusFilePath = statusFilePath;
            Problem = problem;
        }

        public string InstanceName { get; }

        /// <summary>
        /// Null when we couldn't work out where the instance keeps its files.
        /// </summary>
        public string? StatusFilePath { get; }

        /// <summary>
        /// Why we couldn't work out where the instance keeps its files.
        /// </summary>
        public string? Problem { get; }
    }

    public interface ITentacleInstancesOnHost
    {
        /// <summary>
        /// Null when this instance has no home directory.
        /// </summary>
        string? OwnStatusFilePath { get; }
        string OwnInstanceName { get; }

        /// <summary>
        /// The other Tentacle instances registered on this host.
        /// </summary>
        IReadOnlyList<TentacleInstanceOnHost> Others();
    }

    class TentacleInstancesOnHost : ITentacleInstancesOnHost
    {
        readonly IApplicationInstanceStore instanceStore;
        readonly IApplicationInstanceSelector instanceSelector;
        readonly string? ownHomeDirectory;

        public TentacleInstancesOnHost(IApplicationInstanceStore instanceStore, IApplicationInstanceSelector instanceSelector, IHomeConfiguration homeConfiguration)
        {
            this.instanceStore = instanceStore;
            this.instanceSelector = instanceSelector;
            ownHomeDirectory = homeConfiguration.HomeDirectory;
        }

        public string? OwnStatusFilePath => ownHomeDirectory == null ? null : Path.Combine(ownHomeDirectory, HostUpgradeDrainStatus.FileName);

        public string OwnInstanceName => instanceSelector.Current.InstanceName ?? "Tentacle";

        public IReadOnlyList<TentacleInstanceOnHost> Others()
        {
            var ownConfigurationPath = NormalizedFullPath(instanceSelector.Current.ConfigurationPath);
            var ownHome = NormalizedFullPath(ownHomeDirectory);

            return instanceStore.ListInstances()
                .Where(i => NormalizedFullPath(i.ConfigurationFilePath) != ownConfigurationPath)
                .Where(i => i.InstanceName != instanceSelector.Current.InstanceName)
                .Select(i => Describe(i, ownHome))
                .ToArray();
        }

        static TentacleInstanceOnHost Describe(ApplicationInstanceRecord instance, string? ownHome)
        {
            try
            {
                var home = ReadHomeDirectory(instance.ConfigurationFilePath);
                if (home == null)
                {
                    return new TentacleInstanceOnHost(instance.InstanceName, null, $"Its configuration file {instance.ConfigurationFilePath} doesn't say where its home directory is.");
                }

                if (NormalizedFullPath(home) == ownHome)
                {
                    return new TentacleInstanceOnHost(instance.InstanceName, null, $"It uses the same home directory as this instance, {home}.");
                }

                return new TentacleInstanceOnHost(instance.InstanceName, Path.Combine(home, HostUpgradeDrainStatus.FileName), null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                return new TentacleInstanceOnHost(instance.InstanceName, null, $"Couldn't read its configuration file {instance.ConfigurationFilePath}: {e.Message}");
            }
        }

        /// <summary>
        /// Reads Octopus.Home straight from the configuration file. It is never encrypted.
        /// A relative home is relative to the configuration file, the same as <see cref="HomeConfiguration"/>.
        /// </summary>
        internal static string? ReadHomeDirectory(string configurationFilePath)
        {
            if (!File.Exists(configurationFilePath))
            {
                throw new FileNotFoundException("The file doesn't exist.", configurationFilePath);
            }

            var home = XDocument.Load(configurationFilePath)
                .Root?
                .Elements("set")
                .FirstOrDefault(e => (string?)e.Attribute("key") == HomeConfiguration.OctopusHomeSettingName)?
                .Value;

            if (string.IsNullOrWhiteSpace(home))
            {
                return null;
            }

            return Path.IsPathRooted(home)
                ? home
                : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configurationFilePath)) ?? "", home!);
        }

        static string? NormalizedFullPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception)
            {
                fullPath = path!;
            }

            // Windows paths are case insensitive
            return PlatformDetection.IsRunningOnWindows ? fullPath.ToLowerInvariant() : fullPath;
        }
    }
}
