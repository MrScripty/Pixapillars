# Plan: Pixapillars Godot C# Host

## Objective

Build Pixapillars as a Godot 4 desktop application with C# as the primary app
host, Pantograph behind a narrow bridge, a high-performance infinite image
feed, and future-ready 3D viewport support.

## Scope

### In Scope

- Godot 4 desktop application shell
- C# controllers, services, models, and infrastructure
- Infinite-scrolling image feed with thumbnail loading
- Prompt pages, hearts, groups, and restore-on-reopen behavior
- Pantograph integration through a lightweight bridge
- Linux and Windows support with macOS best-effort

### Out of Scope

- Pentimento crate reuse in v1
- Direct Rust or GDExtension integration in v1
- Cloud sync or collaboration
- Mobile targets
- Advanced 3D editing tools in v1

## Inputs

### Problem

Pixapillars needs a desktop host that can support a feed-heavy 2D UI now and
future 3D scene or object viewport workflows later.

### Constraints

- Pantograph remains the generation backend.
- Godot and C# are the runtime host for v1.
- Business state must stay in the C# application layer, not the scene tree.
- The Pantograph contract must remain narrow and replaceable.
- Infinite scrolling must not rely on unbounded UI node growth.

### Assumptions

- Godot `Control` UI is sufficient for the initial feed shell.
- A custom pooled or virtualized feed will be needed for large image counts.
- Pantograph integration starts as a lightweight local bridge rather than
  direct bindings.
- Future Rust integration remains optional and must not shape v1 boundaries.

### Dependencies

- Godot 4 with .NET support
- Pantograph headless workflow APIs under `pantograph-workflow-service`
- Coding standards in the local `Coding-Standards` repo

### Risks

| Risk | Impact | Mitigation |
| ---- | ------ | ---------- |
| Naive Godot feed implementation creates one node per image indefinitely | High | Design pooling or virtualization from the start |
| Pantograph details leak across controllers and scenes | High | Freeze a Pixapillars bridge contract before deep UI work |
| Scene scripts accumulate business state | High | Keep a single app-state owner service and immutable snapshots |
| Packaging/export behavior differs materially across platforms | Medium | Standardize launcher flows and platform smoke checks |
| Future Rust integration pressures current architecture prematurely | Medium | Treat Rust reuse as a later adapter boundary, not a current requirement |

## Definition of Done

- Users can create multiple prompt pages.
- Scrolling queues more generation work and appends results continuously.
- Hearts and groups persist and restore on reopen.
- The feed remains responsive with a large local image set.
- Pantograph sessions are started, monitored, and cleaned up through one
  app-owned lifecycle path.
- Linux and Windows builds work through the launcher flow.

## Milestones

### Milestone 1: Host Shell and C# Architecture

**Goal:** Establish the Godot project, launcher, source layout, and frozen app
contracts.

**Tasks:**
- [x] Create the root plan document for the Godot and C# architecture.
- [x] Scaffold the Godot project, launcher, and source roots.
- [x] Add `README.md` coverage for the source directories.
- [x] Define initial core models for pages, images, groups, jobs, and snapshots.
- [x] Define the initial Pantograph bridge interface and DTOs.

**Verification:**
- `bash -n launcher.sh`
- `./launcher.sh --help`
- Source directory README coverage reviewed manually

**Status:** In progress

### Milestone 2: Persistence and App State

**Goal:** Centralize persistent application data in C# services.

**Tasks:**
- [ ] Implement persistence for pages, image metadata, hearts, groups, and settings.
- [ ] Separate metadata storage from image file storage.
- [ ] Define cache and thumbnail retention policy.
- [ ] Build a single app-state owner service that publishes immutable snapshots.
- [ ] Add startup restore and shutdown flush behavior.

**Verification:**
- Unit tests for repositories and app-state services
- Integration test for restore-on-reopen
- Acceptance check for create page -> save -> reopen

**Status:** Not started

### Milestone 3: Pantograph Bridge and Session Lifecycle

**Goal:** Integrate Pantograph through a narrow bridge with one owner for page
session lifecycle.

**Tasks:**
- [ ] Implement a lightweight local bridge around Pantograph workflow APIs.
- [ ] Support `workflow_get_io`, `workflow_preflight`,
  `create_workflow_session`, `run_workflow_session`, `close_workflow_session`,
  status, and queue operations.
- [ ] Normalize Pantograph failures into Pixapillars-specific error types.
- [ ] Add one page generation controller with start, stop, retry, and cleanup.
- [ ] Add bounded queue depth and keep-alive policy.

**Verification:**
- Contract tests for bridge request and response mapping
- Integration tests for create, run, status, cancel, and close lifecycle
- Recovery check for restart with active work

