# git clone

get or update source from git

 `git clone https://github.com/OpenSim-NGC/OpenSim-Tranquillity.git`
  
### Building
 Prebuild is no longer used.  There is a top level Solution (sln) and csproj files for each
 of the projects in the solution. The projects are designed to be publishable, which
 optimizes the build for a specific platform:
 
 To run a build from a CLI run:

 dotnet publish --configuration Debug -r linux-x64
 dotnet publish --configuration Release -r linux-x64

 dotnet publish --configuration Debug -r win-x64
 dotnet publish --configuration Release -r win-x64

If no configuration is specified the default is a release build. If no platform is specified default 
is the platform being used for the compilation.

The output from the publish of each server will be in
Source/<Project>/bin/<Configuration>/net10.0/<platform>/publish/, for example
Source/OpenSim.Server.RegionServer/bin/Release/net10.0/linux-x64/publish/.

Where Configuration is either Debug or Release and Platform is either linux-x64 or win-x64 as shown above.

For running and writing tests (including YEngine state-load telemetry), see [TESTING.md](TESTING.md).

For the completed solution warning cleanup, verification commands and excluded-project backlog, see
[WarningCleanup.md](WarningCleanup.md).

## Plugin discovery

Plugin discovery now always uses DotNetCorePlugins. The old `PluginDiscovery`
setting and `OPENSIM_PLUGIN_DISCOVERY` override are no longer used.

Either configuration will do a NuGet restore (dotnet restore) to restore any required NuGet package references prior to
kicking off a build using a current version of msbuild.  The Csproj and SLN files are all designed to use the new
format for Msbuild which is simplified and really directly replaces what prebuild provided.

Configure. See below

For rebuilding and debugging use the dotnet command options
  *  clean:  `dotnet clean`
  *  restore: dotnet restore
  *  debug:   dotnet publish --configuration Debug
  *  release: dotnet publish --configuration Release

# NuGet restore and Docker builds #

The repository's `nuget.config` uses nuget.org. Restore and build with the .NET
SDK version specified by `global.json`:

```bash
dotnet restore
dotnet build --configuration Debug
```

To build the GridServer, MoneyServer and RegionServer images, run from the
repository root:

```bash
docker compose build
```

The Dockerfiles use the .NET 10 SDK and runtime images. Restore requires access
to nuget.org; GitHub credentials are not required with the included NuGet configuration.

### Container startup and optional mounts

The container entrypoints run the servers directly (`dotnet <Server>.dll`), with the
arguments given in `compose.yaml`. Compose bind-mounts three host directories into each
service. They must exist, since Compose does not create them:

| variable | default | mounted at |
|---|---|---|
| `CONFIGDIR` | `/var/opt/opensim/config` | `/app/config` (read-only) |
| `LOGDIR` | `/var/opt/opensim/logs` | `/app/logdata` |
| `DATADIR` | `/var/opt/opensim/data` | `/app/data` |

Under Compose, GridServer reads `/app/config/GridServer.Grid.ini`. RegionServer reads
`/app/config/RegionServer.ini`, its packaged `RegionServerDefaults.ini`, and
the `.ini` files in `/app/config/regions/Welcome`. MoneyServer reads
`/app/config/MoneyServer.ini`. GridServer and MoneyServer are started with
`--inidirectory ""`, as the start scripts do, so they do not read the other `.ini` files
in `/app/config` (such as `RegionServer.ini`); use includes as needed.

The start scripts in `Scripts/` (`grid-start.sh <name>`, `region-start.sh <name>` and
`service-start.sh` for MoneyServer, which takes no name) start the servers the same way
outside Compose. They default `CONFIGDIR` to `/app/config`; it and `CONFIGFILE` can be
overridden. RegionServer's script also accepts `DEFAULTCONFIG` and `REGIONDIR`. The
directories and selected configuration must exist. Set `SERVER_NAME` if the hostname
cannot be resolved to the fully qualified name required by your configuration. The
scripts run the server in the foreground; the screen-based command and stop scripts no
longer ship, so use `screen`, `tmux` or a service manager yourself if you need one.
The servers use a local interactive console, so Compose allocates a TTY, keeps
stdin open, and allows 60 seconds for shutdown. When using `docker run`, use `-it`
for the console and `--stop-timeout 60` to allow time for shutdown.

To supply host directories, create separate config and log directories for each
server, then set their absolute paths and use the optional Compose file:

```bash
export GRID_CONFIG_DIR=/path/to/grid/config
export GRID_LOG_DIR=/path/to/grid/logs
export MONEY_CONFIG_DIR=/path/to/money/config
export MONEY_LOG_DIR=/path/to/money/logs
export REGION_CONFIG_DIR=/path/to/region/config
export REGION_LOG_DIR=/path/to/region/logs

docker compose -f compose.yaml -f compose.mounts.yaml up
```

