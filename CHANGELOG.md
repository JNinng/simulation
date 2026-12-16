# Changelog

All notable changes to GSR (Gameplay Simulation Runtime) are documented in this file.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to semantic versioning for its APIs and schemas.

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
- Raised the Rules benchmark default warmup for P0/P1/P2 profiles to 30 iterations to exclude tiered-JIT compilation spikes from measured percentiles without changing datasets, workloads or budgets; updated benchmark reports accordingly.
- Dependency matrix updates approved during implementation: `Gsr.Scheduling` may reference `Gsr.Time`; `Gsr.Domains.Agriculture` and `Gsr.Domains.Organization` may reference the required Core contracts (`Runtime`, `Persistence.Abstractions`, and for Organization `Events`). Boundary tests and `04-Dependency-Graph.md` are in sync.
- `ICommandHandler<TCommand>` and `IEventHandler<TEvent>` drop the `in` generic variance modifier required by C# CS1961 while retaining `in` parameter signatures.

### Performance

Measured on this machine with the committed benchmark harness (reports under `benchmarks/reports/`):

| Scenario | P0 P95 (budget 16.7 ms) | P1 P95 (budget 50 ms) | P2 P95 (budget 100 ms) |
|---|---:|---:|---:|
| `BENCH-ENTITY-001` | 5.722 ms (PASS) | 4.552 ms (PASS) | 16.358 ms (PASS) |
| `BENCH-RULE-001` | 1.865 ms (PASS) | 52.294 ms (FAIL) | 342.524 ms (FAIL) |
| Event / Timer / Relation / Attribute / Persistence / Field / E2E | PASS | PASS | PASS |

- P0 all scenarios pass. P1/P2 Rule budgets remain above target; the dominant remaining cost is per-hit `CommitCoordinator`/`IntentBuffer`/command-envelope allocation and handler dispatch outside the optimized `Gsr.Rules.Runtime` paths (see `benchmarks/reports/p1-summary.md`, `p2-summary.md`).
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
- API surface deviations approved during implementation are recorded in `docs/implementation/16-Traceability-Matrix.md` and the per-task completion reports.

### Verification

- `dotnet restore Gsr.sln`, Release build, `dotnet test Gsr.sln`, and `dotnet format Gsr.sln --verify-no-changes` pass.
- 26 test assemblies, 5,833 tests passing, 0 failures.
- Determinism harness (1/2/4/8 workers, save/load continuation), fault injection suite, persistence compatibility suite and cross-domain E2E-FIRE-001 pass.
- Gate AC-001 through AC-010, Alpha Gate, Beta Gate and RC Gate closed; P1/P2 performance differences are recorded above and in the benchmark reports.