**Status:** Not started

### Milestone 4: Infinite Feed UI

**Goal:** Build a Godot-native image feed that stays responsive under growth.

**Tasks:**
- [ ] Build prompt page navigation and composer UI.
- [ ] Build the image feed using pooling or virtualization.
- [ ] Add thumbnail loading, full-image loading, and placeholders.
- [ ] Add selection, detail panel, and keyboard navigation.
- [ ] Push updates from services to controllers and UI without global polling loops.

**Verification:**
- UI integration tests for append, render, and selection flows
- Manual performance check with a large seeded image set
- Acceptance check for scroll -> queue more -> images appear

**Status:** Not started

### Milestone 5: Curation Features

**Goal:** Add the core organizational workflows.

**Tasks:**
- [ ] Heart and unheart images.
- [ ] Create groups, assign images, and filter by group.
- [ ] Add multi-select and bulk actions.
- [ ] Add page duplication and prompt metadata editing.
- [ ] Add safe archive or delete semantics.

**Verification:**
- Unit tests for curation services
- Integration tests for persisted hearts and groups
- Acceptance check for prompt -> generate -> heart -> group -> reopen

**Status:** Not started

### Milestone 6: Viewport and Future 3D Readiness

**Goal:** Reserve the host architecture for future 3D workflows without forcing
that work into v1.

**Tasks:**
- [ ] Add a viewport module boundary to the architecture.
- [ ] Add a basic 3D preview shell and camera controls.
- [ ] Route viewport interaction through controllers and services.
- [ ] Define future extension points for Rust, GDExtension, or extracted kernels.

**Verification:**
- Manual viewport smoke test
- Architecture review confirming viewport code does not own app state

**Status:** Not started

### Milestone 7: Packaging and Release Hardening

**Goal:** Make the app operable and releasable across supported platforms.

**Tasks:**
- [ ] Add export presets and packaging workflow.
- [ ] Add isolated launcher state for dev and verification flows.
- [ ] Add changelog and release artifact workflow.
- [ ] Add Linux and Windows smoke checks.
- [ ] Add bounded release smoke verification.

**Verification:**
- `./launcher.sh --test`
- `./launcher.sh --build-release`
- `./launcher.sh --release-smoke`

**Status:** Not started

## Execution Notes

- Freeze the Pantograph bridge contract before the UI spreads backend details.
- Treat the infinite feed as a virtualization problem from the start.
- Keep scene scripts thin and put business logic in plain C# services.

## Commit Cadence Notes

- Commit after each milestone slice is complete and verified.
- Use conventional commits and atomic slices.

## Re-Plan Triggers

- Godot `Control` feed rendering cannot stay responsive at the required scale.
- Pantograph requires streaming or lifecycle semantics beyond the initial bridge.
- 3D requirements become central enough to reorder milestones.
- Direct bindings become clearly safer or simpler than the bridge.

## Recommendations

- Use a lightweight bridge first instead of direct Pantograph bindings.
  This keeps the v1 host architecture simple and decoupled.
- Defer Pentimento reuse until the viewport or high-performance editing work is
  real. Premature integration would distort the Godot and C# architecture.

## Standards Collision Notes

- `FRONTEND-STANDARDS.md` is web- and DOM-shaped. Apply the event-driven sync,
  cleanup, and no-optimistic-update principles by analogy to Godot scenes and
  controllers rather than literally.
- `ACCESSIBILITY-STANDARDS.md` is HTML-specific. Preserve keyboard navigation,
  focus visibility, and dialog focus management using Godot equivalents.
- `DOCUMENTATION-STANDARDS.md` refers to `src/` and equivalent roots. Treat
  `godot/scenes`, `godot/scripts`, and `godot/tests` as the equivalent source
  roots and require `README.md` there.
- `TOOLING-STANDARDS.md` examples are Rust and Node-heavy. Keep the launcher,
  hooks, and CI principles, but substitute Godot and .NET commands.
- `LANGUAGE-BINDINGS-STANDARDS.md` applies only when Rust bindings are added
  later. It is not a v1 implementation constraint.
- `CODING-STANDARDS.md` and `ARCHITECTURE-PATTERNS.md` still apply strongly if
  "backend-owned data" is interpreted as "service-owned data" inside the C#
  host process.

## Completion Summary

### Completed

- Initial Godot and C# implementation plan created

### Deviations

- None yet

### Follow-Ups

- Implement persistence and Pantograph bridge slices

### Verification Summary

- Pending initial scaffold verification

### Traceability Links

- Module README updated: `godot/scenes/README.md`
- Module README updated: `godot/scripts/README.md`
- ADR added or updated: N/A in this slice

