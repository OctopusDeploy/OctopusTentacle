using System;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Octopus.Tentacle.CommonTestUtils.Builders;
using Octopus.Tentacle.Contracts.ClientServices;
using Octopus.Tentacle.Tests.Integration.Common.Builders.Decorators;
using Octopus.Tentacle.Tests.Integration.Support;
using Octopus.Tentacle.Tests.Integration.Util;
using Octopus.Tentacle.Tests.Integration.Util.Builders;
using Octopus.Tentacle.Tests.Integration.Util.Builders.Decorators;

namespace Octopus.Tentacle.Tests.Integration
{
    [IntegrationTestTimeout]
    public class ClientScriptExecutorObservesScriptObserverBackoffStrategy : IntegrationTest
    {
        [Test]
        [TentacleConfigurations(testCommonVersions: true)]
        public async Task TheScriptObserverBackoffShouldBeRespected(TentacleConfigurationTestCase tentacleConfigurationTestCase)
        {
            var backoff = TimeSpan.FromSeconds(20);

            await using var clientTentacle = await tentacleConfigurationTestCase.CreateBuilder()
                .WithScriptObserverBackoffStrategy(new FuncScriptObserverBackoffStrategy(iters => backoff))
                .WithTentacleServiceDecorator(new TentacleServiceDecoratorBuilder()
                    .RecordMethodUsages(tentacleConfigurationTestCase, out var recordedUsages)
                    .Build())
                .Build(CancellationToken);

            // The script runs for about 10 seconds, so the default backoff (starting at 300ms) would check its status over a dozen times.
            var startScriptCommand = new TestExecuteShellScriptCommandBuilder()
                .SetScriptBody(new ScriptBuilder().PrintNTimesWithDelay("another one", 10, TimeSpan.FromSeconds(1)))
                .Build();

            var duration = Stopwatch.StartNew();
            var (_, logs) = await clientTentacle.TentacleClient.ExecuteScript(startScriptCommand, CancellationToken);
            duration.Stop();

            // The first status check happens straight after the script starts, then one per backoff period.
            // Bound the calls by how long the script actually took, so a slow agent doesn't fail the test.
            var maxGetStatusCalls = 1 + (long)(duration.Elapsed.Ticks / backoff.Ticks);
            if (tentacleConfigurationTestCase.ScriptServiceToTest == TentacleConfigurationTestCases.ScriptServiceV1Type)
            {
                // When using ScriptServiceV1 we check the final status twice on completion
                maxGetStatusCalls++;
            }

            recordedUsages.For(nameof(IAsyncClientScriptServiceV2.GetStatusAsync)).Started
                .Should()
                .BeGreaterThan(0)
                .And
                .BeLessThanOrEqualTo(maxGetStatusCalls);
        }
    }
}
