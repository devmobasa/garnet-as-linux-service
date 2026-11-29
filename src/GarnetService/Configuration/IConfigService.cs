using Garnet.server;

namespace GarnetService.Configuration;

internal interface IConfigService
{
    Task<GarnetServerOptions> GetServerOptions(
        CancellationToken cancellationToken = default );
}
