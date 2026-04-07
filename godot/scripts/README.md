# Scripts

## Purpose
This directory contains the C# application host for Pixapillars, including
controllers, services, models, infrastructure helpers, and Pantograph bridge
contracts.

## Contents
| File/Folder | Description |
|-------------|-------------|
| `Controllers/` | Scene-facing controllers that translate Godot events into app commands. |
| `Services/` | Business logic and state ownership. |
| `Models/` | Core entities and immutable snapshots. |
| `Infrastructure/` | Cross-cutting helpers such as path handling. |
| `Bridge/` | Pantograph integration contracts and adapters. |

## Problem
Pixapillars needs a host-side application layer that can remain testable and
stable even as the Godot presentation tree changes.

## Constraints
- Business state must not live in scene nodes.
- Pantograph details must not spread across unrelated code.
- File growth and responsibility drift should stay within the coding standards.

## Decision
Use a layered C# structure where controllers translate Godot events, services
own state and orchestration, models stay dumb, and infrastructure isolates
external concerns.

## Alternatives Rejected
- Flat script directory with scene logic and services mixed together: rejected
  because it would make later growth hard to reason about.

## Invariants
- Services own application data and lifecycle decisions.
- Controllers are thin translators between Godot and the service layer.
- Bridge contracts remain the only Pantograph-facing surface in this tree.

## Revisit Triggers
- The Pantograph bridge expands enough to justify a separate package or repo.
- A viewport module requires its own deeper architecture branch.

## Dependencies
**Internal:** `godot/scenes`  
**External:** Godot .NET, .NET 8

## Related ADRs
- None identified as of 2026-04-07.
- Reason: the repo is in initial scaffold state.
- Revisit trigger: application layering changes materially.

## Usage Examples
Create services in controllers and publish immutable snapshots to the UI layer.

## API Consumer Contract
- Consumed by attached Godot scene scripts and future tests.
- Service methods should be deterministic and validate external input at boundaries.
- Controllers must not bypass the service layer to mutate business state directly.

## Structured Producer Contract
- Model records and bridge DTOs here define stable host-side shapes.
- Renaming public DTO fields must be coordinated with persistence and bridge consumers.
- Persisted model changes require explicit migration guidance.

