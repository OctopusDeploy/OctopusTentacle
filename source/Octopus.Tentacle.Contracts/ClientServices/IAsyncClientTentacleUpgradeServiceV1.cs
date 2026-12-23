using System;
using System.Threading.Tasks;
using Halibut.ServiceModel;
using Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1;

namespace Octopus.Tentacle.Contracts.ClientServices
{
    public interface IAsyncClientTentacleUpgradeServiceV1
    {
        Task<UpgradeDrainStatusResponseV1> StartDrainAsync(StartUpgradeDrainCommandV1 command, HalibutProxyRequestOptions proxyRequestOptions);
        Task<UpgradeDrainStatusResponseV1> GetDrainStatusAsync(UpgradeDrainStatusRequestV1 request, HalibutProxyRequestOptions proxyRequestOptions);
        Task<UpgradeDrainStatusResponseV1> ReleaseDrainAsync(ReleaseUpgradeDrainCommandV1 command, HalibutProxyRequestOptions proxyRequestOptions);
    }
}
