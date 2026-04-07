# Tests

## Purpose
This directory will contain the canonical C# and integration tests for the
Godot host, application services, and Pantograph bridge.

## Contents
| File/Folder | Description |
|-------------|-------------|
| `README.md` | Test strategy placeholder for the initial scaffold. |

## Problem
Pixapillars needs a dedicated place for unit and integration verification that
is not entangled with scene files or runtime-only code.

## Constraints
- Tests should favor service and bridge boundaries over scene-tree-heavy flows.
- Cross-layer acceptance checks will be required once Pantograph integration lands.
- The repo is still at scaffold stage, so tests are planned before they are numerous.

## Decision
Reserve a dedicated test root now so service and bridge code can grow into a
standardized verification layout.

## Alternatives Rejected
- Colocating all tests in scene scripts: rejected because it would reduce
  discoverability and overcouple verification to runtime nodes.

## Invariants
- The canonical test workflow will run through `launcher.sh --test`.
- Bridge and persistence changes will eventually require integration coverage here.

## Revisit Triggers
- A mixed colocated and dedicated test strategy becomes clearly preferable.

## Dependencies
**Internal:** `godot/scripts`  
**External:** .NET test tooling to be chosen in a later slice

## Related ADRs
- None identified as of 2026-04-07.
- Reason: initial scaffold.
- Revisit trigger: the first test project is added.

## Usage Examples
Future test projects under this directory should cover service behavior and
Pantograph integration boundaries.

## API Consumer Contract
- Consumed by local developers and CI through the launcher workflow.
- Tests should remain deterministic and avoid mutating operator state by default.
- Integration fixtures must clean up sessions and temporary state explicitly.

## Structured Producer Contract
- Test fixtures may become machine-consumed artifacts later, but none exist yet.
- Reason: the scaffold has not added persisted fixtures.
- Revisit trigger: the first committed fixture or mock payload is added.

