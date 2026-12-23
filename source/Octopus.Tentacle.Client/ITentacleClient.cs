using System;
using System.Threading;
using System.Threading.Tasks;
using Halibut;
using Halibut.Diagnostics;
using Octopus.Tentacle.Client.EventDriven;
using Octopus.Tentacle.Client.Scripts;
using Octopus.Tentacle.Client.Scripts.Models;
using Octopus.Tentacle.Client.Upgrade;
using Octopus.Tentacle.Contracts;
using Octopus.Tentacle.Contracts.Logging;

namespace Octopus.Tentacle.Client
{
    public interface ITentacleClient : IDisposable
    {
        Task<UploadResult> UploadFile(string fileName, string path, DataStream package, ITentacleClientTaskLog logger, CancellationToken cancellationToken);
        Task<DataStream?> DownloadFile(string remotePath, ITentacleClientTaskLog logger, CancellationToken cancellationToken);

        /// <summary>
        /// Execute a script on Tentacle in its entirety. 
        /// </summary>
        /// <param name="executeScriptCommand">The execute script command</param>
        /// <param name="onScriptStatusResponseReceived"></param>
        /// <param name="onScriptCompleted">Called when the script has finished executing on Tentacle but before the working directory is cleaned up.
        /// This is called regardless of the outcome of the script. It will also be called if the script execution is cancelled.</param>
        /// <param name="logger">Used to output user orientated log messages</param>
        /// <param name="scriptExecutionCancellationToken">When cancelled, will attempt to stop the execution of the script on Tentacle before returning.</param>
        /// <param name="scriptCancellationTimeoutBeforeAbandoning">If cancellation is requested but cannot be completed within this duration,
        /// script observation is abandoned and the script may be left running on the Tentacle. When this occurs, OnScriptCompleted is NOT
        /// called since the script is NOT completed. The stopwatch is started AFTER the first call to CancelScript.</param>
        /// <returns></returns>
        Task<ScriptExecutionResult> ExecuteScript(
            ExecuteScriptCommand executeScriptCommand,
            OnScriptStatusResponseReceived onScriptStatusResponseReceived,
            OnScriptCompleted onScriptCompleted,
            ITentacleClientTaskLog logger,
            CancellationToken scriptExecutionCancellationToken,
            TimeSpan? scriptCancellationTimeoutBeforeAbandoning = null);

        /// <summary>
        /// Start the script.
        /// </summary>
        /// <returns>The result, which includes the CommandContext for the next command</returns>
        Task<ScriptOperationExecutionResult> StartScript(ExecuteScriptCommand command,
            StartScriptIsBeingReAttempted startScriptIsBeingReAttempted,
            ITentacleClientTaskLog logger,
            CancellationToken scriptExecutionCancellationToken);

        /// <summary>
        /// Get the status.
        /// </summary>
        /// <param name="commandContext">The CommandContext from the previous command</param>
        /// <param name="logger"></param>
        /// <param name="scriptExecutionCancellationToken"></param>
        /// <returns>The result, which includes the CommandContext for the next command</returns>
        Task<ScriptOperationExecutionResult> GetStatus(CommandContext commandContext, ITentacleClientTaskLog logger, CancellationToken scriptExecutionCancellationToken);

        /// <summary>
        /// Cancel the script.
        /// </summary>
        /// <param name="commandContext">The CommandContext from the previous command</param>
        /// <param name="logger"></param>
        /// <returns>The result, which includes the CommandContext for the next command</returns>
        Task<ScriptOperationExecutionResult> CancelScript(CommandContext commandContext, ITentacleClientTaskLog logger);

        /// <summary>
        /// Complete the script.
        /// </summary>
        /// <param name="commandContext">The CommandContext from the previous command</param>
        /// <param name="logger"></param>
        /// <param name="scriptExecutionCancellationToken"></param>
        Task<ScriptStatus?> CompleteScript(CommandContext commandContext, ITentacleClientTaskLog logger, CancellationToken scriptExecutionCancellationToken);

        /// <summary>
        /// Drains the Tentacle before upgrading it. New scripts are held back, then this waits for running scripts to finish,
        /// on this Tentacle and on the other Tentacle instances on its host. Scripts from <paramref name="taskId"/> still run,
        /// so the upgrade itself can run.
        /// </summary>
        /// <param name="taskId">The upgrade task. Its scripts must use the same task ID.</param>
        /// <param name="drainTimeout">How long the Tentacle waits for running scripts to finish. The Tentacle enforces it.</param>
        /// <param name="holdAfterDrain">How long the Tentacle keeps holding new scripts back after draining, if it isn't restarted or released.</param>
        /// <param name="logger">Receives the drain's progress, for the task log.</param>
        /// <param name="cancellationToken">When canceled, the drain is released before this returns.</param>
        /// <returns>
        /// <see cref="UpgradeDrainResult.NotSupported"/> when the Tentacle can't drain.
        /// <see cref="UpgradeDrainResult.AnotherDrainingInProgress"/> when another task is already upgrading the Tentacle. There is nothing to release.
        /// </returns>
        Task<UpgradeDrainResult> DrainBeforeUpgrade(string taskId, TimeSpan drainTimeout, TimeSpan holdAfterDrain, ITentacleClientTaskLog logger, CancellationToken cancellationToken);

        /// <summary>
        /// Lets new scripts start again after <see cref="DrainBeforeUpgrade"/>, such as when the upgrade fails.
        /// </summary>
        Task ReleaseUpgradeDrain(string taskId, ITentacleClientTaskLog logger, CancellationToken cancellationToken);
    }
}