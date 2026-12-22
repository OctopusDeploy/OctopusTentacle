using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace Octopus.Tentacle.Upgrade
{
    /// <summary>
    /// What one Tentacle instance tells the other instances on its host about upgrade drains.
    /// Each instance only ever writes the file in its own home directory. The other instances only read it.
    /// That way no instance needs write access to another's files, even when they run as different accounts.
    /// </summary>
    public class HostUpgradeDrainStatus
    {
        public const string FileName = "host-upgrade-drain.json";

        public string InstanceName { get; set; } = "";

        public int ProcessId { get; set; }

        /// <summary>
        /// Written every few seconds while the instance is running.
        /// An old heartbeat means the instance has stopped, or is stuck.
        /// </summary>
        public DateTimeOffset HeartbeatUtc { get; set; }

        /// <summary>
        /// This instance's own drain, when it is the one being upgraded.
        /// </summary>
        public HostUpgradeDrainRequestStatus? Request { get; set; }

        /// <summary>
        /// Drains of other instances that this instance has joined.
        /// </summary>
        public List<JoinedHostUpgradeDrain> Joined { get; set; } = new();

        public bool IsFresh(DateTimeOffset now, TimeSpan staleAfter) => now - HeartbeatUtc <= staleAfter;

        public static HostUpgradeDrainStatus? TryRead(string path)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            // Share everything, so the owner can replace the file while we read it
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return JsonConvert.DeserializeObject<HostUpgradeDrainStatus>(reader.ReadToEnd());
        }

        public void Write(string path)
        {
            // Write to a temporary file first, then swap it in, so readers never see a half written file
            var temporaryPath = path + ".tmp";
            File.WriteAllText(temporaryPath, JsonConvert.SerializeObject(this, Formatting.Indented), Encoding.UTF8);
            if (File.Exists(path))
            {
                File.Replace(temporaryPath, path, null);
            }
            else
            {
                File.Move(temporaryPath, path);
            }
        }

        /// <summary>
        /// Everything but the heartbeat, to tell whether anything worth publishing has changed.
        /// </summary>
        public string ContentWithoutHeartbeat()
            => JsonConvert.SerializeObject(new { InstanceName, ProcessId, Request, Joined });
    }

    public enum HostUpgradeDrainRequestState
    {
        /// <summary>
        /// Waiting for scripts to finish. Other instances should hold new scripts back while the owner is alive.
        /// </summary>
        Draining,

        /// <summary>
        /// Every instance drained, and the upgrade is restarting them.
        /// Instances that joined keep holding new scripts back until they restart, or until the deadline.
        /// </summary>
        Upgrading
    }

    public class HostUpgradeDrainRequestStatus
    {
        public string Id { get; set; } = "";

        public string TaskId { get; set; } = "";

        public HostUpgradeDrainRequestState State { get; set; }

        public DateTimeOffset? DeadlineUtc { get; set; }
    }

    public class JoinedHostUpgradeDrain
    {
        public string Owner { get; set; } = "";

        public string RequestId { get; set; } = "";

        /// <summary>
        /// No scripts are running on this instance, other than those from the upgrade task itself.
        /// </summary>
        public bool Drained { get; set; }

        public List<string> RunningTaskIds { get; set; } = new();
    }
}
