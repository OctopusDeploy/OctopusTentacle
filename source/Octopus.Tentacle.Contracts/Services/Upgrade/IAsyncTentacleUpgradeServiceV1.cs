using System;
using System.Threading;
using System.Threading.Tasks;
using Octopus.Tentacle.Contracts.TentacleUpgradeServiceV1;

namespace Octopus.Tentacle.Services.Upgrade
{
    public interface IAsyncTentacleUpgradeServiceV1
    {
        Task<UpgradeDrainStatusResponseV1> StartDrainAsync(StartUpgradeDrainCommandV1 command, CancellationToken cancellationToken);
        Task<UpgradeDrainStatusResponseV1> GetDrainStatusAsync(UpgradeDrainStatusRequestV1 request, CancellationToken cancellationToken);
        Task<UpgradeDrainStatusResponseV1> ReleaseDrainAsync(ReleaseUpgradeDrainCommandV1 command, CancellationToken cancellationToken);
    }
}
