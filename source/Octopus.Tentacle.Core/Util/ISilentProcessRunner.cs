using System;
using System.Threading;
using System.Threading.Tasks;

namespace Octopus.Tentacle.Util
{
    public interface ISilentProcessRunner
    {
        Task<int> ExecuteCommandAsync(
            string executable,
            string arguments,
            string workingDirectory,
            Action<string> info,
            Action<string> error,
            CancellationToken cancel = default);

        Task<int> ExecuteCommandAsync(
            string executable,
            string arguments,
            string workingDirectory,
            Action<string> debug,
            Action<string> info,
            Action<string> error,
            CancellationToken cancel = default);
    }
}
