# Trusted Hypergrid

Trusted Hypergrid gives a grid a signed identity on the Hypergrid. It also lets the operator keep a registry of
the other grids it has seen, each marked trusted, open or blocked. It implements the NGC *Trusted HyperGrid*
charter (ADR-001). The design decisions behind it are in `ADR-trusted-hypergrid.md`.

It provides attribution and revocation, not copy prevention (§9, ADR-008).

Section numbers are stable: code comments cite them as "Design Brief §n".

## 1. What it does today

- Signs the gatekeeper's outbound `link_region` and `get_region` XML-RPC calls with the grid's Ed25519 key.
- Verifies the same two calls inbound and classifies the caller as Trusted, Open or Blocked.
- Records each signed caller in a trust registry the first time it is seen (trust on first use), as Open and
  pending approval.
- Gives the operator `hgtrust` console commands to approve, block and forget grids.
- Optionally refuses `link_region` / `get_region` from a grid the operator has blocked. Nothing else is ever
  refused.

With `[TrustedHypergrid] Enabled = false` (the default), none of this runs. No key is read or written, nothing
is signed or verified, and no registry is created.

## 2. Compatibility rules

- **Unsigned or unverifiable callers are Open, never refused** (ADR-005). All of these classify as Open and the
  request proceeds as it would without this code: a stock OpenSim grid, a Tranquillity grid with the feature
  off, a bad signature, a stale timestamp, a replayed nonce.
- **Open loses nothing** (ADR-011). Trusted and Open get identical access. The only refusal is of a Blocked
  grid, and only when the operator arms it (§8).
- **No new endpoints or transports.** Signatures ride as extra parameters on the existing calls (ADR-004).

## 3. Trust model

Three tiers, per remote grid:

| Tier | How a grid gets it |
|---|---|
| **Trusted** | Only `hgtrust approve <uri>`. Nothing promotes a grid automatically. |
| **Open** | Every unknown grid and every unverifiable request. A newly recorded grid is Open. |
| **Blocked** | Only `hgtrust block <uri>`. |

**Identity is the public key, not the URI** (ADR-003). The URI a grid sends is only a label. Several URIs can
map to one key (aliases). `hgtrust show` finds a grid by home URI, alias URI or key fingerprint. A verified
caller is resolved by its key fingerprint, so a blocked grid stays blocked under any URI it claims. If more than
one row ever carries the same fingerprint, the most restrictive tier wins (Blocked, then Open, then Trusted). A
grid that generates a new key is a new, Open grid.

**First contact.** A request may verify and carry `tg_uri`. If so, the registry records that URI with the
presented key and fingerprint, at tier Open, state pending. A repeat contact with the same key only updates
`last_seen`. If the fingerprint is already registered under another URI, the new URI is added as an alias of
that grid and no second row is created, so a block set on one URI covers the others. A grid keeps at most 16
aliases.

First contact is recorded only after the gatekeeper call itself succeeded; a call it refused leaves no row. The
registry keeps at most 1000 pending rows; a Blocked row does not count. Past that, new callers are not recorded and are served as Open as
before; approving, blocking or forgetting a pending row, or `hgtrust forget pending`, makes room. The count is a database count query. Contact recording writes only `last_seen`, the key
columns and the key-changed state, and the operator commands write only the tier and approval columns, so a
contact and an operator command that overlap cannot undo each other.

**Key change.** If a known URI presents a different key, the row is flagged state 2 (key changed, pending
re-approval). The original key and tier are kept. The new key resolves to nothing, so calls signed with it
classify Open. `hgtrust approve <uri>` refuses a key-changed row and prints how to proceed. To accept the new
key, run `hgtrust forget <uri>`, let the grid reconnect, then run `hgtrust approve <uri>`.

**Where `tg_uri` comes from.** Each grid sends its own `GatekeeperURI`, normalised. It is read at startup from
`[Startup]`, `[Hypergrid]`, `[GatekeeperService]` or `[UserAgentService]`. A grid with no `GatekeeperURI` sends
no `tg_uri`. Its calls are still classified, but it cannot be recorded.

## 4. Trust registry

The registry has two tables. A migration creates them the first time the service starts with the feature
enabled. MySQL and SQLite stores exist.

