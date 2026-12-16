using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Octopus.Client;

namespace Octopus.Tentacle.Commands.OptionSets
{
    public interface IOctopusClientInitializer
    {
        Task<IOctopusAsyncClient> CreateClient(ApiEndpointOptions apiEndpointOptions, IWebProxy? overrideProxy, CancellationToken cancellationToken);
        Task<IOctopusAsyncClient> CreateClient(ApiEndpointOptions apiEndpointOptions, bool useDefaultProxy, CancellationToken cancellationToken);
    }
}