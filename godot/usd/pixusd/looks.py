"""Writes looks: materials that are made of those in the file and lie over them."""

import json
import os

import numpy as np
from pxr import Gf, Sdf, Tf, Usd, UsdGeom, UsdShade

from . import mtlx_files, networks
from .geometry import IN_COPIES, bound_material, is_solid
from .materials import MATERIALX, Materials
from .missing import Missing

# As the shaders of the app have it: smoother than this, a sun is a blinding dot.
SMOOTHEST = 0.14
TYPES = {"diffuseColor": Sdf.ValueTypeNames.Color3f, "emissiveColor": Sdf.ValueTypeNames.Color3f, "roughness": Sdf.ValueTypeNames.Float,
         "metallic": Sdf.ValueTypeNames.Float, "opacity": Sdf.ValueTypeNames.Float, "opacityThreshold": Sdf.ValueTypeNames.Float, "normal": Sdf.ValueTypeNames.Normal3f,
         "clearcoat": Sdf.ValueTypeNames.Float, "clearcoatRoughness": Sdf.ValueTypeNames.Float}
USUAL = {"diffuseColor": (0.18, 0.18, 0.18), "emissiveColor": (0.0, 0.0, 0.0), "roughness": 0.5, "metallic": 0.0}
# The group of nodes in a material that the app writes, and what tells which of them stand for something that the object has of its own.
GROUP = "MaterialX"
OWN = "pixapillars_own"
OURS = {"color": "diffuseColor", "glow": "emissiveColor", "roughness": "roughness", "metal": "metallic", "opacity": "opacity", "bumps": "normal"}


class _Images:
    """Instead of copying images, says where they are."""

    def __init__(self, writer):
        self.writer = writer
        self.sums = _Same()

    def take(self, asset, where):
        path = asset.resolvedPath or asset.path
        return self.writer.near(path) if path else None


class _Same(dict):
    def __missing__(self, key):
        return key


class _Quiet:
    def add(self, *_):
        pass


