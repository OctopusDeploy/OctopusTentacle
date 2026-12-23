using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Util;

namespace Octopus.Tentacle.Core.Services.Scripts.Locking
{
    /// <summary>
    /// Coordinates upgrades between the Tentacle instances on a host, using locks on files they can all read.
    /// The operating system releases a lock when its process stops, so an instance that dies never leaves the others waiting.
    ///
    /// An instance holds a shared lock on <see cref="ScriptsLockFileName"/> while it runs scripts.
    /// The instance that is draining holds an exclusive lock on <see cref="DrainLockFileName"/>. It has drained the host
    /// once it can also lock <see cref="ScriptsLockFileName"/> exclusively.
    /// A script takes its shared lock before it checks for a drain, and a drain takes its lock before it checks for scripts.
    /// So either the script sees the drain, or the drain sees the script.
    ///
    /// The locks only need read access, so the instances can run as different accounts.
    /// The upgrading instance has to run as an administrator to upgrade at all, so it can always create the files.
    /// An instance that can't use the files carries on without coordinating, as it did before.
    ///
    /// The upgrade stops the upgrading instance, which releases its lock before the other instances have restarted.
    /// So it first writes <see cref="DrainRecordFileName"/>, which tells them to keep holding scripts back until they restart.
    /// </summary>
    public class HostUpgradeLock : IHostUpgradeLock, IDisposable
    {
        public const string DirectoryName = "Upgrade";
        public const string ScriptsLockFileName = "scripts.lock";
        public const string DrainLockFileName = "drain.lock";
        public const string DrainRecordFileName = "drain.json";

        // A script checks for a drain by opening the drain lock for a moment, which can get in the way of a drain taking it.
        const int DrainLockAttempts = 5;
        static readonly TimeSpan DrainLockRetryDelay = TimeSpan.FromMilliseconds(20);

        const int RecordWriteAttempts = 3;
        static readonly TimeSpan RecordWriteRetryDelay = TimeSpan.FromMilliseconds(50);

        readonly string directory;
        readonly Func<string> instanceName;
        readonly ILog log;
        readonly Func<DateTimeOffset> clock;
        readonly object sync = new();
        readonly string? drainIdAtStartup;
        int runningScripts;
        FileStream? runningScriptsLock;
        Drain? ownDrain;
        bool? locksWork;
        string? loggedProblem;

        public HostUpgradeLock(string directory, Func<string> instanceName, ILog log) : this(directory, instanceName, log, () => DateTimeOffset.UtcNow)
        {
        }

        public HostUpgradeLock(string directory, Func<string> instanceName, ILog log, Func<DateTimeOffset> clock)
        {
            this.directory = directory;
            this.instanceName = instanceName;
            this.log = log;
            this.clock = clock;

            // Create the files as early as we can, so instances that can't create them find them.
            TryCreateFiles(out _);

            // This process started after that upgrade restarted it, or was never part of it.
            drainIdAtStartup = TryReadRecord()?.DrainId;
        }

        string ScriptsLockPath => Path.Combine(directory, ScriptsLockFileName);
        string DrainLockPath => Path.Combine(directory, DrainLockFileName);
        string DrainRecordPath => Path.Combine(directory, DrainRecordFileName);

        public IDisposable? TryEnterScript(out HostUpgrade? upgradeInProgress)
        {
            upgradeInProgress = null;
            lock (sync)
            {
                // The gate only lets the upgrade's own scripts through while this instance drains. The other instances are waiting on us.
                if (ownDrain != null || !CanCoordinate())
                {
                    return AddScript();
                }

                if (runningScriptsLock == null)
                {
                    var scriptsLock = TryLock(ScriptsLockPath, FileShare.Read, out var unavailable);
                    if (unavailable)
                    {
                        return AddScript();
                    }

                    if (scriptsLock == null)
                    {
                        // Another instance is checking that no scripts are running, as part of its drain
                        upgradeInProgress = ActiveUpgradeFrom(TryReadRecord()) ?? new HostUpgrade(null, null);
                        return null;
                    }

                    runningScriptsLock = scriptsLock;
                }

                upgradeInProgress = FindUpgradeOfAnotherInstance();
                if (upgradeInProgress != null)
                {
                    ReleaseScriptsLockIfIdle();
                    return null;
                }

                return AddScript();
            }
        }

