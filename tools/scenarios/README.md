# BeaverBuddies test scenarios

These run through the
[TimberbornAutomation](https://github.com/DonoA/TimberbornAutomation) test
mod: it plays a co-op game with no user input, a host and a client on one PC,
and checks the results. That mod's README describes the scenario format,
triggers and expectations. This page covers only what BeaverBuddies adds.

```powershell
./tools/autotest.ps1 -Scenario tools/scenarios/resync.json
```

The script builds both mods, then calls TimberbornAutomation's runner. It
expects a checkout of TimberbornAutomation next to this repo; use
`-AutomationDir` or `TIMBERBORN_AUTOMATION` to point elsewhere. Pass
`-NoBuild` to skip building. Results go to `autotest-results/`. Exit code:
0 = pass, 1 = fail, 2 = setup problem.

| Scenario | Checks |
|---|---|
| `basic.json` | 300 ticks with host and client hashes matching on every tick |
| `desync-detected.json` | A desync forced on the client is detected on both sides |
| `resync.json` | After a desync, "Resync All Clients" brings the client back, and the next 300 ticks match |
| `long.json` | Soak: 3000 ticks with desync tracing on |
| `framerate.json` | Host at 10 fps, client uncapped, 1500 ticks: catches code that depends on frame timing |

## What BeaverBuddies adds

The code is in `BeaverBuddies/TestAutomation/`. BeaverBuddies finds the
automation mod by reflection, so it builds and runs without it. None of
this does anything unless that mod is installed and the game was started
with `-automation`.

### Actions

| Name | Args | Does |
|---|---|---|
| `bb.host` | `settlement` (`Automation`), `save` (`scenario`), `clients` (1), `port` | Main menu: start a co-op server, wait for the clients to connect, then load the save. Logs `[BeaverBuddies] Host listening` once the server is up; the client instance's start waits for that line |
| `bb.connect` | `address` (`127.0.0.1`), `port` | Main menu: connect to the host, retrying until it is listening |
| `bb.resync` | | Host: resync all clients (same as the "Resync All Clients" button) |
| `bb.trace` | | Turn on desync tracing for this session |

### Checkpoints

| Name | When |
|---|---|
| `bb.loaded` | A co-op game is loaded and ready, including after each resync reload. Unpause from here, not from `gameLoaded`; a speed change before this point isn't sent to the other players |
| `bb.desync` | A desync was detected or reported (once per resync epoch) |
| `bb.resyncStarted` | A resync reload is starting |

### Counters and series

| Name | Meaning |
|---|---|
| `bb.desyncs`, `bb.resyncs` | Counts for this session |
| `bb.hashes` | Each tick's `order`, `move` and random `s0` hashes; compare them between `host` and `client` |

Each resync reload is a new game load, so it starts a new epoch, and ticks
count from 0 again.

The host instance is `keepAlive`. It keeps serving the client after reaching
its own tick count, and the runner stops it once the client is done.