The override uses the same service names as `compose.yaml` (`gridserver-grid`,
`moneyserver` and `regionserver-welcome`) and replaces only their `/app/config` and
`/app/logdata` mounts; `/app/data` still comes from `DATADIR`. If you rename a service
in `compose.yaml`, rename it in `compose.mounts.yaml` too.
All six directory variables and directories are required when using this override,
even when starting just one service. Config directories are mounted read-only at
`/app/config`. Any referenced include files must also be accessible inside the
container.

The `Util` directory helpers also accept process environment variables. An unset
or empty variable retains the existing `.` (working-directory) default:

| variable | helper | use |
|---|---|---|
| `HOMEDIR` | `homeDir()` | Home directory |
| `CONFIGDIR` | `configDir()` | Base for region configuration and includes; `assetsDir()` and `inventoryDir()` use its `assets` and `inventory` subdirectories |
| `DATADIR` | `dataDir()` | Base for the user-statistics `wwwroot` resources |

Relative values are resolved against the process working directory. The images set
`CONFIGDIR=/app/config` and `DATADIR=/app/data` inside the container. Compose's
host-side variables of the same names choose mount sources, not those container
values. RegionServer uses the absolute `/app/RegionServerDefaults.ini` path for
its packaged master file; relative includes must exist under `/app/config`.
Region and estate loaders and console history may write under the config directory,
so a read-only mount requires suitable writable paths or other configuration.
`DATADIR=/app/data` requires the relevant `wwwroot` files there if user statistics
are enabled; it does not automatically redirect database files or caches.

Log directories are mounted at `/app/logdata`. The images run as the `app`
user (UID 1654 in the current images), so each host log directory must be
writable by that user. Config directories must be readable by it. The images
default `LOGDIR` to `/app/logdata`; it can be overridden with an environment
variable. Without the mount, logs there are lost when the container
is removed.

The mounts do not automatically redirect database files, caches, region
configuration, or explicitly configured log paths. Point those at `/app/data` (or
another mounted path) in your configuration where persistence is needed, and back up
external databases independently. The RegionServer's packaged web resources are in
`/app/wwwroot`; do not mount over it.

# Configure #
The steps below are for the RegionServer, in the directory it was published to (see above). Its settings
come from `RegionServerDefaults.ini`, which holds every default and should not be edited, and the files you
give it on top of that. Only settings you change go in your own files.

## Standalone mode ##
1. Copy `RegionServer.ini.example` to `RegionServer.ini`, and check the `[Const]` section for your case.
2. In the `[Architecture]` section at the end of `RegionServer.ini`, keep `config-include/Standalone.ini`,
   or use `config-include/StandaloneHypergrid.ini` instead if you want Hypergrid.
3. Copy `config-include/StandaloneCommon.ini.example` to `config-include/StandaloneCommon.ini`. It sets the
   database and the services the region uses. It uses SQLite by default, which needs no setup; MySQL,
   MariaDB and PostgreSQL are optional. Experiences are stored only in MySQL or MariaDB, so with SQLite
   the region runs but logs `Experiences are not available: OpenSim.Data.SQLite.dll has no Experience store`
   at startup and experiences are unavailable.
4. Start the region server with your file:

   ```sh
   dotnet OpenSim.Server.RegionServer.dll --inifile RegionServer.ini
   ```

   `Scripts/region-start.sh <name>` starts it with `$CONFIGDIR/RegionServer.ini` and reads the `.ini` files
   in `$CONFIGDIR/regions/<name>/` instead of a `config/` folder (see the Docker section above).

## Grid mode ##
Each grid may have its own requirements, so follow your grid's instructions. In general:

1. Copy `RegionServer.ini.example` to `RegionServer.ini`, and check the `[Const]` section for your case.
2. In the `[Architecture]` section, use `config-include/Grid.ini`, or `config-include/GridHypergrid.ini` if
   the grid uses Hypergrid.
3. Copy `config-include/GridCommon.ini.example` to `config-include/GridCommon.ini` and set the grid's
   service addresses as the grid tells you.
4. Start it as in standalone mode.

If the region server stops at startup with `No StorageProvider configured`, the `StandaloneCommon.ini` or
`GridCommon.ini` file from step 3 is missing.

# Runtime memory settings (opt-in) #

RegionServer, GridServer and MoneyServer run with workstation GC, concurrent GC and the
.NET runtime's default thread-pool limits; that is today's behaviour and it stays the
default. An operator on a small host can opt in to the knobs below without editing any
shipped file (`runtimeconfig.template.json` and the built `*.runtimeconfig.json` included):
the .NET runtime reads these as process environment variables, which take effect for a
single deployment (a container's `environment:`/`-e`, a systemd unit's `Environment=`, or
the shell that starts the binary) and override the compiled-in configuration. See
[.NET runtime configuration settings](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/).

