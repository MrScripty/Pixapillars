# Bridge

## Purpose
This directory contains the Pantograph integration contract and future adapter
implementations used by the C# host.

## Contents
| File/Folder | Description |
|-------------|-------------|
| `IPantographBridge.cs` | Application-facing Pantograph bridge interface. |
| `PantographBridgeModels.cs` | DTOs and enums for Pixapillars-to-Pantograph coordination. |
| `PantographRunInputBuilder.cs` | Builds validated run input payloads for prompt, dimensions, and seed. |
| `NativePantographBridge.cs` | Direct C# binding adapter over Pantograph's embedded runtime. |
| `PantographHeadless/` | Generated C# UniFFI binding source for `pantograph_headless`. |
| `UnavailablePantographBridge.cs` | Safe fallback bridge for unconfigured local development. |
| `PantographBridgeFactory.cs` | Default bridge creation based on environment configuration. |

## Problem
Pixapillars needs to integrate with Pantograph without letting workflow or
session contract details leak throughout the Godot and C# codebase.

## Constraints
- The bridge must be replaceable later with direct bindings or Rust adapters.
- Pantograph-specific failures must be normalized for the app host.
- Lifecycle ownership for sessions and queued work must remain explicit.

## Decision
Define a narrow application-facing bridge contract and implement it through
Pantograph's direct native C# binding surface.

## Alternatives Rejected
- Calling Pantograph details directly from controllers and services: rejected
  because it would couple the host too tightly to backend semantics.

## Invariants
- Pantograph access flows through this directory's contracts.
- Bridge DTOs remain stable enough for controllers and services to depend on.

## Revisit Triggers
- Generated C# binding packaging changes.
- Streaming or event delivery needs a richer lifecycle contract.

## Dependencies
**Internal:** `../Models`  
**External:** `System.Threading.Tasks`

## Related ADRs
- None identified as of 2026-04-07.
- Reason: initial scaffold.
- Revisit trigger: the bridge transport or ownership model changes.

## Usage Examples
Create the default bridge through `PantographBridgeFactory.CreateDefault()` and
inject the returned `IPantographBridge` into generation services.

Current environment variables:
- `PIXAPILLARS_PANTOGRAPH_PROJECT_ROOT`
- `PIXAPILLARS_PANTOGRAPH_HEADLESS_LIBRARY_DIR`
- `PIXAPILLARS_PANTOGRAPH_APP_DATA_DIR`
- `PIXAPILLARS_PANTOGRAPH_WORKFLOW_ROOTS`
- `PIXAPILLARS_PANTOGRAPH_WORKFLOW_ID`
- `PIXAPILLARS_PANTOGRAPH_USAGE_PROFILE`
- `PIXAPILLARS_PANTOGRAPH_PROMPT_NODE_ID`
- `PIXAPILLARS_PANTOGRAPH_PROMPT_PORT_ID`
- `PIXAPILLARS_PANTOGRAPH_OUTPUT_NODE_ID`
- `PIXAPILLARS_PANTOGRAPH_OUTPUT_PORT_ID`
- `PIXAPILLARS_PANTOGRAPH_WIDTH_NODE_ID`
- `PIXAPILLARS_PANTOGRAPH_HEIGHT_NODE_ID`
- `PIXAPILLARS_PANTOGRAPH_DIMENSION_PORT_ID`
- `PIXAPILLARS_PANTOGRAPH_IMAGE_WIDTH`
- `PIXAPILLARS_PANTOGRAPH_IMAGE_HEIGHT`
- `PIXAPILLARS_PANTOGRAPH_TIMEOUT_MS`
- `PIXAPILLARS_PANTOGRAPH_OUTPUT_ROOT`
- `PIXAPILLARS_PUMAS_LIBRARY_ROOT`

The prompt and output node/port values remain explicit until Pixapillars uses
Pantograph workflow I/O discovery to resolve bindable surfaces dynamically.

The native bridge prepares an app-local workflow copy before runtime startup.
That copy makes node types explicit for the embedded executor, points Pumas
model paths at the configured local Pumas-Library when available, and marks
diffusion execution environments ready for the current direct native runtime.

Generated image paths returned by Pantograph are importable only when they
resolve inside `PIXAPILLARS_PANTOGRAPH_OUTPUT_ROOT`. Inline base64 PNG image
outputs are also imported into Pixapillars-managed image storage. Default
generation dimensions stay at 96x96 until Pantograph can return file-backed
image artifacts or raise the native output binding payload cap.

## API Consumer Contract
- Consumed by application services, not scene nodes directly.
- Async methods must accept cancellation tokens when long-running.
- Errors should be reported as structured bridge results rather than raw transport failures.

## Structured Producer Contract
- DTO field names and enum values define the host-side Pantograph contract.
- `PantographRunInputBuilder` maps Pixapillars run requests to Pantograph
  workflow input node IDs and ports, including the configured seed input.
- Any transport-specific metadata should stay out of these types.
- Contract changes require coordinated updates in services and persistence consumers.
