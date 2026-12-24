# Tranquillity 1.2 - Release Notes

**Previous release:** `v1.1` (tagged 2026-10-29, commit `0b09871c`)
**This release:** `1.2` (release-candidate draft; final release date not assigned)
**Coverage:** changes after `v1.1` through the first release candidate
(`0068ca96ee`, 2026-12-08) and the `[1.2]` pull requests merged into
`release/v1.2` after it: #675, #677, #679, #681, #683, #685, #688, #690, #692,
#694, #696-#699, #701-#704, #708 and #710-#717.

These notes summarize the code in the 1.2 release-candidate history compared
with the `v1.1` tag. The range includes merges of the `v1.1.2` and `v1.1.3`
hotfix lines, so installations already updated to those versions may already
have some of the fixes below.

## Highlights

- **Jolt becomes an optional region physics engine**, including vehicle support,
  native-library checks, diagnostics and scenario tests (#326, #328-330,
  #332-334, #338-344). The shipped default remains ubODE.
- **Groups V2 is rebuilt** with group bans, a SQLite store, batched queries,
  cross-region change notifications and an import path from Flotsam XmlRpcGroups
  (#441-442, #444-452).
- **The WebRTC voice addon grows** from spatial voice to optional avatar calls,
  group calls, conferences and moderation, with a grid session service for
  multi-process deployments (#345, #348, #365).
- **Weather and wind gain new capabilities**, including ZephyrWind and optional
  region wind volumes with script and console controls (#315, #320-322, #371,
  #372).
- **Teleports, region crossings, land editing and persistence receive broad
  correctness fixes**, backed by expanded regression tests.
- **Map tiles and viewer networking improve**, with richer Warp3D rendering and
  per-network viewer address selection.

## Upgrade checklist and compatibility

1. **Back up databases and configuration before upgrading.** This release
   includes data-store fixes and schema migrations (see
   [Database migrations](#database-migrations)). Upgrade Robust and region
   servers together, and test the upgrade against a copy of production data
   first.
2. **Plan any Groups V2 migration.** XmlRpcGroups remains available, but Groups
   V2 has new migrations and an importer that reads the Flotsam tables from the
   database `[Groups] FlotsamImportConnectionString` names. On Robust (or a
   standalone), `groups import flotsam dry-run` counts what would be copied
   and `groups import flotsam` copies it. A repeat run leaves groups already in V2
   as they are; `groups import flotsam update` also adds the roles, members,
   invitations and notices they lack, and should only be used before the
   regions use V2. Follow the
   [Groups V2 rollout guide](feature/groups-rebuild/ROLLOUT-groups-v2.md).
   Hypergrid groups still use the V1 protocol.
3. **Set the same Groups `SecretKey` on Robust and every region server.** Robust
   now checks it: once `[Groups] SecretKey` is set on Robust, a request without
   it is refused (HTTP 403) and logged. A key set on Robust but not on the
   regions breaks groups on those regions. With no key and no `AuthType`, Robust
   answers as before and warns at startup.
4. **WebRTC voice remains opt-in and needs an external Janus Gateway.** The
   voice switches are off by default. For calls between separate region-server
   processes, choose either a shared `CarrierSecret` or the grid session store
   on Robust. Features that require the `slvoice` mixer need that separately
   deployed mixer; see the [voice overview](voice/overview.md) and
   [deployment guide](voice/deployment.md).
5. **Jolt is opt-in.** The default physics engine remains ubODE. To select Jolt,
   configure `physics = Jolt` and `meshing = Meshmerizer`; deploy the matching
   native runtime files with the application. The current native supports one
   job pool per process. See the [Jolt operator guide](JoltPhysics.md) for
   platform status and configuration.
6. **Rebuild Docker images and update compose files.** The server Dockerfiles
   now use the .NET 10 ASP.NET runtime base image (v1.1 used .NET 8 images)
   and install `curl`, `libgdiplus` and `libfontconfig1`. The containers still
   run `dotnet <Server>.dll` directly. In `compose.yaml`:
   - the services are now `gridserver-grid`, `moneyserver` and
     `regionserver-welcome`;
   - each service binds three host folders: configuration (`CONFIGDIR`,
     read-only, at `/app/config`), logs (`LOGDIR`, at `/app/logdata`) and data
     (`DATADIR`, at `/app/data`). They default to
     `/var/opt/opensim/config`, `/var/opt/opensim/logs` and
     `/var/opt/opensim/data`, and must exist before the services start;
   - the grid server reads `GridServer.Grid.ini`, the money server
     `MoneyServer.ini`, and the region server `RegionServer.ini` and the folder
     `regions/Welcome/`, all from the configuration folder.
   - inside the container `CONFIGDIR=/app/config` is also the region
     configuration and relative-include root. Provide the required include files
     there and configure writable paths for region files and console history.
     `DATADIR=/app/data` is the root for user-statistics `wwwroot` files.

   Check the ports each service publishes against your `Regions.ini`. See
   [Building](BUILDING.md).
7. **Start scripts run the server in the foreground.** `region-start.sh`,
   `grid-start.sh` and `service-start.sh` no longer start `screen`: they
   replace themselves with the server process. Run them under systemd,
   `screen` or `tmux` as you prefer. The `*-command.sh` and `*-stop.sh` scripts
   are no longer shipped. `CONFIGDIR` now defaults to `/app/config` (it was
   `$HOME/config`); set it when your configuration is elsewhere.
8. **Name the configuration file when starting a server by hand.** Start the
   region server with `--inifile RegionServer.ini` and the grid server with
   `--inifile GridServer.ini`. Without `--inifile`, the region server reads
   `OpenSim.ini` and the grid server `OpenSim.Server.GridServer.ini`, so a
   `RegionServer.ini` or `GridServer.ini` beside them is not read.
9. **A first start without a terminal needs the estate owner preset.** A server
   started with `--background`, as a service, or with its input redirected now
   answers a startup question with its default and says so on the console. A
   question with no default (the estate owner's password and email) stops
   startup with an error naming it. Set `[Estates] DefaultEstateName`,
   `DefaultEstateOwnerName`, `DefaultEstateOwnerUUID`,
   `DefaultEstateOwnerEMail` and `DefaultEstateOwnerPassword`, and create
   `Regions/Regions.ini`, before the first unattended start.
10. **Move customised static files from `data/` to `wwwroot/`.** The region
    server's shipped files (`avataranimations.xml`, `sim.html`, `sim.css`,
    `prototype.js`, `updater.js`) are now read from `wwwroot/`. A customised
    `data/avataranimations.xml` is no longer read.
11. **Carry script state over to the new install.** Script state is kept on
    disk in the region server's directory, not in the database: Phlox's in
    `ScriptEngines/Phlox/state/script_state.db`, YEngine's in its
    `ScriptEngines/` folder. A new version installed into a clean directory
    starts every script from `state_entry`, and a rollback to the old install
    brings back that install's older saved state. Copy `ScriptEngines/` from
    the old install before the first start, or set `[InWorldz.Phlox]` and
    `[YEngine] ScriptEnginesPath` to a folder outside the install. See
    [Where Phlox keeps its files](PhloxSetup.md#where-phlox-keeps-its-files).
12. **Review trusted control-plane hosts.** `ControlPlaneTrustedHosts` is now
    read from both `[Network]` and `[Security]`. Entries with a port
    (`robust:8003`, `[fd00::1]:8003`), bare IPv6 addresses and URLs now trust
    the host they name; before, such an entry trusted only this machine. A
    name that cannot be looked up, or an entry with no host, is a startup
    warning, and the startup line lists the trusted addresses. A child
    agent's position update now needs the agent's session, and a script's
    XML-RPC call to its own host is no longer treated as a trusted caller. See
    [Hardening](security/Hardening.md).
13. **`[Network] bind_ip_address` now applies.** When set, every HTTP and HTTPS
    listener of the process binds to that address, including ports that
    modules open later. A value that is not an IP address stops startup with
    an error. Empty or unset keeps the old behaviour (every interface).
    `[RemoteAdmin] bind_ip_address`, when unset, now follows it.
14. **Merge configuration changes deliberately.** Preserve local settings while
    bringing in new options for Groups V2, voice, Jolt, weather and
    `[ViewerAddress]`. The .NET 10 target and the `[Startup]
    DefaultScriptEngine` choice between Phlox and YEngine were already in 1.1.
    New in 1.2 is the per-script engine choice, `[Startup]
    ScriptEngineChoice`, which is on by default (see
    [Changed defaults](#changed-defaults)).
15. **Replace the placeholder passwords and keys.** Some shipped settings
    carry placeholder values that are the same in every copy, among them
    `[RemoteAdmin] access_password = unknown`, the REST console login
    (`ConsoleUser`/`ConsolePass`) and the certificate passwords
    (`mycertpass`). Most are used only when their feature is on. Before a
    server can be reached from other machines, set your own values: the list
    is in [Settings to set before going live](security/Hardening.md#settings-to-set-before-going-live).
16. **Configure authenticated legacy service channels.** Deployments using
    the DTL/NSL MoneyServer must set the same `MoneyServerAccessKey` of at
    least 32 characters in the MoneyServer's `[MoneyServer]` section and
    every participating region's `[Economy]` section. Deployments using the
    legacy grid WebRTC connector must set the same `GridServiceAccessKey` of
    at least 32 characters in `[WebRtcVoice]` on every participating region
    and grid server. Keep these values out of source control. Without a valid
    key, the affected connector is disabled.
    `enabled_methods = all` no longer exposes the RemoteAdmin
    `admin_console_command`; include it explicitly in `enabled_methods` if
    required.

### Database migrations

The stores migrate themselves at startup. Large tables take time, so plan for
it on production data:

- MySQL: InventoryStore 9 (`thumbnailID` and `isFavorite` on
  `inventoryitems` and `inventoryfolders`; slow on large inventory tables),
  RegionStore 71-72, GridStore 11, UserAccount 8, and Groups V2
  (`os_groups_Store`) 4-6. Groups V2 version 6 converts the eight
  `os_groups_*` tables to `utf8mb4` (`ROW_FORMAT=DYNAMIC`), so group, role and
  notice text can hold any character. Group names that differ only by an
  emoji now count as the same name. It needs MySQL 5.7 or MariaDB 10.2 or
  later.
- PostgreSQL: InventoryStore 12, RegionStore 62-63, GridStore 10, UserAccount
  6-7, MuteListStore 2, and `os_groups_Store` 5-6.
- SQLite: RegionStore 47-49, UserAccount 4-5, XInventoryStore 4, a new
  offline IM store (`IM_Store` 1), and a new Groups V2 store (`os_groups_Store`
  1-2, in `groups.db`).
- A migration step that fails is now logged as a warning naming the store,
  the version and the database error. The version is still recorded, so such
  a change must be fixed by hand.
- When several servers share one MySQL/MariaDB or PostgreSQL database and
  start together, one server at a time migrates a store. The others log that
  they are waiting, again every 30 seconds, and wait with no time limit; then
  they read the version again and find nothing left to do (#694).

### Changed defaults

- **Console log level:** the console shows Information and above (it was
  Debug). The log file still starts at Debug. Levels are set in the
  `Logging:LogLevel` section of `appsettings.json` in the folder the server is
  started from; `set log level <level>` changes the console until the next
  start.
- **`[Startup] ScriptEngineChoice = true`** (new): a script keeps the engine a
  person chooses for it (a save with `engine:<Name>`, or `osSetScriptEngine`).
  `ScriptEngineChoiceNoMod = false` keeps owners from choosing the engine of
  scripts they cannot edit.
- **`[Startup] MinWorkerThreads = 128`** (new, pending): only if #700 is
  merged before the release. The region server would raise the .NET thread
  pool's minimum of worker threads, so busy regions do not wait seconds for a
  thread; `0` would keep the runtime's default. The release candidate does not
  have this setting.
- **`[Startup] LoginConnectWaitSeconds = 120`** (new): a login whose viewer
  never connects to the region is closed and the user logged out after this
  many seconds.
- **`SensorMaxResults`** is 32 (it was 16), for both Phlox and YEngine.
- **Asset cache:** the `[AssetCache]` defaults are now in
  `RegionServerDefaults.ini`, and `Include-FlotsamCache` is commented out in
  `GridCommon.ini.example` and `StandaloneCommon.ini.example`. Copy
  `FlotsamCache.ini.example` to `FlotsamCache.ini` and include it only to
  change them. An existing configuration that includes `FlotsamCache.ini`
  keeps working.
- **Server-side baking:** `Standalone.ini` and `StandaloneHypergrid.ini` now
  enable `AppearanceServiceInConnector` on the public port, with an
  `[AppearanceService]` section and `AgentAppearanceServiceURL`. On Robust,
  `[AppearanceService]` reads bakes through `[AvatarService]` and
  `[AssetService]` unless you name other services, so a grid on FSAssets serves
  bakes. `[Appearance] MaxConcurrentBakes` limits how many bakes run at once
  (default a quarter of the cores, at least 1), and the same bake is made once
  and shared (#702).
- **OSSL:** `osslDefaultEnable.ini` adds `Allow_osSetScriptEngine` (estate
  managers and estate owner, plus parcel owners when `osslParcelO` is set) and
  `Allow_osWindVolumeCreate` / `Allow_osWindVolumeRemove` (estate managers,
  estate owner and gods).
- **"Disable scripts"** in the region or estate tools now pauses scripts with
  their state instead of removing them; allowing scripts again resumes them.
- **SQLite:** a statement now waits up to 30 seconds for another connection's
  lock on the same file instead of failing with "database is locked". A
  connection string that sets `BusyTimeout` keeps its own value (#703).
- **Offline IM:** without `OfflineMessageURL`, "Offline Message Module V2"
  keeps messages in the database `[DatabaseService]` names, and SQLite now has
  a store for them. If the store cannot be loaded, offline messages are off
  and the region logs an error instead of stopping.

New settings worth knowing: `[Startup] ChildPresenceWaitSeconds` (30),
`RootAgentWaitSeconds` (25) and `TimerResolutionMs` (Windows only, 0);
`[Network] OutboundDisallowForUserScriptsExceptRefreshMinutes`;
`[EntityTransfer] ScriptRezzedObjectsDieAtEdge` and
`EnableStandingRiderCrossing` (both off); `[Hypergrid] AllowPrivateGrids`;
`[Weather]`; `[Jolt]`; `[ViewerAddress]`; and on Robust,
`[UserAgentService] PublicAddress`, `DnsServers` and
`ExternalIPRefreshMinutes`, and `[ServiceList] VoiceSessionConnector` with
`[WebRtcVoiceSessionService]`.

## New and expanded features

### Physics and region behavior

- Added the optional Jolt engine, using Jolt Physics for region bodies, shapes,
  ray casts, avatar movement and vehicles. Vehicle behavior can follow the
  Second Life model or the InWorldz variant. Physics scenario tests and a
  baseline harness accompany the engine (#326, #328-330, #332-334, #338-344).
- Added controls for Jolt stepping, capacities, vehicles, avatar speeds,
  materials, edge handling and diagnostics. Diagnostic commands are in a
  separate assembly and are not enabled by default.
- Added an opt-in option, `[EntityTransfer] EnableStandingRiderCrossing`, to
  carry avatars riding moving objects across region borders. Vehicle state and
  rider crossings receive related fixes.
- Improved scene behavior for teleports and crossings, including retries for
  viewers that do not accept a crossing, child-agent handling, avatar arrival
  and release, and linkset part ordering.
- Strengthened server-side land and terrain handling: parcel join/divide and
  terraform restrictions are enforced, parcel landing points are kept on the
  parcel, and terrain operations validate their ranges and selections.

### Groups V2

- Added group bans and the viewer-facing `GroupAPIv1` support, improved role and
  group permission rules, and corrected group creation, ejection and notice
  behavior (#441-442, #444-452).
- Added a SQLite Groups V2 store, batched membership and role queries, and
  targeted cache invalidation. Robust can notify regions of group changes so
  remote region caches do not wait for their normal expiry.
- Added a Flotsam XmlRpcGroups importer for groups, roles, memberships,
  invitations, notices and active-group records, run with the Robust console
  command `groups import flotsam [dry-run] [update]`. A dry run counts what
  would be copied before anything is written. The import reports groups the
  store refuses and sets active groups V2 lacks (#675).
- Group notice attachments are handled using the sender's inventory item, and
  large group notices no longer hold up unrelated region messages.

### WebRTC voice

- Expanded `os-webrtc-janus` with avatar-to-avatar calling, group voice, ad-hoc
  conferences and conference text. These features can operate between region
  server processes using signed carriers or the optional Robust session
  service (#345, #348, #365).
- Added optional group and parcel voice moderation, session limits, room
  cleanup, request timeouts and improved cleanup after failed Janus requests.
- Added optional spatial-mixer features: visibility feeds, join capabilities,
  position feeds and NPC voice connectors. These require the compatible
  `slvoice` Janus mixer; position reporting is observe-only.
- Janus credentials are not written to logs. Voice is disabled unless
  configured, and the stock Janus AudioBridge does not provide the mixer-only
  spatial controls.

See the [voice configuration reference](voice/configuration.md) for the full
list of switches and defaults.

### Weather, maps and viewer networking

- Added ZephyrWind, with terrain-shaped, elevated and underwater wind, and the
  Phlox script function `iwSetWind` (#315).
- Added optional region wind volumes, off by default (`[Weather] enabled =
  false`): scripts owned by the estate owner, an estate manager or a god can
  add wind to a sphere or cylinder for a limited time (Phlox
  `iwWindVolumeCreate`, YEngine `osWindVolumeCreate`). Volumes are kept in
  memory only and are gone when the region restarts. The console commands
  `weather volumes` and `weather clear` list and remove them (#320-322, #371,
  #372).
- Improved Warp3D map tiles with terrain relief, antialiasing, tree foliage
  colours and PBR material colours. Fixed JPEG 2000 map-image output and reduced
  unnecessary texture decoding and terrain fetches.
- Added `[ViewerAddress]` address selection so viewers connecting from
  different networks can receive an appropriate region address. Address
  hostnames can use configured DNS servers (#302, #327).

### Scripting and viewer compatibility

- Filled in Phlox and YEngine behavior gaps and corrected script API results,
  state transitions, event counts, prim parameters and script-engine selection
  responses.
- Improved handling of stopped and reset Phlox scripts, including preserving
  stopped state across reset and restart.
- Fixed viewer-facing inventory and appearance behavior, including AIS item
  and asset handling, server-side baking for Hypergrid visitors, outfit bake
  inputs, object animations and material texture retrieval.
- Kept permission and object state consistent across scene changes, including
  object collection, attachment derez, friend permissions and linkset updates.

## Storage, services and operational improvements

- Improved PostgreSQL asset and inventory operations, including filesystem
  asset lookup/import/delete paths, metadata paging, mutelist migrations and
  transaction handling.
- Corrected SQLite region link-number persistence, mask-column handling and
  user-account lookups. Improved MySQL asset-store transactions and related
  asset metadata operations.
- Improved filesystem asset-store failure reporting and handling of damaged
  files, failed writes and expired cache entries.
- Improved login and logout cleanup, offline status recovery, console-client
  login, status-page output, HTTP error handling and landmark teleports.
- Improved startup and deployment behavior for Docker images and CI workflows.
  The solution remains on .NET 10.
- Legacy MoneyServer and grid WebRTC requests require authenticated,
  replay-protected service channels. See the upgrade checklist for their keys.
- Inventory, group, bake and object-purchase operations use server-side owner,
  membership, path and sale-state checks. Failed no-copy consumption rolls back
  the recipient copy or rezzed object.
- Console configuration output, plugin-load errors and inventory-archive
  command history redact or omit credential values. Remote region persistence
  validates canonical path containment, and `admin_console_command` requires
  explicit RemoteAdmin method enablement.
- Web login keys are consumed atomically and authentication password updates
  no longer replace unrelated authentication fields.

### Fixes after the first release candidate

- Groups V2 on MySQL stores text in any script, including emoji (#677). The
  Flotsam import reports groups the store refuses, can catch up groups it
  copied, and sets active groups V2 lacks (#675).
- A SQLite account store adds an account column that a failed migration left
  out (#679).
- Offline IM: a region restart no longer turns offline messages off for the
  whole server (#681), and an IM sent while the recipient's viewer is logging
  out is stored offline (#688).
- Server-side baking: a resident who logs out during the login bake is skipped
  quietly (#683); the same bake is made once and at most `MaxConcurrentBakes`
  run at once (#702).
- A new grid user's first position and home are written without an error
  (#685).
- A region or Robust whose database has no Experience store (anything but
  MySQL) logs one warning, "Experiences are not available", instead of three
  errors, and runs without experiences (#692).
- Fixed errors from an avatar set up or closed while another thread uses it
  (#696, #701).
- Teleports: an avatar that teleports back is not closed by the old region's
  delayed close (#697), and a teleport within a region moves the avatar before
  telling the viewer (#704).
- Under load: a client's packet queue gives its thread back when it is empty
  (#698), and a SQLite statement waits for another connection's lock (#703).
  Raising the thread pool's minimum (#700) is pending; see
  [Changed defaults](#changed-defaults).
- Shared databases: one server at a time migrates a store (#694).
- Docker Compose: the region service starts and publishes its ports (#708),
  and GridServer and MoneyServer read only their own ini (#710).
- Configuration and documentation: `config-include/osslEnable.ini` is shipped
  so the default include exists (#711); the Groups V2 rollout guide's
  `groups-scale.sql` script is added (#712); stale statements in `README`, the
  shipped ini files, `BUILDING.md`, `TESTING.md`, the CI notes and these notes
  are corrected (#713-#716); the hardening guide lists the placeholder settings
  to set before going live (#717).

## Engineering and validation

- Added regression coverage across physics, region crossings, Groups V2, voice,
  scripting, storage, AIS and appearance baking.
- Added a Jolt scenario harness and recorded baselines for repeatable physics
  checks.
- Updated test project references and CI test execution; corrected flaky tests
  and restored additional test projects to the build (#690, #699).

These notes summarize the changes in the Git range; they do not claim a fresh
full solution build, full test run or live viewer/grid validation for this
release-candidate draft.

## Known limitations

- Jolt is optional and is not the shipped default. Its native runtime is not
  available for musl-based Linux, and the current native library supports one
  job pool per process. See [Jolt physics](JoltPhysics.md) for tested
  platforms and deployment details.
- Groups V2 is separate from the retained XmlRpcGroups module. Hypergrid group
  operations still use the V1 protocol.
- WebRTC voice requires a separately operated Janus Gateway. Mixer-specific
  features require the compatible `slvoice` plugin; position feeds report
  observations and do not enforce positions.
- Experiences need a MySQL database; with another database the region and
  Robust run without them.

## Documentation map

| Topic | Reference |
|---|---|
| Jolt physics setup and limits | [Jolt physics](JoltPhysics.md) |
| Groups V2 migration | [Groups V2 rollout](feature/groups-rebuild/ROLLOUT-groups-v2.md) |
| WebRTC voice features | [Voice overview](voice/overview.md) |
| WebRTC voice configuration | [Voice configuration](voice/configuration.md) |
| WebRTC voice deployment | [Voice deployment](voice/deployment.md) |
| Control-plane trusted hosts | [Hardening](security/Hardening.md) |
| Build and publish | [Building](BUILDING.md) |
| Test commands and guidance | [Testing](TESTING.md) |
