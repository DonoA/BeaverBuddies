# Autotest scenarios

Run one with:

```powershell
./tools/autotest.ps1 -Scenario tools/scenarios/resync.json
```

The script builds the mod, starts a host and a client Timberborn instance on
localhost, runs the scenario and compares the per-tick determinism hashes
(order, move, random s0) of both. Exit code 0 = pass, 1 = fail, 2 = setup
problem. Output goes to `autotest-results/<timestamp>/`.

## Format

```jsonc
{
  "name": "resync",
  "save": "DeezWoodz/DeezWoodz (6).timber", // relative to Documents/Timberborn/Saves, or absolute
  "ticks": 300,          // ticks to run (per epoch; see below)
  "speed": 3,            // game speed the host sets
  "timeoutSec": 600,
  "stopOnDesync": true,  // false if triggers handle the desync (e.g. resync)
  "expect": {
    "outcome": "completed", // or "desync"
    "resyncs": 0            // number of resync reloads expected
  },
  "triggers": [
    { "at": "tick", "tick": 100, "epoch": 0, "role": "client", "action": "injectDesync" },
    { "at": "desync", "role": "host", "action": "resync" }
  ]
}
```

`-SaveFile`, `-Ticks`, `-Speed` and `-TimeoutSec` on the script override the
scenario's values.

An **epoch** is one load of the game: epoch 0 is the original load, and each
resync reload starts a new epoch with ticks counting from 0 again. Hashes are
compared within each epoch. A mismatch before the final epoch is accepted
when `expect.resyncs > 0` (it is what caused the resync); the final epoch must
match on every tick.

## Triggers

A trigger runs an `action` when the mod reaches a checkpoint (`at`).

| Field   | Meaning |
|---------|---------|
| `at`    | Checkpoint name (below) |
| `tick`  | For `tick`: which tick |
| `epoch` | Only fire in this epoch (optional) |
| `role`  | `host`, `client` or `any` (default) |
| `action`| Action name (below) |
| `args`  | Action arguments (object) |
| `times` | How often it may fire; default 1, 0 = unlimited |

### Checkpoints

| Name | When |
|------|------|
| `mainMenu` | Main menu is ready, before hosting/connecting |
| `gameLoaded` | Co-op game finished loading (again after each resync) |
| `tick` | End of a tick's IO (actions run immediately, at the tick boundary) |
| `desync` | A desync was detected or reported (once per epoch) |
| `resyncStarted` | A resync reload is starting |

Actions for every checkpoint except `tick` run on the next frame, never
inside event replay.

### Actions

| Name | Args | Does |
|------|------|------|
| `injectDesync` | | Advances the RNG so this instance desyncs |
| `resync` | | Host: resync all clients (same as "Resync All Clients") |
| `setSpeed` | `speed` | Changes game speed like a player (replicated) |
| `log` | `message` | Writes to the game log |
| `finish` | `status` | Ends the run now with this status |

### Adding an action

Register it in `AutotestTriggers.RegisterBuiltInActions`
(`BeaverBuddies/Autotest/AutotestTriggers.cs`):

```csharp
RegisterAction("myAction", ctx =>
{
    // ctx.ReplayService (null outside a game), ctx.Tick, ctx.Epoch, ctx.Args
});
```

To add a checkpoint, call `AutotestTriggers.Raise("name", tick, replayService)`
where it happens, and list it in `Checkpoints`. Prefer a trigger to a new
`-bb*` command-line flag.
