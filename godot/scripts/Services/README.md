# Services

## Purpose
This directory contains the application services that own Pixapillars business
state, orchestration, and lifecycle decisions.

## Contents
| File/Folder | Description |
|-------------|-------------|
| `AppStateService.cs` | In-memory owner of pages, groups, image grouping/filter state, and immutable snapshots. |
| `GenerationService.cs` | Page-scoped generation orchestration and output ingestion over the Pantograph bridge. |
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

## Alternatives Rejected
- Multiple feature-local mutable stores: rejected because they would create
  hidden ownership splits and recovery bugs.

## Invariants
- Services are the single source of truth for business data.
- UI and controllers react to snapshots instead of mutating service internals.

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
`AppBootstrapService`, and route generation commands through `GenerationService`.

## API Consumer Contract
- Controllers call service methods to perform business actions.
- Services emit immutable snapshots after accepted mutations.
- Future async work must flow cancellation tokens through service APIs.

## Structured Producer Contract
- `AppSnapshot` and related records are stable host-side data shapes.
- Persisted changes to these models require migration notes.
- Ordering semantics for lists should remain deterministic.
