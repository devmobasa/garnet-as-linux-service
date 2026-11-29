using System.Net;
using System.Net.Sockets;
using System.Text;
using GarnetService.Configuration;

namespace GarnetService;

internal readonly record struct HealthCheckOptions(
    IPAddress Host,
    int Port,
    string PasswordFile,
    TimeSpan Timeout );

internal static class HealthCheckClient
{
    private const int MaximumResponseBytes = 4 * 1024;

    public static async Task CheckAsync(
        HealthCheckOptions options,
        CancellationToken cancellationToken = default )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken );
        timeout.CancelAfter( options.Timeout );

        var password = await ReadPasswordAsync(
                options.PasswordFile,
                timeout.Token )
            .ConfigureAwait( false );
        var passwordBytes = Encoding.UTF8.GetBytes( password );

        using var client = new TcpClient( options.Host.AddressFamily );
        await client.ConnectAsync( options.Host, options.Port, timeout.Token )
            .ConfigureAwait( false );
        using var stream = client.GetStream( );

        var authPrefix = Encoding.ASCII.GetBytes(
            $"*2\r\n$4\r\nAUTH\r\n${passwordBytes.Length}\r\n" );
        await stream.WriteAsync( authPrefix, timeout.Token ).ConfigureAwait( false );
        await stream.WriteAsync( passwordBytes, timeout.Token ).ConfigureAwait( false );
        await stream.WriteAsync( "\r\n"u8.ToArray( ), timeout.Token )
            .ConfigureAwait( false );

        var authResponse = await ReadResponseLineAsync( stream, timeout.Token )
            .ConfigureAwait( false );
        if ( !string.Equals( authResponse, "+OK", StringComparison.Ordinal ) )
        {
            throw new InvalidOperationException(
                "Garnet rejected the health-check credentials." );
        }

        await stream.WriteAsync(
                "*1\r\n$4\r\nPING\r\n"u8.ToArray( ),
                timeout.Token )
            .ConfigureAwait( false );

        var pingResponse = await ReadResponseLineAsync( stream, timeout.Token )
            .ConfigureAwait( false );
        if ( !string.Equals( pingResponse, "+PONG", StringComparison.Ordinal ) )
        {
            throw new InvalidOperationException(
                "Garnet did not return PONG during the health check." );
        }
    }

    private static async Task<string> ReadPasswordAsync(
        string path,
        CancellationToken cancellationToken )
    {
        var file = new FileInfo( path );
        if ( !file.Exists )
        {
            throw new InvalidOperationException(
                $"The password file '{path}' does not exist." );
        }

        if ( file.Length > ServerDefaults.MaximumPasswordFileBytes )
        {
            throw new InvalidOperationException(
                $"The password file exceeds " +
                $"{ServerDefaults.MaximumPasswordFileBytes} bytes." );
        }

        var password = await File.ReadAllTextAsync( path, cancellationToken )
            .ConfigureAwait( false );
        password = password.TrimEnd( '\r', '\n' );

        if ( password.Length == 0 )
        {
            throw new InvalidOperationException( "The password file is empty." );
        }

        return password;
    }

    private static async Task<string> ReadResponseLineAsync(
        NetworkStream stream,
        CancellationToken cancellationToken )
    {
        var response = new byte[MaximumResponseBytes];
        var length = 0;

        while ( length < response.Length )
        {
            var read = await stream.ReadAsync(
                    response.AsMemory( length, 1 ),
                    cancellationToken )
                .ConfigureAwait( false );
            if ( read == 0 )
            {
                throw new IOException(
                    "Garnet closed the connection during the health check." );
            }

            length += read;
            if ( length >= 2 &&
                response[length - 2] == ( byte ) '\r' &&
                response[length - 1] == ( byte ) '\n' )
            {
                return Encoding.UTF8.GetString( response, 0, length - 2 );
            }
        }

        throw new InvalidOperationException(
            "Garnet returned an oversized health-check response." );
    }
}
