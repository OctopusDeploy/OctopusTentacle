using FluentAssertions;
using FluentAssertions.Execution;
using Octopus.Tentacle.Client.Scripts.Models;
using Octopus.Tentacle.Client.Scripts.Models.Builders;
using Octopus.Tentacle.CommonTestUtils;
using Octopus.Tentacle.CommonTestUtils.Diagnostics;
using Octopus.Tentacle.Contracts;
using Octopus.Tentacle.Contracts.ClientServices;
using Octopus.Tentacle.Kubernetes.Tests.Integration.Util;
using Octopus.Tentacle.Tests.Integration.Common.Builders.Decorators;
using Octopus.Tentacle.Tests.Integration.Common.Builders.Decorators.Proxies;

namespace Octopus.Tentacle.Kubernetes.Tests.Integration.KubernetesAgent;

public class KubernetesScriptServiceV1WithNfsIntegrationTests: KubernetesAgentIntegrationTest
{
    protected override bool EnableNfsStorage => true;
    
    IRecordedMethodUsages? recordedMethodUsages;
    IRecordedMethodUsages RecordedMethodUsages => recordedMethodUsages ?? throw new InvalidOperationException("Expected recordedMethodUsages to be set");

    protected override void ConfigureTentacleServiceDecoratorBuilder(TentacleServiceDecoratorBuilder builder)
    {
        builder.RecordMethodUsages<IAsyncClientKubernetesScriptServiceV1>(out var recordedUsages);

        recordedMethodUsages = recordedUsages;
    }
    
    
    [Test]
    public async Task NfsPodIsTerminatedDuringNormalScriptExecution_ScriptFails()
    {
        // Arrange
        var logs = new List<ProcessOutput>();
        var scriptCompleted = false;
        var semaphoreSlim = new SemaphoreSlim(0, 1);

        var command = new ExecuteKubernetesScriptCommandBuilder(LoggingUtils.CurrentTestHash())
            .WithScriptBody(script => script
                .Print("Hello World")
                .Sleep(TimeSpan.FromSeconds(1))
                .Print("waitingtobestopped")
                .Sleep(TimeSpan.FromSeconds(100)))
            .Build();

        //act
        var scriptTask = Task.Run(async () => await TentacleClient.ExecuteScript(command, StatusReceived, ScriptCompleted, new InMemoryLog(), CancellationToken));

        //wait for the script to be started, then waiting
        await semaphoreSlim.WaitAsync(CancellationToken);

        Logger?.Information("Deleting NFS pod");
        await KubeCtl.ExecuteNamespacedCommand("delete pods -l app.kubernetes.io/name=octopus-agent-nfs");

        var result = await scriptTask;

        //Assert
        logs.Should().Contain(po => po.Source == ProcessOutputSource.StdOut && po.Text == "Hello World");
        logs.Should().Contain(po => po.Source == ProcessOutputSource.StdOut && po.Text == "waitingtobestopped");

        scriptCompleted.Should().BeTrue();
        result.ExitCode.Should().NotBe(0); // The error exit code seems to change and I can't work out why, so just testing that it's not success
        result.State.Should().Be(ProcessState.Complete);

        return;

        void StatusReceived(ScriptExecutionStatus status)
        {
            if (status.Logs.Any(l => l.Text == "waitingtobestopped"))
            {
                semaphoreSlim.Release();
            }

            logs.AddRange(status.Logs);
        }

        Task ScriptCompleted(CancellationToken ct)
        {
            scriptCompleted = true;
            return Task.CompletedTask;
        }
    }

    [Test]
    public async Task NfsPodIsTerminatedDuringRawScriptExecution_ShouldRestartAndPickUpPodStatus()
    {
        // Arrange
        var logs = new List<ProcessOutput>();
        var scriptCompleted = false;
        const int count = 100;
        var semaphoreSlim = new SemaphoreSlim(0, 1);

        var command = new ExecuteKubernetesScriptCommandBuilder(LoggingUtils.CurrentTestHash())
            .WithScriptBody(script => script
                .Print("Hello World")
                .Sleep(TimeSpan.FromSeconds(1))
                .Print("waitingtobestopped")
                .PrintNTimesWithDelay(i => $"Count: {i}", count, TimeSpan.FromSeconds(1)))
            .IsRawScript()
            .Build();

        //act
        var scriptTask = Task.Run(async () => await TentacleClient.ExecuteScript(command, StatusReceived, ScriptCompleted, new InMemoryLog(), CancellationToken));

        //wait for the script to be started, then waiting
        await semaphoreSlim.WaitAsync(CancellationToken);

        Logger?.Information("Deleting NFS pod");
        var deleteResult = await KubeCtl.ExecuteNamespacedCommand("delete pods -l app.kubernetes.io/name=octopus-agent-nfs");
        deleteResult.ExitCode.Should().Be(0);

        var result = await scriptTask;

        //Assert
        logs.Should().Contain(po => po.Source == ProcessOutputSource.StdOut && po.Text == "Hello World");
        logs.Should().Contain(po => po.Source == ProcessOutputSource.StdOut && po.Text == "waitingtobestopped");

        //verify that we are getting all the logs and that the tentacle has been killed
        using (var scope = new AssertionScope())
        {
            scope.FormattingOptions.MaxLines = 200;
            for (var i = 1; i < count; i++)
            {
                var testString = $"Count: {i}";
                logs.Should().Contain(po => po.Source == ProcessOutputSource.StdOut && po.Text == testString, because: $"the logs should contain all script output. Missing '{testString}'");
            }
        }

        scriptCompleted.Should().BeTrue();
        result.ExitCode.Should().Be(0);
        result.State.Should().Be(ProcessState.Complete);

        return;

        void StatusReceived(ScriptExecutionStatus status)
        {
            if (status.Logs.Any(l => l.Text == "waitingtobestopped"))
            {
                semaphoreSlim.Release();
            }

            logs.AddRange(status.Logs);
        }

        Task ScriptCompleted(CancellationToken ct)
        {
            scriptCompleted = true;
            return Task.CompletedTask;
        }
    }
}