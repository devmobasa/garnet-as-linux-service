using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GarnetService.UnitTests;

[TestFixture]
public sealed class CommandLineApplicationTests
{
    [Test]
    public async Task VersionCommandReportsApplicationVersion( )
    {
        using var output = new StringWriter( );
        using var error = new StringWriter( );

        var exitCode = await CommandLineApplication.RunAsync(
            ["--version"],
            output,
            error );

        using ( Assert.EnterMultipleScope( ) )
        {
            Assert.That( exitCode, Is.Zero );
            Assert.That( output.ToString( ), Does.StartWith( "GarnetService 0.1.0" ) );
            Assert.That( error.ToString( ), Is.Empty );
        }
    }

    [TestCase( "--Garnet:HostAddress=0.0.0.0" )]
    [TestCase( "unknown-command" )]
    public async Task ArbitraryCommandLineConfigurationIsRejected( string argument )
    {
        using var output = new StringWriter( );
        using var error = new StringWriter( );

        var exitCode = await CommandLineApplication.RunAsync(
            [argument],
            output,
            error );

        using ( Assert.EnterMultipleScope( ) )
        {
            Assert.That( exitCode, Is.EqualTo( 2 ) );
            Assert.That( error.ToString( ), Does.Contain( "Unknown command or option" ) );
        }
    }

    [TestCase( "512m", 2, "exceeds this unit's budget" )]
    [TestCase( "512MB", 2, "exceeds this unit's budget" )]
    [TestCase( "524288k", 2, "exceeds this unit's budget" )]
    [TestCase( "536870912", 2, "exceeds this unit's budget" )]
    [TestCase( "1g", 2, "exceeds this unit's budget" )]
    [TestCase( "512mb\n", 2, "valid positive size" )]
    [TestCase( "536870911", 0, null )]
    [TestCase( "256m", 0, null )]
    public async Task InstallerChecksTheParsedMemorySize(
        string size, int expectedExitCode, string? expectedError )
    {
        using var error = new StringWriter( );

        var exitCode = await CommandLineApplication.RunAsync(
            ["validate-install-memory-size", size],
            error: error );

        using ( Assert.EnterMultipleScope( ) )
        {
            Assert.That( exitCode, Is.EqualTo( expectedExitCode ) );
            Assert.That( error.ToString( ), expectedError is null
                ? Is.Empty
                : Does.Contain( expectedError ) );
        }
    }

    [Test]
    public async Task HealthCheckRejectsInvalidPasswordFilePath( )
    {
        using var output = new StringWriter( );
        using var error = new StringWriter( );

        var exitCode = await CommandLineApplication.RunAsync(
            [
                "health-check",
                "--host", "127.0.0.1",
                "--port", "6379",
                "--password-file", "invalid\0path"
            ],
            output,
            error );

        using ( Assert.EnterMultipleScope( ) )
        {
            Assert.That( exitCode, Is.EqualTo( 2 ) );
            Assert.That( error.ToString( ), Does.Contain( "not a valid path" ) );
        }
    }

    [Test]
    public async Task HealthCheckAuthenticatesAndRequiresPong( )
    {
        const string password = "health-check-password";
        var passwordFile = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"health-password-{Guid.NewGuid( ):N}" );
        await File.WriteAllTextAsync( passwordFile, $"{password}\n" );

        using var listener = new TcpListener( IPAddress.Loopback, 0 );
        listener.Start( );
        var port = (( IPEndPoint ) listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource( TimeSpan.FromSeconds( 5 ) );

        try
        {
            var server = RespondToHealthCheck(
                listener,
                password,
                "+OK\r\n",
                "+PONG\r\n",
                timeout.Token );

            await HealthCheckClient.CheckAsync(
                new HealthCheckOptions(
                    IPAddress.Loopback,
                    port,
                    passwordFile,
                    TimeSpan.FromSeconds( 2 ) ),
                timeout.Token );
            await server;
        }
        finally
        {
            File.Delete( passwordFile );
        }
    }

    [Test]
    public async Task HealthCheckFailsWhenAuthenticationIsRejected( )
    {
        const string password = "wrong-password";
        var passwordFile = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"rejected-password-{Guid.NewGuid( ):N}" );
        await File.WriteAllTextAsync( passwordFile, password );

        using var listener = new TcpListener( IPAddress.Loopback, 0 );
        listener.Start( );
        var port = (( IPEndPoint ) listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource( TimeSpan.FromSeconds( 5 ) );

        try
        {
            var server = RespondToHealthCheck(
                listener,
                password,
                "-ERR invalid password\r\n",
                null,
                timeout.Token );

            await Assert.ThrowsAsync<InvalidOperationException>( async ( ) =>
                await HealthCheckClient.CheckAsync(
                    new HealthCheckOptions(
                        IPAddress.Loopback,
                        port,
                        passwordFile,
                        TimeSpan.FromSeconds( 2 ) ),
                    timeout.Token ) );
            await server;
        }
        finally
        {
            File.Delete( passwordFile );
        }
    }

    private static async Task RespondToHealthCheck(
        TcpListener listener,
        string password,
        string authResponse,
        string? pingResponse,
        CancellationToken cancellationToken )
    {
        using var client = await listener.AcceptTcpClientAsync( cancellationToken );
        using var stream = client.GetStream( );
        var expectedAuth = Encoding.UTF8.GetBytes(
            $"*2\r\n$4\r\nAUTH\r\n${Encoding.UTF8.GetByteCount( password )}\r\n" +
            $"{password}\r\n" );
        var authRequest = new byte[expectedAuth.Length];
        await stream.ReadExactlyAsync( authRequest, cancellationToken );
        Assert.That( authRequest, Is.EqualTo( expectedAuth ) );

        await stream.WriteAsync(
            Encoding.ASCII.GetBytes( authResponse ),
            cancellationToken );

        if ( pingResponse is null )
        {
            return;
        }

        var expectedPing = "*1\r\n$4\r\nPING\r\n"u8.ToArray( );
        var pingRequest = new byte[expectedPing.Length];
        await stream.ReadExactlyAsync( pingRequest, cancellationToken );
        Assert.That( pingRequest, Is.EqualTo( expectedPing ) );
        await stream.WriteAsync(
            Encoding.ASCII.GetBytes( pingResponse ),
            cancellationToken );
    }
}
