using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Octopus.Tentacle.Contracts;
using Octopus.Tentacle.Contracts.ScriptServiceV2;
using Octopus.Tentacle.Core.Diagnostics;
using Octopus.Tentacle.Core.Maintenance;
using Octopus.Tentacle.Core.Services.Scripts.Locking;
using Octopus.Tentacle.Core.Services.Scripts.PowerShellStartup;
using Octopus.Tentacle.Core.Services.Scripts.Shell;
using Octopus.Tentacle.Core.Services.Scripts.StateStore;
using Octopus.Tentacle.Scripts;
using Octopus.Tentacle.Services.Scripts;
using Octopus.Tentacle.Util;

namespace Octopus.Tentacle.Core.Services.Scripts
{
    [Service(typeof(IScriptServiceV2))]
    public class ScriptServiceV2 : IAsyncScriptServiceV2, IRunningScriptReporter
    {
        readonly IShell shell;
        readonly IScriptWorkspaceFactory workspaceFactory;
        readonly IScriptStateStoreFactory scriptStateStoreFactory;
        readonly ISystemLog log;
        readonly TentacleUpgradeGate upgradeGate;
        readonly ScriptIsolationMutex scriptIsolationMutex;
        readonly ConcurrentDictionary<ScriptTicket, RunningScriptWrapper> runningScripts = new();
        readonly IReadOnlyDictionary<string, string> environmentVariables;
        readonly TimeSpan powerShellStartupTimeout;

        public ScriptServiceV2(
            IShell shell,
            IScriptWorkspaceFactory workspaceFactory,
            IScriptStateStoreFactory scriptStateStoreFactory,
            TentacleUpgradeGate upgradeGate,
            ScriptIsolationMutex scriptIsolationMutex,
            ISystemLog log, 
            IReadOnlyDictionary<string, string> environmentVariables,
            TimeSpan powerShellStartupTimeout)
        {
            this.shell = shell;
            this.workspaceFactory = workspaceFactory;
            this.scriptStateStoreFactory = scriptStateStoreFactory;
            this.log = log;
            this.environmentVariables = environmentVariables;
            this.powerShellStartupTimeout = powerShellStartupTimeout;
            this.upgradeGate = upgradeGate;
            this.scriptIsolationMutex = scriptIsolationMutex;
        }

        public ScriptServiceV2(
            IShell shell,
            IScriptWorkspaceFactory workspaceFactory,
            IScriptStateStoreFactory scriptStateStoreFactory,
            TentacleUpgradeGate upgradeGate,
            ScriptIsolationMutex scriptIsolationMutex,
            ISystemLog log) : this(shell, workspaceFactory, scriptStateStoreFactory, upgradeGate, scriptIsolationMutex, log, new Dictionary<string, string>(), PowerShellStartupDetection.PowerShellStartupTimeout)
        {
        }

        public async Task<ScriptStatusResponseV2> StartScriptAsync(StartScriptCommandV2 command, CancellationToken cancellationToken)
        {
            var runningScript = runningScripts.GetOrAdd(
                command.ScriptTicket,
                _ =>
                {
                    var workspace = workspaceFactory.GetWorkspace(command.ScriptTicket, WorkspaceReadinessCheck.Perform);
                    var scriptState = scriptStateStoreFactory.Create(workspace);
                    return new RunningScriptWrapper(scriptState);
                });

            using (runningScript.StartScriptMutex.Lock())
            {
                var stateExists = runningScript.ScriptStateStore.Exists();

                // If the script has already started then it is running or has already run, and we should not run it again
                if (stateExists && (runningScript.ScriptStateStore.Load().HasStarted() || runningScript.Process != null))
                {
                    return GetResponse(command.ScriptTicket, 0, runningScript.Process);
                }

                // A script that was accepted but never started, before the Tentacle restarted, is prepared again from this request.
                // Its arguments and isolation settings are only ever held in memory, because the arguments can carry sensitive values.
                var workspace = await workspaceFactory.PrepareWorkspace(command.ScriptTicket,
                    command.ScriptBody,
                    command.Scripts,
                    command.Isolation,
                    command.ScriptIsolationMutexTimeout,
                    command.IsolationMutexName,
                    command.Arguments,
                    command.Files,
                    CancellationToken.None);

                if (!stateExists)
                {
                    runningScript.ScriptStateStore.Create();
                }

                var process = LaunchShell(command.ScriptTicket,
                    command.TaskId,
                    workspace,
                    runningScript.ScriptStateStore,
                    runningScript.CancellationToken);

                runningScript.Process = process;

                if (command.DurationToWaitForScriptToFinish != null)
                {
                    var waited = Stopwatch.StartNew();
                    while (process.State != ProcessState.Complete && waited.Elapsed < command.DurationToWaitForScriptToFinish.Value)
                    {
                        Thread.Sleep(TimeSpan.FromMilliseconds(10));
                    }
                }

                return GetResponse(command.ScriptTicket, 0, runningScript.Process);
            }
        }