`hg_trusted_grids`:

| Column | Type | Notes |
|---|---|---|
| `id` | CHAR(36) | primary key |
| `home_uri` | VARCHAR(255) | normalised, unique |
| `public_key` | VARBINARY(32) | raw Ed25519 public key |
| `key_fingerprint` | CHAR(64) | SHA-256 hex of the public key; the identifier operators see |
| `tier` | TINYINT | 0 = Blocked, 1 = Open, 2 = Trusted; default 1 |
| `state` | TINYINT | 0 = pending, 1 = approved, 2 = key changed, pending re-approval; default 0 |
| `first_seen`, `last_seen` | DATETIME | |
| `approved_by` | VARCHAR(64) | free text from `hgtrust approve` (default `console`) |
| `approved_at` | DATETIME | null until approved |
| `notes` | TEXT | |

`hg_grid_aliases` has two columns, `grid_id` and `alias_uri` (normalised). One grid can have many aliases.
There is no console command to add an alias; code can call `AddAlias` on the registry service.

**URI normalisation** is done by one shared function, `HGUriNormalizer`, at every write and lookup. It
lowercases the scheme and host, makes the port explicit and adds a trailing slash.

**The grid's private key** is never stored in the database. It lives in the file named by `PrivateKeyFile`
(§8), as `[TrustedHypergrid] PrivateKey = <hex>`. If the file is absent on first run, it is generated. The
fingerprint is logged at INFO whenever the key is generated or loaded. `TrustedHypergridSecret.ini` is listed
in `.gitignore`.

## 5. Signature envelope

A signed call names its format in `tg_ver`. Signers send format **2**; format 1 is what earlier code sent and is
still accepted under the rule in §5.1. Signer and verifier build the signed bytes through the one canonicaliser,
`HGSignatureEnvelope`. The signature is Ed25519 over those bytes, base64-encoded.

### Format 2 (`HGSignatureEnvelope.TryBuildCanonicalPayloadV2`)

Every string is written as its length in UTF-8 bytes (4 bytes, big-endian) followed by those bytes, so no
value can run into the next field. The signed bytes are, in order:

| # | Field | Encoding |
|---|---|---|
| 1 | domain tag | string `OpenSim-TrustedHG-Envelope` |
| 2 | version | string `2` |
| 3 | method | string, e.g. `link_region` |
| 4 | timestamp | string, `yyyy-MM-ddTHH:mm:ssZ` (UTC) |
| 5 | nonce | string, base64 of 16 random bytes |
| 6 | parameters | one map (below) |

A **map** is the byte `H`, the entry count (4 bytes, big-endian), then each entry as its key (a string) followed
by its value. Entries are sorted by key in ordinal order (`StringComparer.Ordinal`). The top level is a map of the call's own
parameters, leaving out every `tg_*` / `X-TG-*` entry; when the sender has a URI it is added as the string entry
`tg_uri`, so it is signed once however it travelled and rewriting it in transit breaks the signature.

A **value** is one of:

| Value | Encoding |
|---|---|
| string | `S` + string |
| `int` or `double` | `N` + the invariant-culture text of the number, as a string |
| null, an empty string | `Z` (no content). The XML-RPC writer sends both as a value with nothing in it and the reader returns null for each, so both sides must see them as one thing |
| bool | `B` + `True` or `False`, as a string |
| `Hashtable` | a map; its keys must be strings |
| `ArrayList` or array | `L`, the item count (4 bytes, big-endian), then the items in order |

Nesting is encoded the same way, up to 16 levels. Any other value (a date, raw bytes, an empty `Hashtable` (the XML-RPC reader loses the other members of a struct that holds an empty struct), any other number type such as `long` or `float`, which the XML-RPC writer cannot carry, any other object), a
key that is not a string, or deeper nesting is not encoded: the signer then sends the call unsigned, which the far
side classifies Open. A type name is never signed.

**Test vector.** These inputs and results are asserted exactly in `EnvelopeV2EncodingTests.FixedVector_PayloadBytesAndSignature_AreExact`
and were computed once by an independent script:

- private key (32 bytes): `000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f`
- public key: `03a107bff3ce10be1d70dd18e74bc09967e4d6309ba50d5f1ddc8664125531b8`
- method `link_region`, timestamp `2026-01-02T03:04:05Z`, nonce `oKGio6SlpqeoqaqrrK2urw==`
- sender URI `https://gatekeeper.example.org:8002/`
- parameters: `region_name` = `Test Region`; `xloc` = the integer 256; `flags` = the list `"a"`, the bool true;
  `extra` = the map `k` = `v`; `tg_sig` = `left out` (left out of the bytes)

Signed bytes (hex, split at field boundaries):

```
0000001a 4f70656e53696d2d5472757374656448472d456e76656c6f7065   domain tag
00000001 32                                                     version "2"
0000000b 6c696e6b5f726567696f6e                                 method
00000014 323032362d30312d30325430333a30343a30355a               timestamp
00000018 6f4b47696f36536c7071656f71617172724b327572773d3d       nonce
48 00000005                                                     map, 5 entries
00000005 6578747261   48 00000001 00000001 6b   53 00000001 76  extra = map { k = "v" }
00000005 666c616773   4c 00000002 53 00000001 61  42 00000004 54727565
                                                                flags = list [ "a", true ]
0000000b 726567696f6e5f6e616d65   53 0000000b 5465737420526567696f6e   region_name = "Test Region"
00000006 74675f757269  53 00000024 68747470733a2f2f676174656b65657065722e6578616d706c652e6f72673a383030322f
                                                                tg_uri = the sender URI
00000004 786c6f63     4e 00000003 323536                        xloc = number "256"
```

Signature (hex): `079ab25caa3707af8a77ce9d55fd6feae6f946f55892b3c8cd2838300e1743b29e563d96563c025f620eb7b703eba2c9b6a7a456686066e5534fa8e5c0c8bb02`

### Format 1 (earlier code)

The signed payload is five fields joined by newlines: the method name, the sender's key fingerprint, the
timestamp, the nonce and a parameter digest. The digest is the lowercase SHA-256 hex of the parameters written as
`key=value` lines in sorted order, leaving out every `tg_*` / `X-TG-*` entry, with `tg_uri=<uri>` added when the sender has a URI.
Format 1 cannot tell one parameter containing a newline and `=` from two parameters, and it writes a table or list
value as its type name; that is why format 2 exists. This code no longer signs in format 1; it still reads it.

**Replay defence.**
- A timestamp more than 300 s from the receiver's clock is unverified (`TimestampTolerance`).
- Nonces are remembered for 600 s (`NonceWindow`), and a repeated nonce is unverified.
- A nonce is recorded only after the rest of the signature checks out, so a bad request cannot use one up.

Unverified always means Open (§2).

**XML-RPC carriage.** Six keys go in the existing parameter table:
- `tg_key` (base64 public key), `tg_ts`, `tg_nonce`, `tg_sig`: all four must be present for a signature to be
  checked.
- `tg_ver`: the format, `2` from this code; absent from older signers (format 1).
- `tg_uri`: omitted when the sender has no `GatekeeperURI`.

Stock grids ignore keys they don't recognise.

**HTTP carriage.** `SignatureMaterial` defines the headers `X-TG-Key`, `X-TG-Timestamp`, `X-TG-Nonce`,
`X-TG-Signature`, `X-TG-Uri` and `X-TG-Version`. `TrustedGridAuthentication.AddAuthorization` writes none of them: no HTTP
signature is verified yet, so outbound HTTP requests carry no signature headers (§7).

### 5.1 Version compatibility

How the verifier reads `tg_ver`:

- `2`: verified in format 2.
- absent: verified in format 1, but only when every parameter value (signature fields aside) is a plain string,
  the one shape format 1 signs meaningfully. Otherwise the caller is classified Open, with a rate-limited
  Information line.
- anything else: classified Open, with a rate-limited Information line.

A format problem is never a refusal. A call that verifies has every existing outcome, Blocked included.
`tg_ver` itself is not in the signed bytes, but changing or removing it makes the verifier read a different format,
and the signature no longer matches.

