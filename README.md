# Pixapillars

Write one prompt and get an endless wall of images or 3D models, until you stop it. Then sort them,
collect the good ones into groups for your projects, turn whole groups into 3D models, and arrange them in scenes where you
set materials, light and colors, plan a film with a shot board and a timeline, and keep track of its shots and their versions.

![A group of the best images from many walls: whales, fox astronauts, ceramic monsters, beetles and greenhouses](docs/group.webp)

**Paint a scene in rough colors, say what each one is, and have it made in its place:**

![Four clay assets in a scene, with their versions and prompts in the Guide panel](docs/guide.webp)

**Then light it, give it materials, and turn it into a film:**

![Three teapots in evening light, with a panel for their materials and a timeline of three shots](docs/scene.webp)

Pixapillars is a Linux desktop app made with Godot and C#. The images are made on your own computer by
[Pumas Library](https://github.com/MrScripty/Pumas-Library), using FLUX.3 or any other text-to-image model it serves. Other
models in Pumas turn images into 3D models, label them and make them searchable.

## Open it

```bash
./launcher.sh
```

The first start builds the app. To open it from your applications menu instead, run `./launcher.sh --shortcut` once.

You need:

- Pumas Library 0.9.0, running. Pixapillars finds it by itself. The 0.8.2 build of 18 December 2026 works too.
- The .NET SDK 8.0 or later.
- Godot 4.6.2 with .NET support. `./launcher.sh --get-godot` downloads it into `redistributable/`, or name your own in `GODOT`.
- A graphics card with Vulkan.
- For videos and sounds, FFmpeg.
- To open and edit USD and MaterialX files, OpenUSD and MaterialX: `./launcher.sh --get-usd` installs them into `redistributable/`, from PyPI and
  checked against known sums. It needs Python 3.12 or later. Pixapillars also offers that when you open the first USD file. Everything else works without it.
- For color grading, [Crispen](https://github.com/MrScripty/Crispen): `cargo build --release -p crispen-rpc` in its folder.
  Pixapillars finds it in `../../creative-media/Crispen`, on the `PATH`, or where `PIXAPILLARS_CRISPEN` says. Everything
  else works without it.

If no image model is loaded, Pixapillars lists the ones installed in Pumas and loads the one you choose. FLUX.3 also needs
stable-diffusion.cpp, the Qwen3-VL 4B text encoder (GGUF) and `flux2-vae.safetensors` in Pumas. When you choose
**Load FLUX.3**, Pixapillars records in your Pumas library that these files belong together, and adds a runtime profile
named Pixapillars if there is none for stable-diffusion.cpp.

The other features each need one more model in Pumas:

| Feature | Model | Runtime |
| --- | --- | --- |
| 3D models | TRELLIS.2 or another image-to-3D model | trellis.cpp |
| AI videos of shots | A video model that starts from an image, such as LTX-2.3 | stable-diffusion.cpp or PyTorch |
| Labels | A decision model that sees images, such as d1 2B | llama.cpp |
| Search | An embedding model that sees images, such as EmbeddingGemma 2 | llama.cpp |

**Settings** (Ctrl+comma) lists what your Pumas has for each and lets you choose. Decision and embedding models that only
read text can't be used. The label and search models are loaded when they are first needed.

Loaded models share the graphics memory. If FLUX.3 no longer fits next to the others, Pumas keeps part of it in main memory,
which makes images much slower and can slow down the whole computer. Unload models you don't need in Pumas.

## Use it

![A wall of ceramic monster planters filling up in Pixapillars, with the prompt and settings beside it](docs/wall.webp)

1. Describe the image.
2. Choose a shape, a size and how many images. The panel shows exactly the settings the chosen model offers.
3. Press **Start**. Images appear at the top as they are made. **Stop** ends the run at once.

Each prompt has its own wall. Running the same prompt again adds to it, and **History** opens earlier ones. Changes made
during a run apply to the next run.

### Select

Point at an image and choose the circle in its corner. Shift+click selects everything up to the next one, and Ctrl+A all
images shown. The bar at the bottom then adds the selected images to a group, makes 3D models of them, changes them, marks
them as favorites or moves them to the trash.

### Projects and groups

A project collects the images you want to use, sorted into groups such as furniture or plants. Select images on any wall and
choose **Add to group**. An image can be in several groups, and it stays on its wall too.

The **Projects** panel lists them. A group, or a whole project, opens like a wall: you can filter, search and label it. The
**…** button of each can

- **Make 3D models** of all its images that have none yet, with the 3D settings of the Create panel;
- **Change images**, see below;
- **Copy files to a folder** as PNG and GLB, one folder per group. Files keep their names, so copying again only adds what is
  new. Files of images you took out of the group stay in the folder;
- rename or delete it. Deleting a project or group never deletes images.

### Change images

Choose **Images** from **Images shown** in the Create panel, or **Change** for selected images, and describe the change, such
as "Make it out of rusty iron". Every image gets a new version in its own size, and the originals stay. New versions join the
groups of the project or group you started from. This needs a model that takes images, such as FLUX.3.

### 3D models

Choose **3D models** in the Create panel. They are made from new images of a prompt, or from the images shown or selected
that have none yet. **Textured** keeps the colours; **Plain** saves only the form. A 3D model takes the place
of its image on the wall. Drag it there to spin and tilt it; let go while moving and it keeps spinning for a moment. Click
to open it larger, look at it without its texture, or see the image it came from. In the viewer, **Make 3D model** makes
one from a single image.

One took about two minutes with detail 512 and more than five with 1024 on a laptop RTX 5090. Plain ones take as
long as textured ones, because the model always paints.

### Look dev and scenes

A scene puts 3D models and images on a stage, to arrange them and work on their materials, light and color. **Look dev**
above the wall opens one or starts a new one. For selected images it is in the bar at the bottom, and for a single one in
the viewer; both put the images in the scene you choose. The **Projects** panel lists all scenes, and the menu of a group
has **Put in a new scene**. Every scene belongs to a project; without one, Pixapillars starts "My project".

The images of the project's groups, or those on the wall, are at the bottom: click one or drag it into the picture.

- The controls are those of Blender: **G**, **R** and **S** move, turn and size what is selected, **X**, **Y** or **Z** after
  them hold it to an axis, and a typed number is exact. A click keeps it, a right-click takes it back. **Keys** below the
  scene lists all of them.
- **Move, Turn and Size** at the top say what dragging an object does, and which handles it has. A drag beside the objects
  selects with a box. A click goes through the transparent and cut out parts of an image to what is seen behind it.
- The middle or right mouse button turns the camera, with Shift moves it, and scrolling brings it closer. So does the
  compass in the corner, where a click on an axis looks from there. **Camera** has the lens and blur.
- **Floor** at the top shows or hides the floor.
- **Object** has the exact place of what is selected. Drag sideways on a number to change it, or click to type. Shift makes
  the drag finer, Ctrl moves in steps, and Escape or a right-click takes it back. All number boxes work like this. Images can
  be shown in their exact colors whatever the light.
- **Cut out**, there too, removes an even background from an image. To refine that, or to cut out an image by hand, press **/**
  or **Refine with a brush**: the image is shown alone and from the front, what is cut away is red, and a drag cuts more away or
  brings it back. Ctrl does the opposite meanwhile, **X** switches, **[** and **]** change the size, and scrolling zooms to the
  pointer. **Only similar colors** paints just what looks like the place you begin on, such as background between leaves. Cut out
  can still be changed afterwards; the strokes stay on top of it. **/** again returns to the scene.
- **Change with AI**, for an image shown alone, takes a description of the change, such as "Make the pot blue". With **Painted
  area** only what you paint over changes. Every change is a new version; **Versions** switches between them, and the original
  stays. The model always makes the whole image anew, and Pixapillars puts only the painted area of it into the original.
- **Make 3D model** turns an image into a 3D model where it stands, about as large and turned the same way, with its look and
  its keys. Only what isn't cut out is used, so a clean cutout makes a better model. Undo brings the image back.
- **Look** has paint, gloss, metal, varnish and glow, with ready-made looks such as gold and clay. Set it for
  everything, for a group, for one object or by a rule. The closest setting wins, and what isn't set comes from the wider
  one, so a change to a group reaches all its objects but leaves alone what you set for one of them. **Save** keeps a look for all
  scenes of the project, **Copy** and **Paste** move it to other objects.
- **Material**, in the Look panel, makes 3D models of something else than their files say: marble, wood, brushed steel, hammered
  copper, rust over paint, concrete, terrazzo, velvet, molten rock or snow on top. These are networks of nodes that are computed at every
  point of the object, so they need no images and have no seams. Like the rest of a look, a material can be set for everything, a
  group, an object or by a rule, and paint, gloss and color corrections come on top of it. Agents can choose materials by name.
- **Nodes** beside it opens the material below the scene, as the steps it is made of: images, noise and other patterns, math, colors,
  mixes and layered surfaces. Drag wires between the dots, let one go over nothing to choose what comes next, and drag numbers;
  the scene follows at once. The ball shows the selected node, or the whole material when none is. **New material** begins with the
  object as it is. Changing a ready-made material makes your own of it. **Keep** makes a material available in every scene.
  Nodes marked ≈ are simplified in Pixapillars; hold the mouse over the mark to read how. Images that you drop on the nodes become nodes.
- **MaterialX files** (`.mtlx`) open in there too, under **More**, or by dropping them on the window: their materials are kept and can be
  used in every scene. **Save as a MaterialX file** writes a material with its images into `gallery/exports/Materials/`. What a file has that
  can't be shown is listed, and nodes that aren't known stay in the material, but aren't written into
  files again. An object's own colors are gray in such a file, since it knows no object.
- **Rule**, in the Look panel, gives a look to every object that meets certain conditions, also to those you add later. A
  condition looks for words, such as "teapot", in names, groups, prompts and labels, or at the kind of object. **Add condition**
  adds up to nine more. All of them have to be met or any of them, and each can ask that the words are not there, as in "rim, but
  not top". A rule wins over groups, and an object's own look over rules.
- A rule for **Lights** changes the lamps and the main light that meet its conditions: brightness and color on top of what they
  have, and diffuse light, shine, shadow and falloff where nothing is set on the lamp itself. It can also turn them off. The
  settings of the lamps stay as they are, so switching the rule off brings the light back. Agents see rules but can't change them.
- **Light** has ready-made setups, the main light, bounced light, and what is behind: a color, a sky, one of your images or
  a panorama. **Light from around** takes a panorama (HDR, EXR or an image twice as wide as high) and lights the scene with
  it. The button **Lights everything** of each light limits it to some objects, or leaves some out.
- **Add lamp** puts bulbs, spots, panels, discs and tubes in the scene. The larger a lamp, the softer its shadows. Besides
  color, strength and reach each has a **Falloff**, and **Diffuse light**, **Shine** and **Shadows** on their own, so a lamp can
  give a kettle a highlight and light nothing else, or fill a scene without a shadow. The main light has these three too.
  **Choose image** has a spot throw an image like a projector, a bulb throw a panorama around itself, and a larger lamp shine with the image's colors.
- **Color** grades with Crispen: the finished picture, or only the surfaces of a group or an object. Detail, sharpness, mist
  and film grain show in the rendered image only.

Hold **C** or the compare button to see the scene without looks and grades. Scenes are saved by themselves, and deleting one
never deletes images.

**Import** at the bottom adds 3D models from elsewhere (GLB, glTF or FBX), and so does dropping the files on the window. Their
lights, cameras and movements are left out. They are kept on a wall of their own.

#### Guided generation

**Guide**, at the top of a scene, is for painting what should be in it and having it made in place. Drag to rough something in: every
color is one asset, and it stands where its lowest point touches the floor or another object. **New asset** begins the next one.
Describe each asset in its field, and give all of them one style if you like.

| Painted | Made by FLUX.3 |
| --- | --- |
| ![Four flat colors: a tree, a house, a toadstool and a snail](docs/guide-painted.webp) | ![A clay tree, cottage, toadstool and snail in the same shapes and places](docs/guide-made.webp) |

**Make all** makes versions of every asset, a few of each or on and on until you stop it, and **Make this one** only of the picked
one. Each version appears in the place, size and view of its asset. Turn the wheel over an asset to go through its versions, also
while more are made. The lock keeps a version, **Shuffle** tries another combination of the others, and favorites are preferred.

- **Cut out** makes the asset alone and cuts away its background, so the light of the scene falls on it. If a pale edge or shadow
  stays, raise **Cut out** in the Object panel; about 0.6 suits FLUX.3.
- **In the scene** makes it into the picture the camera sees, with the light and shadows there. It fits best from that camera.
- **Distance from the camera** moves an asset nearer or farther while it looks the same from here.

**Redraw as seen from here**, in the Object panel, turns any object into such an asset: a picture of it from the camera takes its
place, and the versions made of that keep its perspective. The object itself is hidden, not deleted.

Models that take a reference image follow the painted outline; others only follow the words. With a version of Pumas and a model
that take masks, the painted area is sent as a mask.

#### Shots

**+** beside **Shots** saves the view under a name. While a shot is open, **Own light**, **Own looks** and **Own color** let it
differ from the scene in just that; everything else stays shared. Click the open shot again to go back to the scene.

**Board**, at the top, shows the shots as a story in pictures. Drag them into another order, or use Alt with the arrow keys. **Add
shot** adds a view of the scene, paper to draw on, or an image or video; files can also be dropped on the board. The **Shot** panel has
the length, what happens, what is said, and how the shot begins and ends: a cut, a dissolve or black. **D** draws on the open
shot. **Export board** makes a PDF or PNG pages with the pictures and texts.

**Make AI video**, in the Shot panel, has a video model bring the first picture of the shot to life, by what you wrote under What
happens. It makes up to ten seconds. The clip then takes the place of the scene in that shot, and **Shows** switches back.

#### Status and versions

Every shot has a status: to do, in progress, needs review or approved. Change it on its card on the **Board** or in the **Shot**
panel. An approval counts for what was approved: when anything in the picture changes afterwards, the shot is in progress again,
and undoing the change brings the approval back.

**Keep version** in the Shot panel keeps the shot as it is, with a few words about what is new; approving it does so too. Click
a version to compare it with the shot as it is now, or to bring it back. In the comparison you can choose any two versions, drag the
edge between them or hold **C**, and read what differs. Bringing a version back changes that shot alone. An object that other shots
show differently comes back as a copy, which only this shot shows.

**What it uses** shows the images and 3D models in the picture of a shot. Click one to see its own status and versions, and every
shot that uses it. **Use in all scenes** there swaps one version for another everywhere.

**Whole project**, above the board, or **Shots and assets** in the menu of a project lists all of them, by status if you like. The name that
stands beside your versions is in the settings.

#### Notes

**Review**, at the top of a scene, is for saying what should change. Click in the picture to pin a note to that frame of the shot, or
choose **Object** to pin it to a spot on an object, which it follows from every side. **Whole shot** writes one about all of it. In the viewer,
**Pin a note** does the same for an image or 3D model of a project; a note on an object in a scene shows there too.

Click a pin or a note to read it, reply, or change what you wrote. **Resolve** puts it away, and replying to a resolved note opens it
again. The list can show open or resolved notes, search them, and show those where an agent or a person wrote last. A note says when the shot or image
has changed since. The board shows how many are open for each shot, and **Whole project** lists all of them.

Notes stay when you undo changes to the scene. They are stored in the form of Fire Moss comments, so that they can be shared through it
later.

#### Agents

Programs such as Claude Code can work on your notes. Turn on **Let agents work here** in the settings, press **Copy for Claude Code** and paste
the command in a terminal; for other agents, copy the command they have to start as a local MCP server. Pixapillars has to be open. Then ask, for
example: "Work on the open notes in Tea party."

Agents can list projects, shots, assets and notes, read what is in a shot, look at pictures of shots, versions, assets and notes, change a scene, keep a version,
reply, and mark something as to do, in progress or ready for review. You see each change as it happens. A version of a shot is kept before an agent first changes it,
and in the open scene each change is one step to undo.

**Only you can approve a shot or resolve a note.** Agents also can't change what is approved, not even by changing something it shares with
another shot. (A shot that begins with a dissolve shows the end of the shot before it; an approval is only for the shot itself.) In a scene that isn't open,
they can only change what a kept version can bring back. All of this holds for what they ask Pixapillars for. A program that runs as you could still change files itself, so only let in agents that you trust.

The connection is a socket on this computer that only your user can open; nothing goes over the network. The agent sends what it reads to its own model, though.

#### Timeline

**Timeline**, below the scene, plays the shots one after another with their sounds. Drag the end of a shot to change its length,
and split one at the playhead. Sounds can be moved, trimmed, faded and made louder or quieter.

Objects, lamps and the camera move by keys, which belong to the open shot. Go to a frame, place what is selected and press **I**.
With nothing selected, that sets a key for the camera. Or press the record button, and everything you move gets a key by itself. A
key can go on smoothly, evenly or hold until the next one. Drag keys to retime them.

#### Render

**Render image** saves a PNG up to 3840 pixels wide in `gallery/renders/`, one folder per project. It never replaces an
earlier one. The **Render** panel can do all shots in one go.

**Make video** there saves all shots, or the open one, as an MP4 with their sounds, or as numbered images. **Fine** has
softer shadows and less flicker, but can take several seconds for each frame in which something moves. Mist, grain, detail and sharpness of a grade show in single images only.

**Render passes** save an EXR file beside each image, and beside each frame when a video is saved as images. It has the light
before it is fitted to a screen, brighter than white where it is, and what you choose:

| Pass | In the file | |
| --- | --- | --- |
| Lights | `Light …` | The light of the main light, of each lamp, of the surroundings, and of what shines by itself |
| Depth | `Depth.Z` | The distance from the camera's plane in meters, and 1e10 where there is nothing |
| Normals | `Normal.X` `.Y` `.Z` | Which way surfaces face in the scene, with Z up |
| Masks | `CryptoObject…`, `CryptoGroup…` | Cryptomatte for objects and for groups, by the names they have in the scene |
| Base color | `BaseColor.R` `.G` `.B` | The colors of surfaces without light |

Choose a pass above a rendered image to look at it. In Blender, add an Image node to the compositor for the passes, and a
Cryptomatte node that is set to Image to pick objects.

- The pictures of the lights add up to the whole. For half of all pixels the sum is exact to about 0.2 %, and for 99 of 100
  to about 1 % without bounced light and 3 to 8 % with it. Shiny metal mirrors bounced light less exactly, and single pixels can be further off.
- The shadows of all lamps share one picture, so they are coarser with more than about 30 bulbs, and coarser still with more than 90. With 60
  bulbs, 99 of 100 pixels were exact to 4 %.
- The main light's shadow on a floor that only catches shadows is part of "Background and glow", since that floor shows the picture behind it.
  The sun in the sky belongs there too, and its light to the surroundings.
- Depth isn't smoothed at edges, on purpose. Depth, normals, masks and base color are sharp also where the image is out of focus; the light is blurred like the image.
- Reflections that are more than 32 times as bright as white are held there, or single white dots would be left of them.
- They show the scene without its glow and color grade, without what is drawn on a shot, and without its fades. A shot that
  shows an image or a video has none.
- A floor that only catches shadows has depth, normals and a mask, but no color.
- The names of masks have no commas and quotes, because Blender couldn't find them. A mask holds up to six objects per pixel.

**Finish with an image model** gives the render to a model that takes images, such as FLUX.3, and has it painted over. Say what
it should look like, how close it has to stay to the render, and how many versions you want. The render is kept, and you can
compare the two. The mouse wheel makes a rendered image smaller, or larger down to its pixels; drag with the middle or right button to move
it, and press **0** to fit the window again. Image models can't be told how much to change, so "Exact" is a request in words and not a guarantee.

**Mix lights**, above an image that was rendered with a picture for each light, is a mixing desk for them. Give each light another brightness and
color, turn it off or look at it alone, and the image follows at once, without rendering again. **Save image** keeps the mix as another
image beside the render. **Apply to scene** gives the lights of the scene, or of the shot, the same brightness and color; rendered
again, 99 of 100 pixels were the same to 3 %. It can be undone there, and doing it twice changes nothing more. **Reset all** and
**Apply to scene** take it back as well, except for lights you changed in the scene since.

- Rendering takes about as long for each light as for the image; 60 lamps at 1920 pixels took six minutes. It says which light it is at.
- "Background and glow" can only be changed in the image: what is behind the scene and what shines by itself have no light of their own in it.
- Where a light can't be as bright in the scene, it gets as bright as it can, and the app says so.
- It works for the images rendered last, not for videos, for older files or for what an image model painted over; that shows the render's lights.
- Glow from just outside the image is missing at its edges.

Some things about lights are as far as the engine goes. The main light can't throw an image. Shadows can be made lighter, but not colored.
In the view a large lamp is a small one with blurred shadows until the view rests; only then, and in rendered images, light comes from all over it.
Shiny objects show a large lamp as a soft highlight, not as a sharp reflection. Bounced light follows the diffuse light of a lamp, and ignores its shine.

**Export scene as USD** writes the scene for Blender, Houdini or Katana into `gallery/exports/`: objects, materials, lights with
what they fall on, and all cameras. Materials made of nodes are in it twice: as MaterialX nodes, and as images for programs that don't know those,
such as Blender. Where an object has no places for images, or uses them more than once, its mean color stands in. A shot with its own light or looks gets a file of its own. Color grades,
images that bulbs, spots, discs and tubes shine with, falloff and half-transparent shadows aren't included, since USD has no words for them. Blender 5.0 shows the main light four times too strong; divide its strength by 4 there.

#### USD files

**Open a USD file**, in the Projects panel, makes a scene of a `usd`, `usda`, `usdc` or `usdz` file. So does dropping it on the window, or
`./launcher.sh --open FILE`. Models with their materials, lights and cameras come along; each camera is a shot. **In the scene** shows them
under what they are in, as in the file: the arrow opens and closes a level, a click on its name selects all in it. The models are on
a wall of their own too. Your file is only read, never changed.

What the file calls one whole is one object, however many parts it has. Up to 500 fit into a scene.

**USD**, above the list, says what you changed, and what isn't shown as it is in the file, and where. It also opens the file again
**with every part by itself**.

**Save edits as a layer**, in there, writes a second file beside yours: `room.usdz` gets `room edits.usda`. It has only what you changed
and takes the rest from your file, so whatever can't be shown here is still in it. Open the new file in Blender or another
program to see both together, and keep the two in the same folder. It can say what was moved, turned, resized, hidden, renamed, painted or
taken out, changed lights and cameras, materials made of nodes, and new objects, lamps and shots, whose files go into `room edits files`. Saving again replaces the
edits of that scene. If you or another program added something to them since, they stay and the new ones get another name. Things
in the file that are made of what you changed, such as copies, stay as they were. If the folder can't be written to, the layer goes to `gallery/exports/`. OpenUSD
then checks the result, and **USD** shows what it found and what couldn't be written.

Materials made of nodes go into the layer as MaterialX nodes, together with what an object has of its own. Programs that don't know those nodes, such as
Blender, show one mean color instead, or the object's own colors when the material builds on them.

What USD has no words for stays in the scene here: color corrections, falloff, half-transparent shadows, images that lamps other than panels
shine with, what moves in shots, light and looks that a single shot has for itself, and the backdrop.

These are the limits of what is shown:

- What moves is shown in one pose, and of choices (variants) only the chosen one. Curves, points, volumes and NURBS aren't shown.
- Groups of scattered copies are shown up to 20,000 parts or 4 million triangles each, and a file with more than 2 million parts isn't opened.
- One far light and one light all around are shown. Glass doesn't bend light.
- Materials are shown as USD's own preview surface has them, or as their MaterialX nodes do, also when those are in a `.mtlx` file. The surfaces
  OpenPBR, glTF and Disney are shown as the nearest standard surface. Where images cut holes into a material of nodes, its plain surface is shown.
  In **Export scene as USD** the nodes of such materials become images. In a layer they stay as they are,
  until the look of an object is changed: then its plain surface is used, which is said after saving.
- Smooth surfaces (subdivision) are made of triangles once; Loop subdivision is shown without smoothing.
- Cameras that are tilted sideways stand upright, and all shots have the proportions of the first.

### Sort

In the **Sort** panel you write questions and the labels that can answer them, one on each line. After a colon you can
describe what a label means. **Label images** has the model look at every image on the wall, and choosing a label then
shows only those images. The viewer shows how sure the model was.

### Search

Type what you are looking for above the wall and press Enter. The best matches come first. The first search on a wall
takes a moment, because every image is read once. **Find similar** in the viewer orders the wall by likeness to one image.

### The caterpillar

While something is being made, the caterpillar leaves the logo to explore the wall. It rides images, and falls when they
scroll away.

| Keys | Action |
| --- | --- |
| Ctrl+Enter | Start or stop |
| Ctrl+F | Search the wall |
| Ctrl+comma | Settings |
| Arrow keys, Enter | Move over the wall, open an image |
| Space, Shift+Space | Select an image, select up to it |
| Ctrl+A, Escape | Select all images shown, clear the selection |
| G | Add to a group |
| Left, Right, Escape | Newer image, older image, close |
| Shift+arrow keys | Turn the open 3D model |
| F | Add to or remove from favorites |
| Delete | Move to the trash, or take out of the open group or project |
| Ctrl+scroll | Image size on the wall |
| Ctrl and +, -, 0 | Interface size |

In a scene:

| Keys | Action |
| --- | --- |
| G, R, S | Move, turn, size what is selected with the pointer; R twice turns freely |
| then X, Y, Z | Hold it to an axis, a second time to the object's own; with Shift to the two others |
| then a number, Enter | Be exact: G X 2 Enter, R Z 90 Enter |
| then Ctrl, Shift | Go in steps, or finely |
| Alt+G, Alt+R, Alt+S | Reset the position, turn or stretch |
| Shift+D | Duplicate and move; Ctrl+D puts the copy beside it |
| X or Delete | Take out |
| A, Alt+A, Ctrl+I, B | Select all, nothing, the others, with a box |
| H, Shift+H, Alt+H | Hide, hide the others, show all |
| 1, 3, 7, 9, 0 | Look from the front, the right, the top, the opposite side, and back; Ctrl with 1, 3 or 7 for the other side |
| . or F, Home | Bring what is selected into view, or everything |
| /, + and - | Show only what is selected, zoom |
| Alt+drag | Turn the camera without a middle button |
| Arrow keys | Move, turn or size what is selected, or turn the camera |
| Space | Play or stop |
| Page Up, Page Down | Open the shot before or after |
| Ctrl+B | Board or scene |
| Ctrl+R | Review or scene |
| Ctrl+G | Guide or scene |
| In Guide: P, E, V, N | Paint, erase, choose, begin a new asset |
| In Guide: Ctrl+drag, Shift+click | Erase while painting, pick the asset under the pointer |
| In Guide: wheel, arrow keys | Go through the versions of an asset; up and down pick another |
| T | Timeline or images |
| I | Set a key for what is selected, or for the camera |
| D | Draw on the open shot |
| [ and ] | Size of the brush |
| C | Hold to compare with no looks and grades |
| N | Nodes of the material, or what was below the scene before |
| In nodes: Shift+A, X, Ctrl+D, Ctrl+C, Ctrl+V, Home | Add, delete, duplicate, copy, paste, show all |
| Ctrl+Z, Ctrl+Shift+Z | Undo, redo |
| In the timeline: arrow keys, Home, End, Delete | Frame by frame, from key to key, to the ends, delete what is picked |
| Escape | Take back what is under way, clear the selection, then leave the scene |

## Where images are kept

Every image is a full-size PNG in `.launcher-state/pixapillars/gallery/walls/`, one folder per prompt, and every
3D model is a GLB file in its `models` folder. The folder button above the wall opens it. Set `PIXAPILLARS_STATE_ROOT`
to keep them somewhere else. Projects with their scenes are small files in `gallery/projects/`,
materials you keep are in `gallery/materials/` and their images in `gallery/textures/`, the materials of USD files are in `gallery/usd/`, copied files and exported USD scenes go to `gallery/exports/`, rendered scenes to `gallery/renders/`, and panoramas to `gallery/surrounds/`. A run ends with a message when less than 512 MB of disk space is left.

## If something goes wrong

- **Pumas is busy:** the run waits and asks again for about ten minutes.
- **An image or 3D model fails while it is being made:** it is skipped and never asked for twice, because it may still
  be running. Three failures in a row end the run.
- **Color grading isn't there:** the Color panel of a scene says why. A scene with grades isn't rendered without them.
- **Pumas isn't found:** its port changes at every start, so Pixapillars asks Pumas's own discovery command, first about the
  library chosen in the Pumas app. If that fails, enter the address on the start screen or set `PIXAPILLARS_PUMAS_URL`.
- **FLUX.3 failed to load in Pumas:** Pumas needs to know its text encoder and VAE. **Load FLUX.3** in Pixapillars tells it.

Pumas doesn't report progress for images, so the time left is estimated from the previous ones. For 3D models it does.

## Develop

`./launcher.sh --test` runs the tests and `./launcher.sh --smoke` checks that the app starts. The code is described in
[godot/scripts/README.md](godot/scripts/README.md).

Run `./launcher.sh --hooks` once in a new clone. Commits are then checked for their message, layout, large files and secrets, and
pushes also for a build and passing tests. GitHub does the same for every pull request, with OpenUSD, and checks that the app starts. It
has no Crispen and no graphics card, so run the tests on your own computer too, and look at what you changed.

Materials follow the names and formulas of [MaterialX](https://materialx.org). Their noise is ported from its libraries, which are under
the [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0) and in part from Open Shading Language by Sony Pictures Imageworks; the
notices are at the top of `godot/shaders/noise.gdshaderinc` and `network.gdshaderinc`. MaterialX itself, which reads and checks the files, is
downloaded and not part of this repository.

The Figtree typeface is included under the [SIL Open Font License](godot/assets/fonts/OFL.txt).