        public IHostUpgradeDrain? TryBeginDrain(string taskId, out HostUpgrade? upgradeInProgress)
        {
            upgradeInProgress = null;
            lock (sync)
            {
                if (!CanCoordinate())
                {
                    return NoHostUpgradeLock.NoDrain.Instance;
                }

                FileStream? drainLock = null;
                for (var attempt = 1; attempt <= DrainLockAttempts; attempt++)
                {
                    drainLock = TryLock(DrainLockPath, FileShare.None, out var unavailable);
                    if (unavailable)
                    {
                        return NoHostUpgradeLock.NoDrain.Instance;
                    }

                    if (drainLock != null || attempt == DrainLockAttempts)
                    {
                        break;
                    }

                    Thread.Sleep(DrainLockRetryDelay);
                }

                var previous = TryReadRecord();
                if (drainLock == null)
                {
                    upgradeInProgress = ActiveUpgradeFrom(previous) ?? new HostUpgrade(null, null);
                    return null;
                }

                if (IsRestartingInstances(previous))
                {
                    drainLock.Dispose();
                    upgradeInProgress = ActiveUpgradeFrom(previous);
                    return null;
                }

                var record = new HostUpgradeRecord
                {
                    DrainId = Guid.NewGuid().ToString("N"),
                    InstanceName = SafeInstanceName(),
                    TaskId = taskId,
                    State = HostUpgradeState.Draining
                };
                TryWriteRecord(record);

                // No other instance can drain while we hold the drain lock, so nothing needs to see our scripts.
                // Our own lock would stop us seeing that the other instances have finished theirs.
                runningScriptsLock?.Dispose();
                runningScriptsLock = null;

                ownDrain = new Drain(this, drainLock, record);
                return ownDrain;
            }
        }

        /// <summary>
        /// Drops the locks without telling the other instances anything, the same as when the process stops.
        /// </summary>
        public void Dispose()
        {
            lock (sync)
            {
                runningScriptsLock?.Dispose();
                runningScriptsLock = null;
                ownDrain?.DrainLock.Dispose();
                ownDrain = null;
            }
        }

        IDisposable AddScript()
        {
            runningScripts++;
            return new ScriptPass(this);
        }

        void RemoveScript()
        {
            lock (sync)
            {
                runningScripts--;
                ReleaseScriptsLockIfIdle();
            }
        }

        void ReleaseScriptsLockIfIdle()
        {
            if (runningScripts == 0)
            {
                runningScriptsLock?.Dispose();
                runningScriptsLock = null;
            }
        }

        HostUpgrade? FindUpgradeOfAnotherInstance()
        {
            var drainLock = TryLock(DrainLockPath, FileShare.Read, out var unavailable);
            if (unavailable)
            {
                return null;
            }

            var record = TryReadRecord();
            if (drainLock == null)
            {
                return ActiveUpgradeFrom(record) ?? new HostUpgrade(null, null);
            }

            drainLock.Dispose();
            return IsRestartingInstances(record) ? ActiveUpgradeFrom(record) : null;
        }

        /// <summary>
        /// The upgrading instance has drained the host, and may have been stopped by the upgrade already.
        /// </summary>
        bool IsRestartingInstances(HostUpgradeRecord? record)
            => record is { State: HostUpgradeState.Upgrading, HoldUntilUtc: { } holdUntil }
                && holdUntil > clock()
                && record.DrainId != drainIdAtStartup;

        static HostUpgrade? ActiveUpgradeFrom(HostUpgradeRecord? record)
            => record is { State: HostUpgradeState.Draining or HostUpgradeState.Upgrading }
                ? new HostUpgrade(record.InstanceName, record.TaskId)
                : null;

        bool OtherInstancesHaveNoRunningScripts()
        {
            lock (sync)
            {
                var scriptsLock = TryLock(ScriptsLockPath, FileShare.None, out var unavailable);
                scriptsLock?.Dispose();
                return scriptsLock != null || unavailable;
            }
        }

        void Drained(Drain drain, TimeSpan holdAfterDrain)
        {
            lock (sync)
            {
                if (ownDrain != drain)
                {
                    return;
                }

                drain.Record.State = HostUpgradeState.Upgrading;
                drain.Record.HoldUntilUtc = clock() + holdAfterDrain;
                TryWriteRecord(drain.Record);
            }
        }

        void Release(Drain drain)
        {
            lock (sync)
            {
                if (ownDrain != drain)
                {
                    return;
                }

                // Scripts from the upgrade task can still be running. Other instances need to see them again before they can drain.
                if (runningScripts > 0)
                {
                    runningScriptsLock = TryLock(ScriptsLockPath, FileShare.Read, out _);
                }

                drain.Record.State = HostUpgradeState.Released;
                drain.Record.HoldUntilUtc = null;
                TryWriteRecord(drain.Record);

                drain.DrainLock.Dispose();
                ownDrain = null;
            }
        }

        bool CanCoordinate()
        {
            if (!TryCreateFiles(out var problem))
            {
                LogProblemOnce($"Couldn't use the files in {directory}: {problem}");
                return false;
            }

            if (!LocksWork())
            {
                LogProblemOnce($"File locks don't work in {directory}.");
                return false;
            }

            return true;
        }

        bool TryCreateFiles(out string? problem)
        {
            problem = null;
            if (File.Exists(ScriptsLockPath) && File.Exists(DrainLockPath))
            {
                return true;
            }

            try
            {
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                    LetEveryoneRead(directory, isDirectory: true);
                }

                foreach (var path in new[] { ScriptsLockPath, DrainLockPath })
                {
                    using (new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                    {
                    }

                    LetEveryoneRead(path, isDirectory: false);
                }

                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem = e.Message;
                return false;
            }
        }