| Signer | Verifier | Result |
|---|---|---|
| current (format 2) | current | Verified; first contact recorded |
| current (format 2) | older code, no `tg_ver` | Open, never refused; nothing recorded. The older verifier cannot verify format 2, so the caller stays Open until that grid upgrades |
| older code (format 1), string parameters | current | Verified |
| older code (format 1), a table or list value | current | Open |
| a call with a value format 2 cannot encode | any | sent unsigned; Open |
| stock grid (no signature) | any | Open |

When upgrading a pair of grids, upgrade the verifying side first.

## 6. Verification and enforcement are separate

- **`GridSignatureVerifier`** classifies a request and returns a `GridTrustContext` (grid id, tier, outcome).
  It never rejects.
- **`TrustedHypergridHooks.Classify`** publishes that context as `GridTrustContext.Current` for the length of
  one request. It clears the context on every exit path, so the context cannot leak into the next request.
- **`TrustedGridAuthentication`** (an `IServiceAuth`) is the only component that refuses. It refuses only when
  the current context's tier is Blocked. No context means Open.

## 7. What is wired, and what is not

| Path | Status |
|---|---|
| Gatekeeper `link_region`, `get_region`, outbound (`GatekeeperServiceConnector`) | signed |
| Gatekeeper `link_region`, `get_region`, inbound (`HypergridHandlers`) | verified, classified, first contact recorded; Blocked refused when armed |
| UserAgent and HGFriends XML-RPC calls | not wired |
| `HGAssetService`, `HGInventoryService` HTTP calls | not wired |
| Export-bit and asset-service enforcement | not built (ADR-006, ADR-007) |

**Process scope.** Only the inbound gatekeeper connector initialises the runtime. That is the Robust process
serving the Hypergrid gatekeeper. A region simulator does not initialise it, so gatekeeper calls made by a
simulator itself go out unsigned, unless the region signing service (§13) is set up.

## 8. Configuration and console

All keys are in `[TrustedHypergrid]` in `GridServer.HG.ini`:

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | Turns on signing, verification, the registry and the `hgtrust` commands. |
| `PrivateKeyFile` | `TrustedHypergridSecret.ini` | File holding this grid's private key. A relative path is resolved against the process working directory. Created on first run. |
| `RegionSigning` | `false` | Registers the region signing service (§13). Also needs the service in `[ServiceList]` on the private port and `AuthType = "BasicHttpAuthentication"` in `[RegionSigningService]`. |
| `RegionSigningServiceURI` | empty | Set on a region server (not in Robust): the grid's private-port URL; the region asks it to sign outbound `get_region` (§13). Empty is off. |
| `StorageProvider` | value from `[DatabaseService]` | Data plugin for the registry, if it should differ from the main database. |
| `ConnectionString` | value from `[DatabaseService]` | Connection string for the registry, if it should differ. |

To load the key file through the config include system instead, add
`Include-TrustedHypergrid = "TrustedHypergridSecret.ini"`.

**Refusing blocked grids** is a separate switch, in `[GatekeeperService]`:

```ini
[GatekeeperService]
    AuthType = "TrustedGridAuthentication"
```

The switch takes effect only when `Enabled = true`. With both set, `link_region` and `get_region` refuse a grid
whose verified key is Blocked. The response is `result = False` with the message "Refused: this grid's
operator has blocked your grid."

- An unsigned request is never refused, even from a blocked URI: a block needs a verifying signature.
- `AuthType = "TrustedGridAuthentication"` in `[Network]` arms the gatekeeper as well, because `[Network] AuthType`
  is the default for every service. `[Network]` holds one AuthType, so every service with no `AuthType` of its own
  then runs without HTTP authentication. One warning at startup names those services and names
  `[GatekeeperService]` as the place to set `TrustedGridAuthentication`. A service with its own `AuthType`
  (for example `BasicHttpAuthentication`) keeps it.
- The shipped ini has the line commented out. In that state, nothing on the Hypergrid can be refused by this
  feature.

**Console commands** (Robust console, Hypergrid group):

