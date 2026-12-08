# Tranquillity 1.2 - Release Notes

**Previous release:** `v1.1` (tagged 2026-10-29, commit `0b09871c`)
**This release:** `1.2` (release-candidate draft; final release date not assigned)
**Coverage:** changes after `v1.1` through `0068ca96ee` (2026-12-08, `v1.2-rc1`).

These notes summarize the code in the 1.2 release-candidate history compared
with the `v1.1` tag. The range includes merges of the `v1.1.2` and `v1.1.3`
hotfix lines, so installations already updated to those versions may already
have some of the fixes below.

## Highlights

- **Jolt becomes an optional region physics engine**, including vehicle support,
  native-library checks, diagnostics and scenario tests (#326-344). The shipped
  default remains ubODE.
- **Groups V2 is rebuilt** with group bans, a SQLite store, batched queries,
  cross-region change notifications and an import path from Flotsam XmlRpcGroups
  (#441-452).
- **The WebRTC voice addon grows** from spatial voice to optional avatar calls,
  group calls, conferences and moderation, with a grid session service for
  multi-process deployments (#345-365).
- **Weather and wind gain new capabilities**, including ZephyrWind and optional
  region weather volumes with script and console controls (#315, #320-322, #372).
- **Teleports, region crossings, land editing and persistence receive broad
  correctness fixes**, backed by expanded regression tests.
- **Map tiles and viewer networking improve**, with richer Warp3D rendering and
  per-network viewer address selection.

## Upgrade checklist and compatibility

1. **Back up databases and configuration before upgrading.** This release
   includes data-store fixes and Groups V2 schema migrations. Upgrade Robust
   and region servers together, and test the upgrade against a copy of
   production data first.
2. **Plan any Groups V2 migration.** XmlRpcGroups remains available, but Groups
   V2 has new migrations and a `FlotsamImportConnectionString`-based importer.
   The importer provides a dry run and is safe to repeat; follow the
   [Groups V2 rollout guide](feature/groups-rebuild/ROLLOUT-groups-v2.md).
   Configure the same Groups `SecretKey` on Robust and every region server
   using Groups V2. Hypergrid groups still use the V1 protocol.
3. **WebRTC voice remains opt-in and needs an external Janus Gateway.** The
   voice switches are off by default. For calls between separate region-server
   processes, choose either a shared `CarrierSecret` or the grid session store
   on Robust. Features that require the `slvoice` mixer need that separately
   deployed mixer; see the [voice overview](voice/overview.md) and
   [deployment guide](voice/deployment.md).
4. **Jolt is opt-in.** The default physics engine remains ubODE. To select Jolt,
   configure `physics = Jolt` and `meshing = Meshmerizer`; deploy the matching
   native runtime files with the application. The current native supports one
   job pool per process. See the [Jolt operator guide](JoltPhysics.md) for
   platform status and configuration.
5. **Rebuild custom Docker images.** The server Dockerfiles now use the .NET 10
   ASP.NET runtime base image and install native libraries needed by
   SkiaSharp. Custom images should carry the corresponding runtime and native
   dependencies.
6. **Merge configuration changes deliberately.** Preserve local settings while
   bringing in new options for Groups V2, voice, Jolt, weather and
   `[ViewerAddress]`. The .NET 10 target and Phlox/YEngine choices were already
   introduced in 1.1; they are not new migration steps for this release.

## New and expanded features

### Physics and region behavior

- Added the optional Jolt engine, using Jolt Physics for region bodies, shapes,
  ray casts, avatar movement and vehicles. Vehicle behavior can follow the
  Second Life model or the InWorldz variant. Physics scenario tests and a
  baseline harness accompany the engine (#326-344).
- Added controls for Jolt stepping, capacities, vehicles, avatar speeds,
  materials, edge handling and diagnostics. Diagnostic commands are in a
  separate assembly and are not enabled by default.
- Added an opt-in option to carry avatars riding moving objects across region
  borders. Vehicle state and rider crossings receive related fixes.
- Improved scene behavior for teleports and crossings, including retries for
  viewers that do not accept a crossing, child-agent handling, avatar arrival
  and release, and linkset part ordering.
- Strengthened server-side land and terrain handling: parcel join/divide and
  terraform restrictions are enforced, parcel landing points are kept on the
  parcel, and terrain operations validate their ranges and selections.

### Groups V2

- Added group bans and the viewer-facing `GroupAPIv1` support, improved role and
  group permission rules, and corrected group creation, ejection and notice
  behavior (#441-452).
- Added a SQLite Groups V2 store, batched membership and role queries, and
  targeted cache invalidation. Robust can notify regions of group changes so
  remote region caches do not wait for their normal expiry.
- Added a Flotsam XmlRpcGroups importer for groups, roles, memberships,
  invitations, notices and active-group records. It supports a dry run before
  writing imported data.
- Group notice attachments are handled using the sender's inventory item, and
  large group notices no longer hold up unrelated region messages.

### WebRTC voice

- Expanded `os-webrtc-janus` with avatar-to-avatar calling, group voice, ad-hoc
  conferences and conference text. These features can operate between region
  server processes using signed carriers or the optional Robust session
  service (#345-365).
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
  `iwSetWind` script function (#315).
- Added optional region weather-volume storage and script functions, plus
  console controls for weather volumes (#320-322, #372).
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

## Engineering and validation

- Added regression coverage across physics, region crossings, Groups V2, voice,
  scripting, storage, AIS and appearance baking.
- Added a Jolt scenario harness and recorded baselines for repeatable physics
  checks.
- Updated test project references and CI test execution; corrected flaky tests
  and restored additional test projects to the build.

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

## Documentation map

| Topic | Reference |
|---|---|
| Jolt physics setup and limits | [Jolt physics](JoltPhysics.md) |
| Groups V2 migration | [Groups V2 rollout](feature/groups-rebuild/ROLLOUT-groups-v2.md) |
| WebRTC voice features | [Voice overview](voice/overview.md) |
| WebRTC voice configuration | [Voice configuration](voice/configuration.md) |
| WebRTC voice deployment | [Voice deployment](voice/deployment.md) |
| Build and publish | [Building](BUILDING.md) |
| Test commands and guidance | [Testing](TESTING.md) |
