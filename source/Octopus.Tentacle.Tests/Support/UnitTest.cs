using System;
using System.Threading;
using NUnit.Framework;
using System.Diagnostics;
using Halibut.Util;
using Octopus.Tentacle.CommonTestUtils.Logging;
using Serilog;

namespace Octopus.Tentacle.Tests.Support
{
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public abstract class UnitTest : IDisposable
    {
        
        CancellationTokenSource? cancellationTokenSource;
        public CancellationToken CancellationToken { get; private set; }
        public ILogger Logger { get; private set; } = null!;

        [SetUp]
        public void SetUp()
        {
            Logger = new SerilogLoggerBuilder().Build().ForContext(GetType());
            Logger.Information("Test started");
            
            // We might make use of a TimeoutAttribute, for now just make the CancellationToken available.
            cancellationTokenSource = new CancellationTokenSource(TestTimeout());
            CancellationToken = cancellationTokenSource.Token;
        }
        
        static TimeSpan TestTimeout()
        {
            if (Debugger.IsAttached)
            {
                return TimeSpan.FromHours(1);
            }

            return TimeSpan.FromMinutes(1);
        }
        
        [TearDown]
        public void TearDown()
        {
            Logger.Information("Staring Test Tearing Down");
            Logger.Information("Cancelling CancellationTokenSource");
            cancellationTokenSource?.Cancel();
            Logger.Information("Disposing CancellationTokenSource");
            cancellationTokenSource?.Dispose();
            cancellationTokenSource = null;
            Logger.Information("Finished Test Tearing Down");
        }
        
        public void Dispose()
        {
            Try.CatchingError(() => cancellationTokenSource?.Cancel(), _ => {});
            Try.CatchingError(() => cancellationTokenSource?.Dispose(), _ => {});
        }
    }
}