# Code

| Folder | Owns | May use |
| --- | --- | --- |
| `Pumas/` | Finding Pumas, its HTTP contract, loading models | nothing here |
| `Generation/` | Settings, seeds, time estimates, making one picture and the loop that makes images and 3D models | `Pumas/` |
| `Reading/` | Questions, vectors and the loop that shows images to models | `Pumas/` |
| `Library/` | Walls, projects, GLB files and preferences on disk, checking 3D models from elsewhere, copies for other programs, the wall layout | `Generation/`, `Reading/`, `Scenes/`, `Passes/` |
| `Grading/` | Color corrections and the connection to Crispen | nothing here |
| `Passes/` | EXR files, masks as Cryptomatte, and pictures of passes to look at | nothing here |
| `Scenes/` | What a scene is, its shots, lights and rules, mixing lights after rendering, time and keys, how looks combine, undo, presets, cutting out and blending images, writing USD, PDF and the arguments for videos | `Grading/` |
| `Tracking/` | Statuses, notes, versions of shots, how two differ, which shot uses what, and their files | `Library/`, `Scenes/` |
| `Shading/` | Materials made of nodes: what they are, the kinds of nodes, writing them as shaders, ready-made ones, and those that are kept | `Library/` |
| `Usd/` | Running the program that reads and writes USD, and checking what it says | `Scenes/` |
| `Agents/` | What agents can ask for and in which form, the MCP server, the socket to the open app, changes to scenes | `Tracking/`, `Scenes/` |
| `Crawl/` | How the caterpillar walks, rides images and falls | `Library/` (the wall layout) |
| `Ui/` | Design tokens and reusable controls | Godot |
| `App/` | The app's state (`Studio`) and its views, those of a scene in `App/Scenes/`, those of tracking in `App/Track/`, what is done for agents in `App/Agents/`, opening USD files in `App/Usd/` | everything |

All but `Ui/` and `App/` don't use Godot. The test project compiles them without the
engine, so a Godot type there breaks the build.

## Rules worth knowing

- `Studio` is the only owner of app state. Views call its methods and redraw on `Changed` and `WallChanged`. Everything in
  it runs on the main thread; only image decoding and file access leave it. It delegates to `ModelChoices` (which model
  does each job), `Sorting` (what is shown, labels and search), `Selection` (the picked images) and `ProjectBook` (projects
  and their groups).
- What is open is an `IPictureSet`: a wall, a group or a whole project. Images know their wall, so work on a set can touch
  images of many walls.
- A group only names images by wall and image id. The image, its 3D model, labels and favorite stay with its wall, and there
  is never a second copy to keep in step. Members that can't be found, for example because a wall is unreadable, stay in the
  project's file and are only left out of view.
- A project is one JSON file that is replaced as a whole.
- A run works through a fixed list of `Sources` or makes new images from the prompt until its limit. A source removed in the
  meantime is passed over.
- A changed image goes on the wall of its source and records it in `Change`. It is requested in the source's size.
- A model is chosen per `ModelJob`. `PumasContract` turns one served model into one entry for each job it can do.
- The Pumas library lists decision and embedding models as text only even when they see images. For models that aren't
  loaded, `ModelLoader` therefore looks for their `mmproj` file. A loaded model's own descriptor is reliable.
- llama.cpp models must be served with device `auto`; Pumas refuses `gpu` for its router.
- `PumasContract` checks everything a server sends. Unknown added fields are ignored, as the Pumas contract asks.
- Closing the HTTP connection is how a generation is cancelled. A failure whose outcome is `unknown` must never be sent
  again, because the first request may still be running.
- Prompts go out in the `prompt` input form when the model lists it. Pumas 0.9.0 refuses steps, guidance, sampler and
  scheduler with plain `text` input, although it lists those settings.
- Settings are always sent explicitly. Pumas would otherwise apply values saved for the model, which can differ from the
  defaults it advertises.
- A wall is `wall.json`, a folder of PNG files, one of GLB files and `images.jsonl`, which is only ever appended to. A line
  is written after its file is complete. `thumbnails/` and `vectors/` can be deleted at any time.
- A 3D model belongs to the image it was made from, so a wall item is always an image, perhaps with a 3D model. Pumas always
  makes textures; for a plain one `Glb` removes them before saving.
