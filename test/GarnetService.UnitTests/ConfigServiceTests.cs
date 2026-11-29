using System.Net;
using Garnet.server.Auth.Settings;
using GarnetService.Configuration;
using Microsoft.Extensions.Configuration;
using Tsavorite.core;

namespace GarnetService.UnitTests;

[TestFixture]
public sealed class ConfigServiceTests
{
    [Test]
    public async Task SafeDefaultsBindOnlyToLoopbackWithoutAuthentication( )
    {
        var options = await CreateService( [] ).GetServerOptions( );

        using ( Assert.EnterMultipleScope( ) )
        {
            Assert.That( options.EndPoints, Has.Length.EqualTo( 1 ) );
            Assert.That( options.EndPoints[0], Is.EqualTo(
                new IPEndPoint( IPAddress.Loopback, ServerDefaults.Port ) ) );
            Assert.That( options.DeviceType, Is.EqualTo( DeviceType.RandomAccess ) );
            Assert.That( options.AuthSettings, Is.TypeOf<NoAuthSettings>( ) );
            Assert.That( options.EnableAOF, Is.False );
            Assert.That( options.Recover, Is.False );
            Assert.That( options.FailOnRecoveryError, Is.False );
            Assert.That( options.LogMemorySize, Is.EqualTo( "256m" ) );
            Assert.That( options.IndexMemorySize, Is.EqualTo( "16m" ) );
            Assert.That( options.IndexMaxMemorySize, Is.EqualTo( "64m" ) );
            Assert.That( options.PageSize, Is.EqualTo( "16m" ) );
            Assert.That( options.AofMemorySize, Is.EqualTo( "64m" ) );
            Assert.That( options.AofPageSize, Is.EqualTo( "32m" ) );
            Assert.That( options.NetworkConnectionLimit, Is.EqualTo( 512 ) );
            Assert.That( options.CommitFrequencyMs, Is.Zero );
            Assert.That( options.WaitForCommit, Is.False );
        }
    }

    [Test]
    public async Task RecoveryFailuresAreFatalAndMemorySizeCanBeOverridden( )
    {
        var dataDirectory = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"recovery-{Guid.NewGuid( ):N}" );

        try
        {
            var options = await CreateService( new Dictionary<string, string?>
            {
                ["Garnet:DataDirectory"] = dataDirectory,
                ["Garnet:Recover"] = "true",
                ["Garnet:MemorySize"] = "1g"
            } ).GetServerOptions( );

            using ( Assert.EnterMultipleScope( ) )
            {
                Assert.That( options.Recover, Is.True );
                Assert.That( options.FailOnRecoveryError, Is.True );
                Assert.That( options.LogMemorySize, Is.EqualTo( "1g" ) );
            }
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
    public async Task ExplicitSettingsConfigureEndpointAuthenticationAndPersistence( )
    {
        var dataDirectory = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"garnet-{Guid.NewGuid( ):N}" );

        try
        {
            var values = new Dictionary<string, string?>
            {
                ["Garnet:HostAddress"] = "0.0.0.0",
                ["Garnet:Port"] = "6380",
                ["Garnet:Password"] = new string( 'p', 32 ),
                ["Garnet:DataDirectory"] = dataDirectory,
                ["Garnet:EnableAof"] = "true",
                ["Garnet:Recover"] = "true",
                ["Garnet:IndexMemorySize"] = "32m",
                ["Garnet:IndexMaxMemorySize"] = "128m",
                ["Garnet:PageSize"] = "8m",
                ["Garnet:AofMemorySize"] = "32m",
                ["Garnet:AofPageSize"] = "16m",
                ["Garnet:NetworkConnectionLimit"] = "128",
                ["Garnet:CommitFrequencyMs"] = "250",
                ["Garnet:WaitForCommit"] = "true"
            };

            var options = await CreateService( values ).GetServerOptions( );

            using ( Assert.EnterMultipleScope( ) )
            {
                Assert.That( options.EndPoints[0], Is.EqualTo(
                    new IPEndPoint( IPAddress.Any, 6380 ) ) );
                Assert.That(
                    options.AuthSettings,
                    Is.TypeOf<PasswordAuthenticationSettings>( ) );
                Assert.That( options.EnableAOF, Is.True );
                Assert.That( options.Recover, Is.True );
                Assert.That( options.IndexMemorySize, Is.EqualTo( "32m" ) );
                Assert.That( options.IndexMaxMemorySize, Is.EqualTo( "128m" ) );
                Assert.That( options.PageSize, Is.EqualTo( "8m" ) );
                Assert.That( options.AofMemorySize, Is.EqualTo( "32m" ) );
                Assert.That( options.AofPageSize, Is.EqualTo( "16m" ) );
                Assert.That( options.NetworkConnectionLimit, Is.EqualTo( 128 ) );
                Assert.That( options.CommitFrequencyMs, Is.EqualTo( 250 ) );
                Assert.That( options.WaitForCommit, Is.True );
                Assert.That( options.LogDir, Is.Null );
                Assert.That( options.CheckpointDir, Is.EqualTo(
                    Path.Combine( dataDirectory, "checkpoints" ) ) );
                Assert.That( Directory.Exists( options.CheckpointDir ), Is.True );
            }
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
    public async Task SystemdRejectsPersistenceDirectoryOutsideStateDirectory( )
    {
        var stateDirectory = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"state-{Guid.NewGuid( ):N}" );
        var outsideDirectory = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"outside-{Guid.NewGuid( ):N}" );
        var service = CreateService( new Dictionary<string, string?>
        {
            ["Garnet:EnableAof"] = "true",
            ["Garnet:DataDirectory"] = outsideDirectory,
            ["STATE_DIRECTORY"] = stateDirectory
        } );

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async ( ) => await service.GetServerOptions( ) );