        public async Task<ScriptStatusResponseV2> GetStatusAsync(ScriptStatusRequestV2 request, CancellationToken cancellationToken)
        {
            await Task.CompletedTask;

            runningScripts.TryGetValue(request.Ticket, out var runningScript);
            return GetResponse(request.Ticket, request.LastLogSequence, runningScript?.Process);
        }

        public async Task<ScriptStatusResponseV2> CancelScriptAsync(CancelScriptCommandV2 command, CancellationToken cancellationToken)
        {
            await Task.CompletedTask;

            if (runningScripts.TryGetValue(command.Ticket, out var runningScript))
            {
                runningScript.Cancel();
            }

            return GetResponse(command.Ticket, command.LastLogSequence, runningScript?.Process);
        }

        public async Task CompleteScriptAsync(CompleteScriptCommandV2 command, CancellationToken cancellationToken)
        {
            await Task.CompletedTask;

            if (runningScripts.TryRemove(command.Ticket, out var runningScript))
            {
                runningScript.Dispose();
            }

            var workspace = workspaceFactory.GetWorkspace(command.Ticket, WorkspaceReadinessCheck.Skip);
            await workspace.Delete(cancellationToken);
        }

        RunningScript LaunchShell(ScriptTicket ticket, string serverTaskId, IScriptWorkspace workspace, IScriptStateStore stateStore, CancellationToken cancellationToken)
        {
            var runningScript = new RunningScript(shell, workspace, stateStore, workspace.CreateLog(), serverTaskId, upgradeGate, scriptIsolationMutex, cancellationToken, environmentVariables, powerShellStartupTimeout, log);
            _ = Task.Run(async () => await runningScript.Execute());
            return runningScript;
        }

        ScriptStatusResponseV2 GetResponse(ScriptTicket ticket, long lastLogSequence, RunningScript? runningScript)
        {
            var workspace = workspaceFactory.GetWorkspace(ticket, WorkspaceReadinessCheck.Skip);
            var (state, exitCode) = GetStateAndExitCode(workspace, runningScript);

            // Logs are flushed before the state is recorded, so read them after the state to avoid returning Complete with a partial log
            var scriptLog = runningScript?.ScriptLog ?? workspace.CreateLog();
            var logs = scriptLog.GetOutput(lastLogSequence, out var next);

            return new ScriptStatusResponseV2(ticket, state, exitCode, logs, next);
        }

        (ProcessState State, int ExitCode) GetStateAndExitCode(IScriptWorkspace workspace, RunningScript? runningScript)
        {
            if (runningScript != null)
            {
                return (runningScript.State, runningScript.ExitCode);
            }

            // If we don't have a RunningProcess we check the ScriptStateStore to see if we have persisted a script result
            var scriptStateStore = scriptStateStoreFactory.Create(workspace);
            if (scriptStateStore.Exists())
            {
                var scriptState = scriptStateStore.Load();

                // The Tentacle restarted before this script started, so it never ran.
                // Don't record a result: the client can send the script again, and it then starts as normal.
                if (!scriptState.HasStarted())
                {
                    return (ProcessState.Complete, ScriptExitCodes.TentacleRestartedBeforeScriptStartedExitCode);
                }

                if (!scriptState.HasCompleted())
                {
                    scriptState.Complete(ScriptExitCodes.UnknownResultExitCode, false);
                    scriptStateStore.Save(scriptState);
                }

                return (scriptState.State, scriptState.ExitCode ?? ScriptExitCodes.UnknownResultExitCode);
            }

            return (ProcessState.Complete, ScriptExitCodes.UnknownScriptExitCode);
        }

        public bool IsRunningScript(ScriptTicket ticket)
        {
            if (runningScripts.TryGetValue(ticket, out var script))
            {
                if (script.Process?.State != ProcessState.Complete)
                {
                    return true;
                }
            }

            return false;
        }

        class RunningScriptWrapper : IDisposable
        {
            readonly CancellationTokenSource cancellationTokenSource = new ();

            public RunningScriptWrapper(ScriptStateStore scriptStateStore)
            {
                ScriptStateStore = scriptStateStore;

                CancellationToken = cancellationTokenSource.Token;
            }

            public RunningScript? Process { get; set; }
            public ScriptStateStore ScriptStateStore { get; }
            public SemaphoreSlim StartScriptMutex { get; } = new(1, 1);

            public CancellationToken CancellationToken { get; }

            public void Cancel()
            {
                cancellationTokenSource.Cancel();
            }

            public void Dispose()
            {
                cancellationTokenSource.Dispose();
            }
        }
    }
}