| Command | Effect |
|---|---|
| `hgtrust list` | Table of every registry row. |
| `hgtrust show <uri\|fingerprint>` | One row, found by home URI, alias URI or fingerprint, with its aliases and any key-change warning. |
| `hgtrust approve <uri> [approved-by]` | Sets the grid Trusted and approved. The only way to make a grid Trusted. |
| `hgtrust block <uri>` | Sets the grid Blocked. |
| `hgtrust open <uri> [reason]` | Sets the grid's tier to Open without deleting the row, for a grid that was Blocked or Trusted. The key, aliases and state are kept, so a key-changed row keeps its flag. The optional reason is written to the row's notes. The argument is looked up as typed; a word that is not a registered URI changes nothing. |
| `hgtrust forget <uri>` | Removes the row and its aliases. The grid's next contact is a first contact. |
| `hgtrust forget pending` | Removes every row still in state Pending, with its aliases, and prints how many. Only the whole word `pending` does this; a shortened word prints the usage and removes nothing. Rows that are Trusted or Blocked, approved rows and key-changed rows are kept. Makes room when the pending cap (§3) is reached. |
| `hgtrust key show` | Shows this grid's own fingerprint. |

**Logs.** The tag is `[TRUSTED HG]`. Generating or loading the key logs at INFO, inbound classification logs at
DEBUG, and refusals log at INFO. A signed call whose timestamp is outside the tolerance is classified Open; it
logs at WARNING, with the key fingerprint, when that key is registered, and at INFO otherwise. Loading or
generating the key logs the absolute path of the key file, and generating a key while the registry holds grids logs
a WARNING that existing trust relationships will see a new key. The first-contact, alias, key-change, lookup-failure and record-failure lines
are rate limited to one line a minute, with a count of the lines held back. The replay cache keeps at most
100000 nonces, evicting the oldest first.

## 9. Threat model

**Defends against:**
- a third party on the wire rewriting a legitimate grid's `tg_uri`: the request fails verification and
  classifies Open, and no registry row changes;
- replay of a captured signed request (nonce cache and timestamp tolerance, §5);
- a blocked grid getting round the block by claiming a different URI, because the block follows its key (§3).

**Does not defend against** (state this wherever the feature is described):
- a modified viewer copying anything rendered on screen;
- a trusted grid's operator misusing content that legitimately reaches them;
- anything once content has left the grid;
- a blocked grid that generates a new key.

**Accepted limitation.** A grid holding any valid keypair can sign a request that claims another grid's URI.
The protocol cannot tell that from a genuine key change, so the claimed URI's row is flagged state 2. A
grid whose key is already registered and that claims a URI nobody has registered gains only an alias (at most
16) on its own row. Its
original key and tier are kept, and the flag shows in `hgtrust show`. An operator resolves it out of band.
Nothing enforces on `state` today; this must be weighed before anything does.

## 10. Not in scope

- gating the presence endpoints (`locate_user`, `get_uui`, `get_uuid`, `get_server_urls`,
  `status_notification`, `get_online_friends`);
- a signed community roster;
- any certificate authority;
- TLS changes;
- any new Hypergrid endpoint or transport;
- any change to landmark handling.

## 11. Behaviour guarantees

Each of these is covered by tests in `Tests/OpenSim.TrustedHypergrid.Tests/`.

1. A signed call between two enabled grids verifies, and the caller is recorded with the right fingerprint.
2. An unsigned call classifies Open and the handler proceeds.
3. A tampered signature, tampered parameters, a stale timestamp or a replayed nonce classifies Open without an
   exception.
4. Only `hgtrust approve` makes a grid Trusted.
5. A different key for a known URI is flagged state 2. The original key is kept and the new key does not resolve.
6. A Blocked grid is refused only when `TrustedGridAuthentication` is configured. Trusted and Open are handled
   identically.
7. With `Enabled = false`, nothing is published and nothing is refused, even with `AuthType` set and a Blocked
   row in the registry. No key file is written.

## 12. Where the code is

