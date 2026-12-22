using System;

namespace Octopus.Tentacle.Contracts
{
    public static class ScriptExitCodes
    {
        public const int RunningExitCode = 0;
        public const int FatalExitCode = -41;
        public const int PowershellInvocationErrorExitCode = -42;
        public const int CanceledExitCode = -43;
        public const int TimeoutExitCode = -44;
        public const int UnknownScriptExitCode = -45;
        public const int UnknownResultExitCode = -46;
        public const int PowerShellNeverStartedExitCode = -47;

        /// <summary>
        /// The Tentacle accepted the script, then restarted before the script started, so the script never ran.
        /// The Tentacle doesn't keep the script's arguments on disk, because they can carry sensitive values.
        /// Send the same start command again to run the script.
        /// </summary>
        public const int TentacleRestartedBeforeScriptStartedExitCode = -48;

        //Kubernetes Agent
        public const int KubernetesScriptPodNotFound = -81;
        
    }
}