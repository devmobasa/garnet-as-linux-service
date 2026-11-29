# Garnet cache as a Linux service

A .NET 11 worker that runs [Microsoft Garnet](https://github.com/microsoft/garnet)
2.1.5, a Redis-compatible cache, as a systemd service on Ubuntu 24.04. The
release includes the service unit and installer. Published binaries include
the .NET runtime and are available for Linux x64 and ARM64.

## What is included

- systemd readiness and graceful `SIGTERM` shutdown integration
- an unprivileged `garnet` service account
- a root-owned password delivered with systemd credentials
- local-only networking, authenticated health checks, and bounded resources
- fail-closed AOF persistence and recovery enabled for production installs
- atomic, versioned installation with automatic startup rollback
- self-contained `linux-x64` and `linux-arm64` release scripts
- SHA-256 manifests, CycloneDX SBOMs, and published-binary tests

## Build and test

Install the stable .NET 11 SDK pinned in `global.json` (11.0.100 or a newer
stable .NET 11 SDK). Run these commands from the repository root on Linux.

```bash
dotnet restore GarnetService.slnx --locked-mode --disable-parallel
dotnet build GarnetService.slnx --configuration Release --no-restore
dotnet test GarnetService.slnx --configuration Release --no-build
./test/deploy/account-ownership-tests.sh
./test/deploy/environment-file-tests.sh
./test/release-script-tests.sh
```

To start the cache for local development, run the following command from the
repository root. The development configuration listens on loopback without a
password.

```bash
DOTNET_ENVIRONMENT=Development dotnet run --project src/GarnetService --configuration Release --no-build
```

Run this command in another terminal with `redis-cli` installed. Expect `PONG`.
Stop the cache with Ctrl+C in the first terminal.

```bash
redis-cli -h 127.0.0.1 -p 6379 PING
```

## Publish

Install `jq` before publishing. Create the Ubuntu 24.04 x64 release with the
following command.

```bash
./build/release.sh
```

For an ARM64 host:

```bash
./build/release.sh linux-arm64
```

The release is written to `artifacts/publish/<runtime-id>`. Each release has
the project license, dependency notices, a `SHA256SUMS` manifest, a CycloneDX
`sbom.cdx.json`, and version metadata with the source commit when built from a
Git checkout. On an x64 host, run the smoke tests with `python3` and `rg`
installed.

```bash
./test/published-binary-tests.sh artifacts/publish/linux-x64
```

The release script rejects output directories outside `artifacts/publish`.
CI packages each release as `GarnetService-<runtime-id>.tar.gz` so executable
permissions are retained when GitHub Actions artifacts are downloaded. Extract
the archive before running `sudo ./install.sh`.

## Install on Ubuntu 24.04

On the target machine, open the matching release directory or extract the
GitHub Actions artifact into a new directory. Run the installer from the
directory that contains `GarnetService` and `SHA256SUMS`.

```bash
sudo ./install.sh
```

The installer:

1. verifies the release checksum manifest;
2. creates the `garnet` system user and group;
3. installs an immutable release in `/opt/garnet/releases/<version>-<hash>`;
4. atomically switches `/opt/garnet/current` to the new release;
5. preserves configuration, credentials, and persisted data;
6. starts the service and runs an authenticated `AUTH` plus `PING` check;
7. rolls back if startup or verification fails. On an upgrade, it restores the
   previous release and systemd unit. If the service was active, the installer
   restarts it and runs the authenticated health check. If it was inactive, the
   installer restores it to its inactive state. A first install has no previous
   release to restore.

The first installation writes non-secret settings to
`/etc/garnet/garnet.env` and generates a random root-readable password at
`/etc/garnet/password`. Upgrades keep the existing settings and password. The
installer requires any existing password file to be a regular file owned by
root with mode `0600` and rejects symbolic links. The installer rejects
unversioned legacy layouts and `Garnet__MemorySize` settings of 512 MiB or
more to leave room beneath the 1 GiB unit limit.

Installation stops if a pre-existing `garnet` user or group does not have the
matching UID/GID ownership record created by this installer. It also rejects an
installer-owned user whose primary group changed or which gained supplementary
group memberships.

Inspect the service and logs with:

```bash
systemctl status garnet.service
journalctl -u garnet.service -f
```

Both probes below use the generated password and default endpoint. If you
changed `/etc/garnet/garnet.env`, use the port set by `Garnet__Port` and the
configured loopback address, such as `127.0.0.2` or `::1`. For a wildcard
bind, use `127.0.0.1` with `0.0.0.0` and `::1` with `::`.

```bash
REDISCLI_AUTH="$(sudo cat /etc/garnet/password)" redis-cli -h 127.0.0.1 -p 6379 PING
```

The installed service binds to `127.0.0.1:6379` by default. The systemd unit
denies all network traffic except localhost, so changing only
`Garnet__HostAddress` cannot expose the service. The stock unit intentionally
does not support remote clients. Remote operation requires a deliberate unit
override, TLS support, a strong password, and host firewall rules; password
authentication alone does not encrypt traffic.

The installer runs the following authenticated probe with the default settings.

```bash
sudo /opt/garnet/current/GarnetService health-check \
  --host 127.0.0.1 \
  --port 6379 \
  --password-file /etc/garnet/password
```

## Configuration

Edit `/etc/garnet/garnet.env`, then restart the service:

```bash
sudo systemctl restart garnet.service
```

| Environment variable | Default after install | Description |
| --- | --- | --- |
| `Garnet__HostAddress` | `127.0.0.1` | IP address to bind. Hostnames are not accepted. The stock systemd unit permits localhost only. |
| `Garnet__Port` | `6379` | TCP port from 1 through 65535. |
| `Garnet__MemorySize` | `256m` | Main-log memory (`LogMemorySize`). |
| `Garnet__IndexMemorySize` | `16m` | Initial hash-index memory. |
| `Garnet__IndexMaxMemorySize` | `64m` | Maximum hash-index memory; must be at least the initial size. |
| `Garnet__PageSize` | `16m` | Main-log page size; cannot exceed log memory. |
| `Garnet__AofMemorySize` | `64m` | In-memory AOF buffer before spilling to disk. |
| `Garnet__AofPageSize` | `32m` | AOF page size; at least twice the main page size, with AOF memory at least twice this value. |
| `Garnet__NetworkConnectionLimit` | `512` | Maximum simultaneous client connections, from 1 through 65535. |
| `Garnet__DataDirectory` | `/var/lib/garnet` | AOF and checkpoint base directory. Under systemd, this must remain `/var/lib/garnet` or a child path. |
| `Garnet__EnableAof` | `true` | Enables the append-only file for new production installs. |
| `Garnet__Recover` | `true` | Recovers persisted state and fails startup on replay errors. |
| `Garnet__CommitFrequencyMs` | `1000` | Issues an AOF commit every second. `0` commits each operation; `-1` requires manual commits. |
| `Garnet__WaitForCommit` | `false` | Returns before the asynchronous AOF commit completes. |

The password source precedence is:

1. `Garnet__Password` (useful for temporary local runs, but not recommended for systemd);
2. `Garnet__PasswordFile`;
3. the `garnet-password` systemd credential loaded from `/etc/garnet/password`.

That precedence applies to standalone runs. The installer rejects
`Garnet__Password` and `Garnet__PasswordFile` in `/etc/garnet/garnet.env`.
The managed service requires the credential that systemd loads from the
root-owned `/etc/garnet/password` file. Installer health checks use that same
file.

The process refuses to bind to a non-loopback address without a password of at
least 32 characters. Passwords are never stored in committed JSON configuration
or logged. Command-line configuration overrides are rejected; only service
mode, `health-check`, help, and `--version` are accepted.

Recovery is fail-closed: if Garnet cannot replay the persisted state, service
startup fails instead of accepting connections with empty or partial data.
With the installed `1000` ms commit interval and `WaitForCommit=false`, an abrupt
power loss can lose roughly the most recent second of cache writes. Graceful
shutdown and recovery should be verified before relying on persisted data.

The unit applies `MemoryHigh=896M`, `MemoryMax=1G`, `TasksMax=256`, and a restart
limit of three starts per minute. The Garnet limits above leave room beneath the
hard cgroup ceiling for connections, native allocations, and .NET runtime
overhead. Raising the store limits may require a matching, reviewed unit
override.

During synchronous AOF recovery, the service periodically extends systemd's
two-minute startup deadline. Readiness is reported only after recovery and
Garnet startup complete.

## Uninstall

From a release directory:

```bash
sudo ./uninstall.sh
```

This preserves `/etc/garnet` and `/var/lib/garnet`. To also remove the password,
configuration, persisted data, cache files, and any service account or group
created by the installer:

```bash
sudo ./uninstall.sh --purge
```

Purge records and verifies the numeric UID and GID created during installation.
Legacy unrecorded identities, and identities whose IDs have since changed, are
preserved.
