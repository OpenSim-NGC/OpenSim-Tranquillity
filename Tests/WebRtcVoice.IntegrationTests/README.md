# WebRTC voice integration tests

These tests need a server that is already running: a Janus gateway, the slvoice mixer or a call session service.
They drive the voice region module and the Janus service, unchanged, with real WebRTC peers.

The voice **unit tests** need no server. They are in `WebRtcJanusService.Tests` and `WebRtcVoiceRegionModule.Tests`,
and nothing in those two projects is skipped.

| | Unit tests | Integration tests |
|---|---|---|
| Projects | `WebRtcJanusService.Tests`, `WebRtcVoiceRegionModule.Tests` | `WebRtcVoice.IntegrationTests` |
| Need | nothing | a running server, named by the variables below |
| In an ordinary run and in CI | always run | skipped, with the reason |
| Trait | none | `Category=Integration` |

A few tests here (`GatewayCheckTests`, `OptInTestsDeclarePluginTests`) check this project's own gating. They need no
server and run every time.

## When a test is skipped and when it fails

- **No variable set:** skipped. The reason names the variable.
- **`WEBRTC_JANUS_TEST_URL` set, but the gateway does not answer, does not have the plugin loaded or refuses the API
  secret:** failed. Every test that would have used the gateway gives the same message, which says what is wrong. The
  gateway is the problem then, not the voice code. The check opens a session and attaches the plugin, as the service
  does, once for the whole run. It gives a gateway that was only just started 15 seconds to accept connections.
- **Gateway fine, but a test needs something else** (the other plugin, or a variable below that is not set, such as the
  one for Python): skipped, with the reason.
- **A variable is set, but what it names does not work** (a Python without `aiortc`, a container on a machine without
  Docker): failed.

## Run

    dotnet test Tests/WebRtcVoice.IntegrationTests

One gateway serves one run at a time. Expect about seven minutes: some tests wait for a room to expire.

To leave the integration tests out of a run of the whole solution:

    dotnet test Tranquillity.sln --filter "Category!=Integration"

## What you need

- A Janus gateway you can discard, with the plugin you want to test (the default is the stock
  `janus.plugin.audiobridge`). Do not point the tests at a gateway that serves real users: they
  create rooms, and one test restarts the gateway's container.
- Python with the `aiortc` package, for the tests that use a peer.
- Docker, for the restart test.

### A throwaway gateway on Linux

This starts the slvoice mixer on a Docker network of its own. No port is published, so only this machine can reach it.

    docker network create --subnet 172.31.77.0/24 voice-test
    docker run -d --name voice-test-mixer --network voice-test --ip 172.31.77.10 \
        -e JS_PUBLIC_IP=172.31.77.10 -e JS_SELFCHECK=off \
        -e JS_API_SECRET=throwaway-api-secret-0123456789abcdef \
        -e JS_ADMIN_SECRET=throwaway-admin-secret-0123456789abcdef \
        ghcr.io/johnlegionh/legion-voice-mixer:1.2.0
    python3 -m venv ~/voice-test-venv && ~/voice-test-venv/bin/pip install aiortc

    export WEBRTC_JANUS_TEST_PLUGIN=janus.plugin.slvoice
    export WEBRTC_JANUS_TEST_URL=http://172.31.77.10:14223/voice
    export WEBRTC_JANUS_TEST_API_SECRET=throwaway-api-secret-0123456789abcdef
    export WEBRTC_JANUS_TEST_ADMIN_URL=http://172.31.77.10:14225/voiceAdmin
    export WEBRTC_JANUS_TEST_ADMIN_SECRET=throwaway-admin-secret-0123456789abcdef
    export WEBRTC_JANUS_TEST_CONTAINER=voice-test-mixer
    export WEBRTC_JANUS_TEST_PYTHON=~/voice-test-venv/bin/python
    dotnet test Tests/WebRtcVoice.IntegrationTests

    docker rm -f voice-test-mixer && docker network rm voice-test

For the stock AudioBridge plugin, use any stock Janus the same way (its API is `http://<address>:8088/janus` and its admin
API, when switched on, `http://<address>:7088/admin`) and leave `WEBRTC_JANUS_TEST_PLUGIN` unset. Each plugin has tests
the other skips, so a full check is one run against each. On Docker Desktop (Windows, macOS) the container's own address
cannot be reached: publish the API, admin and media ports and set the advertised address to one this machine can reach.

## Variables: Janus gateway (`StockJanus/`)

| Variable | Meaning |
|---|---|
| `WEBRTC_JANUS_TEST_URL` | Gateway API URL, for example `http://localhost:8088/janus`. Required. |
| `WEBRTC_JANUS_TEST_API_SECRET` | The gateway's `api_secret`. |
| `WEBRTC_JANUS_TEST_ADMIN_URL`, `WEBRTC_JANUS_TEST_ADMIN_SECRET` | The admin API URL and its secret. |
| `WEBRTC_JANUS_TEST_PLUGIN` | Plugin to drive. Default `janus.plugin.audiobridge`. |
| `WEBRTC_JANUS_TEST_PYTHON` | Path to a Python interpreter that has `aiortc`. Tests that need a peer are skipped without it. |
| `WEBRTC_JANUS_TEST_CONTAINER` | Name of the gateway's Docker container. The restart test is skipped without it. |
| `WEBRTC_JANUS_TEST_GRACE_SECONDS` | How long the room-lifetime test waits for an emptied room to disappear. Default 70. |
| `WEBRTC_JANUS_TEST_JOIN_CAP_SECRET` | The mixer's `JS_JOIN_CAP_SECRET`. The join capability tests and the connector tests are skipped without it. |
| `WEBRTC_JANUS_TEST_CONNECTORS_DIR` | The `connectors` directory of the mixer's repository (the Python recorder and injector). The connector tests are skipped without it, and need `WEBRTC_JANUS_TEST_PYTHON` to be a Python 3.12 with `aiortc` and `aiohttp`. The mixer must run with `JS_JOIN_CAP_REQUIRED=1`. |

Audio checks play a sine tone from each peer and measure, with a Goertzel filter, how much of what
the other peer receives is at the expected frequency. A tone in a mix of other tones is judged by
the median of several short windows, so one late packet does not fail a run.

## Variables: call session service (`VoiceStore/`)

`WEBRTC_VOICE_STORE_TEST_URL` and `WEBRTC_VOICE_STORE_TEST_PASSWORD` name a grid server that carries the call session
service. The comment at the top of `GridStoreProcessTests.cs` lists the optional ones and the restart proof.

## Variables: mixer over TLS and visibility arming (`LiveMixer/`)

These three tests are marked `Explicit`, so they run only when asked for by name in a runner that can (for example
`dotnet test Tests/WebRtcVoice.IntegrationTests --filter "FullyQualifiedName~LiveMixer" -- xUnit.Explicit=only`), and are
skipped unless their `LVM_*` variables are set. The comment at the top of each file lists them. One of them restarts the
mixer, and needs a POSIX shell (`sh`) for that.

## Adding a test

A test that needs a server goes in this project. For Janus, call `StockJanusEnvironment.IgnoreUnlessConfigured()` before
anything else and say which plugin it needs with `[NeedsPlugin(...)]`. If it can run against a stand-in inside the test
process, it is a unit test and belongs in one of the other two projects.
