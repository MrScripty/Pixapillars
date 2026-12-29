"""What surfaces look like, in the terms that the app has: color, roughness, metal, bumps, glow, holes and varnish."""

import hashlib
import json
import math
import os

import numpy as np
from pxr import Ar, Sdf, Usd, UsdShade

from . import mtlx_files, networks
from .missing import Missing

LARGEST_TEXTURE = 400_000_000
MOST_STEPS = 32
# Goes up when the app is to make other surfaces of the same materials.
LOOK = 1
KINDS = {".png", ".jpg", ".jpeg", ".webp", ".exr", ".hdr", ".tga", ".bmp"}

# How other descriptions of a surface call what a preview surface has, and what they have when nothing is said.
MATERIALX = {
    "ND_UsdPreviewSurface_surfaceshader": {"diffuseColor": "diffuseColor", "emissiveColor": "emissiveColor", "metallic": "metallic", "roughness": "roughness",
                                          "normal": "normal", "opacity": "opacity", "opacityThreshold": "opacityThreshold", "clearcoat": "clearcoat"},
    "ND_standard_surface_surfaceshader": {"diffuseColor": "base_color", "emissiveColor": "emission_color", "metallic": "metalness",
                                         "roughness": "specular_roughness", "normal": "normal", "clearcoat": "coat"},
    "ND_open_pbr_surface_surfaceshader": {"diffuseColor": "base_color", "emissiveColor": "emission_color", "metallic": "base_metalness",
                                         "roughness": "specular_roughness", "normal": "geometry_normal", "clearcoat": "coat_weight", "opacity": "geometry_opacity"},
    "ND_gltf_pbr_surfaceshader": {"diffuseColor": "base_color", "emissiveColor": "emissive", "metallic": "metallic", "roughness": "roughness", "normal": "normal",
                                 "clearcoat": "clearcoat"},
}
USUAL = {
    "ND_standard_surface_surfaceshader": {"diffuseColor": (0.8, 0.8, 0.8), "roughness": 0.2, "metallic": 0.0},
    "ND_open_pbr_surface_surfaceshader": {"diffuseColor": (0.8, 0.8, 0.8), "roughness": 0.3, "metallic": 0.0},
    "ND_gltf_pbr_surfaceshader": {"diffuseColor": (1.0, 1.0, 1.0), "roughness": 1.0, "metallic": 1.0},
}
PREVIEW = {"diffuseColor": (0.18, 0.18, 0.18), "emissiveColor": (0.0, 0.0, 0.0), "metallic": 0.0, "roughness": 0.5, "opacity": 1.0, "opacityThreshold": 0.0, "clearcoat": 0.0}


class Textures:
    """Copies of the images that surfaces use, in the folder for the app. Nothing else is taken from a file."""

    def __init__(self, folder, missing):
        self.folder = folder
        self.missing = missing
        self.known = {}
        self.sums = {}

    def take(self, asset, where):
        """Copies an image and returns its name there, or None."""
        path = asset.resolvedPath
        if not path and "<UDIM>" in asset.path:
            path = self._first_tile(asset, where)
        if not path:
            self.missing.add(where, f"The image {asset.path} isn't there", "gone")
            return None
        if path in self.known:
            return self.known[path]
        ending = os.path.splitext(path.rstrip("]"))[1].lower()
        name = None
        if ending not in KINDS:
            self.missing.add(where, f"Images of the kind {ending or 'without an ending'} can't be read")
        else:
            opened = Ar.GetResolver().OpenAsset(Ar.ResolvedPath(path))
            if not opened or not 0 < opened.GetSize() <= LARGEST_TEXTURE:
                self.missing.add(where, f"The image {os.path.basename(path)} can't be read or is too large")
            else:
                name = f"image-{len(self.known) + 1}{ending}"
                content = bytes(opened.GetBuffer())
                self.sums[name] = hashlib.sha256(content).hexdigest()[:32]
                with open(os.path.join(self.folder, name), "xb") as to:
                    to.write(content)
        self.known[path] = name
        return name

    def _first_tile(self, asset, where):
        for tile in range(1001, 1101):
            found = Ar.GetResolver().Resolve(asset.path.replace("<UDIM>", str(tile)))
            if found:
                self.missing.add(where, "Of an image in tiles only the first one is shown", "approximated")
                return str(found)
        return None


def _uses(found):
    """What a material needs of the surfaces that have it."""
    return {"measured": found["needs_points"], **({"places": found["places"]} if found["places"] else {})}


