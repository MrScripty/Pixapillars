# Infrastructure

## Purpose
This directory contains cross-cutting host helpers such as filesystem and path
utilities that support the C# application layer without owning business rules.

## Contents
| File/Folder | Description |
|-------------|-------------|
| `AppPaths.cs` | Central path builder for app data, cache, and image storage roots. |
| `PathValidator.cs` | Centralized path validation utility for external path input. |
| `AppJson.cs` | Shared JSON serializer configuration for persisted data and bridge payloads. |
| `IAppStateStore.cs` | Interface for loading and saving application state documents. |
| `JsonFileAppStateStore.cs` | Atomic JSON file persistence for host-owned app state. |
| `GeneratedImageStore.cs` | Imports generated image files and creates app-managed thumbnails. |
| `ImageDisplayPathResolver.cs` | Resolves safe thumbnail display paths with a full-image fallback. |

## Problem
Path handling and environment-specific file layout need one implementation so
controllers and services do not improvise filesystem logic.

## Constraints
- External paths must be validated at the boundary.
- Platform-specific filesystem details must stay behind helpers.
- Infrastructure code must not absorb service orchestration logic.

## Decision
Centralize host path construction and validation here so future persistence and
bridge code can share the same rules.

## Alternatives Rejected
- Inline path handling inside services and controllers: rejected because it
  would duplicate validation logic and increase security risk.

## Invariants
- All external path validation flows through `PathValidator`.
- App-owned directories come from `AppPaths` rather than ad hoc string joins.

## Revisit Triggers
- Platform-specific path behavior grows enough to require per-platform classes.

## Dependencies
**Internal:** `../Services`  
**External:** `System.IO`

## Related ADRs
- None identified as of 2026-04-07.
- Reason: initial scaffold.
- Revisit trigger: platform-specific storage behavior diverges.

## Usage Examples
Resolve app-owned storage roots through `AppPaths.BuildDefault` and persist the
application state through `JsonFileAppStateStore`. Import Pantograph output
files through `GeneratedImageStore`, which stores full-resolution assets under
the image root and smaller thumbnails under the cache thumbnail root. Feed and
list surfaces should resolve display assets through
`ImageDisplayPathResolver`, while explicit preview/detail flows can opt into
`LocalPath`.

## API Consumer Contract
- Consumed by services and bridge adapters before file I/O occurs.
- Validation returns safe absolute paths or rejects input cleanly.
- Helpers should remain side-effect-light except for deliberate directory creation.

## Structured Producer Contract
- Produces host-side path and validation outputs, not persisted schema artifacts.
- If path layout semantics change, migration and cleanup behavior must be documented.
- No ordering guarantees apply beyond deterministic path construction.
