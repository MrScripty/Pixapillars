# Scenes

## Purpose
This directory contains the Godot scene files that define Pixapillars' visual
shell and compose the C# controller scripts into a runnable desktop app.

## Contents
| File/Folder | Description |
|-------------|-------------|
| `Main.tscn` | Initial application shell scene with the main controller attached. |

## Problem
Pixapillars needs a stable scene root that can host a feed-heavy 2D interface
today and expand to 3D preview or viewport features later.

## Constraints
- Scene files must stay thin and avoid owning business state.
- Runtime orchestration belongs in C# controllers and services.
- The scene tree must remain simple enough to refactor as the feed architecture evolves.

## Decision
Start with a single root scene and attach a controller that composes the
application services, instead of spreading app startup logic across many nodes.

## Alternatives Rejected
- Godot-only scene scripting with business logic in nodes: rejected because it
  would blur presentation and application responsibilities.

## Invariants
- Scene files only describe presentation structure and controller attachment.
- Persistent application data is not authored directly in `.tscn` files.

## Revisit Triggers
- The app shell grows enough to require dedicated sub-scenes for feed,
  navigation, and viewport areas.

## Dependencies
**Internal:** `godot/scripts/Controllers`  
**External:** Godot 4 scene system

## Related ADRs
- None identified as of 2026-04-07.
- Reason: the repo is in initial scaffold state.
- Revisit trigger: the scene composition model changes materially.

## Usage Examples
Open `Main.tscn` as the application entry scene from `project.godot`.

## API Consumer Contract
- Consumed by the Godot runtime as the main scene.
- Controllers attached here must tolerate empty or scaffold-level services.
- Scene startup should remain deterministic and side-effect-light.

## Structured Producer Contract
- `.tscn` files are machine-consumed by Godot and should be modified with care.
- Node paths referenced by attached scripts must stay aligned when renamed.
- Future changes that add generated scenes should document regeneration rules.