def _whole(value):
    """A value, or None when it has something in it that isn't a number."""
    parts = value if hasattr(value, "__len__") and not isinstance(value, str) else [value]
    return None if any(isinstance(part, float) and not math.isfinite(part) for part in parts) else value


class Materials:
    def __init__(self, textures, missing, time, kinds=None, change=None):
        """kinds are the nodes of the app. Without them, materials that are made of nodes are read as plain surfaces."""
        self.kinds = kinds
        self.files = {}
        self.change = np.eye(4) if change is None else change
        self.textures = textures
        self.missing = missing
        self.time = time
        self.list = []
        self.known = {}

    def of(self, material, colors=None):
        """The number of a material in the list. Without one, a surface has only the color that is written on it."""
        key = (str(material.GetPath()) if material else "", colors)
        if key not in self.known:
            self.known[key] = len(self.list)
            self._add(self._read(material) if material else {"name": "Color", "color": {"value": list(colors)} if colors else {"points": True}, "roughness": {"value": 0.5}})
        return self.known[key]

    def _add(self, material):
        """Two materials that look the same have the same id, whatever they are called and wherever their images are."""
        look = {name: {**part, "image": self.textures.sums[part["image"]]} if isinstance(part, dict) and "image" in part else part
                for name, part in material.items() if name not in ("path", "name", "network")}
        if "network" in material:
            look["network"] = [{**node, "inputs": [{**entry, "image": self.textures.sums[entry["image"]]} if "image" in entry else entry for entry in node["inputs"]]}
                               for node in material["network"]["nodes"]]
        material["id"] = hashlib.sha256(json.dumps([LOOK, look], sort_keys=True).encode()).hexdigest()[:32]
        self.list.append(material)

    def _read(self, material):
        """What a material is as a plain surface, and the nodes it is made of when it is more than that."""
        path, found = str(material.GetPath()), None
        if self.kinds:
            notes = Missing()
            try:
                file = mtlx_files.source_of(material)
                if file:
                    if file[0] not in self.files:
                        self.files[file[0]] = mtlx_files.open_asset(file[0])
                    found = networks.of_file(self.files[file[0]], file[1], mtlx_files.finder(file[0]), self.kinds, self.textures.take, notes, path, self.change)
                else:
                    found = networks.of_material(material, self.time, self.kinds, self.textures.take, notes, path, self.change)
            except Exception as error:
                self.missing.add(path, f"{networks.reason(error)}, so it is shown with its plain values", "approximated")
            if found and not found["is_plain"]:
                for note in notes.list:
                    self.missing.add(note["path"], note["words"], note["kind"])
        if not found:
            return self._plainly(material)
        if found["is_plain"] and not file:
            return self._plainly(material, is_whole=True)
        if file:
            return {**self.of_surface(found["network"]), "path": path, "network": found["network"], "uses": _uses(found)}
        # What is missing of the plain surface isn't missing.
        told, self.missing = self.missing, Missing()
        try:
            result = self._plainly(material)
        finally:
            said, self.missing = self.missing, told
        for note in said.list:
            if note["kind"] == "moving":
                self.missing.add(note["path"], note["words"], note["kind"])
        result["network"] = found["network"]
        result["uses"] = _uses(found)
        return result

    @staticmethod
    def of_surface(network):
        """The plain values of a surface, for where nodes can't be shown."""
        surface = next((node for node in network["nodes"] if node["kind"] == "standard_surface"), {"inputs": []})
        values = {entry["name"]: entry["value"] for entry in surface["inputs"] if entry.get("value")}
        color = values.get("base_color", [0.8])
        return {"name": network["name"], "color": {"value": color if len(color) == 3 else color[:1] * 3}, "roughness": {"value": values.get("specular_roughness", [0.2])[0]},
                "metal": {"value": values.get("metalness", [0.0])[0]}}

    def _plainly(self, material, is_whole=False):
        path = str(material.GetPath())
        result = {"path": path, "name": material.GetPrim().GetName()}
        shader, _, _ = material.ComputeSurfaceSource()
        kind = shader.GetIdAttr().Get() if shader else None
        if not shader or kind is None:
            for context in ("mtlx", "", *[output.GetBaseName() for output in material.GetSurfaceOutputs()]):
                shader, _, _ = material.ComputeSurfaceSource(context.split(":")[0])
                kind = shader.GetIdAttr().Get() if shader else None
                if kind in MATERIALX or kind == "UsdPreviewSurface":
                    break
        if any(attribute.ValueMightBeTimeVarying() for node in Usd.PrimRange(material.GetPrim(), Usd.TraverseInstanceProxies(Usd.PrimDefaultPredicate)) for attribute in node.GetAuthoredAttributes()):
            self.missing.add(path, "It changes in the file and is shown in one state", "moving")
        if kind == "UsdPreviewSurface":
            names, usual = {name: name for name in (*PREVIEW, "normal")}, PREVIEW
        elif kind in MATERIALX:
            names, usual = MATERIALX[kind], {**PREVIEW, **USUAL.get(kind, {})}
            if not is_whole:
                self.missing.add(path, "This MaterialX surface is shown with its plain values and images", "approximated")
        else:
            self.missing.add(path, f"The surface {kind or 'of this material'} can't be shown; it is gray", "gone")
            return {**result, "color": {"value": [0.5, 0.5, 0.5]}, "roughness": {"value": 0.6}}

        for ours, name, plain in (("color", "diffuseColor", None), ("glow", "emissiveColor", (0, 0, 0)), ("metal", "metallic", None), ("roughness", "roughness", None),
                                  ("opacity", "opacity", 1.0), ("bumps", "normal", None)):
            value = self._value(shader, names.get(name), usual.get(name), path, name == "normal")
            if value is not None and value != {"value": plain} and value != {"value": list(plain) if isinstance(plain, tuple) else plain}:
                result[ours] = value
        if kind != "UsdPreviewSurface":
            self._weigh(shader, kind, result)

        limit = self._plain(shader, names.get("opacityThreshold"), 0.0)
        if limit > 0:
            result["cut"] = limit
        elif "opacity" in result and (result["opacity"].get("value") or 0) < 1:
            self.missing.add(path, "Light goes straight through its glass", "approximated")
        if self._plain(shader, names.get("clearcoat"), 0.0) > 0 or self._is_connected(shader, "clearcoat"):
            self.missing.add(path, "A clear coat isn't shown")
        if kind == "UsdPreviewSurface":
            if self._plain(shader, "useSpecularWorkflow", 0):
                self.missing.add(path, "Shine that is given as a color isn't shown")
            for name, words in (("displacement", "Surfaces that are moved by an image stay flat"), ("occlusion", "Painted shade isn't shown")):
                if self._is_connected(shader, name):
                    self.missing.add(path, words)
        return result

    def _weigh(self, shader, kind, result):
        """Colors that come with a strength of their own."""
        strengths = {"ND_standard_surface_surfaceshader": ("base", 1.0, "emission", 0.0), "ND_open_pbr_surface_surfaceshader": ("base_weight", 1.0, "emission_luminance", 0.0)}
        if kind in strengths:
            base, usual, glow, none = strengths[kind]
            for name, weight in (("color", self._plain(shader, base, usual)), ("glow", self._plain(shader, glow, none) / (1000 if "luminance" in glow else 1))):
                if name in result:
                    part = result[name]
                    if "image" in part:
                        part["scale"] = [number * weight for number in part["scale"][:3]] + part["scale"][3:]
                    else:
                        part["value"] = [number * weight for number in part["value"]]
            if result.get("glow", {}).get("value") == [0, 0, 0]:
                result.pop("glow")

    def _plain(self, shader, name, usual):
        attribute = shader.GetInput(name) if name else None
        value = attribute.Get(self.time) if attribute else None
        return float(value) if isinstance(value, (int, float)) and math.isfinite(value) else usual

    @staticmethod
    def _is_connected(shader, name):
        return bool(shader.GetInput(name)) and shader.GetInput(name).HasConnectedSource()

    def _value(self, shader, name, usual, path, is_normal=False):
        """What goes into a surface: a value, an image, or the colors of the points."""
        entry = shader.GetInput(name) if name else None
        plain = None if usual is None else {"value": list(usual) if isinstance(usual, tuple) else usual}
        if not entry:
            return plain
        found = UsdShade.Utils.GetValueProducingAttributes(entry)
        if not found:
            return plain
        source = found[0]
        if UsdShade.Utils.GetType(source.GetName()) == UsdShade.AttributeType.Input:
            value = source.Get(self.time)
            if value is None or is_normal:
                return plain
            numbers = [float(value)] if isinstance(value, (int, float)) else [float(part) for part in value][:3]
            if not all(map(math.isfinite, numbers)):
                self.missing.add(path, "One of its values isn't a number", "gone")
                return plain
            return {"value": numbers[0] if isinstance(value, (int, float)) else numbers}

        node = UsdShade.Shader(source.GetPrim())
        kind = node.GetIdAttr().Get() or ""
        output = UsdShade.Output(source).GetBaseName()
        if kind == "UsdUVTexture":
            return self._texture(node, output, path) or plain
        if kind.startswith("UsdPrimvarReader"):
            return {"points": True} if kind.endswith("float3") else self._fallback(node, usual, path)
        if kind.startswith("ND_"):
            image = self._image_before(node)
            if image is not None:
                return self._materialx_image(*image, path, is_normal) or plain
        self.missing.add(path, f"What {kind or 'an unknown node'} makes isn't shown")
        return plain

    def _fallback(self, node, usual, path):
        value = node.GetInput("fallback").Get(self.time) if node.GetInput("fallback") else None
        self.missing.add(path, "A value that is read from the object isn't shown")
        return {"value": float(value)} if isinstance(value, (int, float)) and math.isfinite(value) else None if usual is None else {"value": list(usual) if isinstance(usual, tuple) else usual}

    def _texture(self, node, output, path):
        file = self._asset(node.GetInput("file"))
        image = self.textures.take(file, path) if file else None
        if image is None:
            return None
        get = lambda name, usual: _whole(node.GetInput(name).Get(self.time) if node.GetInput(name) else None) or usual
        space = str(get("sourceColorSpace", "auto"))
        result = {
            "image": image,
            "channel": output if output in ("r", "g", "b", "a") else "rgb",
            "scale": [float(part) for part in get("scale", (1, 1, 1, 1))],
            "bias": [float(part) for part in get("bias", (0, 0, 0, 0))],
            "space": {"sRGB": "srgb", "raw": "raw"}.get(space, "auto"),
            "wrap": [str(get("wrapS", "useMetadata")), str(get("wrapT", "useMetadata"))],
        }
        result.update(self._places(node.GetInput("st")))
        return result

    def _places(self, entry):
        """Which places on the surface an image goes by, and how they are moved."""
        result = {}
        for _ in range(MOST_STEPS):
            source = entry.GetConnectedSources()[0] if entry else None
            if not source:
                return result
            node = UsdShade.Shader(source[0].source.GetPrim())
            kind = node.GetIdAttr().Get() if node else None
            if kind == "UsdTransform2d":
                get = lambda name, usual: _whole(node.GetInput(name).Get(self.time) if node.GetInput(name) else None) or usual
                result["moved"] = [float(part) for part in (*get("scale", (1, 1)), get("rotation", 0), *get("translation", (0, 0)))]
                entry = node.GetInput("in")
            elif kind == "UsdPrimvarReader_float2":
                found = UsdShade.Utils.GetValueProducingAttributes(node.GetInput("varname")) if node.GetInput("varname") else []
                name = found[0].Get(self.time) if found else None
                return {**result, "places": str(name)} if name else result
            else:
                # The input of a material or a group of nodes leads on.
                entry = source[0].source.GetInput(source[0].sourceName) if hasattr(source[0].source, "GetInput") else None
        return result

    def _asset(self, entry):
        found = UsdShade.Utils.GetValueProducingAttributes(entry) if entry else []
        value = found[0].Get(self.time) if found else None
        if not isinstance(value, Sdf.AssetPath):
            return None
        if "<UDIM>" in value.path and not value.resolvedPath:
            # OpenUSD only finds whole names, and others are meant from the file that has them.
            for spec in found[0].GetPropertyStack(self.time):
                if spec.HasDefaultValue() and spec.default.path:
                    return Sdf.AssetPath(Sdf.ComputeAssetPathRelativeToLayer(spec.layer, spec.default.path))
        return value

    def _image_before(self, node):
        """The first image on the way to a node of MaterialX."""
        waiting, seen = [node], set()
        while waiting and len(seen) < MOST_STEPS:
            node = waiting.pop(0)
            if node.GetPath() in seen:
                continue
            seen.add(node.GetPath())
            file = self._asset(node.GetInput("file"))
            if file:
                return node, file
            for entry in node.GetInputs():
                for source in UsdShade.Utils.GetValueProducingAttributes(entry):
                    if UsdShade.Utils.GetType(source.GetName()) == UsdShade.AttributeType.Output:
                        waiting.append(UsdShade.Shader(source.GetPrim()))
        return None

    def _materialx_image(self, node, file, path, is_normal):
        image = self.textures.take(file, path)
        if image is None:
            return None
        kind = node.GetIdAttr().Get() or ""
        space = node.GetInput("file").GetAttr().GetColorSpace() or ""
        is_color = "color" in kind and "lin" not in space and space != "raw"
        return {"image": image, "channel": "r" if kind.endswith("float") else "rgb", "scale": [2, 2, 2, 1] if is_normal else [1, 1, 1, 1],
                "bias": [-1, -1, -1, 0] if is_normal else [0, 0, 0, 0], "space": "srgb" if is_color else "raw", "wrap": ["repeat", "repeat"]}
