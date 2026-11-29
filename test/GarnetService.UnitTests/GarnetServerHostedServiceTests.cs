using System.Net;
using System.Net.Sockets;
using System.Text;
using GarnetService.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Systemd;
using Microsoft.Extensions.Logging.Abstractions;

namespace GarnetService.UnitTests;

[TestFixture]
public sealed class GarnetServerHostedServiceTests
{
    [Test]
    public async Task ServiceEnforcesAuthenticationAcceptsPingAndStopsCleanly( )
    {
        var port = GetAvailablePort( );
        var configuration = new ConfigurationBuilder( )
            .AddInMemoryCollection( new Dictionary<string, string?>
            {
                ["Garnet:HostAddress"] = "127.0.0.1",
                ["Garnet:Port"] = port.ToString( ),
                ["Garnet:Password"] = "test-password"
            } )
            .Build( );
        var configService = new ConfigService(
            configuration,
            new TestHostEnvironment( TestContext.CurrentContext.WorkDirectory ) );
        var systemdNotifier = new RecordingSystemdNotifier( );
        using var service = new GarnetServerHostedService(
            NullLogger<GarnetServerHostedService>.Instance,
            NullLoggerFactory.Instance,
            configService,
            systemdNotifier );
        using var timeout = new CancellationTokenSource( TimeSpan.FromSeconds( 10 ) );

        await service.StartAsync( timeout.Token );

        using var client = new TcpClient( );
        await client.ConnectAsync( IPAddress.Loopback, port, timeout.Token );
        await using var stream = client.GetStream( );
        using var reader = new StreamReader(
            stream,
            Encoding.ASCII,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 1024,
            leaveOpen: true );

        await stream.WriteAsync( "*1\r\n$4\r\nPING\r\n"u8.ToArray( ), timeout.Token );
        var unauthenticatedResponse = await reader.ReadLineAsync( timeout.Token );

        Assert.That( unauthenticatedResponse, Does.StartWith( "-NOAUTH" ) );
        Assert.That(
            systemdNotifier.Notifications,
            Does.Contain( "EXTEND_TIMEOUT_USEC=120000000" ) );

        await stream.WriteAsync(
            "*2\r\n$4\r\nAUTH\r\n$13\r\ntest-password\r\n"u8.ToArray( ),
            timeout.Token );
        var authenticationResponse = await reader.ReadLineAsync( timeout.Token );

        Assert.That( authenticationResponse, Is.EqualTo( "+OK" ) );

        await stream.WriteAsync( "*1\r\n$4\r\nPING\r\n"u8.ToArray( ), timeout.Token );
        var pingResponse = await reader.ReadLineAsync( timeout.Token );

        Assert.That( pingResponse, Is.EqualTo( "+PONG" ) );

        await service.StopAsync( timeout.Token );
    }

    [Test]
    public async Task ServicePersistsAndRecoversWithAofEnabled( )
    {
        var port = GetAvailablePort( );
        var dataDirectory = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"aof-{Guid.NewGuid( ):N}" );
        var configuration = new ConfigurationBuilder( )
            .AddInMemoryCollection( new Dictionary<string, string?>
            {
                ["Garnet:HostAddress"] = "127.0.0.1",
                ["Garnet:Port"] = port.ToString( ),
                ["Garnet:DataDirectory"] = dataDirectory,
                ["Garnet:EnableAof"] = "true",
                ["Garnet:Recover"] = "true",
                ["Garnet:CommitFrequencyMs"] = "0"
            } )
            .Build( );
        var configService = new ConfigService(
            configuration,
            new TestHostEnvironment( TestContext.CurrentContext.WorkDirectory ) );
        using var service = new GarnetServerHostedService(
            NullLogger<GarnetServerHostedService>.Instance,
            NullLoggerFactory.Instance,
            configService,
            new SystemdNotifier( ) );
        using var timeout = new CancellationTokenSource( TimeSpan.FromSeconds( 10 ) );

