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

## Pantograph Bridge Configuration

The current C# host expects Pantograph bridge settings through environment
variables:

- `PIXAPILLARS_PANTOGRAPH_BASE_URL`
- `PIXAPILLARS_PANTOGRAPH_API_TOKEN`
- `PIXAPILLARS_PANTOGRAPH_WORKFLOW_ID`
- `PIXAPILLARS_PANTOGRAPH_PROMPT_NODE_ID`
- `PIXAPILLARS_PANTOGRAPH_PROMPT_PORT_ID`
- `PIXAPILLARS_PANTOGRAPH_OUTPUT_NODE_ID`
- `PIXAPILLARS_PANTOGRAPH_OUTPUT_PORT_ID`

The prompt and output node/port variables exist because workflow I/O discovery
is not yet wired into the host. They make the current binding assumptions
explicit instead of burying them inside the transport adapter.

Generated images are copied into app-managed storage and receive thumbnail
derivatives so the Godot shell can render feed previews from thumbnails instead
of loading full-resolution assets by default. Full-resolution image loading is
reserved for the selected-image preview flow.

Imported images can also be assigned to local groups, and the current image
feed can be filtered by the selected group without changing page ownership.