class Looks:
    def __init__(self, writer):
        self.writer = writer
        self.stage = writer.stage
        self.time = writer.time
        self.scope = None
        self.made = {}
        self.layers = {}

    def write(self, entries):
        # All of them are looked at first, since materials that are bound later change what is found.
        plans = [(entry, self._parts(self.writer.before.GetPrimAtPath(entry["path"]))) for entry in entries]
        for entry, parts in plans:
            if not parts:
                continue
            look = dict(entry["look"])
            nodes = look.pop("material", None)
            if nodes and "object" in self._needed(nodes) and any(inner.IsA(UsdGeom.PointInstancer) for inner in
                                                                 Usd.PrimRange(self.writer.before.GetPrimAtPath(entry["path"]), Usd.TraverseInstanceProxies())):
                self.writer.missed.add(entry["path"], "A pattern that is measured on the object is the same on each of its scattered copies in other programs")
            kinds = {(key, self._rows(path, nodes) if nodes else None) for path, key in parts}
            made = {kind: self._of_nodes(kind[0], look, nodes, kind[1]) if nodes else self._material(kind[0], look) for kind in sorted(kinds, key=str)}
            if len(made) == 1 and self._is_whole(entry["path"], {path for path, _ in parts}):
                self._bind(entry["path"], next(iter(made.values())), [path for path, _ in parts], UsdShade.Tokens.strongerThanDescendants)
            else:
                for path, key in parts:
                    self._bind(path, made[(key, self._rows(path, nodes) if nodes else None)], [path])

    def _is_whole(self, path, parts):
        """Whether nothing in an object has a look but its parts, so that one material can be put on all of it."""
        if any(other.startswith(path + "/") for other in self.writer.all):
            return False
        return all(str(inner.GetPath()) in parts or not (inner.IsA(UsdGeom.Gprim) or inner.IsA(UsdGeom.PointInstancer) or inner.IsA(UsdGeom.Subset))
                   for inner in Usd.PrimRange(self.stage.GetPrimAtPath(path), Usd.TraverseInstanceProxies(Usd.PrimAllPrimsPredicate)))

    def _parts(self, prim):
        """What of an object has a material of its own, with that material or the color that is written on it."""
        result, within = [], []

        def collect(prim, moved=lambda path: path, of=Usd.PrimDefaultPredicate):
            shown = UsdGeom.Imageable(prim)
            if shown and shown.GetPurposeAttr().Get() in (UsdGeom.Tokens.proxy, UsdGeom.Tokens.guide):
                return
            if prim.IsA(UsdGeom.PointInstancer):
                for target in UsdGeom.PointInstancer(prim).GetPrototypesRel().GetTargets():
                    source = prim.GetStage().GetPrimAtPath(target)
                    own = self.writer.sharing.own.get((str(prim.GetPath()), str(target)))
                    if source and target not in within:
                        within.append(target)
                        collect(source, (lambda path, own=own, target=target: str(Sdf.Path(path).ReplacePrefix(target, own))) if own else moved, IN_COPIES)
                        within.pop()
                return
            if is_solid(prim):
                bound = self._bound(prim)
                subsets = UsdShade.MaterialBindingAPI(prim).GetMaterialBindSubsets() if prim.IsA(UsdGeom.Mesh) else []
                for subset in subsets:
                    result.append((moved(str(subset.GetPath())), self._bound(subset.GetPrim()) or bound or self._plain(prim)))
                result.append((moved(str(prim.GetPath())), bound or self._plain(prim)))
            for child in prim.GetFilteredChildren(Usd.TraverseInstanceProxies(of)):
                # What is copied has the look of the copies there, even if it can be seen by itself too.
                if within or str(child.GetPath()) not in self.writer.all:
                    collect(child, moved, of)

        collect(prim)
        return list(dict.fromkeys(result))

    @staticmethod
    def _bound(prim):
        material = bound_material(prim)
        return str(material.GetPath()) if material else None

    def _plain(self, prim):
        """What a surface without a material has instead: one color, or the name of colors on its points."""
        color = UsdGeom.PrimvarsAPI(prim).FindPrimvarWithInheritance("displayColor")
        value = color.ComputeFlattened(self.time) if color and color.HasValue() else None
        if value is None or len(value) == 0:
            return (0.8, 0.8, 0.8)
        return tuple(float(part) for part in value[0]) if len(value) == 1 else ("points",)

    def _bind(self, path, material, parts, strength=UsdShade.Tokens.weakerThanDescendants):
        prim = self.writer.own_prim(path)
        binding, wanted = UsdShade.MaterialBindingAPI.Apply(prim), str(material.GetPath())
        binding.Bind(material, strength)
        # Some programs prefer what the file has for them alone, such as for the last rendering.
        special = [purpose for purpose in (UsdShade.Tokens.full, UsdShade.Tokens.preview) if any(self._for(part, purpose) != wanted for part in parts)]
        for purpose in special:
            binding.Bind(material, strength, purpose)
        self.writer.sharing.keep(prim.GetPath())
        for part in parts:
            if any(self._for(part, purpose) != wanted for purpose in (UsdShade.Tokens.allPurpose, *special)):
                self.writer.missed.add(part, "Its look can't be written, since the file insists on another material")

    def plain(self, prim):
        """A material that looks as a surface without one."""
        return self._material(self._plain(prim), {})

    def _for(self, part, purpose):
        material = UsdShade.MaterialBindingAPI(self.stage.GetPrimAtPath(part)).ComputeBoundMaterial(purpose)[0]
        return str(material.GetPath()) if material else None

    def _material(self, source, look):
        key = (source, json.dumps(look, sort_keys=True))
        if key not in self.made:
            self.made[key] = self._make(source, look)
        return self.made[key]

    # Materials made of nodes

    def _rows(self, path, nodes):
        """What such a material is told of a surface: from its points, and from the world of the file, to where they are for nodes."""
        prim = self.stage.GetPrimAtPath(path)
        while prim and not prim.IsA(UsdGeom.Xformable):
            prim = prim.GetParent()
        world = self.writer._world(prim) @ self.writer.change if prim else self.writer.change
        home = np.array(nodes["home"], dtype=np.float64).reshape(4, 4)
        measured = []
        for space, matrix in (("object", world @ home), ("scene", self.writer.change)):
            # Which way a surface faces is stretched the other way round.
            facing = np.linalg.pinv(matrix[:3, :3]).T
            measured.append((space, *(matrix[:3, column] for column in range(3)), matrix[3, :3], *(facing[:, column] for column in range(3))))
        # Rounded, so that what only differs by calculating is the same.
        return tuple((space, *(tuple(float(f"{part:.7g}") for part in row) for row in rows)) for space, *rows in measured)

    def _of_nodes(self, source, look, nodes, rows):
        """A material that a file beside the layer has, told what it needs to know of a surface."""
        file = f"./{self.writer.files}/{nodes['file']}"
        within = Sdf.Path(nodes["path"]).AppendChild(GROUP)
        needed, asks = self._needed(nodes), nodes["own"] or self._asks(nodes)
        key = (nodes["path"], json.dumps(look, sort_keys=True), source if asks else None, tuple(row for row in rows if row[0] in needed))
        if key in self.made:
            return self.made[key]
        if nodes["own"]:
            # Programs that don't know nodes show what the object has of its own.
            material = self._make(source, look)
            path = self._free(material, GROUP)
            graph = UsdShade.NodeGraph.Define(self.stage, path)
            graph.GetPrim().GetReferences().AddReference(file, within)
            material.CreateSurfaceOutput("mtlx").ConnectToSource(graph.GetOutput("surface"))
            material.GetPrim().AddAppliedSchema("MaterialXConfigAPI")
            material.GetPrim().CreateAttribute("config:mtlx:version", Sdf.ValueTypeNames.String, False, Sdf.VariabilityUniform).Set("1.39")
            self._put_in(graph, source)
        else:
            material = UsdShade.Material.Define(self.stage, self._new(Sdf.Path(nodes["path"]).name))
            material.GetPrim().GetReferences().AddReference(file, nodes["path"])
            graph = UsdShade.NodeGraph(self.stage.GetPrimAtPath(material.GetPath().AppendChild(GROUP)))
            if asks:
                self._put_in(graph, source)
        for space, *values in rows:
            for name, value in zip(("x", "y", "z", "shift", "nx", "ny", "nz"), values):
                entry = graph.GetInput(f"{space}_{name}")
                if entry:
                    entry.Set(Gf.Vec3f(*value))
        self.made[key] = material
        return material

    def _group(self, nodes):
        if nodes["file"] not in self.layers:
            # What is in a layer is gone when nobody has the layer.
            self.layers[nodes["file"]] = Sdf.Layer.FindOrOpen(os.path.join(self.writer.folder, self.writer.files, nodes["file"]))
        return self.layers[nodes["file"]].GetPrimAtPath(Sdf.Path(nodes["path"]).AppendChild(GROUP))

    def _asks(self, nodes):
        """Whether a material has something in it that the object has of its own, if only its bumps."""
        return any(OWN in node.customData for node in self._group(nodes).nameChildren)

    def _needed(self, nodes):
        """Whether a material asks where points are on the object, in the scene, or both."""
        graph = self._group(nodes)
        return {space for space in ("object", "scene") if any(name.startswith(f"inputs:{space}_") for name in graph.attributes.keys())}

    def _read(self, known):
        """What the app shows of a material as a plain surface."""
        file = mtlx_files.source_of(known)
        if file and self.writer.kinds:
            try:
                found = networks.of_file(mtlx_files.open_asset(file[0]), file[1], mtlx_files.finder(file[0]), self.writer.kinds, _Images(self.writer).take, Missing(), "", self.writer.change)
                return Materials.of_surface(found["network"])
            except Exception:
                self.writer.missed.add(known.GetPath(), "Its MaterialX file can't be read, so what it had before is gray")
        return Materials(_Images(self.writer), _Quiet(), self.time)._read(known)

    def _put_in(self, graph, source):
        """Gives the nodes what the object has of its own: images, colors on points, or one color."""
        if isinstance(source, str):
            read = self._read(UsdShade.Material(self.writer.before.GetPrimAtPath(source)))
        else:
            read = {"color": {"value": list(source)}} if source != ("points",) else {}
        made = {}
        for prim in graph.GetPrim().GetChildren():
            part = prim.GetCustomDataByKey(OWN)
            if part is None:
                continue
            found = read.get({"metalness": "metal", "normal": "bumps"}.get(part, part))
            if part == "color" and (source == ("points",) or found and found.get("points")):
                made[prim.GetPath()] = self._shader(graph, "PointColors", "ND_geompropvalue_color3", [("geomprop", Sdf.ValueTypeNames.String, "displayColor")], "out", Sdf.ValueTypeNames.Color3f)
            elif found and "image" in found:
                made[prim.GetPath()] = self._image(graph, part, found, read.get("cut", 0))
            elif found and part != "normal" and "value" in found:
                value = found["value"]
                numbers = value if isinstance(value, list) else [value] * 3
                is_one = part in ("roughness", "metalness")
                if part == "opacity" and read.get("cut"):
                    numbers = [float(number >= read["cut"]) for number in numbers]
                UsdShade.Shader(prim).GetInput("value").Set(float(numbers[0]) if is_one else Gf.Vec3f(*numbers))
        for prim in graph.GetPrim().GetChildren():
            for entry in UsdShade.Shader(prim).GetInputs():
                paths = entry.GetAttr().GetConnections()
                if paths and paths[0].GetPrimPath() in made:
                    entry.GetAttr().SetConnections([made[paths[0].GetPrimPath()]])
        for path in made:
            self.stage.GetPrimAtPath(path).SetActive(False)

    def _image(self, graph, part, found, cut=0):
        """An image of the file as nodes, with what it is multiplied by and shifted. Returns the path of what comes out."""
        types = Sdf.ValueTypeNames
        name, channel = f"Own_{part}_image", found["channel"]
        read = found.get("places", "st")
        places_at = self._shader(graph, "Own_places" if read == "st" else f"Own_places_{Tf.MakeValidIdentifier(read)}", "ND_geompropvalue_vector2", [("geomprop", types.String, read)], "out", types.Float2)
        if "moved" in found:
            width, height, turn, along, up = found["moved"]
            for step, kind, given, value, usual in (("sized", "ND_multiply_vector2", "in2", Gf.Vec2f(width, height), Gf.Vec2f(1)), ("turned", "ND_rotate2d_vector2", "amount", -float(turn), 0.0),
                                                    ("shifted", "ND_add_vector2", "in2", Gf.Vec2f(along, up), Gf.Vec2f(0))):
                if value != usual:
                    takes = "in" if step == "turned" else "in1"
                    places_at = self._shader(graph, f"{name}_{step}", kind, [(takes, types.Float2, places_at), (given, types.Float if step == "turned" else types.Float2, value)], "out", types.Float2)
        sides = {"clamp": "clamp", "mirror": "mirror", "black": "constant"}
        wraps = [(side, types.String, sides[wrap]) for side, wrap in zip(("uaddressmode", "vaddressmode"), found["wrap"]) if wrap in sides]
        file = ("file", types.Asset, Sdf.AssetPath(found["image"]))
        is_color = part in ("color", "glow") and found["space"] != "raw" and not found["image"].lower().endswith((".exr", ".hdr"))
        scale, shift = found["scale"], found["bias"]
        if channel != "rgb":
            place = "rgba".index(channel)
            texture = self._shader(graph, name, "ND_image_color4", [file, ("texcoord", types.Float2, places_at), *wraps], "out", types.Color4f, is_color)
            one = self._shader(graph, f"{name}_parts", "ND_separate4_color4", [("in", types.Color4f, texture)], f"out{channel}", types.Float)
            ends, kind, sizes = "float", types.Float, (float(scale[place]), float(shift[place]))
        else:
            ends, kind = ("vector3", types.Float3) if part == "normal" else ("color3", types.Color3f)
            one = self._shader(graph, name, f"ND_image_{ends}", [file, ("texcoord", types.Float2, places_at), *wraps], "out", kind, is_color)
            sizes = Gf.Vec3f(*scale[:3]), Gf.Vec3f(*shift[:3])
        if part == "normal":
            # As usual the numbers of the image go from -1 to 1. More than that is how deep the bumps are.
            return self._shader(graph, "Own_bumps", "ND_normalmap_float", [("in", types.Float3, one), ("scale", types.Float, abs(float(scale[0])) / 2 or 1.0)], "out", types.Float3)
        if sizes[0] != (1.0 if kind == types.Float else Gf.Vec3f(1)):
            one = self._shader(graph, f"{name}_scaled", f"ND_multiply_{ends}", [("in1", kind, one), ("in2", kind, sizes[0])], "out", kind)
        if sizes[1] != (0.0 if kind == types.Float else Gf.Vec3f(0)):
            one = self._shader(graph, f"{name}_shifted", f"ND_add_{ends}", [("in1", kind, one), ("in2", kind, sizes[1])], "out", kind)
        if part == "opacity":
            if cut and kind == types.Float:
                # Holes have sharp rims.
                one = self._shader(graph, f"{name}_cut", "ND_ifgreater_float", [("value1", types.Float, float(cut)), ("value2", types.Float, one), ("in1", types.Float, 0.0), ("in2", types.Float, 1.0)], "out", types.Float)
            return self._shader(graph, f"{name}_all", "ND_convert_float_color3", [("in", types.Float, one)], "out", types.Color3f) if kind == types.Float else one
        return one

    def _shader(self, graph, name, kind, inputs, output, gives, is_color=False):
        path = graph.GetPath().AppendChild(name)
        node = UsdShade.Shader(self.stage.GetPrimAtPath(path))
        if not node:
            node = UsdShade.Shader.Define(self.stage, path)
            node.CreateIdAttr(kind)
            for entry, given, value in inputs:
                made = node.CreateInput(entry, given)
                made.GetAttr().SetConnections([value]) if isinstance(value, Sdf.Path) else made.Set(value)
                if given == Sdf.ValueTypeNames.Asset and is_color:
                    made.GetAttr().SetColorSpace("srgb_texture")
        return node.CreateOutput(output, gives).GetAttr().GetPath()

    def _free(self, material, name):
        path, number = material.GetPath().AppendChild(name), 2
        while self.stage.GetPrimAtPath(path):
            path, number = material.GetPath().AppendChild(f"{name}{number}"), number + 1
        return path

    def _new(self, name):
        """Where a new material goes."""
        if self.scope is None:
            self.scope = self.writer.home("PixapillarsLooks", is_scope=True)
        path, number = self.scope.AppendChild(name), 2
        while self.stage.GetPrimAtPath(path):
            path, number = self.scope.AppendChild(f"{name}_{number}"), number + 1
        return path

    def _make(self, source, look):
        path = self._new(Sdf.Path(source).name if isinstance(source, str) else "Color")
        material = UsdShade.Material.Define(self.stage, path)
        surface = None
        if isinstance(source, str):
            known = UsdShade.Material(self.writer.before.GetPrimAtPath(source))
            shader = known.ComputeSurfaceSource()[0]
            if shader and shader.GetIdAttr().Get() == "UsdPreviewSurface" and shader.GetPath().HasPrefix(known.GetPath()):
                # Everything that the look says nothing of stays, also what the app doesn't show.
                material.GetPrim().GetReferences().AddInternalReference(source)
                self.writer.sharing.origins[path] = Sdf.Path(source)
                surface = UsdShade.Shader(self.stage.GetPrimAtPath(shader.GetPath().ReplacePrefix(known.GetPath(), path)))
                for output in material.GetSurfaceOutputs():
                    # Descriptions for certain programs would be shown instead of this one.
                    if output.GetBaseName() != "surface" or output.GetFullName() != "outputs:surface":
                        if output.HasConnectedSource() and self._has_nodes(known):
                            self.writer.missed.add(source, "Its look is written on its plain surface. Its nodes from MaterialX aren't used there")
                        output.GetAttr().SetConnections([])
            if not surface:
                surface = self._anew(material, known)
        else:
            surface = self._surface(material)
            if source == ("points",):
                reader = self._node(material, "PointColors", "UsdPrimvarReader_float3")
                reader.CreateInput("varname", Sdf.ValueTypeNames.String).Set("displayColor")
                self._input(surface, "diffuseColor").ConnectToSource(reader.CreateOutput("result", Sdf.ValueTypeNames.Float3))
            else:
                self._input(surface, "diffuseColor").Set(Gf.Vec3f(*source))
        self._apply(material, surface, look, source)
        return material

    @staticmethod
    def _has_nodes(material):
        shader = material.ComputeSurfaceSource("mtlx")[0]
        return bool(shader) and (shader.GetIdAttr().Get() or "").startswith("ND_")

    def _surface(self, material):
        surface = self._node(material, "Surface", "UsdPreviewSurface")
        material.CreateSurfaceOutput().ConnectToSource(surface.CreateOutput("surface", Sdf.ValueTypeNames.Token))
        return surface

    def _node(self, material, name, kind):
        node = UsdShade.Shader.Define(self.stage, self._free(material, name))
        node.CreateIdAttr(kind)
        return node

    def _anew(self, material, known):
        """A preview surface with what the app shows of another kind of material."""
        read = self._read(known)
        surface = self._surface(material)
        shader = known.ComputeSurfaceSource()[0] or known.ComputeSurfaceSource("mtlx")[0]
        kind = shader.GetIdAttr().Get() if shader else None
        self.writer.missed.add(known.GetPath(), "Its look is written on a simpler material, since this kind can't be changed here" if kind not in MATERIALX else
                               "Its look is written on a simpler material than the one from MaterialX")
        for ours, name in OURS.items():
            part = read.get(ours)
            if not part:
                continue
            entry = self._input(surface, name)
            if "image" in part:
                node = self._node(material, name, "UsdUVTexture")
                node.CreateInput("file", Sdf.ValueTypeNames.Asset).Set(Sdf.AssetPath(part["image"]))
                node.CreateInput("sourceColorSpace", Sdf.ValueTypeNames.Token).Set({"srgb": "sRGB"}.get(part["space"], part["space"]))
                node.CreateInput("scale", Sdf.ValueTypeNames.Float4).Set(Gf.Vec4f(*part["scale"]))
                node.CreateInput("bias", Sdf.ValueTypeNames.Float4).Set(Gf.Vec4f(*part["bias"]))
                for side, wrap in zip(("wrapS", "wrapT"), part["wrap"]):
                    node.CreateInput(side, Sdf.ValueTypeNames.Token).Set(wrap)
                reader = self._node(material, "Places", "UsdPrimvarReader_float2")
                reader.CreateInput("varname", Sdf.ValueTypeNames.String).Set(part.get("places", "st"))
                node.CreateInput("st", Sdf.ValueTypeNames.Float2).ConnectToSource(reader.CreateOutput("result", Sdf.ValueTypeNames.Float2))
                channel = part["channel"]
                entry.ConnectToSource(node.CreateOutput(channel, Sdf.ValueTypeNames.Float3 if channel == "rgb" else Sdf.ValueTypeNames.Float))
            elif "value" in part:
                value = part["value"]
                entry.Set(Gf.Vec3f(*value) if isinstance(value, list) else value)
        if read.get("cut"):
            self._input(surface, "opacityThreshold").Set(read["cut"])
        return surface

    def _input(self, surface, name):
        return surface.GetInput(name) or surface.CreateInput(name, TYPES[name])

    def _apply(self, material, surface, look, source):
        path = source if isinstance(source, str) else str(material.GetPath())
        cover = float(look.get("cover", 1)) if look.get("paint") else 0.0
        paint = np.array(look.get("paint") or (0, 0, 0), dtype=np.float64) * cover
        if cover >= 1:
            self._set(surface, "diffuseColor", paint)
        elif cover > 0 and not self._mix(material, surface, "diffuseColor", "diffuseColor", 1 - cover, paint):
            self.writer.missed.add(path, "Paint that covers only a part of its colors can't be written for this material")

        glow = float(look.get("glow", 0))
        if glow > 0:
            if self._value_of(surface, "emissiveColor") is None:
                self.writer.missed.add(path, "Its glow replaces the light that it had of its own")
            if not self._mix(material, surface, "diffuseColor", "emissiveColor", glow, np.zeros(3), more=self._value_of(surface, "emissiveColor")):
                self.writer.missed.add(path, "Its glow can't be written for this material")
        for name, amount, least in (("roughness", -float(look.get("gloss", 0)), SMOOTHEST), ("metallic", float(look.get("metal", 0)), 0.0)):
            if amount and not self._mix(material, surface, name, name, 1.0, np.full(3, amount), least=least):
                self.writer.missed.add(path, "How smooth or metallic it is can't be written for this material")
        if look.get("varnish"):
            self._set(surface, "clearcoat", float(look["varnish"]))
            self._set(surface, "clearcoatRoughness", SMOOTHEST)

    def _set(self, surface, name, value):
        entry = self._input(surface, name)
        if entry.HasConnectedSource():
            entry.GetAttr().SetConnections([])
        entry.Set(Gf.Vec3f(*[float(part) for part in value]) if isinstance(value, np.ndarray) else float(value))

    def _value_of(self, surface, name):
        """The value of an input, or None when something else makes it."""
        entry = surface.GetInput(name)
        usual = USUAL[name]
        if not entry:
            return np.array(usual, dtype=np.float64)
        found = UsdShade.Utils.GetValueProducingAttributes(entry)
        if not found:
            return np.array(usual, dtype=np.float64)
        if UsdShade.Utils.GetType(found[0].GetName()) != UsdShade.AttributeType.Input:
            return None
        value = found[0].Get(self.time)
        return np.array(usual if value is None else value, dtype=np.float64)

    def _mix(self, material, surface, origin, name, scale, bias, more=None, least=0.0):
        """Makes one input from another: times a number, and something added to it. Returns whether that can be said."""
        value = self._value_of(surface, origin)
        if value is not None:
            result = value * scale + (bias if value.ndim else bias[0])
            if name == "emissiveColor":
                result = result + (0 if more is None else more)
                self._set(surface, name, result)
            else:
                result = np.clip(result, least, 1)
                self._set(surface, name, result if value.ndim else float(result))
            return True
        source = UsdShade.Utils.GetValueProducingAttributes(surface.GetInput(origin))[0]
        node = UsdShade.Shader(source.GetPrim())
        if node.GetIdAttr().Get() != "UsdUVTexture":
            return False
        output = UsdShade.Output(source).GetBaseName()
        # The image may be used for something else too, so it gets a node of its own.
        copy = self._node(material, f"{name[0].upper()}{name[1:]}Look", "UsdUVTexture")
        for entry in node.GetInputs():
            to = copy.CreateInput(entry.GetBaseName(), entry.GetTypeName())
            if entry.HasConnectedSource():
                to.GetAttr().SetConnections(entry.GetAttr().GetConnections())
            elif entry.GetTypeName() == Sdf.ValueTypeNames.Asset:
                to.Set(Sdf.AssetPath(self._anchored(entry.GetAttr())))
            elif entry.Get(self.time) is not None:
                to.Set(entry.Get(self.time))
        read = lambda part, usual: np.array(node.GetInput(part).Get(self.time) if node.GetInput(part) and node.GetInput(part).Get(self.time) is not None else usual, dtype=np.float64)
        scales, biases = read("scale", (1, 1, 1, 1)), read("bias", (0, 0, 0, 0))
        scales[:3], biases[:3] = scales[:3] * scale, biases[:3] * scale + bias + (0 if more is None else more)
        if output == "a":
            scales[3], biases[3] = scales[3] * scale, biases[3] * scale + bias[0]
        copy.CreateInput("scale", Sdf.ValueTypeNames.Float4).Set(Gf.Vec4f(*scales.tolist()))
        copy.CreateInput("bias", Sdf.ValueTypeNames.Float4).Set(Gf.Vec4f(*biases.tolist()))
        entry = self._input(surface, name)
        entry.GetAttr().SetConnections([copy.CreateOutput(output, UsdShade.Output(source).GetTypeName()).GetAttr().GetPath()])
        return True

    def _anchored(self, attribute):
        """The path of a file as it can be written into the new layer. In the file it may be meant from where that is."""
        value = attribute.Get(self.time)
        for spec in attribute.GetPropertyStack(self.time):
            if spec.HasDefaultValue() and spec.default.path:
                return self.writer.near(Sdf.ComputeAssetPathRelativeToLayer(spec.layer, spec.default.path))
        return self.writer.near(value.resolvedPath or value.path) if value else ""
