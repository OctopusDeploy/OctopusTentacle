using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Octopus.Tentacle.Client;
using Octopus.Tentacle.Client.Scripts.Models;
using Octopus.Tentacle.Client.Upgrade;
using Octopus.Tentacle.CommonTestUtils;
using Octopus.Tentacle.Contracts;
using Octopus.Tentacle.Contracts.Logging;
using Octopus.Tentacle.Core.Util;
using Octopus.Tentacle.Tests.Integration.Support;
using Octopus.Tentacle.Tests.Integration.Support.ExtensionMethods;
using Octopus.Tentacle.Tests.Integration.Util;
using Octopus.Tentacle.Tests.Integration.Util.Builders;
using Serilog;

namespace Octopus.Tentacle.Tests.Integration.UpgradeDrain
{
    static class UpgradeDrainTestSupport
    {
        public static readonly TimeSpan LongTime = TimeSpan.FromMinutes(10);
        static readonly TimeSpan ScriptStartTimeout = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Polls quickly, so tests don't wait on the default backoff.
        /// </summary>
        public static ClientAndTentacleBuilder WithQuickPolling(this ClientAndTentacleBuilder builder)
            => builder.WithScriptObserverBackoffStrategy(new FuncScriptObserverBackoffStrategy(_ => TimeSpan.FromMilliseconds(250)));

        /// <summary>
        /// Gives the Tentacle the same machine configuration directory as the other Tentacles using it, as if they were installed on the same host.
        /// </summary>
        public static ClientAndTentacleBuilder OnSharedHost(this ClientAndTentacleBuilder builder, TemporaryDirectory machineConfigurationHomeDirectory)
            => builder
                .UseDefaultMachineConfigurationHomeDirectory()
                .WithTentacle(t => t.WithEnvironmentVariable(EnvironmentVariables.TentacleMachineConfigurationHomeDirectory, machineConfigurationHomeDirectory.DirectoryPath));

        public static Task<(UpgradeDrainResult Result, RecordingTaskLog Log)> Drain(this ClientAndTentacle clientAndTentacle,
            string taskId,
            TimeSpan drainTimeout,
            TimeSpan holdAfterDrain,
            CancellationToken cancellationToken)
            => clientAndTentacle.Drain(taskId, drainTimeout, holdAfterDrain, new RecordingTaskLog(), cancellationToken);

        public static async Task<(UpgradeDrainResult Result, RecordingTaskLog Log)> Drain(this ClientAndTentacle clientAndTentacle,
            string taskId,
            TimeSpan drainTimeout,
            TimeSpan holdAfterDrain,
            RecordingTaskLog log,
            CancellationToken cancellationToken)
        {
            var result = await clientAndTentacle.TentacleClient.DrainBeforeUpgrade(taskId, drainTimeout, holdAfterDrain, TestLog().Chain(log), cancellationToken);
            return (result, log);
        }

        public static Task Release(this ClientAndTentacle clientAndTentacle, string taskId, CancellationToken cancellationToken)
            => clientAndTentacle.TentacleClient.ReleaseUpgradeDrain(taskId, TestLog(), cancellationToken);

        /// <summary>
        /// Runs a script that keeps running until <see cref="ScriptOnTentacle.Finish"/> is called.
        /// </summary>
        public static ScriptOnTentacle StartLongRunningScript(this ClientAndTentacle clientAndTentacle, string taskId, CancellationToken cancellationToken)
            => ScriptOnTentacle.Start(clientAndTentacle, taskId, keepRunning: true, arguments: null, mutexTimeout: null, cancellationToken);

        public static ScriptOnTentacle StartScript(this ClientAndTentacle clientAndTentacle, string taskId, CancellationToken cancellationToken)
            => ScriptOnTentacle.Start(clientAndTentacle, taskId, keepRunning: false, arguments: null, mutexTimeout: null, cancellationToken);

        public static ScriptOnTentacle StartScript(this ClientAndTentacle clientAndTentacle, string taskId, string[] arguments, CancellationToken cancellationToken)
            => ScriptOnTentacle.Start(clientAndTentacle, taskId, keepRunning: false, arguments, mutexTimeout: null, cancellationToken);

