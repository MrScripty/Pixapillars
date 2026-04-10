# Controllers

## Purpose
This directory contains Godot-facing controllers that receive scene lifecycle
events and user interaction, then translate them into commands on the service
layer.

## Contents
| File/Folder | Description |
|-------------|-------------|
| `MainController.cs` | Root scene controller for startup wiring and service composition. |
| `MainController.Events.cs` | Page-selection handlers that forward commands to services. |
| `MainController.GenerationEvents.cs` | Prompt, queue, scroll-fill, status refresh, and cancellation handlers. |
| `MainController.CurationEvents.cs` | Group, heart, image selection, and full-preview handlers. |
| `MainController.Layout.cs` | Responsive scene layout measurement and column sizing. |
| `MainController.Lifecycle.cs` | Shutdown cleanup, event unsubscription, and persistence flush. |
| `MainController.Rendering.cs` | Snapshot-to-control synchronization for page, job, group, and status views. |
| `MainController.SeedControls.cs` | Seed mode and base seed controls backed by page generation settings. |
| `MainController.ImageTiles.cs` | Thumbnail tile construction and image tile input handling. |
| `MainController.Selection.cs` | Selected-image detail state and full-preview cleanup. |
| `MainController.Text.cs` | UI text truncation and status string formatting. |

## Problem
Godot nodes need a place to translate engine events into application commands
without letting those nodes become the application layer.

## Constraints
- Controllers must stay thin.
- Controllers can depend on services and models, but not on persistence details directly.
- Godot node references should remain local to the controller layer.

## Decision
Use one root controller per major scene surface and keep orchestration logic in
plain C# services.

## Alternatives Rejected
- Putting business rules directly in scene nodes: rejected because it would
  split ownership of application state across the scene tree.

## Invariants
- Controllers do not own persistent application data.
- Controllers only publish derived view state to controls.
- Generation cancellation controls delegate to service-owned feed generation
  state instead of mutating job state directly.

## Revisit Triggers
- Scene complexity requires controller extraction by feature area.

## Dependencies
**Internal:** `../Services`, `../Models`  
**External:** Godot .NET node lifecycle

## Related ADRs
- None identified as of 2026-04-07.
- Reason: initial scaffold.
- Revisit trigger: multiple top-level scenes or viewports appear.

## Usage Examples
Attach `MainController.cs` to the root scene and update labels from app snapshots.

## API Consumer Contract
- Consumed by Godot scene files through script attachment.
- Controllers may allocate services during startup but must release long-lived resources cleanly.
- Input handlers should forward commands explicitly rather than mutating UI state ad hoc.

## Structured Producer Contract
- Controllers produce transient view updates only.
- They do not define persisted artifacts or external payload contracts.
- If controller-produced messages become machine-consumed, document them here.
