using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Garnet.server;
using GarnetService.Configuration;
using Microsoft.Extensions.Hosting.Systemd;

namespace GarnetService;

internal static class CommandLineApplication
{
    private const int InvalidArgumentsExitCode = 2;
    private const long InstallMemoryLimitBytes = 512L * 1024 * 1024;

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter? output = null,
        TextWriter? error = null,
        CancellationToken cancellationToken = default )
    {
        output ??= Console.Out;
        error ??= Console.Error;

        if ( args.Length == 0 )
        {
            return await RunServiceAsync( ).ConfigureAwait( false );
        }

        if ( args is ["--systemd-credential", var credentialFile] &&
            Path.IsPathFullyQualified( credentialFile ) )
        {
            return await RunServiceAsync( credentialFile ).ConfigureAwait( false );
        }

        if ( args is ["validate-install-memory-size", var memorySize] )
        {
            return await ValidateInstallMemorySizeAsync(
                    memorySize, error, cancellationToken )
                .ConfigureAwait( false );
        }

        if ( args is ["--version"] )
        {
            await WriteLineAsync( output, GetVersion( ), cancellationToken )
                .ConfigureAwait( false );
            return 0;
        }

        if ( args is ["--help"] or ["-h"] )
        {
            await WriteLineAsync( output, Usage, cancellationToken )
                .ConfigureAwait( false );
            return 0;
        }

        if ( args[0] == "health-check" )
        {
            return await RunHealthCheckAsync(
                    args[1..],
                    output,
                    error,
                    cancellationToken )
                .ConfigureAwait( false );
        }

        await WriteLineAsync(
                error,
                $"Unknown command or option: {args[0]}",
                cancellationToken )
            .ConfigureAwait( false );
        await WriteLineAsync( error, Usage, cancellationToken )
            .ConfigureAwait( false );
        return InvalidArgumentsExitCode;
    }

    private static async Task<int> RunServiceAsync( string? systemdCredentialFile = null )
    {
        var builder = Host.CreateApplicationBuilder( );

        builder.Services
            .AddSingleton<IConfigService>( services => new ConfigService(
                services.GetRequiredService<IConfiguration>( ),
                services.GetRequiredService<IHostEnvironment>( ),
                systemdCredentialFile ) )
            .AddSingleton<ISystemdNotifier, SystemdNotifier>( )
            .AddHostedService<GarnetServerHostedService>( )
            .AddSystemd( );

        var host = builder.Build( );
        await host.RunAsync( ).ConfigureAwait( false );
        return 0;
    }

    private static async Task<int> ValidateInstallMemorySizeAsync(
        string memorySize,
        TextWriter error,
        CancellationToken cancellationToken )
    {
        if ( !ServerOptions.TryParseSize( memorySize, out var bytes ) || bytes <= 0 )
        {
            await WriteLineAsync( error,
                    "Garnet__MemorySize must be a valid positive size.",
                    cancellationToken )
                .ConfigureAwait( false );
            return InvalidArgumentsExitCode;
        }

        if ( bytes >= InstallMemoryLimitBytes )
        {
            await WriteLineAsync( error,
                    "Garnet__MemorySize of 512 MiB or more exceeds this unit's budget. " +
                    "Set Garnet__MemorySize=256m after reviewing the other resource limits.",
                    cancellationToken )
                .ConfigureAwait( false );
            return InvalidArgumentsExitCode;
        }

        return 0;
    }

    private static async Task<int> RunHealthCheckAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken )
    {
        if ( !TryParseHealthCheckOptions( args, out var options, out var parseError ) )
        {
            await WriteLineAsync( error, parseError, cancellationToken )
                .ConfigureAwait( false );
            await WriteLineAsync( error, HealthCheckUsage, cancellationToken )
                .ConfigureAwait( false );
            return InvalidArgumentsExitCode;
        }

        try
        {
            await HealthCheckClient.CheckAsync( options, cancellationToken )
                .ConfigureAwait( false );
            await WriteLineAsync(
                    output,
                    "Garnet health check passed.",
                    cancellationToken )
                .ConfigureAwait( false );
            return 0;
        }
        catch ( Exception exception ) when (
            exception is IOException or SocketException or
            OperationCanceledException or InvalidOperationException or
            UnauthorizedAccessException )
        {
            await WriteLineAsync(
                    error,
                    $"Garnet health check failed: {exception.Message}",
                    CancellationToken.None )
                .ConfigureAwait( false );
            return 1;
        }
    }

    private static bool TryParseHealthCheckOptions(
        string[] args,
        out HealthCheckOptions options,
        out string error )
    {
        options = default;
        error = string.Empty;

        if ( args.Length != 6 )
        {
            error = "health-check requires --host, --port, and --password-file.";
            return false;
        }

        var values = new Dictionary<string, string>( StringComparer.Ordinal );
        for ( var index = 0; index < args.Length; index += 2 )
        {
            var key = args[index];
            if ( key is not ("--host" or "--port" or "--password-file") )
            {
                error = $"Unknown health-check option: {key}";
                return false;
            }

            if ( !values.TryAdd( key, args[index + 1] ) )
            {
                error = $"Duplicate health-check option: {key}";
                return false;
            }
        }

        if ( !values.TryGetValue( "--host", out var hostText ) ||
            !IPAddress.TryParse( hostText, out var host ) )
        {
            error = "--host must be an IP address.";
            return false;
        }

        if ( !values.TryGetValue( "--port", out var portText ) ||
            !int.TryParse(
                portText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var port ) ||
            port is < 1 or > IPEndPoint.MaxPort )
        {
            error = "--port must be between 1 and 65535.";
            return false;
        }

        if ( !values.TryGetValue( "--password-file", out var passwordFile ) ||
            string.IsNullOrWhiteSpace( passwordFile ) )
        {
            error = "--password-file is required.";
            return false;
        }

        string fullPasswordFile;
        try
        {
            fullPasswordFile = Path.GetFullPath( passwordFile );
        }
        catch ( Exception exception ) when (
            exception is ArgumentException or NotSupportedException or
            PathTooLongException )
        {
            error = "--password-file is not a valid path.";
            return false;
        }

        options = new HealthCheckOptions(
            host,
            port,
            fullPasswordFile,
            TimeSpan.FromSeconds( 5 ) );
        return true;
    }

    private static string GetVersion( )
    {
        var assembly = typeof( CommandLineApplication ).Assembly;
        var version = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>( )?
            .InformationalVersion ?? assembly.GetName( ).Version?.ToString( ) ?? "unknown";

        return $"GarnetService {version}";
    }

    private static Task WriteLineAsync(
        TextWriter writer,
        string value,
        CancellationToken cancellationToken ) =>
        writer.WriteLineAsync( value.AsMemory( ), cancellationToken );

    private const string HealthCheckUsage =
        "Usage: GarnetService health-check --host <ip> --port <port> " +
        "--password-file <path>";

    private const string Usage =
        "Usage:\n" +
        "  GarnetService\n" +
        "  GarnetService health-check --host <ip> --port <port> " +
        "--password-file <path>\n" +
        "  GarnetService --version";
}
