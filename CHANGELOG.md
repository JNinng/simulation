# Changelog

All notable changes to GSR (Gameplay Simulation Runtime) are documented in this file.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to semantic versioning for its APIs and schemas.

## [Unreleased]

### Added

- `CommitCoordinatorOptions.IdempotencyRetentionTicks`: number of commit ticks during which an accepted command result is returned again for a repeated `CommandId` or `IdempotencyKey`; defaults to 1.
- `ITickBoundedCommandIdempotencyCache`: optional interface for an injected `ICommandIdempotencyCache` whose records expire by commit tick; the coordinator calls it at the start of every commit. `TickWindowCommandIdempotencyCache` is the new default implementation.

### Changed

- **Behavior change (ADR-024)**: command idempotency is bounded by a tick window instead of lasting for the lifetime of the World. Outside the window a repeated `CommandId` or `IdempotencyKey` is executed as a new command.
- Late redelivery of an unchanged envelope is still rejected as stale by the `TargetTick` validation, so it never executes twice. Only a resubmission with the same identifiers and a later `TargetTick` executes again.
- Callers that depended on cross-tick deduplication must widen the window or inject their own cache; an injected cache keeps its own retention policy unless it implements `ITickBoundedCommandIdempotencyCache`.
- Idempotency records are not saved in snapshots, so a restored World starts with an empty window.
- Within the window the default cache returns the original `CommandResult` when it carries a reason or events, and an instance equal to it otherwise.

### Performance

- `BENCH-RULE-001` P95 improved from 36.199 ms to 25.797 ms at P1 and from 240.386 ms to 210.990 ms at P2, with unchanged datasets, workloads and budgets.
- P2 Rule still exceeds its 100 ms budget. Committing rule actions once per signal was measured and rejected: the fixed cost it could amortize is about 6% of the tick and a whole-signal commit is slower than one commit per hit. The remaining cost is in the per-hit evaluation and commit steps (see `docs/implementation/18-Future-Work.md`).
- GC pause per tick fell from 7.0 ms to 2.2 ms at P1 and from 64.7 ms to 30.6 ms at P2.
- Heap no longer grows with tick count under sustained command volume; it previously grew by about 6.7 MB per tick at P1 and 24.4 MB at P2.
- Against a non-retaining control cache on the same machine (ten ticks, three interleaved rounds, P50 median), the default cache measured 26.0 ms at P1 and 182.0 ms at P2, the control 24.3 ms and 168.4 ms.

## [1.0.0] - 2026-12-16

### Added

- .NET 10 / C# 14 solution (`Gsr.sln`) with 32 production projects, 26 test projects, 2 samples and 4 benchmark projects; centralized build settings, deterministic build, `global.json` SDK pin and dependency boundary contract tests.
- Core identity and result contracts (`WorldId`, `StableId`, `ObjectRef`, `RuntimeHandle`, `DefinitionRef`, `WorldLink`, `SchemaId`, message IDs, `OwnedResourceKey`, `Result<T>`, error codes) plus deterministic stable-ID derivation and byte encoding.
- World object registry (`ObjectRegistry`), versioned Definition catalog (`DefinitionRegistry`), SoA entity store (`SoaEntityStore`), strongly typed command contracts / handler registry / commit coordinator, immutable event envelope / bounded queue / causal-round dispatcher, deterministic `xoshiro256**` RNG with stream isolation, rational `TimeDomainService`, logical `TimerService`, and `SimulationRunner` / `TickCoordinator` headless kernel with fixed tick phases and Faulted semantics.
- Fixed64 Q32.32 arithmetic, attribute schema registry, six-stage attribute calculator with Explain, modifier store and dirty propagation.
- Rule Definition/Instance DTOs, closed AST and value bindings, compiler with static type/dependency/budget validation and deterministic PlanHash, multi-source trigger index, target resolver registry, rule evaluator, action planner, atomic action batch and owned-resource ledger.
- JSON Source Generation snapshot codec, atomic file snapshot store, staging-world two-phase restore coordinator, schema migration registry and opaque record preservation.
- World services: typed relation graph with bidirectional indexes, spatial frame/grid query provider with UInt128 quantized distance, chunked SoA field store with atomic cross-chunk commit, calendar/season/weather domain with timer binding and snapshot.
- Gameplay and economy domains: Inventory aggregate and reservations, trade Saga/Outbox/Inbox, Combat damage pipeline and health resource store, Status Effects with stacking policies and resource transactions, Skill cast state machine and reservations, Projectile registry/processor with deterministic RNG, Agriculture plots/soil fertility/crop growth and quality, Organization aggregate with relation/rule/modifier integration.
- Mod support: manifest/SemVer/dependency resolver, safe-point mod registry with atomic `RegistryDelta` and epoch management, restricted JSON L0/L1 Rule DSL parser/compiler, capability and budget execution binding.
- Diagnostics trace buffer, metrics adapter and trace correlation helpers.
- Headless Host composition root and CLI (`start/run/save/load/pause/resume`), HeadlessWorld sample and runbook.
- Cross-domain Fire→Fertility→Crop E2E integration action provider, Calendar→Agriculture season handler, typed sample scenario and fixture (`samples/Gsr.Sample.FireToFertility/fire-to-fertility.json`).
- P0/P1/P2 benchmark harness, fixed-seed dataset hashing, machine metadata, GC/allocation/queue/memory-slope metrics, JSON+Markdown reports, baseline comparison and 1,000,000-tick soak scenario under `benchmarks/`.