- Labels are stored under a key made from the exact question and its labels. Changing a question never shows old answers.
- Vectors only compare within one model, so each model has its own file. Similarities lie close together; they are used to
  order images, never to leave any out.
- `ShapeStage` draws a 3D model only when something changed. `ShapePainter` uses it for the tiles, in the image's own
  proportions, so the wall keeps its layout.
- A tile shows a picture of its 3D model. `TileTurner` puts one live `ShapeStage` over the tile under the pointer, so a wall of
  hundreds has a single live one. A press that moves turns the model, one that doesn't opens the image.
- `WallView` only creates tiles near the visible part of the wall, and `Thumbnails` keeps a fixed number in memory.
- The greys in `Palette` are neutral on purpose, so they don't tint how an image is judged. Amber is for the main action,
  focus and images being made. The caterpillar is green.
- The caterpillar follows a path of legs that are tied to the tiles, so it moves with them. `Wanderer` lets go when its
  image is out of sight or gone. `CaterpillarLayer` never takes mouse input, and it stays home when the desktop asks for
  less animation.

## Scenes

- A scene is an immutable record in its project's file. `SceneDesk` owns the open one, and every change goes through it and
  `SceneDraft`, which keeps the undo steps. Changes of the same kind within a second are one step. The camera has none.
  Between `Begin` and `Settle` everything is one step however long it takes, and `Cancel` takes it back.
- Moving, turning and sizing with G, R and S or a handle is a `SceneGrip`, which works everything out from where the objects
  were at first. `SceneCanvas` gives it the pointer and the keys while it lasts.
- What is cut out of an image is what `Cutout` finds, with the strokes of the `Piece` drawn over it by `MaskBrush`. Only the strokes
  are stored, never the mask, so undo and the slider work with them. `PictureAsset.CutOut` keeps the last masks and is the one
  source for the shader, for picking and for the export.
- Passes are made by `PassMaker` from the same stage as the picture. `SceneStage.Passes.cs` has a second camera in the same world without any
  light or effects; the shaders then give out a number instead of light (`data.gdshaderinc`). A new shader for something in a scene has to include
  that file too, or it is missing in the passes. Numbers come back as half floats, so distances are split into three whole numbers.
- Finished pictures are drawn with `Frames.Force`, many in one frame of the app. The engine reports these frames like any other, so whoever waits
  for a frame uses `Frames.DrawnAsync`. Waiting for `FramePostDraw` itself gave blank pictures while something was rendered. Moved nodes only reach the engine with an ordinary
  frame, so whatever moves between two samples needs `ForceUpdateTransform`, or it stays where it was and shows as a ghost.
- Pictures of single lights have to add up, so everything a scene is lit by has to belong to exactly one `LightPart`, and nothing may depend on
  how bright something else is. That is why the engine's specular occlusion is off and temporal antialiasing rests for them. The engine
  also ignores `AmbientLightEnergy` for the light of a sky, and `LightBakeMode` for bounced light of the sun. The sky shaders have their own
  strength, and what they show to the camera is apart from the light they give (`backdrop.gdshaderinc`).
- An approval holds the fingerprint of what a shot shows, which is made from its JSON (`ShotStill`). A new setting of a scene therefore is
  null until someone sets it, and isn't written then. Otherwise an update of the app would end approvals.
- While an image is painted, `SceneDesk.Scene` is seen from near and `SceneDesk.Whole` keeps the real view. Rendering, exporting and
  saving shots use the latter.
- Scenes are stored as Godot has them, with Y up. What the user sees has Z up, like Blender, and `Axes` goes between the two.
- An object can only be stretched along its own axes, so that it is never skewed.
- A piece names its image like a group does. One whose image is gone stays in the scene and isn't drawn.
- Looks combine as object over rule over group over scene, value by value; null means not set. `Scene.LookOf` is the only place that
  does this. Rules for lights are applied by `Scene.Lit`: what shows, measures or exports light needs the scene it returns, and what changes
  or keeps the scene needs the one without. The mixer's notes hold the values without rules too.
- The engine has bulbs and spots only. A panel, a disc or a tube is one of them that moves over its surface while frames are added up, in the color its
  image has there (`LampPicture`). `SceneStage.Split` turns diffuse light and shine into the engine's two numbers.
