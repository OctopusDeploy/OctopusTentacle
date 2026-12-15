using System;
using System.Diagnostics;
using NUnit.Framework;

namespace Octopus.Tentacle.Tests.Integration.Support
{
    // NUnit 5 fails any test with a TimeoutAttribute on .NET, because it can't abort the test thread there.
    // CancelAfterAttribute cancels TestContext.CurrentContext.CancellationToken instead, which IntegrationTest
    // links into its own CancellationToken. Tests only stop if they observe that token.
    public class IntegrationTestTimeout : CancelAfterAttribute
    {
        public IntegrationTestTimeout(int timeoutInSeconds) : base((int)TimeSpan.FromSeconds(timeoutInSeconds).TotalMilliseconds)
        {
        }

        public IntegrationTestTimeout() : base(TestTimeoutInMilliseconds())
        {
        }

        public static int TestTimeoutInMilliseconds()
        {
            if (Debugger.IsAttached)
            {
                return (int)TimeSpan.FromHours(1).TotalMilliseconds;
            }

            return (int)TimeSpan.FromMinutes(2).TotalMilliseconds;
        }
    }
}