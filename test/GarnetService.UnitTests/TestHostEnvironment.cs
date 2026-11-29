using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace GarnetService.UnitTests;

internal sealed class TestHostEnvironment( string contentRootPath ) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = Environments.Development;
    public string ApplicationName { get; set; } = nameof( GarnetService.UnitTests );
    public string ContentRootPath { get; set; } = contentRootPath;
    public IFileProvider ContentRootFileProvider { get; set; } =
        new NullFileProvider( );
}