- New settings of lights and lamps are null until someone sets them, and the usual value is stored as null: an approval holds a fingerprint of the scene, so
  a setting that is written with every scene would end all approvals.
- Light is added up first and fitted to a screen last (`LightFitter`): in the stage after all samples, in the mixer (`MixStage`) after all lights. Done the
  other way round, highlights that move from sample to sample would be cut off and vanish. The mixer shows small pictures of the lights from the graphics
  card while something changes, and adds up the whole ones from the file when it rests. What it has to know is in the notes of the EXR file (`MixNotes`).
- `SceneStage` draws the scene for both the canvas and `SceneRenderer`, so a render can't look different. It is linear light
  after the tone mapping, and `print.gdshader` turns it into sRGB.
- The stage draws only after a change: a few frames that settle, then sixty that are averaged. In each of those the main
  light and the lamps shine from another point of their surface, which makes soft shadows without noise. What Godot does for
  soft shadows in one frame shows dots, so it is used only while something moves.
- What must be awaited must also be asked for: Godot draws no frame while nothing changes, so waiting for one without a
  redraw lasts until the mouse moves.
- Bounced light (SDFGI) takes its light from the background, so that is always a sky. For a plain color, the sky shaders show
  it to the camera only (`backdrop.gdshaderinc`). It is measured anew after a change, for 45 frames, before averaging.
- A light falls on some objects by layers, one for each different list. `LightLayers` hands them out, and there are only so
  many. Godot has no area light with shadows for what a panel needs, so it is a spot that moves over the panel while averaging.
- A `Shot` holds its view and, only if it has its own, light, looks and grade. `Scene.In` gives the scene as a shot has it. While
  one is open, `SceneDesk` sends each change to the shot or the scene, whichever owns that part.
- Time is counted in whole frames. A shot has a length and no start; `Timeline` works out where each one is, so moving one can't
  leave a gap. Keys count from the start of their shot. `ShotKeys` and `Motion` say where everything is at a frame.
- `SceneDesk.Changed` means that anything may be different. `Moved` only means another moment, and only what shows the moment listens
  to it. Playing sends just that, because refreshing every panel for each frame would be too slow.
- `ScenePlayer` owns playing. `MomentLayer` draws clips, sketches and fades over the scene, on the canvas as in a video.
  `FrameComposer` makes whole pictures with it, for the board and for videos, and `Film` tells FFmpeg what to do with the frames
  and sounds.
- `ShotPictures` makes the pictures of the board one by one while nothing else is drawn. They are a cache and can be made again.
- FFmpeg is a program of its own, started by `Ffmpeg`. A video or a folder of images gets its name only when it is complete.
- `SceneWork` owns what a model does for a scene: 3D models, changed images and videos, one at a time and never beside a run. It
  puts the result into the scene as one undo step, and only if the object or shot is still there.
- A mask is only sent to a model that says it takes one, which Pumas has from 0.10 on. With or without it, `Retouch` blends a
  painted area into the original with a soft edge, so every pixel outside it stays exactly the same.
- A painted asset is a `Piece` with a `Block`. Its strokes are on a sheet: the whole picture of the camera at the first stroke,
  standing in the scene. The object shows a part of that sheet, and a version (`GalleryImage.Guide`) says which part it fills, so
  versions of any proportions land in the same place. `Guiding` has the geometry, `GuidePlan` and `GuideWords` what a model is asked.
- `GuideWork` makes the versions, through `SceneWork` like all other work for a scene. The first version of an asset shows itself,
  which is no undo step: `SceneDraft.Amend` puts it into the whole history. All later ones wait until they are chosen.
- An asset made into the scene is shown without light, since it has its light already. What the model sees is therefore rendered
  before exposure, bloom and grade, which happen to the result again.
- `VideoPlan` chooses the size and number of frames of an AI video. The limits a video model gives can be far more than a
  graphics card can hold, so they alone are no guide.
- `RenderWork` owns rendering, finishing and videos. A finished version is one request for a changed image, through `PictureMaker`
  like those of a run, and never at the same time as one. The API has no strength, so `Finish.Prompt` says in words how close
  it has to stay.
- `UsdWriter` writes text USD in meters with Y up, and its lights by the specification. Blender 5.0 reads a distant light four
  times too strong; that is its mistake and isn't made up for in the file. The folder gets its name only when it is complete.