| Area | Path |
|---|---|
| Identity, signing, verification, hooks | `Source/OpenSim.Framework/TrustedHypergrid/` |
| Refusal component | `Source/OpenSim.Framework/ServiceAuth/TrustedGridAuthentication.cs`, registered in `ServiceAuth.cs` |
| Registry service and console | `Source/OpenSim.Services.HypergridService/TrustedGridRegistryService.cs`, `TrustedGridServiceBase.cs` |
| Data stores and migrations | `Source/OpenSim.Data/ITrustedGridData.cs`, `Source/OpenSim.Data.MySQL/MySQLTrustedGridData.cs`, `Source/OpenSim.Data.SQLite/SQLiteTrustedGridData.cs`, and `Resources/TrustedGrid.migrations` in each of the two store projects |
| Call sites | `Source/OpenSim.Server.Handlers/Hypergrid/GatekeeperServerConnector.cs`, `HypergridHandlers.cs`; `Source/OpenSim.Services.Connectors/Hypergrid/GatekeeperServiceConnector.cs` |
| Shipped config | `Source/OpenSim.Server.GridServer/AppData/GridServer.HG.ini.example`, sections `[TrustedHypergrid]` and `[GatekeeperService]` |
| Region signing | `Source/OpenSim.Framework/TrustedHypergrid/RegionSigningProtocol.cs`, `RegionSigningClient.cs`; `Source/OpenSim.Server.Handlers/Hypergrid/RegionSigningHandler.cs`, `RegionSigningServiceConnector.cs`; set up from `HGEntityTransferModule` and `HGLureModule` |
| Tests | `Tests/OpenSim.TrustedHypergrid.Tests/` |

## 13. Region signing

A region server holds no grid key and does not load the gatekeeper connector, so the `get_region` it sends for a
Hypergrid teleport, landmark teleport or lure (`HGEntityTransferModule`, `HGLureModule`) goes out unsigned (§7). Region
signing lets the grid sign it instead. The key stays in Robust; the region sends the call's parameters to a Robust service
and attaches what comes back.

**Both settings are off by default, the wire format does not change, and a receiving grid needs nothing new.** What a region
sends is an ordinary format 2 signature (§5) made by the grid key, so the far side verifies it as it verifies one from Robust's
own gatekeeper.

**Robust side.** `RegionSigningServiceConnector` is listed in `[ServiceList]` on the private port (the shipped ini has the line
commented out). It registers only when all of these hold; otherwise it logs one warning naming the first that fails and
registers nothing:

- `[TrustedHypergrid] RegionSigning = true`;
- `[RegionSigningService] AuthType = "BasicHttpAuthentication"` with `HttpAuthUsername` and `HttpAuthPassword`. The section's
  own `AuthType` is required; a `[Network]` one does not count;
- the service is on the port `[Const] PrivatePort` names.

It answers `POST /hgregionsign` with a JSON body `{"method": "get_region", "params": {...}}`. Only the method `get_region` is
signed. `params` holds `region_uuid` (required) and, as the region's connector sends them, `agent_id` and `agent_home_uri` (the
latter only with `agent_id`); every value is a string. A different method, another or missing parameter, a value that is not a
string, a field outside `method` and `params`, or a body over 4096 bytes is refused with status 400 and `{"error": "..."}`, and nothing
is signed. The reply is the six fields `tg_key`, `tg_ts`, `tg_nonce`, `tg_sig`, `tg_uri` and `tg_ver` (`"2"`), signed with the grid key.
`tg_uri` is always Robust's own `GatekeeperURI`, as for a call Robust signs itself; nothing in the request can change it. Without
an enabled `[TrustedHypergrid]` runtime in the process the service answers 503. A caller is limited to 120 requests per minute
(status 429, one WARNING line per minute); each signing is logged at DEBUG.

**Region side.** `[TrustedHypergrid] RegionSigningServiceURI` is the private-port URL of Robust; `HttpAuthUsername` and
`HttpAuthPassword` in the same section (or `[Network]`) are the credentials. The hook is set up once, from the Hypergrid entity
transfer and lure modules. A process that has a grid key of its own signs locally and does not ask. The call waits at most 2
seconds. On any failure (unreachable, timeout, 401, a refusal, a reply that is not a complete format 2 signature) the call goes out
unsigned, exactly as without the setting, and one INFO line a minute says why. A teleport is never failed or held up beyond the
timeout because of signing.

**What it does not cover.** Only `get_region`. `link_region` is made by Robust processes, which sign it themselves. The UserAgent,
friends, instant message and HTTP calls in §7 are not wired and are not signed by this either.

**Trust.** The shared user name and password authenticate a region server as a caller of the service; they say nothing about the
request. Anything on the private network that holds them can have a `get_region` signed as this grid, so keep the private port
off the internet, as for every other Robust service on it.
