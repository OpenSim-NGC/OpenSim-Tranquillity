# Security hardening guide

This guide describes the operational requirements for the security hardening in this branch. Read it before deploying the changes to a production grid.

## Control-plane trust

OpenSim exposes public HTTP endpoints for viewers and Hypergrid interoperability. Some of those endpoints are also used as an internal control plane. The hardening separates the two:

- Public viewer and federation traffic remains available where required.
- High-impact control-plane requests are accepted only from explicitly trusted simulator and service hosts.
- No implicit trust domain is inferred from grid topology, region coordinates, a shared message key, or a Hypergrid identity.

For the active region control-plane checks, configure trusted peer addresses in `[Network]` on each destination region:

```ini
[Network]
ControlPlaneTrustedHosts = 10.20.0.10, 10.20.0.21, 10.20.0.22
```

The region control-plane endpoints read trusted hosts from both `[Network]` and `[Security]`. An entry may be an address (`10.20.0.10`, `fd00::1`), an address with a port (`10.20.0.10:8003`, `[fd00::1]:8003`), a hostname with or without a port (`robust`, `robust:8003`), or a URL (`http://robust:8003`); the local `[Network] hostname` is read the same way. Address ranges are not supported. A hostname is looked up when the service starts, and again when a call from an untrusted address arrives, at most once a minute: a host that was not up yet at startup, or that moved, is trusted without a restart, and a lookup that fails keeps the addresses last found. An entry that names no host, or whose name cannot be looked up, is logged as a warning and trusts nothing until it is found; the startup line `Trusted control-plane addresses:` lists every address in use. The service checks the actual TCP peer address and does not use `X-Forwarded-For`. `/assets` and `/xinventory` are currently excluded from control-plane checks.

The configured local `[Network] hostname` is also trusted. This keeps same-host multi-region deployments working when regions contact each other through the host's LAN name instead of loopback.

Add the actual source addresses of:

- Every region/simulator that can create child agents, cross objects, announce neighbours, or relay friendship state to this process.
- ROBUST/GridServer hosts that send privileged control-plane requests to regions.
- Any trusted reverse proxy only when it is the direct TCP peer of the service.

Do not add public client networks, arbitrary foreign Hypergrid grids, or broad internet ranges.

### Grid login and child-agent `403` diagnosis

Viewer login requests to the XML-RPC/LLSD login endpoint are not directly gated by `ControlPlaneTrustedHosts`. However, a successful grid login still requires the login service to create the root agent on the selected region with `POST /agent/<avatar-id>/...`. If credentials are accepted but the login finishes with `403`, add the login service or ROBUST/GridServer host's actual outbound IP address to `ControlPlaneTrustedHosts` on the destination region host.

A child-agent create is `POST /agent/<avatar-id>/...` from the source simulator to the destination simulator. If a crossing, teleport, or visibility update fails with `403`, add the **source simulator's outbound IP address** to `ControlPlaneTrustedHosts` on the destination simulator.

### Neighbour hello `404` diagnosis

Neighbour startup sends `POST /region/<region-id>/...` to the neighbouring simulator. An untrusted caller deliberately receives `404 NotFound` so the endpoint is not exposed to scanners. A log entry such as `Exception on DoHelloNeighbourCall from Skye Garden back to Musings ... 404` uses confusing legacy wording: the first named region is the HTTP destination. In that example, add the outbound source address of **Musings** to `ControlPlaneTrustedHosts` on **Skye Garden**.

If the two regions run on different hosts, configure each destination host to trust the other host's actual outbound address. If they run in the same process or host via loopback, no entry is normally required.

If each region has its own per-region `.ini` with a `[Network]` section, verify that the destination process logs the expected `Trusted control-plane addresses` line at startup. Put `ControlPlaneTrustedHosts` in the per-region file if the shared setting is not present after per-region overrides are merged.

