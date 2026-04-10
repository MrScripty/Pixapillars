# Models

## Purpose
This directory contains the host-side data models for pages, images, groups,
jobs, sessions, and immutable application snapshots.

## Contents
| File/Folder | Description |
|-------------|-------------|
| `AppModels.cs` | Core record types used by services and controllers. |

## Problem
The app needs stable data shapes that can be shared between services,
controllers, persistence, generation seed policy, and bridge code without
coupling those layers.

## Constraints
- Models must avoid framework-specific behavior.
- Public shapes should stay deterministic and easy to serialize later.
- Persistent model changes need explicit migration planning.

## Decision
Use immutable record types for app-state snapshots and core entities, with IDs
owned by the application layer.

## Alternatives Rejected
- Mutable Godot node-backed data models: rejected because they would tie state
  to the scene tree and complicate testing.

## Invariants
- Models do not contain orchestration logic.
- IDs are stable string identifiers suitable for persistence and bridge payloads.

## Revisit Triggers
- Persistence requires dedicated storage DTOs separate from runtime records.

## Dependencies
**Internal:** `../Services`, `../Bridge`  
**External:** .NET base types

## Related ADRs
- None identified as of 2026-04-07.
- Reason: initial scaffold.
- Revisit trigger: persistence or bridge contracts diverge from runtime models.

## Usage Examples
Create immutable snapshots in services and hand them to controllers for view updates.

## API Consumer Contract
- Consumed by services, controllers, and future persistence adapters.
- Public fields should remain safe for serialization and comparison.
- Breaking changes to IDs or timestamps require migration notes.

## Structured Producer Contract
- These record types define the host-side business data contract.
- `PageGenerationSettings` stores per-page seed policy and seed progression.
- `ImageRecord.Seed` stores the seed used when it is known; older records may
  have no seed.
- Ordering guarantees should be applied by services, not assumed by raw collections.
- Persisted consumers must be updated if field semantics change.
