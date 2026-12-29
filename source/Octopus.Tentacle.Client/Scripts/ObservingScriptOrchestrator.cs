using System;
using System.Threading;
using System.Threading.Tasks;
using Octopus.Tentacle.Client.Scripts.Models;
using Octopus.Tentacle.Contracts;
using Octopus.Tentacle.Contracts.Logging;
using Octopus.Tentacle.Contracts.Observability;

namespace Octopus.Tentacle.Client.Scripts
{
    sealed class ObservingScriptOrchestrator
    {
        readonly IScriptObserverBackoffStrategy scriptObserverBackOffStrategy;
        readonly OnScriptStatusResponseReceived onScriptStatusResponseReceived;
        readonly OnScriptCompleted onScriptCompleted;
        readonly IScriptExecutor scriptExecutor;
        readonly ITentacleClientObserver tentacleClientObserver;

        public ObservingScriptOrchestrator(
            IScriptObserverBackoffStrategy scriptObserverBackOffStrategy,
            OnScriptStatusResponseReceived onScriptStatusResponseReceived,
            OnScriptCompleted onScriptCompleted,
            IScriptExecutor scriptExecutor,
            ITentacleClientObserver tentacleClientObserver)
        {
            this.scriptExecutor = scriptExecutor;
            this.tentacleClientObserver = tentacleClientObserver;
            this.scriptObserverBackOffStrategy = scriptObserverBackOffStrategy;
            this.onScriptStatusResponseReceived = onScriptStatusResponseReceived;
            this.onScriptCompleted = onScriptCompleted;
        }

        public async Task<ScriptExecutionResult> ExecuteScript(ExecuteScriptCommand command,
            TimeSpan? scriptCancellationTimeoutBeforeAbandoning,
            ITentacleClientTaskLog logger,
            CancellationToken scriptExecutionCancellationToken)
        {
            var startScriptIsBeingReAttempted = StartScriptIsBeingReAttempted.FirstAttempt; // This is not re-entrant so this should be true.
            var timesSentAgain = 0;
            ScriptStatus scriptStatus;
            while (true)
            {
                var startScriptResult = await scriptExecutor.StartScript(command,
                    startScriptIsBeingReAttempted,
                    scriptExecutionCancellationToken).ConfigureAwait(false);

                scriptStatus = await ObserveUntilCompleteThenFinish(
                    startScriptResult,
                    scriptCancellationTimeoutBeforeAbandoning,
                    command.TaskId,
                    command.IsolationConfiguration.IsolationLevel,
                    command.IsolationConfiguration.MutexName,
                    logger,
                    scriptExecutionCancellationToken).ConfigureAwait(false);

                if (!TentacleRestartedBeforeTheScriptStarted(scriptStatus)
                    || scriptExecutionCancellationToken.IsCancellationRequested
                    || timesSentAgain >= MaximumTimesToSendAScriptAgain)
                {
                    break;
                }

                // The Tentacle doesn't keep the script's arguments, so send the whole script again
                timesSentAgain++;
                startScriptIsBeingReAttempted = StartScriptIsBeingReAttempted.PossiblyBeingReAttempted;
                logger.Info("The Tentacle restarted before this script started. Sending the script to the Tentacle again.");
            }

            if (scriptExecutionCancellationToken.IsCancellationRequested)
            {
                // Throw an error so the caller knows that execution of the script was cancelled
                throw new OperationCanceledException("Script execution was cancelled");
            }

            return new ScriptExecutionResult(scriptStatus.State, scriptStatus.ExitCode);
        }

        async Task<ScriptStatus> ObserveUntilCompleteThenFinish(ScriptOperationExecutionResult startScriptResult,
            TimeSpan? scriptCancellationTimeoutBeforeAbandoning,
            string taskId,
            ScriptIsolationLevel isolationLevel,
            string mutexName,
            ITentacleClientTaskLog logger,
            CancellationToken scriptExecutionCancellationToken)
        {
            using var activity = TentacleClient.ActivitySource.StartActivity($"{nameof(ObservingScriptOrchestrator)}.{nameof(ObserveUntilCompleteThenFinish)}");
            activity?.AddTag("octopus.tentacle.script.status.state", startScriptResult.ScriptStatus.State);
            activity?.AddTag("octopus.tentacle.script.status.exit_code", startScriptResult.ScriptStatus.ExitCode);
            
            OnScriptStatusResponseReceived(startScriptResult.ScriptStatus);

            var observingUntilCompleteResult =  await ObserveUntilComplete(
                startScriptResult,
                logger,
                scriptCancellationTimeoutBeforeAbandoning,
                taskId,
                isolationLevel,
                mutexName,
                scriptExecutionCancellationToken).ConfigureAwait(false);

            if(observingUntilCompleteResult.ScriptStatus.State != ProcessState.Complete) return observingUntilCompleteResult.ScriptStatus;

            // The script never ran, so keep its workspace for the script to be sent again
            if (TentacleRestartedBeforeTheScriptStarted(observingUntilCompleteResult.ScriptStatus)) return observingUntilCompleteResult.ScriptStatus;
            
            await onScriptCompleted(scriptExecutionCancellationToken).ConfigureAwait(false);
            
            var completeScriptResponse = await scriptExecutor.CompleteScript(observingUntilCompleteResult.ContextForNextCommand, scriptExecutionCancellationToken).ConfigureAwait(false);

            // V1 can return a result when completing. But other versions do not.
            // The behaviour we are maintaining is that the result to use for V1 is that of "complete"
            // but the result to use for other versions is the last observing result.
            if (completeScriptResponse is not null)
            {
                // Because V1 can actually return a result, we need to handle the response received as well (so the output appears in Octopus Server)
                OnScriptStatusResponseReceived(completeScriptResponse);
                return completeScriptResponse;
            }
            
            return observingUntilCompleteResult.ScriptStatus;
        }