        try
        {
            await service.StartAsync( timeout.Token );

            using ( var client = new TcpClient( ) )
            {
                await client.ConnectAsync( IPAddress.Loopback, port, timeout.Token );
                await using var stream = client.GetStream( );
                using var reader = new StreamReader(
                    stream,
                    Encoding.ASCII,
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 1024,
                    leaveOpen: true );

                await stream.WriteAsync(
                    "*3\r\n$3\r\nSET\r\n$13\r\npersisted-key\r\n$15\r\npersisted-value\r\n"u8.ToArray( ),
                    timeout.Token );

                Assert.That(
                    await reader.ReadLineAsync( timeout.Token ),
                    Is.EqualTo( "+OK" ) );
            }

            await service.StopAsync( timeout.Token );

            using var recoveredService = new GarnetServerHostedService(
                NullLogger<GarnetServerHostedService>.Instance,
                NullLoggerFactory.Instance,
                configService,
                new SystemdNotifier( ) );
            await recoveredService.StartAsync( timeout.Token );

            using ( var client = new TcpClient( ) )
            {
                await client.ConnectAsync( IPAddress.Loopback, port, timeout.Token );
                await using var stream = client.GetStream( );
                using var reader = new StreamReader(
                    stream,
                    Encoding.ASCII,
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 1024,
                    leaveOpen: true );

                await stream.WriteAsync(
                    "*2\r\n$3\r\nGET\r\n$13\r\npersisted-key\r\n"u8.ToArray( ),
                    timeout.Token );

                using ( Assert.EnterMultipleScope( ) )
                {
                    Assert.That(
                        await reader.ReadLineAsync( timeout.Token ),
                        Is.EqualTo( "$15" ) );
                    Assert.That(
                        await reader.ReadLineAsync( timeout.Token ),
                        Is.EqualTo( "persisted-value" ) );
                }
            }

            await recoveredService.StopAsync( timeout.Token );
        }
        finally
        {
            if ( Directory.Exists( dataDirectory ) )
            {
                Directory.Delete( dataDirectory, recursive: true );
            }
        }
    }

    [Test]
    public async Task ServiceDoesNotStartWhenAofReplayFails( )
    {
        var port = GetAvailablePort( );
        var dataDirectory = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"corrupt-aof-{Guid.NewGuid( ):N}" );
        var configuration = new ConfigurationBuilder( )
            .AddInMemoryCollection( new Dictionary<string, string?>
            {
                ["Garnet:HostAddress"] = "127.0.0.1",
                ["Garnet:Port"] = port.ToString( ),
                ["Garnet:DataDirectory"] = dataDirectory,
                ["Garnet:EnableAof"] = "true",
                ["Garnet:Recover"] = "true",
                ["Garnet:CommitFrequencyMs"] = "0"
            } )
            .Build( );
        var configService = new ConfigService(
            configuration,
            new TestHostEnvironment( TestContext.CurrentContext.WorkDirectory ) );
        using var timeout = new CancellationTokenSource( TimeSpan.FromSeconds( 10 ) );

        try
        {
            using ( var service = new GarnetServerHostedService(
                       NullLogger<GarnetServerHostedService>.Instance,
                       NullLoggerFactory.Instance,
                       configService,
                       new SystemdNotifier( ) ) )
            {
                await service.StartAsync( timeout.Token );

                using var client = new TcpClient( );
                await client.ConnectAsync( IPAddress.Loopback, port, timeout.Token );
                await using var stream = client.GetStream( );
                using var reader = new StreamReader(
                    stream,
                    Encoding.ASCII,
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 1024,
                    leaveOpen: true );

                await stream.WriteAsync(
                    "*3\r\n$3\r\nSET\r\n$3\r\nkey\r\n$5\r\nvalue\r\n"u8.ToArray( ),
                    timeout.Token );
                Assert.That(
                    await reader.ReadLineAsync( timeout.Token ),
                    Is.EqualTo( "+OK" ) );

                await service.StopAsync( timeout.Token );
            }

            var aofPath = Directory.GetFiles(
                dataDirectory,
                "aof.log.0",
                SearchOption.AllDirectories ).Single( );
            await using ( var aof = new FileStream(
                             aofPath,
                             FileMode.Open,
                             FileAccess.Write,
                             FileShare.None ) )
            {
                Assert.That( aof.Length, Is.GreaterThan( 128 ) );
                aof.Position = 64;
                await aof.WriteAsync(
                    Enumerable.Repeat( ( byte ) 0xff, 64 ).ToArray( ),
                    timeout.Token );
            }

            using var recoveredService = new GarnetServerHostedService(
                NullLogger<GarnetServerHostedService>.Instance,
                NullLoggerFactory.Instance,
                configService,
                new SystemdNotifier( ) );
            Exception? startupException = null;
            var started = false;

            try
            {
                await recoveredService.StartAsync( timeout.Token );
                started = true;
            }
            catch ( Exception exception )
            {
                startupException = exception;
            }

            if ( started )
            {
                await recoveredService.StopAsync( timeout.Token );
            }

            Assert.That(
                startupException,
                Is.Not.Null,
                "Garnet must fail startup rather than serve partial recovered state." );
        }
        finally
        {
            if ( Directory.Exists( dataDirectory ) )
            {
                Directory.Delete( dataDirectory, recursive: true );
            }
        }
    }

    private static int GetAvailablePort( )
    {
        using var listener = new TcpListener( IPAddress.Loopback, 0 );
        listener.Start( );
        return (( IPEndPoint ) listener.LocalEndpoint).Port;
    }

    private sealed class RecordingSystemdNotifier : ISystemdNotifier
    {
        public bool IsEnabled => true;

        public List<string> Notifications { get; } = [];

        public void Notify( ServiceState state )
        {
            Notifications.Add( state.ToString( ) );
        }
    }
}