        public static ScriptOnTentacle StartScript(this ClientAndTentacle clientAndTentacle, string taskId, TimeSpan mutexTimeout, CancellationToken cancellationToken)
            => ScriptOnTentacle.Start(clientAndTentacle, taskId, keepRunning: false, arguments: null, mutexTimeout, cancellationToken);

        public static async Task WaitUntil(Func<bool> condition, string because, CancellationToken cancellationToken)
            => await Wait.For(condition, ScriptStartTimeout, () => throw new TimeoutException($"Timed out waiting until {because}"), cancellationToken);

        static ITentacleClientTaskLog TestLog() => new SerilogLoggerBuilder().Build().ForContext<TentacleClient>().ToITentacleTaskLog();
    }

    class ScriptOnTentacle
    {
        readonly string startedFile;
        readonly string finishFile;

        ScriptOnTentacle(string startedFile, string finishFile, Task<(ScriptExecutionResult ScriptExecutionResult, System.Collections.Generic.List<ProcessOutput> ProcessOutput)> execution)
        {
            this.startedFile = startedFile;
            this.finishFile = finishFile;
            Execution = execution;
        }

        public Task<(ScriptExecutionResult ScriptExecutionResult, System.Collections.Generic.List<ProcessOutput> ProcessOutput)> Execution { get; }

        public bool HasStarted => File.Exists(startedFile);

        public static ScriptOnTentacle Start(ClientAndTentacle clientAndTentacle, string taskId, bool keepRunning, string[]? arguments, TimeSpan? mutexTimeout, CancellationToken cancellationToken)
        {
            var name = Guid.NewGuid().ToString("N");
            var startedFile = Path.Combine(clientAndTentacle.TemporaryDirectory.DirectoryPath, $"{name}.started");
            var finishFile = Path.Combine(clientAndTentacle.TemporaryDirectory.DirectoryPath, $"{name}.finish");

            var script = new ScriptBuilder().CreateFile(startedFile);
            if (keepRunning)
            {
                script = script.WaitForFileToExist(finishFile);
            }

            if (arguments is { Length: > 0 })
            {
                script = script.PrintArguments();
            }

            var builder = new TestExecuteShellScriptCommandBuilder(taskId)
                .SetScriptBody(script)
                .WithArguments(arguments);

            if (mutexTimeout != null)
            {
                builder = builder.WithIsolationMutexTimeout(mutexTimeout.Value);
            }

            var command = builder.Build();

            var execution = Task.Run(async () => await clientAndTentacle.TentacleClient.ExecuteScript(command, cancellationToken), cancellationToken);
            return new ScriptOnTentacle(startedFile, finishFile, execution);
        }

        public async Task WaitUntilStarted(string because, CancellationToken cancellationToken)
            => await UpgradeDrainTestSupport.WaitUntil(() => HasStarted, because, cancellationToken);

        /// <summary>
        /// Gives a script that is being held back time to start, if it was going to, then checks it hasn't.
        /// </summary>
        public async Task ShouldStillBeHeldBack(string because)
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            HasStarted.Should().BeFalse(because);
        }

        public void Finish() => File.WriteAllText(finishFile, "");

        public async Task<string> Output()
        {
            var (_, output) = await Execution;
            return string.Join(Environment.NewLine, output.Select(o => o.Text));
        }

        public async Task ShouldSucceed()
        {
            var (result, _) = await Execution;
            result.ExitCode.Should().Be(0);
        }

        public async Task ShouldTimeOut()
        {
            var (result, _) = await Execution;
            result.ExitCode.Should().Be(ScriptExitCodes.TimeoutExitCode);
        }
    }

    class RecordingTaskLog : ITentacleClientTaskLog
    {
        readonly ConcurrentQueue<string> messages = new();

        public string[] Messages => messages.ToArray();

        public bool Contains(string text) => messages.Any(m => m.Contains(text));

        public void Info(string message) => messages.Enqueue(message);
        public void Verbose(string message) => messages.Enqueue(message);
        public void Verbose(Exception exception) => messages.Enqueue(exception.Message);
        public void Warn(string message) => messages.Enqueue(message);
        public void Warn(Exception exception, string message) => messages.Enqueue(message);
    }
}