        async Task<ScriptOperationExecutionResult> ObserveUntilComplete(
            ScriptOperationExecutionResult startScriptResult,
            ITentacleClientTaskLog logger,
            TimeSpan? scriptCancellationTimeoutBeforeAbandoning,
            string taskId,
            ScriptIsolationLevel isolationLevel,
            string mutexName,
            CancellationToken scriptExecutionCancellationToken)
        {
            var iteration = 0;
            var cancellationIteration = 0;
            var lastResult = startScriptResult;

            DateTime? firstCancellationAttemptCompletedTime = null;

            while (lastResult.ScriptStatus.State != ProcessState.Complete)
            {
                if (scriptExecutionCancellationToken.IsCancellationRequested)
                {
                    lastResult = await scriptExecutor.CancelScript(lastResult.ContextForNextCommand).ConfigureAwait(false);
                    if(firstCancellationAttemptCompletedTime == null) firstCancellationAttemptCompletedTime = DateTime.UtcNow;
                }
                else
                {
                    try
                    {
                        lastResult = await scriptExecutor.GetStatus(lastResult.ContextForNextCommand, scriptExecutionCancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        if (scriptExecutionCancellationToken.IsCancellationRequested)
                        {
                            continue; // Enter cancellation mode.
                        }
                        
                        // Before giving up, send out an attempt to cancel the inflight script.
                        // This can work around issues where the RPC retry duration is less than the timeout durations in halibut.
                        // In cases of short network issues, this means we  have a chance of canceling the in flight script.
                        var _ = Task.Run(() =>
                        {
                            try
                            {
                                scriptExecutor.CancelScript(lastResult.ContextForNextCommand);
                            }
                            catch (Exception)
                            {
                                // ignored
                            }
                        });

                        throw;
                    }
                }

                OnScriptStatusResponseReceived(lastResult.ScriptStatus);

                if (lastResult.ScriptStatus.State == ProcessState.Complete)
                {
                    continue;
                }
                
                if (scriptCancellationTimeoutBeforeAbandoning != null
                    && firstCancellationAttemptCompletedTime != null 
                    && DateTime.UtcNow - firstCancellationAttemptCompletedTime > scriptCancellationTimeoutBeforeAbandoning)
                {
                    logger.Warn("Unable to cancel task, the task may be left running on the Tentacle. Upgrading Tentacle will likely allow Octopus to correctly cancel the task.");
                    tentacleClientObserver.ScriptCancellationTimedOut(new ScriptCancellationTimedOutEvent(
                        startScriptResult.ContextForNextCommand.ScriptTicket,
                        taskId,
                        isolationLevel,
                        mutexName,
                        scriptCancellationTimeoutBeforeAbandoning.Value), logger);
                    break;
                }

                if (scriptExecutionCancellationToken.IsCancellationRequested)
                {
                    // When cancelling we want to back-off between checks to see if the script has cancelled but restart from iteration 0
                    await Task.Delay(scriptObserverBackOffStrategy.GetBackoff(++cancellationIteration), CancellationToken.None)
                        .ConfigureAwait(false);
                }
                else
                {
                    await Task.Delay(scriptObserverBackOffStrategy.GetBackoff(++iteration), scriptExecutionCancellationToken)
                        .SuppressOperationCanceledException()
                        .ConfigureAwait(false);
                }
            }

            return lastResult;
        }

        // A Tentacle that keeps restarting before the script starts is unlikely to stop, so give up after a few tries
        const int MaximumTimesToSendAScriptAgain = 3;

        static bool TentacleRestartedBeforeTheScriptStarted(ScriptStatus scriptStatus)
            => scriptStatus.State == ProcessState.Complete && scriptStatus.ExitCode == ScriptExitCodes.TentacleRestartedBeforeScriptStartedExitCode;

        void OnScriptStatusResponseReceived(ScriptStatus scriptStatus)
        {
            var scriptExecutionStatus = new ScriptExecutionStatus(scriptStatus.Logs);
            onScriptStatusResponseReceived(scriptExecutionStatus);
        }
    }
}