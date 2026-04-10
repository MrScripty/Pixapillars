# Services

## Purpose
This directory contains the application services that own Pixapillars business
state, orchestration, and lifecycle decisions.

## Contents
| File/Folder | Description |
|-------------|-------------|
| `AppStateService.cs` | In-memory owner of pages, groups, image grouping/filter state, and immutable snapshots. |
| `IGenerationRunner.cs` | Narrow contract used by feed coordination to request generation runs. |
| `GenerationService.cs` | Page-scoped generation orchestration and output ingestion over the Pantograph bridge. |
| `GenerationSeedService.cs` | Per-page seed policy and seed reservation for generation runs. |
| `FeedDemandPlanner.cs` | Pure viewport-to-image-demand calculations for the infinite feed. |
| `FeedGenerationCoordinator.cs` | Single owner for bounded page feed-fill generation loops. |
| `AppBootstrapService.cs` | Startup and shutdown coordination for persisted app state. |

## Problem
Pixapillars needs one owner for application state so scene nodes do not compete
to mutate the same data.

## Constraints
- Services should remain Godot-agnostic where practical.
- Long-lived background work must have explicit ownership and cleanup.
- Services must publish derived snapshots instead of leaking mutable internals.

## Decision
Start with a root app-state service that owns page and group state and can grow
into the central orchestration surface for feed and Pantograph integration.
`FeedDemandPlanner` stays pure so viewport math can be tested without Godot,
while `FeedGenerationCoordinator` owns page fill loops through the
`IGenerationRunner` contract. `GenerationSeedService` owns seed progression so
repeated runs for a page can vary without controller-side seed math.

## Alternatives Rejected
- Multiple feature-local mutable stores: rejected because they would create
  hidden ownership splits and recovery bugs.

## Invariants
- Services are the single source of truth for business data.
- UI and controllers react to snapshots instead of mutating service internals.
- Feed generation loops and cancellation state are bounded and owned by
  `FeedGenerationCoordinator`.
- Seed changes flow through `GenerationSeedService` and page generation settings.

## Revisit Triggers
- Persistence and queue orchestration justify splitting this directory into more
  focused services.

## Dependencies
**Internal:** `../Models`  
**External:** .NET collections and events

## Related ADRs
- None identified as of 2026-04-07.
- Reason: initial scaffold.
- Revisit trigger: state ownership changes materially.

## Usage Examples
Instantiate `AppStateService`, subscribe to `SnapshotChanged`, persist through
`AppBootstrapService`, route generation commands through `GenerationService`,
and use `FeedGenerationCoordinator` when the UI needs enough generated images
to fill a measured feed viewport. Use `GenerationSeedService.ReserveNextSeed`
before submitting a run that should vary from previous outputs.

## API Consumer Contract
- Controllers call service methods to perform business actions.
- Services emit immutable snapshots after accepted mutations.
- Future async work must flow cancellation tokens through service APIs.

## Structured Producer Contract
- `AppSnapshot` and related records are stable host-side data shapes.
- Persisted changes to these models require migration notes.
- Ordering semantics for lists should remain deterministic.