- An imported model is checked by `ModelFile` before Godot reads it, and saved as one GLB without lights and cameras. It is an
  item of the wall "Imported 3D models" like any other, with a name instead of a prompt.
- The stage draws a few pixels more on each side than it shows, because screen effects are wrong at the edges.
- Crispen runs as a program of its own, `crispen-rpc mcp`, and is only spoken to through `CrispenClient`. It is started with
  the first scene, started again if it is lost, and ends with the app.
- While a slider moves, Crispen makes a color table and shaders apply it, on surfaces to the surface color and on the picture
  to the result. `Grader` keeps the tables. Detail, sharpness, mist and grain need neighbouring pixels, so only the render has
  them: there Crispen gets the ungraded picture and the whole grade.
- A Crispen grade works on the numbers of the file as they are. The tables take sRGB, so the picture for a render is saved as
  sRGB in half floats too. In linear light the same grade would look different.

## USD files

- OpenUSD is C++ and Python, so it runs in a program of its own: `godot/usd/pixusd`, which `UsdHelper` starts once for each task. A file
  that makes it crash doesn't end the app. It says one line of JSON for each thing, and its result is in files in a folder: `scene.json`
  with what there is, and a GLB for each shape. `UsdFile` checks it before anything is made of it.
- The program never saves a file that it opened. What it changes to look at a pose is in the session layer.
- One object of the app is one prim: a component, an instance or a single mesh. `reader.cut` decides that. Its shape is seen from the prim, so
  that copies share it; what turns can't express, such as being mirrored or slanted, goes into the shape. See `places.split`.
- `UsdArrival` makes the scene and `UsdOrigin`, which is what everything was like in the file, for telling later what the user changed.
  `Piece.Prim` is where an object is in the file, and `Scene.Usd` names the origin in `gallery/usd/scenes/`.
- `UsdEdits` compares a scene with its `UsdOrigin`, and `writer.py` turns that into a layer with the file as its sublayer. All objects, lamps
  and cameras of the file are listed, also those that didn't change, so that they stay when what they are in is moved. A place is changed by
  one more transform before all others, so what moves in the file goes on moving.
- In USD, what is written about a prim also goes to whatever refers to it or is a copy of it. `sharing.py` finds these, and writes on them
  what they had before. Instancers get prototypes of their own when what they copy is changed. Whatever writes about a prim of the file
  calls `Sharing.keep` right after, before anything else is measured.
- The layer grows under a hidden name and replaces only a file that says it is from the same scene and still has the sum it was
  written with. Of the folder with new objects only files that are as they were made are removed (`.pixapillars` in it lists them).
- The program works for as long as its input is open. Closing that, or the end of the app, makes it stop and clean up. A copy of an object has no `Prim`, because only one of them can be the one in the file.
- New lamps are described in meters and scaled as a whole. Blender doesn't scale the radius of a round lamp, and takes
  `normalize` in centimeter files for ten thousand times as bright.
- The GLBs only name their materials (`usd-` and an id). `SurfaceShelf` has these, by the sum of what they are, so hundreds of objects share a few
  textures. `ShapeStage.ReadAsync` puts them on. A file for elsewhere needs `Imports.PackAsync`.
- `shape_extras.gdshader` adds glow, holes and glass. Only USD materials use it (`SceneStage.IsRich`), so that older scenes and
  what was approved in them stay as they are. Glass is drawn as dots that change with every sample.
- Blender takes the opacity of a texture from its colors when these are scaled, so `UsdWriter` gives it a node of its own then.
- Whatever isn't shown is added to `Missing` where it is noticed. Nothing is left out silently.
- `launcher.sh --get-usd` installs what `godot/usd/requirements.txt` names, by its sums. A newer OpenUSD needs new sums there.

## Tracking

- `Tracker` owns the statuses and versions of all projects, on the main thread. They are in `tracking/<project>/`, beside the project's own
  file, so an earlier version of the app still opens the project. A file that can't be read is never written.
- A shot is named by its scene and its own id, because a copied scene keeps the ids of its shots.
- A version is the shot as a scene of its own (`ShotStill.Of`), with everything it shows and nothing else. Its picture is drawn
  afterwards and can be made again from that.