        /// <summary>
        /// On Linux and macOS, .NET locks files with flock, which can be turned off, and which some file systems don't support.
        /// Without it every lock would succeed, and a drain would never wait for anything.
        /// </summary>
        bool LocksWork()
        {
            if (locksWork != null)
            {
                return locksWork.Value;
            }

            if (PlatformDetection.IsRunningOnWindows)
            {
                locksWork = true;
                return true;
            }

            using var shared = TryLock(ScriptsLockPath, FileShare.Read, out var unavailable);
            if (shared == null)
            {
                // Something else holds the lock, so locks work, unless we couldn't open the file at all. Check again next time.
                return !unavailable;
            }

            using var exclusive = TryLock(ScriptsLockPath, FileShare.None, out _);
            locksWork = exclusive == null;
            return locksWork.Value;
        }

        void LogProblemOnce(string problem)
        {
            if (loggedProblem == problem)
            {
                return;
            }

            loggedProblem = problem;
            log.Warn($"{problem} This Tentacle can't coordinate upgrades with the other Tentacle instances on this host. If one of them is upgraded, scripts on the others may be stopped part way through.");
        }

        /// <returns>Null when the file is locked by another process, or <paramref name="unavailable"/> when it can't be opened at all.</returns>
        static FileStream? TryLock(string path, FileShare share, out bool unavailable)
        {
            unavailable = false;
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, share);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            {
                unavailable = true;
                return null;
            }
            catch (IOException)
            {
                return null;
            }
        }

        HostUpgradeRecord? TryReadRecord()
        {
            try
            {
                if (!File.Exists(DrainRecordPath))
                {
                    return null;
                }

                // Share everything, so the upgrading instance can replace the file while we read it
                using var stream = new FileStream(DrainRecordPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return JsonConvert.DeserializeObject<HostUpgradeRecord>(reader.ReadToEnd());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }

        void TryWriteRecord(HostUpgradeRecord record)
        {
            // Write to a temporary file first, then swap it in, so readers never see a half written file
            var temporaryPath = $"{DrainRecordPath}.{Process.GetCurrentProcess().Id}.tmp";
            for (var attempt = 1; attempt <= RecordWriteAttempts; attempt++)
            {
                try
                {
                    File.WriteAllText(temporaryPath, JsonConvert.SerializeObject(record, Formatting.Indented), Encoding.UTF8);
                    LetEveryoneRead(temporaryPath, isDirectory: false);
                    if (File.Exists(DrainRecordPath))
                    {
                        File.Replace(temporaryPath, DrainRecordPath, null);
                    }
                    else
                    {
                        File.Move(temporaryPath, DrainRecordPath);
                    }

                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (attempt == RecordWriteAttempts)
                    {
                        log.Warn(e, $"Couldn't write {DrainRecordPath}. The other Tentacle instances on this host may not know how the upgrade is going.");
                        return;
                    }

                    Thread.Sleep(RecordWriteRetryDelay);
                }
            }
        }

        /// <summary>
        /// Instances that run as other accounts need to read the files. On Windows they inherit that from the folder.
        /// </summary>
        static void LetEveryoneRead(string path, bool isDirectory)
        {
#if NET
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
            if (isDirectory)
            {
                mode |= UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            }

            File.SetUnixFileMode(path, mode);
#endif
        }

        string SafeInstanceName()
        {
            try
            {
                return instanceName();
            }
            catch (Exception)
            {
                return "Tentacle";
            }
        }

        class ScriptPass : IDisposable
        {
            readonly HostUpgradeLock hostLock;
            int disposed;

            public ScriptPass(HostUpgradeLock hostLock)
            {
                this.hostLock = hostLock;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref disposed, 1) == 0)
                {
                    hostLock.RemoveScript();
                }
            }
        }

        class Drain : IHostUpgradeDrain
        {
            readonly HostUpgradeLock hostLock;

            public Drain(HostUpgradeLock hostLock, FileStream drainLock, HostUpgradeRecord record)
            {
                this.hostLock = hostLock;
                DrainLock = drainLock;
                Record = record;
            }

            public FileStream DrainLock { get; }
            public HostUpgradeRecord Record { get; }

            public bool OtherInstancesHaveNoRunningScripts() => hostLock.OtherInstancesHaveNoRunningScripts();

            public void Drained(TimeSpan holdAfterDrain) => hostLock.Drained(this, holdAfterDrain);

            public void Release() => hostLock.Release(this);
        }
    }

    public enum HostUpgradeState
    {
        /// <summary>
        /// Waiting for scripts to finish. Only means anything while the upgrading instance holds the drain lock.
        /// </summary>
        Draining,

        /// <summary>
        /// Every instance drained, and the upgrade is restarting them.
        /// Instances keep holding new scripts back until they restart, or until the hold ends.
        /// </summary>
        Upgrading,

        Released
    }

    public class HostUpgradeRecord
    {
        public string DrainId { get; set; } = "";

        public string InstanceName { get; set; } = "";

        public string TaskId { get; set; } = "";

        public HostUpgradeState State { get; set; }

        public DateTimeOffset? HoldUntilUtc { get; set; }
    }
}