        using ( Assert.EnterMultipleScope( ) )
        {
            Assert.That( exception!.Message, Does.Contain( "STATE_DIRECTORY" ) );
            Assert.That( Directory.Exists( outsideDirectory ), Is.False );
        }
    }

    [Test]
    public async Task SystemdAllowsPersistenceDirectoryWithinStateDirectory( )
    {
        var stateDirectory = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"state-{Guid.NewGuid( ):N}" );
        var dataDirectory = Path.Combine( stateDirectory, "instance" );

        try
        {
            var service = CreateService( new Dictionary<string, string?>
            {
                ["Garnet:EnableAof"] = "true",
                ["Garnet:DataDirectory"] = dataDirectory,
                ["STATE_DIRECTORY"] = stateDirectory
            } );

            var options = await service.GetServerOptions( );

            Assert.That(
                options.CheckpointDir,
                Is.EqualTo( Path.Combine( dataDirectory, "checkpoints" ) ) );
        }
        finally
        {
            if ( Directory.Exists( stateDirectory ) )
            {
                Directory.Delete( stateDirectory, recursive: true );
            }
        }
    }

    [Test]
    public async Task SystemdRejectsSymlinkedPersistenceDirectory( )
    {
        var testRoot = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"symlink-{Guid.NewGuid( ):N}" );
        var stateDirectory = Path.Combine( testRoot, "state" );
        var outsideDirectory = Path.Combine( testRoot, "outside" );
        var symlinkPath = Path.Combine( stateDirectory, "link" );
        Directory.CreateDirectory( stateDirectory );
        Directory.CreateDirectory( outsideDirectory );
        Directory.CreateSymbolicLink( symlinkPath, outsideDirectory );

        try
        {
            var service = CreateService( new Dictionary<string, string?>
            {
                ["Garnet:EnableAof"] = "true",
                ["Garnet:DataDirectory"] = symlinkPath,
                ["STATE_DIRECTORY"] = stateDirectory
            } );

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                async ( ) => await service.GetServerOptions( ) );

            using ( Assert.EnterMultipleScope( ) )
            {
                Assert.That( exception!.Message, Does.Contain( "symbolic link" ) );
                Assert.That(
                    Directory.Exists( Path.Combine( outsideDirectory, "checkpoints" ) ),
                    Is.False );
            }
        }
        finally
        {
            Directory.Delete( testRoot, recursive: true );
        }
    }

    [TestCase( "checkpoints" )]
    [TestCase( "AOF" )]
    [TestCase( "aof.log.0" )]
    public async Task SystemdRejectsSymlinksInGeneratedPersistenceTree(
        string symlinkLocation )
    {
        var testRoot = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"generated-symlink-{Guid.NewGuid( ):N}" );
        var stateDirectory = Path.Combine( testRoot, "state" );
        var checkpointDirectory = Path.Combine( stateDirectory, "checkpoints" );
        var aofDirectory = Path.Combine( checkpointDirectory, "AOF" );
        var outsideDirectory = Path.Combine( testRoot, "outside" );
        Directory.CreateDirectory( stateDirectory );
        Directory.CreateDirectory( outsideDirectory );

        switch ( symlinkLocation )
        {
            case "checkpoints":
                Directory.CreateSymbolicLink(
                    checkpointDirectory,
                    outsideDirectory );
                break;
            case "AOF":
                Directory.CreateDirectory( checkpointDirectory );
                Directory.CreateSymbolicLink( aofDirectory, outsideDirectory );
                break;
            case "aof.log.0":
                Directory.CreateDirectory( aofDirectory );
                var outsideFile = Path.Combine( outsideDirectory, "sentinel" );
                File.WriteAllText( outsideFile, "unchanged" );
                File.CreateSymbolicLink(
                    Path.Combine( aofDirectory, "aof.log.0" ),
                    outsideFile );
                break;
            default:
                Assert.Fail( $"Unexpected test case: {symlinkLocation}" );
                break;
        }

        try
        {
            var service = CreateService( new Dictionary<string, string?>
            {
                ["Garnet:EnableAof"] = "true",
                ["Garnet:DataDirectory"] = stateDirectory,
                ["STATE_DIRECTORY"] = stateDirectory
            } );

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                async ( ) => await service.GetServerOptions( ) );

            Assert.That( exception!.Message, Does.Contain( "symbolic link" ) );
        }
        finally
        {
            Directory.Delete( testRoot, recursive: true );
        }
    }

    [Test]
    public async Task NonLoopbackBindingWithoutAuthenticationIsRejected( )
    {
        var service = CreateService( new Dictionary<string, string?>
        {
            ["Garnet:HostAddress"] = "0.0.0.0"
        } );

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async ( ) => await service.GetServerOptions( ) );

        Assert.That( exception!.Message, Does.Contain( "authentication is required" ) );
    }

    [Test]
    public async Task NonLoopbackBindingWithShortPasswordIsRejected( )
    {
        var service = CreateService( new Dictionary<string, string?>
        {
            ["Garnet:HostAddress"] = "0.0.0.0",
            ["Garnet:Password"] = new string( 'p', 31 )
        } );

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async ( ) => await service.GetServerOptions( ) );

        Assert.That( exception!.Message, Does.Contain( "at least 32 characters" ) );
    }

    [TestCase( "not-a-size" )]
    [TestCase( "0" )]
    public async Task InvalidMemorySizeIsRejected( string memorySize )
    {
        var service = CreateService( new Dictionary<string, string?>
        {
            ["Garnet:MemorySize"] = memorySize
        } );

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async ( ) => await service.GetServerOptions( ) );

        Assert.That( exception!.Message, Does.Contain( "Garnet:MemorySize" ) );
    }

    [TestCase( "Garnet:IndexMemorySize", "128m", "Garnet:IndexMaxMemorySize", "64m" )]
    [TestCase( "Garnet:PageSize", "512m", "Garnet:MemorySize", "256m" )]
    [TestCase( "Garnet:AofPageSize", "16m", "Garnet:PageSize", "16m" )]
    [TestCase( "Garnet:AofPageSize", "64m", "Garnet:AofMemorySize", "64m" )]
    public async Task InconsistentMemorySettingsAreRejected(
        string firstKey,
        string firstValue,
        string secondKey,
        string secondValue )
    {
        var service = CreateService( new Dictionary<string, string?>
        {
            [firstKey] = firstValue,
            [secondKey] = secondValue
        } );

        await Assert.ThrowsAsync<InvalidOperationException>(
            async ( ) => await service.GetServerOptions( ) );
    }

    [TestCase( "Garnet:NetworkConnectionLimit", "0" )]
    [TestCase( "Garnet:NetworkConnectionLimit", "65536" )]
    [TestCase( "Garnet:CommitFrequencyMs", "-2" )]
    public async Task InvalidOperationalLimitIsRejected( string key, string value )
    {
        var service = CreateService( new Dictionary<string, string?>
        {
            [key] = value
        } );

        await Assert.ThrowsAsync<InvalidOperationException>(
            async ( ) => await service.GetServerOptions( ) );
    }

    [Test]
    public async Task SystemdCredentialSuppliesPassword( )
    {
        var credentialDirectory = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"credentials-{Guid.NewGuid( ):N}" );
        Directory.CreateDirectory( credentialDirectory );

        try
        {
            await File.WriteAllTextAsync(
                Path.Combine( credentialDirectory, ServerDefaults.SystemdCredentialName ),
                $"{new string( 'p', 32 )}\n" );

            var service = CreateService( new Dictionary<string, string?>
            {
                ["Garnet:HostAddress"] = "0.0.0.0",
                ["CREDENTIALS_DIRECTORY"] = credentialDirectory
            } );

            var options = await service.GetServerOptions( );

            Assert.That(
                options.AuthSettings,
                Is.TypeOf<PasswordAuthenticationSettings>( ) );
        }
        finally
        {
            Directory.Delete( credentialDirectory, recursive: true );
        }
    }

    [TestCase( "not-an-ip", "6379" )]
    [TestCase( "127.0.0.1", "0" )]
    [TestCase( "127.0.0.1", "65536" )]
    public async Task InvalidEndpointSettingsAreRejected( string address, string port )
    {
        var service = CreateService( new Dictionary<string, string?>
        {
            ["Garnet:HostAddress"] = address,
            ["Garnet:Port"] = port
        } );

        await Assert.ThrowsAsync<InvalidOperationException>(
            async ( ) => await service.GetServerOptions( ) );
    }

    [Test]
    public async Task ManagedServiceRequiresItsCredentialEvenWhenAPasswordIsConfigured( )
    {
        var missingCredential = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"missing-credential-{Guid.NewGuid( ):N}" );
        var service = CreateService( new Dictionary<string, string?>
        {
            ["Garnet:Password"] = "unused-password"
        }, missingCredential );

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async ( ) => await service.GetServerOptions( ) );

        Assert.That( exception!.Message, Does.Contain( "does not exist" ) );
    }

    private static ConfigService CreateService(
        IEnumerable<KeyValuePair<string, string?>> values,
        string? systemdCredentialFile = null )
    {
        var configuration = new ConfigurationBuilder( )
            .AddInMemoryCollection( values )
            .Build( );

        return new ConfigService(
            configuration,
            new TestHostEnvironment( TestContext.CurrentContext.WorkDirectory ),
            systemdCredentialFile );
    }
}
