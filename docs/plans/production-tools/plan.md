# Production tools

Status: in progress. Parts 0 and 1 are done.

## Objective

Track shots and assets, render passes, mix lights, work with USD and build materials from nodes, so that a scene can go
from a first note to an approved picture, and on to other programs.

Not part of this: work in teams through Fire Moss, and render engines other than Godot.

## Parts

Each part has a feature branch and is merged into `main` when all of its sections are.

| Part | Sections | Done when |
| --- | --- | --- |
| 0. Checks | One workflow | Every pull request is built, tested and started. Done. |
| 1. Shot tracking | Status, versions and links; notes; agents | A note becomes an approved shot, with an agent doing the work in between. Done. |
| 2. Render passes | Passes; one picture per light | The EXR files open in Blender, and the light pictures add up |
| 3. Lights | Mixer; shapes and controls; rules | A light can be changed after rendering and the change taken into the scene |
| 4. USD | Reading; edits as a layer; validation | An edited file passes OpenUSD's validation and opens in Blender |
| 5. Materials | Graph and editor; files | A network is made, assigned by a rule, and read again from MaterialX and USD |

A part counts as done with tests, a description in the README, and pictures of it at work in the running app.

## Decisions

- **Tracking has a file of its own.** Undo is for the scene and must not take back what someone said about it. The project
  file stays as it is, so earlier versions of the app still read it. `gallery/tracking/<project>/track.json` holds
  statuses, the list of versions and the notes; each version is one more file beside it.
- **A version is everything a shot shows**, as a scene with only that shot (`ShotStill`). It can be drawn again at any size.
  Bringing it back changes that shot and no other. Objects that are different now come back as copies.
- **An approval is for one state.** It holds the fingerprint of what was approved. After a change the shot is in progress
  again, and undoing the change restores the approval.
- **Notes have the form of Fire Moss comments** (its decision 0006): one map of threads apart from the scene, each with an
  anchor, the words it was about, whether it is resolved, and messages that keep their place when they are deleted. Fields
  that only Pixapillars has are added beside those that Fire Moss reads.
- **Agents come in by one door.** A small program speaks MCP and passes each call to the running app through a socket that
  only the user can open. The app checks it completely. No call approves anything, so there is nothing to protect by
  asking nicely.

## Limits that are accepted

- Whoever can write the user's files can also change `track.json`. The door keeps out mistakes of agents, not malware.
- Names are only what someone typed, as in Fire Moss.
