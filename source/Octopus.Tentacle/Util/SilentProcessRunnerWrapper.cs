using System;
using System.Threading;
using System.Threading.Tasks;

namespace Octopus.Tentacle.Util
{
    public class SilentProcessRunnerWrapper : ISilentProcessRunner
    {
        public Task<int> ExecuteCommandAsync(string executable, string arguments, string workingDirectory, Action<string> info, Action<string> error, CancellationToken cancel = default)
        {
            return SilentProcessRunnerExtended.ExecuteCommandAsync(executable, arguments, workingDirectory, info, error, cancel);
        }

        public Task<int> ExecuteCommandAsync(string executable, string arguments, string workingDirectory, Action<string> debug, Action<string> info, Action<string> error, CancellationToken cancel = default)
        {
            return SilentProcessRunner.ExecuteCommandAsync(executable, arguments, workingDirectory, debug, info, error, cancel: cancel);
        }
    }
}