### Changed

- Moved API-PERSIST-002 contracts (`SnapshotHeader`, `SnapshotManifest`, `ISnapshotStore`, `ISnapshotCodec`, `IMigrationStep`, `RestoreOptions`, `OpaqueRecord`) to `Gsr.Persistence.Abstractions`; `IWorldRestorer` remains implemented by `Gsr.Persistence.Json` in `Gsr.Persistence.Runtime`.
- Optimized `SoaEntityStore` query path (ordered StableId block index, selective component filtering, reduced per-operation overhead and allocations) and `Gsr.Rules.Runtime` hot paths (target resolution and validation caching, allocation-free condition evaluation, cached action templates, lazy batch hashes/tokens, cached trigger routes and subscription keys), preserving all ordering, determinism, budget, diagnostic and rollback semantics.
- Optimized the per-hit commit path of rule actions, preserving commit order, rejection reasons, idempotency and result semantics: `IntentBuffer` keeps commands in a plain array and hands its storage off as the frozen snapshot; `CommandHandlerRegistry` publishes registrations as an immutable snapshot so lookups take no lock and validation and dispatch share one lookup; `CommitCoordinator` builds results and merged commands in exact-size arrays, skips sorting for a single buffer (already in local-sequence order) and reuses the immutable `CommandContext` across commands with identical envelope metadata; `RuleEvaluator` resolves compiled plans by definition-reference identity and derives the action batch's instance version token and command sources only when they are read.
- Raised the Rules benchmark default warmup for P0/P1/P2 profiles to 30 iterations to exclude tiered-JIT compilation spikes from measured percentiles without changing datasets, workloads or budgets; updated benchmark reports accordingly.
- Dependency matrix updates approved during implementation: `Gsr.Scheduling` may reference `Gsr.Time`; `Gsr.Domains.Agriculture` and `Gsr.Domains.Organization` may reference the required Core contracts (`Runtime`, `Persistence.Abstractions`, and for Organization `Events`). Boundary tests and `04-Dependency-Graph.md` are in sync.
- `ICommandHandler<TCommand>` and `IEventHandler<TEvent>` drop the `in` generic variance modifier required by C# CS1961 while retaining `in` parameter signatures.

### Performance

Measured on this machine with the committed benchmark harness (reports under `benchmarks/reports/`):

| Scenario | P0 P95 (budget 16.7 ms) | P1 P95 (budget 50 ms) | P2 P95 (budget 100 ms) |
|---|---:|---:|---:|
| `BENCH-ENTITY-001` | 2.339 ms (PASS) | 2.826 ms (PASS) | 10.515 ms (PASS) |
| `BENCH-RULE-001` | 5.296 ms (PASS) | 36.199 ms (PASS) | 240.386 ms (FAIL) |
| Event / Timer / Relation / Attribute / Persistence / Field / E2E | PASS | PASS | PASS |

