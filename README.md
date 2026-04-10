# Pixapillars

Pixapillars is a Godot 4 desktop application with a C# host layer that manages
prompt pages, an infinite AI image feed, local curation, and future 3D viewport
work. Pantograph remains the backend for workflow and image generation.

## Current State

The repository is in initial scaffold mode. The implementation plan lives in
`IMPLEMENTATION-PLAN-godot-csharp.md`.

## Canonical Workflow

```bash
./launcher.sh --help
./launcher.sh --install
./launcher.sh --build
./launcher.sh --run
./launcher.sh --test
```

`./launcher.sh --install` now prefers the bundled Linux Godot Mono archive in
`redistributable/` and extracts it for local use before falling back to a
system `godot4` or `godot` binary.

## Runtime Requirements

- .NET SDK 8.0+ for the `net8.0` C# project
- Godot 4 Mono/.NET build

The bundled redistributable in this repo is
`redistributable/Godot_v4.6.2-stable_mono_linux_x86_64.zip`.

## Pantograph Native Binding Configuration

Pixapillars uses Pantograph's generated C# binding and the
`pantograph_headless` native library. It does not use a Pantograph HTTP server.
The launcher points .NET native-library resolution at the local Pantograph build
output by default.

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

Defaults assume the sibling Pantograph repo at
`../../ai-systems/Pantograph`, workflow `Tiny SD Turbo Diffusion`, prompt
binding `prompt-input:text`, output binding `image-output:image`, and sibling
Pumas-Library repo at `../../ai-systems/Pumas-Library`.

The current native Pantograph session API caps individual binding payloads at
32 KiB. Until Pantograph exposes file-backed image artifacts through the native
session API, Pixapillars defaults generation dimensions to 128x128 so inline PNG
outputs can be returned and imported reliably.

Build the Pantograph native library before running generation if it is not
already present:

```bash
cargo build --manifest-path "../../ai-systems/Pantograph/Cargo.toml" -p pantograph-uniffi
```

Generated images are copied into app-managed storage and receive thumbnail
derivatives so the Godot shell can render feed previews from thumbnails instead
of loading full-resolution assets by default. Full-resolution image loading is
reserved for the selected-image preview flow.

Imported images can also be assigned to local groups, and the current image
feed can be filtered by the selected group without changing page ownership.
