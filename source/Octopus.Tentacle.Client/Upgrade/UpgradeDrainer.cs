using System;
using System.Threading;
using System.Threading.Tasks;
using Halibut.ServiceModel;
using Octopus.Tentacle.Client.Execution;
using Octopus.Tentacle.Client.Observability;
using Octopus.Tentacle.Client.Scripts;
using Octopus.Tentacle.Client.ServiceHelpers;
using Octopus.Tentacle.Contracts.Capabilities;
using Octopus.Tentacle.Contracts.Logging;
using Octopus.Tentacle.Contracts.Observability;
using Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1;

namespace Octopus.Tentacle.Client.Upgrade
{
    /// <summary>
    /// Asks the Tentacle to drain, then polls until it has drained, the drain times out on the Tentacle, or we are canceled.
    /// The Tentacle enforces the drain timeout, so this keeps polling for as long as it takes.
    /// </summary>
    class UpgradeDrainer
    {
        readonly AllClients allClients;
        readonly RpcCallExecutor rpcCallExecutor;
        readonly TentacleClientOptions clientOptions;
        readonly IScriptObserverBackoffStrategy backoffStrategy;
        readonly ITentacleClientTaskLog logger;
        readonly ClientOperationMetricsBuilder metrics;

        public UpgradeDrainer(AllClients allClients,
            RpcCallExecutor rpcCallExecutor,
            TentacleClientOptions clientOptions,
            IScriptObserverBackoffStrategy backoffStrategy,
            ITentacleClientTaskLog logger,
            ClientOperationMetricsBuilder metrics)
        {
            this.allClients = allClients;
            this.rpcCallExecutor = rpcCallExecutor;
            this.clientOptions = clientOptions;
            this.backoffStrategy = backoffStrategy;
            this.logger = logger;
            this.metrics = metrics;
        }

        public async Task<UpgradeDrainResult> Drain(string taskId, TimeSpan drainTimeout, TimeSpan holdAfterDrain, CancellationToken cancellationToken)
        {
            var capabilities = await Call(RpcCall.Create<ICapabilitiesServiceV2>(nameof(ICapabilitiesServiceV2.GetCapabilities)),
                ct => allClients.CapabilitiesServiceV2.GetCapabilitiesAsync(new HalibutProxyRequestOptions(ct)),
                cancellationToken);

            if (capabilities.SupportedCapabilities?.Contains(nameof(ITentacleUpgradeServiceV1)) != true)
            {
                return UpgradeDrainResult.NotSupported;
            }

            try
            {
                var status = await Call(RpcCall.Create<ITentacleUpgradeServiceV1>(nameof(ITentacleUpgradeServiceV1.StartDrain)),
                    ct => allClients.TentacleUpgradeServiceV1.StartDrainAsync(new StartUpgradeDrainCommandV1(taskId, drainTimeout, holdAfterDrain), new HalibutProxyRequestOptions(ct)),
                    cancellationToken);

                var iteration = 0;
                while (true)
                {
                    WriteLogs(status);
                    switch (status.State)
                    {
                        case UpgradeDrainState.Drained:
                            return UpgradeDrainResult.Drained;
                        case UpgradeDrainState.AnotherDrainingInProgress:
                            return UpgradeDrainResult.AnotherDrainingInProgress;
                        case UpgradeDrainState.NotFound:
                            logger.Warn("The Tentacle no longer has this drain. It may have restarted, or another task has started upgrading it.");
                            return UpgradeDrainResult.NotDrained;
                        case UpgradeDrainState.Draining:
                            break;
                        default:
                            return UpgradeDrainResult.NotDrained;
                    }

                    await Task.Delay(backoffStrategy.GetBackoff(++iteration), cancellationToken).ConfigureAwait(false);

                    var lastLogSequence = status.NextLogSequence;
                    status = await Call(RpcCall.Create<ITentacleUpgradeServiceV1>(nameof(ITentacleUpgradeServiceV1.GetDrainStatus)),
                        ct => allClients.TentacleUpgradeServiceV1.GetDrainStatusAsync(new UpgradeDrainStatusRequestV1(taskId, lastLogSequence), new HalibutProxyRequestOptions(ct)),
                        cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Don't leave the Tentacle holding scripts back for an upgrade that isn't coming
                await Release(taskId, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }

        public async Task Release(string taskId, CancellationToken cancellationToken)
        {
            var status = await Call(RpcCall.Create<ITentacleUpgradeServiceV1>(nameof(ITentacleUpgradeServiceV1.ReleaseDrain)),
                ct => allClients.TentacleUpgradeServiceV1.ReleaseDrainAsync(new ReleaseUpgradeDrainCommandV1(taskId, long.MaxValue), new HalibutProxyRequestOptions(ct)),
                cancellationToken);

            if (status.State != UpgradeDrainState.NotFound)
            {
                logger.Info("The Tentacle can start new scripts again.");
            }
        }

        void WriteLogs(UpgradeDrainStatusResponseV1 status)
        {
            foreach (var line in status.Logs)
            {
                logger.Info(line);
            }
        }

        Task<T> Call<T>(RpcCall rpcCall, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
            => rpcCallExecutor.Execute(clientOptions.RpcRetrySettings.RetriesEnabled, rpcCall, action, logger, metrics, cancellationToken);
    }
}
