using System.Net;
using Garnet;
using GarnetService.Configuration;
using Microsoft.Extensions.Hosting.Systemd;

namespace GarnetService;

internal sealed partial class GarnetServerHostedService(
    ILogger<GarnetServerHostedService> logger,
    ILoggerFactory loggerFactory,
    IConfigService configService,
    ISystemdNotifier systemdNotifier ) : IHostedService, IDisposable
{
    private static readonly TimeSpan StartupTimeoutExtensionInterval =
        TimeSpan.FromSeconds( 30 );
    private static readonly ServiceState StartupTimeoutExtension =
        new( "EXTEND_TIMEOUT_USEC=120000000" );

#pragma warning disable CA2213 // Dispose(bool) is used so Garnet never deletes persisted data.
    private GarnetServer? server;
#pragma warning restore CA2213

    public async Task StartAsync( CancellationToken cancellationToken )
    {
        using var startupCompleted = CancellationTokenSource
            .CreateLinkedTokenSource( cancellationToken );
        var timeoutExtensionTask = ExtendStartupTimeoutAsync(
            startupCompleted.Token );
        GarnetServer? newServer = null;

        try
        {
            var options = await configService
                .GetServerOptions( cancellationToken )
                .ConfigureAwait( false );

            foreach ( var endpoint in options.EndPoints.OfType<IPEndPoint>( ) )
            {
                LogStarting( endpoint.Address, endpoint.Port );
            }

            newServer = new GarnetServer(
                options,
                loggerFactory,
                cleanupDir: false );

            newServer.Start( );
            server = newServer;
            LogStarted( );
        }
        catch
        {
            newServer?.Dispose( deleteDir: false );
            throw;
        }
        finally
        {
            await startupCompleted.CancelAsync( ).ConfigureAwait( false );
            try
            {
                await timeoutExtensionTask.ConfigureAwait( false );
            }
            catch ( OperationCanceledException )
                when ( startupCompleted.IsCancellationRequested )
            {
            }
        }
    }

    public Task StopAsync( CancellationToken cancellationToken )
    {
        Dispose( );
        return Task.CompletedTask;
    }

    public void Dispose( )
    {
        var currentServer = Interlocked.Exchange( ref server, null );
        if ( currentServer is null )
        {
            return;
        }

        LogStopping( );
        currentServer.Dispose( deleteDir: false );
        LogStopped( );
    }

    private async Task ExtendStartupTimeoutAsync(
        CancellationToken cancellationToken )
    {
        if ( !systemdNotifier.IsEnabled )
        {
            return;
        }

        while ( true )
        {
            cancellationToken.ThrowIfCancellationRequested( );
            systemdNotifier.Notify( StartupTimeoutExtension );
            await Task.Delay(
                    StartupTimeoutExtensionInterval,
                    cancellationToken )
                .ConfigureAwait( false );
        }
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Starting Garnet on {Address}:{Port}" )]
    private partial void LogStarting( IPAddress address, int port );

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "Garnet is accepting connections" )]
    private partial void LogStarted( );

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Information,
        Message = "Stopping Garnet" )]
    private partial void LogStopping( );

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Information,
        Message = "Garnet stopped" )]
    private partial void LogStopped( );
}