Number values are read differently in each place: a `runtimeconfig.json`/`runtimeconfig.template.json`
property takes a decimal number, while the same setting as a `DOTNET_`-prefixed environment variable
is read as **hexadecimal**, with or without a leading `0x` ([.NET runtime configuration
settings](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/), "Ways to specify the
configuration"; this is Microsoft's general rule for numeric settings, not something the heap-limit
variables alone state). The two heap-hard-limit variables below name "hexadecimal value" in their own
documentation, so a decimal value sets the wrong limit. `DOTNET_GCConserveMemory` falls under the
same general rule but its own page does not call hex out by name for it; since its only valid values
are the single digits 0-9 (the same digit in hex and in decimal), the distinction makes no practical
difference for it.

| setting | variable | what it costs or saves |
|---|---|---|
| Server GC | `DOTNET_gcServer=1` (`0` workstation GC / `1` server GC; not a hexadecimal value) | A separate GC heap and thread per CPU core instead of one shared heap. Raises throughput on a busy, many-core host and raises memory use. Leave at the default (`0`, workstation GC) on a small host; see the measured effect below. |
| Conserve memory | `DOTNET_GCConserveMemory=9` (valid range `0`-`9`; see the hex note above) | Trades GC pause time and throughput for a smaller heap budget on workstation GC. `0` (default) favours throughput; higher values shrink the committed-but-not-resident portion of the heap at the cost of more frequent, longer collections. See [GCConserveMemory](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#conserve-memory) and the measured effect below. |
| Heap hard limit (bytes) | `DOTNET_GCHeapHardLimit=<hexadecimal bytes>` | Caps committed GC memory instead of leaving it unbounded (today: no hard limit). Protects a small host from a runaway heap at the cost of an `OutOfMemoryException` instead of growth if the limit is too low. Worked example: a 200 MiB limit is `209715200` as the `runtimeconfig.json` decimal value, `DOTNET_GCHeapHardLimit=0xC800000` (or `C800000`) as the environment variable. See [GCHeapHardLimit](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#heap-limit). |
| Heap hard limit (percent) | `DOTNET_GCHeapHardLimitPercent=<hexadecimal percent, 1-100>` | Caps committed GC memory as a share of physical memory instead of a byte count. Writing the percentage in decimal sets the wrong limit: `=90` is read as hex `0x90` (144), outside the valid 1-100 range. Worked example: a 90% limit is `90` as the `runtimeconfig.json` decimal value, `DOTNET_GCHeapHardLimitPercent=0x5A` (or `5A`) as the environment variable. See [GCHeapHardLimitPercent](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#heap-limit). |
| Invariant globalization | `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` (`0` access cultural data / `1` invariant mode; not a hexadecimal value) | Skips loading ICU and switches all culture-sensitive string comparison and formatting to ordinal/invariant rules. Saves that memory (shared file pages on Windows; a real process cost on Linux, where ICU is not already resident) but changes string sorting, casing and formatting for any culture-sensitive text. See [Invariant mode](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/globalization#invariant-mode). |

These are runtime knobs, not `RegionServer.ini`/`GridServer.ini`/`MoneyServer.ini` settings: they
take effect before OpenSimulator's own configuration is read, and `config show` on the
console does not list them.

### Measured effect (RegionServer)

Measured with Windows process private bytes and .NET's own committed-GC-memory counter
(`dotnet-counters`, `dotnet.gc.last_collection.memory.committed_size`), 60 seconds after the
region(s) reported ready, on one 256 m region and on four 256 m regions sharing one
RegionServer process (RegionServer can host several regions in one process, sharing one GC heap
between them).

| configuration | 1 region, private bytes | 1 region, GC committed | 4 regions, private bytes | 4 regions, GC committed |
|---|---:|---:|---:|---:|
| today's behaviour (the bug in effect: workstation GC regardless of the template) | 86.4 MiB (1 start) | not measured | 191.6 MiB (1 start) | not measured |
| server GC as the templates intended (`DOTNET_gcServer=1`) | 105.6 MiB (1 start) | not measured | 235.8 MiB (median of 2 starts: 234.6, 237.0) | 74.0 MiB (median of 2 starts: 71.4, 76.5) |
| workstation GC, `DOTNET_GCConserveMemory=9` | 73.8 MiB (1 start) | not measured | 194.8 MiB (median of 2 starts: 196.2, 193.3) | 62.5 MiB (median of 2 starts: 62.5, 62.6) |

Each cell is one or two starts, as marked, and readings at one size vary by several MiB between
starts. Server GC cost about 19 MiB more than today's behaviour with one region and about 44 MiB
more with four. `GCConserveMemory=9` showed 12.6 MiB less than today's behaviour with one region
and no saving with four.