- P0 and P1 pass every scenario. P2 Rule remains above target: P95 240.386 ms against a 100 ms budget.
- The table was re-measured in a single run on an idle machine. Core, Persistence and Field scenarios do not execute changed code; their rows moved only because the previous report was recorded under a busier machine state.
- Against the previous build measured on the same idle machine, Rule P95 improved from 53.931 ms to 36.199 ms at P1 and from 341.562 ms to 240.386 ms at P2, and per-tick allocation dropped by 31% (P1 47.4 MB to 32.7 MB, P2 285.0 MB to 197.1 MB).
- P0 Rule P95 reflects GC timing rather than a tail regression: the lower allocation rate moves one gen0+gen1 collection into the 15-tick measurement window (P50 improved from 1.834 ms to 1.295 ms). With a 120-tick window (`--measure 120`) P95 improved from 3.993 ms to 3.298 ms and max from 7.708 ms to 6.832 ms at equal total GC pause.
- The dominant remaining Rule cost is the default in-memory idempotency cache of `CommitCoordinator`, which retains every accepted command result for the lifetime of the World. A control run with a non-retaining cache spends about 10 ms less per P1 tick (29%) and 58 ms less per P2 tick (25%); bounding that retention and committing rule actions once per signal instead of once per instance are the next levers, and both change semantics. The follow-up work is planned in `docs/implementation/18-Future-Work.md`.
- `BENCH-LONGRUN-001` (1,000,000 ticks) passes with no timer/owned-resource orphans and an explained heap slope of approximately 0.52 bytes/tick.

### Known Limitations and Compatibility Notes

- All first-release ADRs are now `Accepted` (2026-12-16) on the documented recommended baselines; future changes require new ADRs:
  - ADR-008 Fixed64 Q32.32; ADR-009 `xoshiro256**` v1 + SplitMix64; ADR-010 JSON Source Generator as first-version encoding (binary codec only via a new ADR); ADR-011 own `IEntityStore`/SoA backend; ADR-012 L0/L1 Mod content only (L2/L3 disabled); ADR-014 no network sync/rollback protocol; ADR-015 current + previous minor compatibility window with contiguous +1 migrations; ADR-017 `SpatialFrame` + Int64 quantized coordinates (double only for non-authoritative projection); ADR-018 single world/single logical committer.
- Determinism is claimed for `LocalDeterministic` only; cross-platform bitwise determinism is not guaranteed.
- Host snapshot integration currently covers core world state (time domains, RNG, timer, event queue, tick/seed/identity); domain snapshot participants are bridged through their own contracts/adapters in composition.
- HOST-001 and domain snapshot DTOs keep explicit schema/version boundaries; domain snapshot participants are not all wired into the Host composition root.
- Weather state is single-zone/single-calendar in the first version; `CalendarWeather` does not reference `Agriculture`, and calendar epoch ordinal 0 remains a baseline boundary not dispatched as an agriculture season command.
- Field chunks use `ChunkEdgeLength <= 128`; Mod DSL L1 supports restricted JSON with root-level `x-...` opaque extensions only; L2/L3 code loading is rejected.
- API-PERSIST-002 compatibility follows first-version +1 migration chains; unknown optional chunks are preserved as opaque records while unknown required chunks reject activation.
- The default in-memory `CommitCoordinator` idempotency cache never evicts. Under sustained command volume it grows without bound, slows idempotency lookups and accounts for roughly a quarter of the P1/P2 Rule benchmark tick.
- API surface deviations approved during implementation are recorded in `docs/implementation/16-Traceability-Matrix.md` and the per-task completion reports.

### Verification

- `dotnet restore Gsr.sln`, Release build, `dotnet test Gsr.sln`, and `dotnet format Gsr.sln --verify-no-changes` pass.
- 26 test assemblies, 5,863 tests passing, 0 failures.
- Determinism harness (1/2/4/8 workers, save/load continuation), fault injection suite, persistence compatibility suite and cross-domain E2E-FIRE-001 pass.
- Gate AC-001 through AC-010, Alpha Gate, Beta Gate and RC Gate closed; the P2 Rule performance difference is recorded above and in the benchmark reports.