This is expected fail-closed behavior. There is no separate domain-association configuration. In a multi-host grid, each region should normally list all region-service hosts and relevant ROBUST hosts. A one-host standalone commonly needs no setting for the region control-plane endpoints because loopback is trusted, and its gatekeeper reaches its own regions in the process, not over HTTP (before, a Hypergrid standalone not bound to loopback refused every login and arrival with `403`: its gatekeeper called its own region's public address).

Hypergrid destinations and home-grid callbacks at private, loopback or link-local addresses are refused. Grids on a private network list one another in `[Hypergrid] AllowPrivateGrids`, by gatekeeper (`host:port` or URL).

The protected region endpoints are:

- `POST /agent/...` -- agent creation only; query, update, and delete paths retain their protocol behavior.
- `POST /object/...` -- object crossings/creation.
- `POST /region/...` -- neighbour announcements.
- `POST /friends` -- inter-region friendship state.

The same trusted-host policy protects sensitive profile operations, Hypergrid groups write operations, privileged instant-message control dialogs, and untrusted Hypergrid logout requests.

The control-plane authorization calls for `/assets` `POST`/`DELETE` and `/xinventory` inventory-changing RPCs are commented out. The implementation is retained for future work, but `ControlPlaneTrustedHosts` does not currently gate these endpoints. Replacement authentication/authorization is deferred, potentially using ASP.NET Core Identity or mTLS certificates. Existing service authentication, asset deletion-type restrictions, and read behavior remain unchanged. Protect backend asset and inventory endpoints with network access controls; the control-plane allowlist does not protect them.

Requests carrying `X-SecondLife-Shard` are rejected on control-plane paths even when their source address is trusted. This prevents in-world `llHTTPRequest` calls from using a trusted simulator as a control-plane proxy. The script filter keeps scripts off loopback and private addresses, but not off a host's own public address, which the host may trust. The XML-RPC checks (privileged instant-message dialogs, Hypergrid logout) treat such a request as untrusted too.

Region `grid_instant_message` calls carrying ordinary dialogs are not limited to trusted hosts. Set the same `[Messaging] MessageKey` on every region and on ROBUST so that a region accepts instant messages only from the grid's own services and regions; without it, anyone who can reach a region's HTTP port can deliver a message, a teleport offer among them, under any sender's name.

`PUT /agent/...` stays open to every caller, because the region a Hypergrid visitor comes from sends its agent update through it. A child agent's position update shares that endpoint: the region applies it only when it carries the agent's session ID, as it already did for the full agent update.

### Marketplace and third-party delivery services

No Kitely Market integration module is present in this source tree, so compatibility depends on the delivery protocol used by the external service.

Normal viewer login requests, CAPS, and viewer inventory/asset workflows are not directly gated by the control-plane checks. The `/assets` and `/xinventory` backend RPC checks are currently disabled as described above. The server-to-region agent placement performed after login is gated as described above. A marketplace using ordinary user-facing paths should be unaffected.

A third-party delivery service that directly posts to a protected control-plane endpoint, particularly `POST /agent/...` or `POST /object/...`, will receive `403` unless its actual outbound source IP is listed in `ControlPlaneTrustedHosts`. Do not broadly allow a public marketplace network by default. First confirm the exact endpoint and source addresses with the provider, then allow only stable, provider-controlled addresses if that integration genuinely requires it.

Before rollout, perform a sandbox purchase and redelivery test. Capture the destination service logs and verify that the delivery uses ordinary inventory/capability APIs or, if it uses a protected endpoint, record the provider address and add it to the allowlist deliberately.

## Reverse proxies and client IPs

The HTTP server now reports the socket peer as the remote endpoint. It does not trust client-supplied `X-Forwarded-For` values. This is necessary for every source-address decision above.

If services sit behind a reverse proxy, put the proxy's source address in `ControlPlaneTrustedHosts` only when the proxy itself is responsible for access control and is the direct connection peer. Do not expose the protected service directly while relying on a forwarded header to identify callers.

## Hypergrid behavior

### Returning home

Hypergrid return-home requests to the local grid are refused unless they originate from the local login service. Users must log in again to return home. This intentionally disables Hypergrid "go home" return behavior because a visited grid can replay an avatar circuit.

### Egress filtering

Caller-supplied Hypergrid home and gatekeeper URLs are checked before outbound verification or agent-transfer requests. Targets resolving to loopback, private, link-local, CGNAT, ULA, multicast, or reserved addresses are rejected. The local grid gateway itself remains allowed.

This check validates DNS resolution before the request. It does not pin the resolved address for the TCP connection and does not independently constrain redirects. Operators should still enforce network egress restrictions at the firewall or proxy layer.

### Hypergrid user controls

- A foreign duplicate-presence request only displaces an existing foreign session when the stored session home matches the arriving agent's claimed HomeURI.
- Hypergrid friendship deletion requires an exact friend UUID and complete shared secret.
- `GodLikeRequestTeleport` and nonlocal god-kick IM dialogs require a trusted source. Ordinary text, typing, inventory, group, friendship, and normal teleport messages remain available to federation.

## Profiles and groups

Cross-grid public profile reads remain available. Sensitive profile methods require a trusted source and appear as unavailable to untrusted callers. This includes private notes, preferences/email, profile writes, picks/classifieds writes or deletes, interests writes, and user-data writes.

When the Groups addon is enabled, Hypergrid `POSTGROUP` and `ADDNOTICE` writes require a trusted source. Read and membership-token methods retain their existing behavior.

## Default services and logging

- The OpenID connector is disabled by default in `GridServer.ini.example` and `GridServer.HG.ini.example`. Enable it only when it is intentionally deployed and protected.
- Reusable web login keys are no longer logged by the XML-RPC login handler.
- Map tile requests always release their process-wide lock, including malformed requests.

## Gloebit addon

The optional Gloebit money addon now stores a random transaction callback key and requires it for enact, consume, and cancel callbacks. OAuth authorization uses a persisted, one-shot `state` value.

Before upgrading a grid that uses Gloebit, back up the database and test the transaction and user-table migrations for the deployed provider:

- `GloebitTransactions`: adds `CallbackKey`.
- `GloebitUsers`: adds `PendingAuthState`.

## Settings to set before going live

The shipped ini files carry placeholder values for some passwords, keys and host names. They are the same in every copy of Tranquillity, so treat them as public. Most are used only when you turn on the feature they belong to. Before a server can be reached from other machines, check each one you use and set your own value in your own ini file (`RegionServer.ini`, `GridServer.ini`, `MoneyServer.ini` or the addon's ini), not in `RegionServerDefaults.ini`.

| Setting | Shipped value | Used when | What to set |
|---|---|---|---|
| `[RemoteAdmin] access_password` (region server) | `unknown` | `[RemoteAdmin] enabled = true` (off by default) | A long random password. An empty value turns the password check off. Also set `access_ip_addresses` to the hosts that may call RemoteAdmin; unset, every address may. |
| `[Network] ConsoleUser`, `ConsolePass` (region server) | `Test`, `secret` | The server is started with `--console rest` | Your own user name and a long random password. The GridServer examples have the same values commented out; set them there too if you use its REST console. |
| `[Startup] CertPassword`, `CertHostName` (region server) | `mycertpass`, `myRegionsExternalHostName` | `[Startup] EnableSelfsignedCertSupport = true` | Your own certificate password, and the region's external host name. |
| `[Network] http_listener_cert_path`, `http_listener_cert_pass`, `http_listener_cn` (region server) | `mycert.p12`, `mycertpass`, `myRegionsExternalHostName` | `[Network] http_listener_ssl = true` | Your certificate's path and password, and its host name. |
| `[Startup] RobustCertPassword` (GridServer examples) | `mycertpass` | `[Startup] EnableRobustSelfsignedCertSupport = true` | Your own certificate password. |
| `[Concierge] password` (region server) | `SECRET` | `[Concierge] enabled = true` | A long random password. |
| `[VivoxVoice] vivox_admin_user`, `vivox_admin_password` (region server) | example values | `[VivoxVoice] enabled = true` | Your Vivox account's values. |
| `[JanusWebRtcVoice] APIToken`, `AdminAPIToken` (`os-webrtc-janus.ini`) | `APITokenToNeverCheckIn`, `AdminAPITokenToNeverCheckIn` | WebRTC voice is configured | The values set on your Janus Gateway: random, at least 32 characters. |
| MySQL `password` (`MoneyServer.ini`) | `Database_password` | The money server is used | Your database user's password. |
| `GLBKey`, `GLBSecret` (`Gloebit.ini`) | all zeros | The Gloebit addon is used | Your Gloebit application's key and secret. |

Also set the estate owner (`[Estates] DefaultEstateOwner*`) and every database connection string to your own values; the examples show placeholders for them.

## Deployment checklist

1. Set every placeholder in [Settings to set before going live](#settings-to-set-before-going-live) that applies to your servers.
2. Inventory region and ROBUST/GridServer source IPs.
3. Set `ControlPlaneTrustedHosts` on every region host.
4. Test child-agent creation, neighbouring regions, crossings, object crossings, friends, profiles, and Hypergrid travel between every host pair.
5. Confirm untrusted requests to protected endpoints receive denial responses.
6. Keep the service ports behind firewall rules in addition to the application allowlist.
7. If using Gloebit, test database migrations and an authorization/transaction callback in a non-production environment.
8. Record that Hypergrid return-home now requires relogin.
