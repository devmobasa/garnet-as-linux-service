using System.Net;
using Garnet.server;
using Garnet.server.Auth.Settings;
using Tsavorite.core;

namespace GarnetService.Configuration;

internal sealed class ConfigService(
    IConfiguration configuration,
    IHostEnvironment environment,
    string? systemdCredentialFile = null ) : IConfigService
{
    public async Task<GarnetServerOptions> GetServerOptions(
        CancellationToken cancellationToken = default )
    {
        var section = configuration.GetSection( ServerDefaults.SectionName );
        var addressText = section["HostAddress"] ?? ServerDefaults.HostAddress;

        if ( !IPAddress.TryParse( addressText, out var address ) )
        {
            throw new InvalidOperationException(
                $"Garnet:HostAddress '{addressText}' is not a valid IP address." );
        }

        var port = section.GetValue<int?>( "Port" ) ?? ServerDefaults.Port;
        if ( port is < 1 or > IPEndPoint.MaxPort )
        {
            throw new InvalidOperationException(
                "Garnet:Port must be between 1 and " +
                $"{IPEndPoint.MaxPort}." );
        }

        var password = await GetPassword( section, cancellationToken )
            .ConfigureAwait( false );

        if ( !IPAddress.IsLoopback( address ) && password is null )
        {
            throw new InvalidOperationException(
                "Garnet authentication is required when binding to a " +
                "non-loopback address. Configure Garnet:Password, " +
                "Garnet:PasswordFile, or the garnet-password systemd credential." );
        }

        if ( !IPAddress.IsLoopback( address ) &&
            password!.Length < ServerDefaults.MinimumRemotePasswordLength )
        {
            throw new InvalidOperationException(
                $"Garnet authentication passwords must contain at least " +
                $"{ServerDefaults.MinimumRemotePasswordLength} characters when " +
                "binding to a non-loopback address." );
        }

        var enableAof = section.GetValue( "EnableAof", false );
        var recover = section.GetValue( "Recover", false );
        var memorySize = GetPositiveSize(
            section,
            "MemorySize",
            ServerDefaults.MemorySize );
        var indexMemorySize = GetPositiveSize(
            section,
            "IndexMemorySize",
            ServerDefaults.IndexMemorySize );
        var indexMaxMemorySize = GetPositiveSize(
            section,
            "IndexMaxMemorySize",
            ServerDefaults.IndexMaxMemorySize );
        var pageSize = GetPositiveSize(
            section,
            "PageSize",
            ServerDefaults.PageSize );
        var aofMemorySize = GetPositiveSize(
            section,
            "AofMemorySize",
            ServerDefaults.AofMemorySize );
        var aofPageSize = GetPositiveSize(
            section,
            "AofPageSize",
            ServerDefaults.AofPageSize );

        if ( indexMemorySize.Bytes > indexMaxMemorySize.Bytes )
        {
            throw new InvalidOperationException(
                "Garnet:IndexMemorySize cannot exceed " +
                "Garnet:IndexMaxMemorySize." );
        }

        if ( pageSize.Bytes > memorySize.Bytes )
        {
            throw new InvalidOperationException(
                "Garnet:PageSize cannot exceed Garnet:MemorySize." );
        }

        if ( aofPageSize.Bytes / 2 < pageSize.Bytes )
        {
            throw new InvalidOperationException(
                "Garnet:AofPageSize must be at least twice Garnet:PageSize." );
        }

        if ( aofPageSize.Bytes > aofMemorySize.Bytes / 2 )
        {
            throw new InvalidOperationException(
                "Garnet:AofMemorySize must be at least twice " +
                "Garnet:AofPageSize." );
        }

        var networkConnectionLimit = section.GetValue<int?>(
            "NetworkConnectionLimit" ) ?? ServerDefaults.NetworkConnectionLimit;
        if ( networkConnectionLimit is < 1 or > 65_535 )
        {
            throw new InvalidOperationException(
                "Garnet:NetworkConnectionLimit must be between 1 and 65535." );
        }

        var commitFrequencyMs = section.GetValue<int?>( "CommitFrequencyMs" ) ??
            ServerDefaults.CommitFrequencyMs;
        if ( commitFrequencyMs < -1 )
        {
            throw new InvalidOperationException(
                "Garnet:CommitFrequencyMs must be -1 or greater." );
        }

        var options = new GarnetServerOptions
        {
            EndPoints = [new IPEndPoint( address, port )],
            DeviceType = DeviceType.RandomAccess,
            AuthSettings = password is null
                ? new NoAuthSettings( )
                : new PasswordAuthenticationSettings( password ),
            EnableAOF = enableAof,
            Recover = recover,
            FailOnRecoveryError = recover,
            LogMemorySize = memorySize.Value,
            IndexMemorySize = indexMemorySize.Value,
            IndexMaxMemorySize = indexMaxMemorySize.Value,
            PageSize = pageSize.Value,
            AofMemorySize = aofMemorySize.Value,
            AofPageSize = aofPageSize.Value,
            NetworkConnectionLimit = networkConnectionLimit,
            CommitFrequencyMs = enableAof ? commitFrequencyMs : 0,
            WaitForCommit = enableAof && section.GetValue( "WaitForCommit", false )
        };

        if ( enableAof || recover )
        {
            var configuredDataDirectory = section["DataDirectory"] ?? "data";
            var dataDirectory = Path.GetFullPath(
                configuredDataDirectory,
                environment.ContentRootPath );

            options.CheckpointDir = Path.Combine( dataDirectory, "checkpoints" );

            EnsureWithinSystemdStateDirectory( options.CheckpointDir );
            Directory.CreateDirectory( options.CheckpointDir );
        }

        return options;
    }

    private static ConfiguredSize GetPositiveSize(
        IConfiguration section,
        string key,
        string defaultValue )
    {
        var value = section[key] ?? defaultValue;
        if ( !ServerOptions.TryParseSize( value, out var bytes ) || bytes <= 0 )
        {
            throw new InvalidOperationException(
                $"Garnet:{key} '{value}' is not a valid positive size." );
        }

        return new ConfiguredSize( value, bytes );
    }

    private void EnsureWithinSystemdStateDirectory( string persistencePath )
    {
        var stateDirectories = configuration["STATE_DIRECTORY"];
        if ( string.IsNullOrWhiteSpace( stateDirectories ) )
        {
            return;
        }

        var matchingStateDirectory = stateDirectories
            .Split( Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries )
            .Select( path => Path.GetFullPath( path, environment.ContentRootPath ) )
            .FirstOrDefault( path => IsSameOrChildPath( persistencePath, path ) );

        if ( matchingStateDirectory is null )
        {
            throw new InvalidOperationException(
                $"Garnet persistence path '{persistencePath}' must be within one " +
                $"of the systemd STATE_DIRECTORY paths: '{stateDirectories}'." );
        }

        EnsureNoSymbolicLinkComponents( matchingStateDirectory, persistencePath );
        EnsureNoSymbolicLinksBelow( persistencePath );
    }

    private static bool IsSameOrChildPath( string candidate, string parent )
    {
        var relativePath = Path.GetRelativePath( parent, candidate );

        return relativePath == "." ||
            (!Path.IsPathRooted( relativePath ) &&
             relativePath != ".." &&
             !relativePath.StartsWith( $"..{Path.DirectorySeparatorChar}",
                 StringComparison.Ordinal ) &&
             !relativePath.StartsWith( $"..{Path.AltDirectorySeparatorChar}",
                 StringComparison.Ordinal ));
    }

    private static void EnsureNoSymbolicLinkComponents(
        string stateDirectory,
        string persistencePath )
    {
        ThrowIfSymbolicLink( stateDirectory );

        var relativePath = Path.GetRelativePath( stateDirectory, persistencePath );
        var currentPath = stateDirectory;

        foreach ( var component in relativePath.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries ) )
        {
            if ( component == "." )
            {
                continue;
            }

            currentPath = Path.Combine( currentPath, component );
            ThrowIfSymbolicLink( currentPath );
        }
    }

    private static void ThrowIfSymbolicLink( string path )
    {
        if ( new DirectoryInfo( path ).LinkTarget is not null )
        {
            throw new InvalidOperationException(
                $"Garnet persistence paths cannot contain the symbolic link '{path}' " +
                "when running under systemd." );
        }
    }

    private static void EnsureNoSymbolicLinksBelow( string persistencePath )
    {
        if ( !Directory.Exists( persistencePath ) )
        {
            return;
        }

        var pendingDirectories = new Stack<DirectoryInfo>( );
        pendingDirectories.Push( new DirectoryInfo( persistencePath ) );

        while ( pendingDirectories.TryPop( out var directory ) )
        {
            foreach ( var entry in directory.EnumerateFileSystemInfos( ) )
            {
                if ( entry.LinkTarget is not null )
                {
                    throw new InvalidOperationException(
                        $"Garnet persistence paths cannot contain the symbolic " +
                        $"link '{entry.FullName}' when running under systemd." );
                }

                if ( entry is DirectoryInfo childDirectory )
                {
                    pendingDirectories.Push( childDirectory );
                }
            }
        }
    }

    private async Task<string?> GetPassword(
        IConfiguration section,
        CancellationToken cancellationToken )
    {
        var configuredPassword = systemdCredentialFile is null ? section["Password"] : null;
        if ( !string.IsNullOrEmpty( configuredPassword ) )
        {
            return configuredPassword;
        }

        var passwordFile = systemdCredentialFile ?? section["PasswordFile"];
        if ( string.IsNullOrWhiteSpace( passwordFile ) )
        {
            var credentialsDirectory = configuration["CREDENTIALS_DIRECTORY"];
            if ( !string.IsNullOrWhiteSpace( credentialsDirectory ) )
            {
                passwordFile = Path.Combine(
                    credentialsDirectory,
                    ServerDefaults.SystemdCredentialName );
            }
        }

        if ( string.IsNullOrWhiteSpace( passwordFile ) )
        {
            return null;
        }

        var fullPath = Path.GetFullPath( passwordFile, environment.ContentRootPath );
        var fileInfo = new FileInfo( fullPath );

        if ( !fileInfo.Exists )
        {
            throw new InvalidOperationException(
                $"The configured Garnet password file '{fullPath}' does not exist." );
        }

        if ( fileInfo.Length > ServerDefaults.MaximumPasswordFileBytes )
        {
            throw new InvalidOperationException(
                $"The configured Garnet password file exceeds " +
                $"{ServerDefaults.MaximumPasswordFileBytes} bytes." );
        }

        var password = await File.ReadAllTextAsync( fullPath, cancellationToken )
            .ConfigureAwait( false );
        password = password.TrimEnd( '\r', '\n' );

        if ( password.Length == 0 )
        {
            throw new InvalidOperationException(
                "The configured Garnet password file is empty." );
        }

        return password;
    }

    private readonly record struct ConfiguredSize( string Value, long Bytes );
}