- `ShotStill.Print` is a fingerprint of what can be seen. An approval holds the one it was given for and counts only while the shot still
  has it. Names, notes and hidden objects aren't in it.
- `ShotStill.BringBack` may change nothing but its shot. What another shot shows differently comes back as a copy that is hidden in the
  scene and shown by this shot. The tests check that with many made-up scenes.
- Only a person can approve, and take an approval back. `Track` and `StatusRecord` refuse it from an agent, also in a file.
- All versions of an image are one asset, named by the image they began with (`ShotUses.KeyOf`).
- `StillMaker` draws all pictures of shots that aren't on the canvas, one at a time.
- `Track.Notes` is written as `comments` in the form of Fire Moss's `web/src/lib/comments/thread.ts`. Fields of our own are marked in `Note.cs`; Fire
  Moss passes over them. Only its author changes a message, only people resolve.
- A spot on a 3D model is in the coordinates of its file, on an image in fractions of its size, so a note stays on it in every scene and
  in the viewer. Where to draw its pin is asked for each frame (`NotePins.Locate`).
- `NotePins` lies over a picture and takes only the left button. All else goes on to the canvas or the viewer below.
- Agents start `launcher.sh --mcp`, which is the small program in `godot/mcp/`. It speaks MCP and passes each call to the open app over a Unix socket
  (`AgentWire`). It is compiled from the same files, but the app trusts nothing it says and checks every call again.
- `AgentTools.All` is the one list of what agents can do. Its `Form`s are both what agents are told, as JSON Schema, and what is checked.
- The rules for agents are in `Track` (they can't approve, resolve or change what others wrote) and in `AgentDesk.ChangeAsync` (no change may alter an
  approved shot). A new tool must go through `Tracker` and must not give a way around them.
- `McpServer` answers clients with the handshake that ended with version 2025-11-25 and those since 2026-07-28 without one.

## Materials

- A `ShaderNetwork` is an immutable record in the `Look` that has it, by value. Copies with the same `Id` are one material:
  `Scene.WithMaterial` changes all of them, except those that a shot has for itself. `Essence` is what an approval looks at.
- `NodeKinds` lists every kind of node with its name, inputs and usual values as in MaterialX, and the code it stands for. A kind
  that isn't known is kept and passed over, so files from later versions stay whole.
- `ShaderWriter` writes a network as one function of `network.gdshaderinc` and `shape.gdshaderinc`. Values are uniforms, so dragging a
  number needs no new shader; wires, types and fixed choices are part of the text. `NetworkShaders` keeps the shaders by their text.
- `NetworkEdits` holds everything the editor does to a network, without Godot: wires, values, copies. `MaterialPanel` shows a network as
  `NodeCard`s in a `GraphEdit` and never keeps one itself; it draws again what the desk says. Undo is therefore that of the scene.
- Points on an object are measured from the middle of its foot with its longest edge as 1. Patterns so fit objects of any size.
- `FileGraphs` turns a network into nodes as files have them. What the app does by itself, such as making a color of a number or a look on
  top, is a node there. `MaterialXWriter` and `UsdShadeWriter` write that down. Points are measured in the material by three rows and a
  shift (`object_x` and so on), which are its inputs, so one material fits every object.
- Reading is done by `godot/usd/pixusd/networks.py` with MaterialX itself, for `.mtlx` files and for USD. The app tells it which kinds of
  nodes there are (`NodeKinds.Describe`), so a new kind only has to be added there. Everything else is translated or kept as unknown.
- OpenUSD from PyPI can't read `.mtlx` files or look up MaterialX's nodes. `mtlx_files.py` puts stand-ins for the files into the stage in
  memory, and the writer's check looks the nodes up in MaterialX.
- The network of a USD file goes by where points are in that file. They are in the third to sixth set of places of its GLB, which Godot
  gives to shaders as `CUSTOM0` and `CUSTOM1`.
- `SceneStage.BakeAsync` draws a surface laid out as its images are, once for each property (`BAKE` in `shape.gdshaderinc`), and
  `BakedSurface` makes images or plain values of that.
- `usd/tests/materials.usda` is what the app writes for a layer. When that changes, a test says so; write the file anew with it.
- Where a variable in a function has the name of a uniform, Godot reads the uniform and says nothing. `ShadingTests` looks for that,
  and has Godot check the shader of every kind of node.
