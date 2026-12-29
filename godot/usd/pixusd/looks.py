"""Writes looks: materials that are made of those in the file and lie over them."""

import json
import os

import numpy as np
from pxr import Gf, Sdf, Usd, UsdGeom, UsdShade

from .geometry import IN_COPIES, bound_material, is_solid
from .materials import MATERIALX, Materials

# As the shaders of the app have it: smoother than this, a sun is a blinding dot.
SMOOTHEST = 0.14
TYPES = {"diffuseColor": Sdf.ValueTypeNames.Color3f, "emissiveColor": Sdf.ValueTypeNames.Color3f, "roughness": Sdf.ValueTypeNames.Float,
         "metallic": Sdf.ValueTypeNames.Float, "opacity": Sdf.ValueTypeNames.Float, "opacityThreshold": Sdf.ValueTypeNames.Float, "normal": Sdf.ValueTypeNames.Normal3f,
         "clearcoat": Sdf.ValueTypeNames.Float, "clearcoatRoughness": Sdf.ValueTypeNames.Float}
USUAL = {"diffuseColor": (0.18, 0.18, 0.18), "emissiveColor": (0.0, 0.0, 0.0), "roughness": 0.5, "metallic": 0.0}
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

    def write(self, entries):
        # All of them are looked at first, since materials that are bound later change what is found.
        plans = [(entry, self._parts(self.writer.before.GetPrimAtPath(entry["path"]))) for entry in entries]
        for entry, parts in plans:
            if not parts:
                continue
            look = entry["look"]
            sources = {key for _, key in parts}
            if len(sources) == 1 and self._is_whole(entry["path"], {path for path, _ in parts}):
                self._bind(entry["path"], self._material(parts[0][1], look), [path for path, _ in parts], UsdShade.Tokens.strongerThanDescendants)
            else:
                for path, key in parts:
                    self._bind(path, self._material(key, look), [path])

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

    def _make(self, source, look):
        if self.scope is None:
            self.scope = self.writer.home("PixapillarsLooks", is_scope=True)
        name = Sdf.Path(source).name if isinstance(source, str) else "Color"
        path, number = self.scope.AppendChild(name), 2
        while self.stage.GetPrimAtPath(path):
            path, number = self.scope.AppendChild(f"{name}_{number}"), number + 1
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
                        output.GetAttr().SetConnections([])
            if not surface:
                surface = self._anew(material, Materials(_Images(self.writer), _Quiet(), self.time), known)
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

    def _surface(self, material):
        surface = self._node(material, "Surface", "UsdPreviewSurface")
        material.CreateSurfaceOutput().ConnectToSource(surface.CreateOutput("surface", Sdf.ValueTypeNames.Token))
        return surface

    def _node(self, material, name, kind):
        path, number = material.GetPath().AppendChild(name), 2
        while self.stage.GetPrimAtPath(path):
            path, number = material.GetPath().AppendChild(f"{name}{number}"), number + 1
        node = UsdShade.Shader.Define(self.stage, path)
        node.CreateIdAttr(kind)
        return node

    def _anew(self, material, materials, known):
        """A preview surface with what the app shows of another kind of material."""
        read = materials._read(known)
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
