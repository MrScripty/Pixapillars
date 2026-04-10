# Tests

## Purpose
This directory contains the canonical C# test runner for the Godot host,
application services, and Pantograph bridge.

## Contents
| File/Folder | Description |
|-------------|-------------|
| `Pixapillars.Tests.csproj` | Console-based test project that references the Godot C# host. |
| `Program.cs` | Lightweight test runner for service and infrastructure boundary checks. |
| `README.md` | Test strategy and standards contract for this directory. |

## Problem
Pixapillars needs a dedicated place for unit and integration verification that
is not entangled with scene files or runtime-only code.

## Constraints
- Tests should favor service and bridge boundaries over scene-tree-heavy flows.
- Cross-layer acceptance checks will be required once Pantograph integration lands.
- Tests avoid third-party test framework dependencies until the project needs
  richer fixture or assertion support.

## Decision
Use a mirrored test root with a small console runner so `launcher.sh --test`
executes real tests without introducing additional package dependencies.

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
**External:** .NET SDK

## Related ADRs
- None identified as of 2026-04-07.
- Reason: initial scaffold.
- Revisit trigger: the test harness changes materially.

## Usage Examples
Run `./launcher.sh --test` from the repository root. The launcher executes the
console test project and returns non-zero if any test fails.

## API Consumer Contract
- Consumed by local developers and CI through the launcher workflow.
- Tests should remain deterministic and avoid mutating operator state by default.
- Integration fixtures must clean up sessions and temporary state explicitly.

## Structured Producer Contract
- The console runner output uses `[pass]` and `[fail]` prefixes for machine-readable summaries.
- Test fixtures may become machine-consumed artifacts later, but none exist yet.
- Reason: current tests create temporary data at runtime.
- Revisit trigger: the first committed fixture or mock payload is added.
