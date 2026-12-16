# GSR Headless World Sample

`Gsr.Sample.HeadlessWorld` is a runnable, GPU-free console sample for the deterministic headless host. It creates a
new simulation world, advances ticks, pauses and resumes the world, saves an atomic snapshot, restores the latest
snapshot through the staging-world pipeline, and verifies that the restored state hash matches the saved state.

## Build

```bash
dotnet restore Gsr.sln
dotnet build Gsr.sln -c Release --no-restore
```

## Run the sample

```bash
dotnet run --project samples/Gsr.Sample.HeadlessWorld -c Release -- --ticks 1000 --seed 42 --world sample --snapshot-dir ./artifacts/headless-sample
```

Sample options:

| Option                 | Default                                      | Meaning                                      |
| ---------------------- | -------------------------------------------- | -------------------------------------------- |
| `--ticks <N>`          | `1000`                                       | Non-negative tick count for the demonstration |
| `--seed <U>`           | `42`                                         | Deterministic world seed                     |
| `--world <name>`       | `sample`                                     | World name used for deterministic identity   |
| `--snapshot-dir <dir>` | `<system temp>/gsr-sample-headless`          | Snapshot root directory                      |
| `--help`, `-h`         |                                              | Print usage                                  |
| `--version`            |                                              | Print sample version                         |

The sample runs half the ticks, pauses, resumes, runs the remaining ticks, saves, restores, and compares the
`CompletedTick` and `StateHash`. On success it prints:

```text
phase=started state=Active completedTick=0 epoch=1 stateHash=... diagnosticErrors=0 elapsedMs=0
phase=run-first state=Active completedTick=500 epoch=1 stateHash=... diagnosticErrors=0 elapsedMs=...
phase=paused state=Paused completedTick=500 epoch=1 stateHash=... diagnosticErrors=0 elapsedMs=...
phase=resumed state=Active completedTick=500 epoch=1 stateHash=... diagnosticErrors=0 elapsedMs=...
phase=run-second state=Active completedTick=1000 epoch=1 stateHash=... diagnosticErrors=0 elapsedMs=...
phase=saved state=Active completedTick=1000 epoch=1 stateHash=... diagnosticErrors=0 elapsedMs=...
phase=restored state=Active completedTick=1000 epoch=2 stateHash=... diagnosticErrors=0 elapsedMs=...
headless-sample: verified deterministic continuation (tick=1000, hash=...)
```

`elapsedMs` is a Stopwatch diagnostic only; it is never part of the deterministic state hash.

## Headless host CLI

The host executable is `src/Gsr.Host.Headless` (built as `Gsr.Host.Headless.dll`):

```bash
dotnet run --project src/Gsr.Host.Headless -c Release -- run --ticks 10000 --seed 7 --world demo --snapshot-dir ./artifacts/headless
dotnet run --project src/Gsr.Host.Headless -c Release -- save --ticks 10000 --seed 7 --world demo --snapshot-dir ./artifacts/headless
dotnet run --project src/Gsr.Host.Headless -c Release -- load --ticks 1000 --seed 7 --world demo --snapshot-dir ./artifacts/headless
```

Commands:

- `start` starts a new world (or fails if `--load` is combined with it).
- `run` starts a new world, or restores the latest snapshot when `--load` is supplied, then runs `--ticks`.
- `save` starts/loads, optionally runs `--ticks`, and saves a snapshot at the end.
- `load` restores the latest snapshot for the configured world and optionally continues ticks.
- `pause` starts/loads, optionally runs `--ticks`, then pauses the world.
- `resume` starts/loads, optionally runs `--ticks`, pauses, then resumes the world.
- `help` / `--help` / `-h` prints usage; `version` / `--version` prints the host version.

Options: `--ticks <N>`, `--seed <U>`, `--world <name>`, `--epoch <U>`, `--snapshot-dir <dir>`, `--load`,
`--save-after <N>`, `--pause`, `--resume`, `--mod <id@version>`.

`--save-after N` saves at the safe point after `N` ticks during a `run`/`load`/`start`/`pause`/`resume` invocation
(`0 <= N <= --ticks`). `--pause` pauses after ticks/save; `--resume` requires a prior `--pause` or the `resume`
command. `--mod` requires a host-supplied `IModPackageSource`; the default CLI configuration has no package container,
so requesting a mod without one fails with a configuration error instead of silently skipping it.

The CLI writes a stable key/value summary to stdout. Failures also write a diagnostic line to stderr.

## Exit codes

| Code | Name                  | Meaning                                                             |
| ---: | --------------------- | ------------------------------------------------------------------- |
| `0`  | Success               | Operation completed and host shut down cleanly                      |
| `2`  | ConfigurationError    | Invalid host options or startup configuration                       |
| `3`  | UsageError            | Invalid CLI command, option, or argument value                      |
| `4`  | WorldFaulted          | World entered `Faulted`; the tick loop stopped and diagnostics were saved |
| `5`  | RuntimeError          | Rejected tick, invalid lifecycle operation, or shutdown failure     |
| `6`  | SnapshotError         | Snapshot capture or atomic write failed; previous snapshot retained |
| `7`  | RestoreError          | Snapshot read/validation/staging restore failed; old world retained |
| `130` | Cancelled             | Ctrl-C/cancellation observed at a safe tick boundary; graceful stop |

## Determinism and persistence

- The resolved `WorldId` is derived deterministically from the trimmed world name and `--seed` with a versioned
  SHA-256 derivation. No wall clock, process ID, environment variable, `System.Random`, or thread identity is used.
- The resolved `WorldSeed` drives the world `RngService`; per-tick simulation time is integer tick counting with
  rational time-domain accumulators.
- `StateHash` is a SHA-256 digest over the canonical schema-versioned snapshot DTO bytes (world identity, seed,
  completed tick, time domains, RNG streams, timers, and pending event queue). It excludes diagnostic elapsed time.
- Snapshots are written through `SnapshotCaptureCoordinator` + `AtomicSnapshotStore`: temporary file, flush,
  verify, atomic pointer replacement. A failed save never overwrites the previous valid snapshot or mutates the
  running world.
- Restore uses `StagingWorldRestoreCoordinator` with `MigrationRegistry` and `JsonSnapshotCodec`: the latest snapshot
  is validated and restored into a staging world, then atomically swapped in. Any failure disposes only the staging
  world and leaves the previous active world usable. Restoring over an active world increments the world epoch.
- Snapshot files live under `<snapshot-dir>/world-<world-high-hex16>-<world-low-hex16>/` as versioned
  `snapshot.<ordinal>.json` files plus `latest.pointer`. Fault diagnostics are written under
  `<snapshot-dir>/diagnostics/` without touching the latest valid snapshot.
- Continue-after-save determinism: running `N1` ticks, saving, then restoring and running `N2` ticks produces the
  same completed tick and `StateHash` as an uninterrupted `N1 + N2` run with the same world name, seed, and options.
- Headless execution requires no GPU, display server, network, or external service. Ctrl-C requests cancellation;
  the tick loop returns at the next tick boundary and the host performs a graceful, idempotent shutdown.
