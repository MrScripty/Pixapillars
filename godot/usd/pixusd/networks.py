"""Materials made of nodes: from MaterialX files, and from USD files that have the same nodes, as the app has them.

What the app has no node for is taken apart into what it is made of, as MaterialX itself describes it. What can't be taken apart
either stays as an unknown node, so that nothing is lost without a word.
"""

import json
import math
import os
import re
import sys

import MaterialX as mx
import numpy as np
from pxr import Sdf, UsdShade

from .missing import Missing

MOST_NODES = 300
DEEPEST = 60
LARGEST_FILE = 32 << 20
MOST_INCLUDED = 1000
# The app takes no larger numbers.
LARGEST = 1e9
SURFACE = "standard_surface"
OURS = {"float": "Number", "vector2": "Place", "vector3": "Vector", "color3": "Color", "surfaceshader": "Surface"}
# Types that the app doesn't have, and what comes close.
NEAR = {"color4": "color3", "vector4": "vector3", "integer": "float", "boolean": "float"}
OUTPUTS = {"outx": 0, "outy": 1, "outz": 2, "outw": 3, "outr": 0, "outg": 1, "outb": 2, "outa": 3}
PLAIN = {"out": 0}
PARTS = {"separate2": ("outx", "outy"), "separate3": ("outr", "outg", "outb")}
# What the app writes on nodes that stand for what an object has of its own.
OWN_MARK = "pixapillars_own"
# And on those that say what it does by itself between two nodes.
BETWEEN_MARK = "pixapillars_between"
# On files whose included files weren't read.
LEFT_OUT = "pixapillars_left_out"
# The inputs that say what a node works with, when what comes out of it doesn't.
MAIN = ("in", "in1", "in2")
SPACES = {"model": 0, "object": 0, "world": 1}

# How other surfaces call what a standard surface has. A number after a name is what it has to be multiplied with.
SURFACES = {
    "open_pbr_surface": {
        "base": "base_weight", "base_color": "base_color", "metalness": "base_metalness", "specular": "specular_weight", "specular_roughness": "specular_roughness",
        "specular_IOR": "specular_ior", "specular_anisotropy": "specular_roughness_anisotropy", "transmission": "transmission_weight", "subsurface": "subsurface_weight",
        "subsurface_color": "subsurface_color", "sheen": "fuzz_weight", "sheen_color": "fuzz_color", "sheen_roughness": "fuzz_roughness", "coat": "coat_weight",
        "coat_color": "coat_color", "coat_roughness": "coat_roughness", "emission": ("emission_luminance", 0.001), "emission_color": "emission_color",
        "opacity": "geometry_opacity", "normal": "geometry_normal",
    },
    "gltf_pbr": {
        "base_color": "base_color", "metalness": "metallic", "specular_roughness": "roughness", "specular": "specular", "specular_IOR": "ior",
        "specular_anisotropy": "anisotropy_strength", "transmission": "transmission", "sheen_color": "sheen_color", "sheen_roughness": "sheen_roughness",
        "coat": "clearcoat", "coat_roughness": "clearcoat_roughness", "emission": "emissive_strength", "emission_color": "emissive", "opacity": "alpha", "normal": "normal",
    },
    "UsdPreviewSurface": {
        "base_color": "diffuseColor", "metalness": "metallic", "specular_roughness": "roughness", "specular_IOR": "ior", "coat": "clearcoat",
        "coat_roughness": "clearcoatRoughness", "emission_color": "emissiveColor", "opacity": "opacity", "normal": "normal",
    },
    "disney_principled": {
        "base_color": "baseColor", "metalness": "metallic", "specular_roughness": "roughness", "specular_anisotropy": "anisotropic", "transmission": "specTrans",
        "subsurface": "subsurface", "subsurface_color": "subsurfaceDistance", "sheen": "sheen", "coat": "clearcoat", "specular_IOR": "ior",
    },
    "surface_unlit": {"emission": "emission", "emission_color": "emission_color"},
}
# What their usual values are when that isn't in the table above.
FIXED = {
    "gltf_pbr": {"base": 1.0, "sheen": 1.0}, "UsdPreviewSurface": {"base": 1.0, "emission": 1.0}, "disney_principled": {"base": 1.0},
    "surface_unlit": {"base": 0.0, "specular": 0.0},
}
# Numbers that say how a color is meant, as amounts of light with the primaries of screens.
TO_SCREEN = {
    "acescg": ((1.70505, -0.62179, -0.08326), (-0.13026, 1.14080, -0.01055), (-0.02400, -0.12897, 1.15297)),
    "lin_ap1": ((1.70505, -0.62179, -0.08326), (-0.13026, 1.14080, -0.01055), (-0.02400, -0.12897, 1.15297)),
    "lin_adobergb": ((1.39836, -0.39836, 0.0), (0.0, 1.0, 0.0), (0.0, -0.04293, 1.04293)),
    "lin_displayp3": ((1.22494, -0.22494, 0.0), (-0.04206, 1.04206, 0.0), (-0.01964, -0.07864, 1.09828)),
}
CURVES = {"srgb_texture": 2.4, "g22_rec709": 2.2, "g18_rec709": 1.8, "g22_ap1": 2.2, "adobergb": 2.19921875, "srgb_displayp3": 2.4, "rec709_display": 2.4, "gamma22": 2.2, "gamma18": 1.8}


class Unknown(ValueError):
    """The material can't be read as nodes."""


def library():
    """The nodes that MaterialX has. Reading them takes a while, so it is done once."""
    if not hasattr(library, "made"):
        library.made = mx.createDocument()
        mx.loadLibraries(mx.getDefaultDataLibraryFolders(), mx.getDefaultDataSearchPath(), library.made)
    return library.made


def open_file(path):
    """A MaterialX file with all that it includes."""
    if not os.path.isfile(path):
        raise Unknown("The file isn't there.")
    if os.path.getsize(path) > LARGEST_FILE:
        raise Unknown("The file is too large.")
    document = mx.createDocument()
    options, count = mx.XmlReadOptions(), []

    def include(inner, name, search, with_options):
        found = search.find(name).asString() if isinstance(search, mx.FileSearchPath) else str(name)
        count.append(name)
        # Something else than a file, such as a pipe, could keep this waiting for ever.
        if len(count) > MOST_INCLUDED:
            raise Unknown(f"It includes more than {MOST_INCLUDED} files")
        if not os.path.isfile(found) or os.path.getsize(found) > LARGEST_FILE:
            raise Unknown("It includes a file that can't be read")
        mx.readFromXmlFile(inner, name, search, with_options)

    options.readXIncludeFunction = include
    try:
        mx.readFromXmlFile(document, path, mx.FileSearchPath(os.path.dirname(os.path.abspath(path))), options)
    except Exception as error:
        raise Unknown(f"MaterialX can't read this file. {str(error).splitlines()[0][:200]}") from error
    document.setDataLibrary(library())
    return document


def open_text(text):
    """A MaterialX file that is in another file, such as a package."""
    document = mx.createDocument()
    options = mx.XmlReadOptions()
    options.readXIncludeFunction = None
    try:
        mx.readFromXmlString(document, text, mx.FileSearchPath(), options)
        if "<xi:include" in text:
            document.setAttribute(LEFT_OUT, "true")
    except Exception as error:
        raise Unknown(f"MaterialX can't read this file. {str(error).splitlines()[0][:200]}") from error
    document.setDataLibrary(library())
    return document


class Kinds:
    """The nodes that the app has."""

    def __init__(self, described):
        self.known = {kind["name"]: {**kind, "inputs": {entry["name"]: entry for entry in kind["inputs"]}} for kind in described}

    def find(self, category, outputs, inputs):
        """The node of the app for one of MaterialX, with the type it works with, or None."""
        kind = self.known.get(category)
        if not kind or category == "mix" and inputs.get("mix", "float") != "float" or category in (SURFACE, "surfacematerial", "own_surface"):
            return None
        fits = []
        for option in kind["types"] or [{"name": None, "type": None}]:
            if [output["type"] or option["type"] for output in kind["outputs"]] == outputs and all(
                    (kind["inputs"][name]["type"] or option["type"]) == found for name, found in inputs.items()
                    if name in MAIN and name in kind["inputs"] and kind["inputs"][name]["use"] == "value"):
                return kind, option["name"], option["type"]
            if len(kind["types"]) > 1 and all(output["type"] is None for output in kind["outputs"]) and [option["type"]] * len(outputs) == outputs:
                fits.append((kind, option["name"], option["type"]))
        # Some take a single number for all parts of a color, which the app does everywhere.
        return fits[0] if fits else None


def _space(entry):
    """What the colors of an input are meant as, by the older one of the names there are for it."""
    name = entry.getActiveColorSpace()
    name = name[:-6] if name.endswith("_scene") else name
    return {"srgb_rec709": "srgb_texture", "srgb_p3d65": "srgb_displayp3", "lin_p3d65": "lin_displayp3", "g22_adobergb": "adobergb"}.get(name, name)


class _Spot:
    """Where something is meant: in a document, or in the inner nodes of one that is taken apart."""

    def __init__(self, node=None, around=None):
        self.node = node
        self.around = around
        self.key = (around.key if around else ()) + ((node.getNamePath(),) if node else ())
        self.depth = around.depth + 1 if around else 0


class Network:
    """Makes the network of one material."""

    def __init__(self, kinds, take, missing, where, is_usd=False):
        self.is_usd = is_usd
        self.needs_alpha = False
        # Which of the places on an object its images use.
        self.places = "st"
        self.has_places = False
        self.placed = set()
        self.kinds = kinds
        self.take = take
        self.missing = missing
        self.where = where
        self.nodes = []
        self.made = {}
        self.busy = set()
        self.names = set()

    def note(self, words, kind="approximated"):
        self.missing.add(self.where, words, kind)

    def of(self, material, name):
        """The network of a material node."""
        # Each node of a chain takes a few calls.
        sys.setrecursionlimit(max(sys.getrecursionlimit(), MOST_NODES * 20))
        entry = material.getActiveInput("surfaceshader") or material.getInput("surfaceshader")
        for other in ("displacementshader", "volumeshader"):
            if material.getInput(other) and material.getInput(other).getNodeName():
                self.note("Surfaces that are moved by a pattern stay flat" if other.startswith("d") else "What fills it isn't shown")
        surface = self._term(entry, _Spot(), "surfaceshader") if entry else None
        if not surface or "from" not in surface:
            raise Unknown("It has no surface")
        end = {"id": self._name("material"), "kind": "surfacematerial", "x": 0, "y": 0, "inputs": [{"name": "surfaceshader", "from": surface["from"]}]}
        self.nodes.insert(0, end)
        places = all("placed" in node for node in self.nodes[1:]) and len(self.nodes) > 1
        if places:
            end["x"] = max(node["x"] for node in self.nodes[1:]) + 280
        for node in self.nodes:
            node.pop("placed", None)
        return {"id": "file", "name": name[:100] or "Material", "nodes": self.nodes, "arranged": places}

    # What goes in

    def _term(self, entry, spot, wanted):
        """What an input has: {"value": numbers}, {"from": id, "output": name}, or None when nothing is said."""
        for _ in range(DEEPEST):
            if entry is None:
                return None
            if entry.hasInterfaceName():
                name = entry.getInterfaceName()
                graph = _graph_of(entry)
                if spot.node is not None:
                    given = spot.node.getInput(name)
                    if given is not None:
                        entry, spot = given, spot.around
                        continue
                    definition = spot.node.getNodeDef()
                    default = definition.getActiveInput(name) if definition else None
                    if default is None:
                        return None
                    if default.getDefaultGeomPropString():
                        return self._given(default.getDefaultGeomPropString())
                    return self._value(default)
                outer = graph.getInput(name) if graph else None
                if outer is None:
                    return self._value(entry)
                entry = outer
                continue
            if entry.getNodeName():
                around = entry.getParent().getParent()
                node = around.getChild(entry.getNodeName()) if around else None
                if node is None or not node.isA(mx.Node):
                    self.note("One of its wires comes from nowhere", "gone")
                    return None
                return self._make(node, entry.getOutputString(), spot)
            if entry.hasNodeGraphString():
                graph = entry.getDocument().getNodeGraph(entry.getNodeGraphString())
                if graph is None:
                    self.note("One of its wires comes from nowhere", "gone")
                    return None
                return self._out(graph, entry.getOutputString(), spot)
            if entry.hasOutputString():
                output = entry.getDocument().getOutput(entry.getOutputString())
                return self._from_output(output, spot) if output else None
            return self._value(entry)
        return None

    def _out(self, graph, name, spot):
        outputs = graph.getOutputs()
        output = graph.getOutput(name) if name else outputs[0] if outputs else None
        return self._from_output(output, spot) if output else None

    def _from_output(self, output, spot):
        if output.hasInterfaceName() or not output.getNodeName():
            return self._term(output, spot, output.getType()) if output.hasInterfaceName() else self._value(output)
        node = output.getParent().getChild(output.getNodeName())
        if node is None or not node.isA(mx.Node):
            return None
        return self._make(node, output.getOutputString(), spot)

    def _value(self, entry):
        """The numbers of a value, with colors as amounts of light."""
        kind, text = entry.getType(), entry.getValueString()
        if not text:
            return None
        if kind in ("string", "filename", "geomname"):
            return {"word": entry.getResolvedValueString()}
        if kind == "boolean":
            return {"value": [1.0 if text.strip() == "true" else 0.0]}
        try:
            numbers = [float(part) for part in text.replace(",", " ").split()][:4]
        except ValueError:
            return None
        if not numbers or not all(map(math.isfinite, numbers)):
            self.note("One of its values isn't a number", "gone")
            return None
        if kind in ("color3", "color4"):
            numbers = self._light(numbers[:3], _space(entry))
        return {"value": numbers[:3]}

    def _light(self, color, space):
        if space in CURVES:
            curve = CURVES[space]
            if curve == 2.4:
                color = [part / 12.92 if part <= 0.04045 else ((part + 0.055) / 1.055) ** 2.4 for part in color]
            else:
                color = [math.copysign(abs(part) ** curve, part) for part in color]
        linear = {"g22_ap1": "acescg", "adobergb": "lin_adobergb", "srgb_displayp3": "lin_displayp3"}.get(space, space)
        if linear in TO_SCREEN:
            return [sum(weight * part for weight, part in zip(row, color)) for row in TO_SCREEN[linear]]
        if space and space not in CURVES and space not in ("lin_rec709", "none", "raw"):
            self.note(f"Colors in {space} are taken as they are")
        return color

    def _given(self, name):
        """What an object gives by itself, by the name that MaterialX has for it."""
        category = {"UV0": "texcoord", "Pobject": "position", "Pworld": "position", "Nobject": "normal", "Nworld": "normal"}.get(name)
        if not category:
            self.note(f"What the object has as {name} isn't known here")
            return None
        key = ("given", name)
        if key not in self.made:
            node = self._add(category, None)
            if name.endswith("world"):
                node["inputs"].append({"name": "space", "value": [1]})
            self.made[key] = {"from": node["id"], "type": "vector2" if name == "UV0" else "vector3"}
        return self.made[key]

    # What is made of it

    def _name(self, wanted):
        plain = re.sub(r"[^A-Za-z0-9_]", "_", wanted)[:80] or "node"
        name, number = plain, 2
        while name in self.names:
            name, number = f"{plain}_{number}", number + 1
        self.names.add(name)
        return name

    def _add(self, kind, works, node=None, inputs=None, wanted=None):
        if len(self.nodes) >= MOST_NODES - 1:
            raise Unknown(f"It has more than {MOST_NODES} nodes")
        made = {"id": self._name(wanted or (node.getName() if node else kind)), "kind": kind, "x": 0, "y": 0, "inputs": inputs if inputs is not None else []}
        if works:
            made["type"] = works
        if node is not None:
            if node.getAttribute("uiname"):
                made["label"] = node.getAttribute("uiname")[:100]
            try:
                made["x"], made["y"] = float(node.getAttribute("xpos")) * 280, float(node.getAttribute("ypos")) * 280
                made["placed"] = math.isfinite(made["x"]) and math.isfinite(made["y"]) and max(abs(made["x"]), abs(made["y"])) < 1e6
                if not made["placed"]:
                    made["x"], made["y"] = 0, 0
                    del made["placed"]
            except ValueError:
                pass
        self.nodes.append(made)
        return made

    def _make(self, node, output, spot):
        key = (spot.key, node.getNamePath())
        if key in self.made and self.made[key] is not None:
            return self._output(self.made[key], node, output)
        if key in self.busy or spot.depth > DEEPEST:
            self.note("One of its wires goes in a circle and is left out", "gone")
            return None
        if len(self.busy) >= MOST_NODES * 2:
            raise Unknown(f"It has more than {MOST_NODES} nodes")
        self.busy.add(key)
        try:
            made = self._translate(node, spot, output)
        finally:
            self.busy.discard(key)
        if made is None or made.get("once"):
            # What is taken apart has another result for each of its outputs.
            return {name: part for name, part in made.items() if name != "once"} if made else None
        self.made[key] = made
        return self._output(made, node, output)

    @staticmethod
    def _output(made, node, output):
        if "names" in made and output:
            index = OUTPUTS.get(output, PLAIN.get(output, 0))
            names = made["names"]
            return {"from": made["from"], "output": names[min(index, len(names) - 1)], "type": "float"}
        return {name: part for name, part in made.items() if name != "names"}

    def _translate(self, node, spot, output):
        category = node.getCategory()
        definition = node.getNodeDef()
        if node.getAttribute(OWN_MARK) in ("out", "color", "roughness", "metalness", "normal"):
            if "own" not in self.made:
                self.made["own"] = self._add("own_surface", None)["id"]
            part = node.getAttribute(OWN_MARK)
            return {"from": self.made["own"], "output": part, "type": node.getType(), "once": True}
        types = [entry.getType() for entry in definition.getActiveOutputs()] if definition else [node.getType()]
        near = [NEAR.get(kind, kind) for kind in types]
        if category == SURFACE:
            return self._surface(node, spot)
        if category in SURFACES:
            self.note(f"A surface of the kind {category} is shown as the nearest one here")
            return self._other_surface(node, spot, category)
        if types == ["surfaceshader"] and category == "mix":
            return self._plain(node, spot, "mix_surface", None, None)
        if category == "surface" or types == ["surfaceshader"] and category == "convert":
            return self._bare_surface(node, spot, category)
        if types != near:
            self.note("Of colors with four parts only three are used")
        if node.hasAttribute(BETWEEN_MARK) and category in ("separate2", "separate3"):
            # The app does this by itself, and writes it where others need it: the first of several numbers, and how bright a color is.
            entry, around = node.getInput("in"), spot
            inner = self._node_of(entry, spot) if entry is not None and output in ("outx", "outr") else None
            if inner and inner[0].hasAttribute(BETWEEN_MARK) and inner[0].getCategory() == "luminance" and inner[0].getInput("in") is not None:
                entry, around = inner[0].getInput("in"), inner[1]
            elif category == "separate3" and output == "outr":
                entry = None
            term = self._term(entry, around, entry.getType()) if entry is not None and output in ("outx", "outr") else None
            wanted = ("color3",) if output == "outr" else ("vector2", "vector3")
            if term and "from" in term and term["type"] in wanted:
                return {**term, "once": True}
        if category in ("convert", "dot"):
            entry = self._term(node.getInput("in"), spot, near[0]) if node.getInput("in") else None
            return self._as(entry, near[0], node) if entry else {"value": [0.0]}
        rewritten = self._rewrite(node, spot, category, near, output)
        if rewritten is not None:
            return rewritten
        found = self.kinds.find(category, near, {entry.getName(): NEAR.get(entry.getType(), entry.getType()) for entry in definition.getActiveInputs()} if definition else {})
        if found:
            kind, works, _ = found
            return self._plain(node, spot, kind["name"], works, near)
        graph = definition.getImplementation() if definition else None
        if graph is not None and graph.isA(mx.NodeGraph):
            inner = _Spot(node, spot)
            result = self._out(graph, output, inner)
            return {**result, "once": True} if result else None
        return self._unknown(node, spot, near)

    def _as(self, term, kind, node):
        """A value that another type is wanted of. Wires change by themselves in the app."""
        if "value" in term and len(term["value"]) == 1:
            return {"value": term["value"] * {"float": 1, "vector2": 2}.get(kind, 3)}
        return term

    def _input(self, name, term):
        """An input as the app has it, or None when there is nothing to say."""
        if term is None or "word" in term:
            return None
        if "from" in term:
            return {"name": name, "from": term["from"], **({"output": term["output"]} if term.get("output") else {})}
        return {"name": name, "value": [min(LARGEST, max(-LARGEST, part)) for part in term["value"]]}

    def _plain(self, node, spot, name, works, near):
        """A node that the app has too."""
        kind = self.kinds.known[name]
        definition = node.getNodeDef()
        inputs, wrong = [], None
        for entry in node.getActiveInputs():
            ours = kind["inputs"].get(entry.getName())
            if ours is None:
                self._extra(node, entry, definition)
            elif ours["use"] == "image":
                image, wrong = self._image(entry, spot, works)
                if image:
                    inputs.append({"name": entry.getName(), "image": image})
            else:
                term = self._term(entry, spot, entry.getType())
                if ours["use"] == "choice" and term and "word" in term:
                    term = {"value": [SPACES.get(term["word"], 0)]}
                if ours["use"] in ("choice", "whole") and term and "from" in term:
                    self.note(f"“{entry.getName()}” can't come from another node here")
                    term = None
                made = self._input(entry.getName(), term)
                if made:
                    inputs.append(made)
        if name == "triplanarprojection":
            upward = self._term(node.getInput("upaxis"), spot, "integer") if node.getInput("upaxis") else None
            if not upward or upward.get("value") != [1.0]:
                self.note("One side of an image that is projected from three sides lies turned here")
        # What MaterialX has as usual in inner nodes can come from outside, and some usual values differ here.
        if name in ("triplanarprojection", "ln") and not any(entry["name"] == ("blend" if name[0] == "t" else "in") for entry in inputs):
            inputs.append({"name": "blend" if name[0] == "t" else "in", "value": [1.0]})
        made = self._add(name, wrong or works, node, inputs)
        result = {"from": made["id"], "type": (near or ["surfaceshader"])[0]}
        if name in PARTS:
            result["names"] = PARTS[name]
        return result

    def _extra(self, node, entry, definition):
        """An input that the app doesn't have. That only matters when it isn't as usual."""
        usual = definition.getActiveInput(entry.getName()) if definition else None
        if entry.getName() in ("uaddressmode", "vaddressmode", "filtertype", "framerange", "frameoffset", "frameendaction", "layer", "layerx", "layery", "layerz", "default") \
                or usual is None or entry.getValueString() == usual.getValueString() and not entry.getNodeName() and not entry.hasNodeGraphString() and not entry.hasInterfaceName():
            if entry.getName().endswith("addressmode") and entry.getValueString() not in ("", "periodic"):
                self.note("Images begin again beyond their rims here")
            return
        if entry.getName() in ("normal", "tangent", "bitangent", "viewdirection", "faceforward", "lumacoeffs", "upaxis") and not entry.getNodeName() and not entry.hasNodeGraphString():
            return
        self.note(f"What “{node.getName()}” has for “{entry.getName()}” isn't used here")

    def _image(self, entry, spot, works):
        """The name of an image that was copied for the app, and another type for its node when its numbers are meant in another way."""
        for _ in range(DEEPEST):
            if not entry.hasInterfaceName():
                break
            name = entry.getInterfaceName()
            graph = _graph_of(entry)
            if spot is not None and spot.node is not None:
                entry, spot = spot.node.getInput(name), spot.around
            else:
                entry = graph.getInput(name) if graph else None
            if entry is None:
                return None, None
        path = entry.getResolvedValueString()
        if not path:
            return None, None
        image = self.take(path, entry, self.where)
        space = _space(entry)
        is_byte = bool(image) and os.path.splitext(image)[1].lower() not in (".exr", ".hdr")
        if works == "Color" and is_byte and space in ("lin_rec709", "raw", "none", "") and not (self.is_usd and not space):
            # The numbers are light already, and the app reads vectors without the curve of screens.
            return image, "Vector"
        if works == "Color" and space and space not in ("srgb_texture", "lin_rec709", "raw", "none", "rec709_display", "g22_rec709"):
            self.note(f"An image in {space} is taken as one for screens")
        if works == "Vector" and is_byte and entry.hasColorSpace() and space == "srgb_texture":
            return image, "Color"
        return image, None

    def _alpha(self):
        self.needs_alpha = True
        self.note("Holes that come from an image aren't shown", "left out")
        return {"value": [1.0], "once": True}

    def _rewrite(self, node, spot, category, near, output):
        """Nodes that are easily said with others."""
        read = lambda name: self._term(node.getInput(name), spot, near[0]) if node.getInput(name) else None
        works = OURS.get(near[0])
        if category == "mix" and works and node.getInput("mix") is not None and NEAR.get(node.getInput("mix").getType(), node.getInput("mix").getType()) != "float":
            # Each part of a color by its own amount: over * amount + under * (1 - amount).
            amount, over, under = (self._input("in2", read(name)) for name in ("mix", "fg", "bg"))
            rest = self._add("subtract", works, None, [{"name": "in1", "value": [1.0]}, *([amount] if amount else [])], f"{node.getName()}_rest")
            parts = [self._add("multiply", works, None, [{**(part or {"value": [0.0]}), "name": "in1"}, by], f"{node.getName()}_{word}")
                     for word, part, by in (("over", over, amount or {"name": "in2", "value": [0.0]}), ("under", under, {"name": "in2", "from": rest["id"]}))]
            made = self._add("add", works, node, [{"name": "in1", "from": parts[0]["id"]}, {"name": "in2", "from": parts[1]["id"]}])
            return {"from": made["id"], "type": near[0]}
        if category == "invert":
            amount = self._input("in1", read("amount")) or {"name": "in1", "value": [1.0]}
            entry = self._input("in2", read("in"))
            made = self._add("subtract", works, node, [amount, *([entry] if entry else [])])
            return {"from": made["id"], "type": near[0]}
        if category == "extract":
            index = read("index")
            place = int(index["value"][0]) if index and "value" in index else 0
            if place > 2:
                return self._alpha()
            entry = self._input("in", read("in"))
            is_two = node.getInput("in") is not None and node.getInput("in").getType() == "vector2"
            kind = "separate2" if is_two else "separate3"
            made = self._add(kind, None, node, [entry] if entry else [])
            return {"from": made["id"], "output": PARTS[kind][min(place, len(PARTS[kind]) - 1)], "type": "float", "once": True}
        if category == "separate4" and output in ("outa", "outw"):
            return self._alpha()
        if category in ("separate4", "combine4"):
            kind = category[:-1] + "3"
            inputs = [self._input(entry.getName(), self._term(entry, spot, entry.getType())) for entry in node.getActiveInputs() if entry.getName() != "in4"]
            made = self._add(kind, works if kind == "combine3" else None, node, [entry for entry in inputs if entry])
            result = {"from": made["id"], "type": near[0]}
            if kind == "separate3":
                result["names"] = PARTS[kind]
            return result
        if category == "separate3":
            entry = self._input("in", read("in"))
            made = self._add("separate3", None, node, [entry] if entry else [])
            return {"from": made["id"], "names": PARTS["separate3"], "type": "float"}
        if category in ("geompropvalue", "geompropvalueuniform"):
            word = read("geomprop")
            name = word.get("word", "") if word else ""
            if near[0] == "vector2" and (self.is_usd and name or re.fullmatch(r"(st|uv|UV|map)[A-Za-z0-9_]*", name)):
                if self.is_usd:
                    if self.has_places and self.places != name:
                        self.note("Its images lie on the object by different places. Only one of these is used")
                    self.places, self.has_places = name, True
                elif name not in ("st", "uv", "UV0", "UVMap", "map1", "st0", "uv0"):
                    self.note(f"Images lie on the object by its first places, not by “{name}”")
                made = self._add("texcoord", None, node)["id"]
                self.placed.add(made)
                return {"from": made, "type": "vector2"}
            if near[0] == "color3" and name in ("displayColor", "color", "Cd"):
                return {"from": self._add("geomcolor", None, node)["id"], "type": "color3"}
            self.note(f"What the object has as “{name}” isn't known here", "gone")
            return self._term(node.getInput("default"), spot, near[0]) if node.getInput("default") else {"value": [0.0]}
        return None

    def _unknown(self, node, spot, near):
        """Kept with its wires, so that the user sees what is missing."""
        self.note(f"What a node of the kind “{node.getCategory()}” does isn't shown", "gone")
        inputs, names = [], set()
        for entry in node.getActiveInputs():
            made = self._input(re.sub(r"[^A-Za-z0-9_]", "_", entry.getName())[:100], self._term(entry, spot, entry.getType()))
            if made and made["name"] not in names:
                names.add(made["name"])
                inputs.append(made)
        made = self._add(re.sub(r"[^A-Za-z0-9_]", "_", node.getCategory())[:100], OURS.get(near[0]) if near[0] != "surfaceshader" else None, node, inputs[:64])
        return {"from": made["id"], "type": near[0]}

    # Surfaces

    def _surface(self, node, spot):
        known = self.kinds.known[SURFACE]["inputs"]
        definition = node.getNodeDef()
        inputs, lost = [], []
        for entry in node.getActiveInputs():
            if entry.getName() not in known:
                usual = definition.getActiveInput(entry.getName()) if definition else None
                term = self._term(entry, spot, entry.getType()) if entry.getName() != "tangent" else None
                is_as_usual = usual is not None and "value" in (term or {}) and self._value(usual) == term or entry.getName().endswith("normal") and self._is_given(term)
                if term and not is_as_usual:
                    lost.append(entry.getName().replace("_", " "))
                continue
            made = self._input(entry.getName(), self._term(entry, spot, entry.getType()))
            if made:
                inputs.append(made)
        if lost:
            self.note(f"Of its surface these aren't shown: {', '.join(sorted(lost)[:12])}")
        return {"from": self._add(SURFACE, None, node, inputs)["id"], "type": "surfaceshader"}

    def _is_given(self, term):
        """Whether it is only which way the surface faces."""
        return any(made["id"] == (term or {}).get("from") and made["kind"] == "normal" for made in self.nodes)

    def _opacity(self, node, spot):
        """How opaque a surface of glTF is: that only counts when it says so, and it can have a limit for holes."""
        mode = self._term(node.getInput("alpha_mode"), spot, "integer") if node.getInput("alpha_mode") else None
        mode = int(mode["value"][0]) if mode and "value" in mode else 0
        alpha = self._term(node.getInput("alpha"), spot, "float") if mode in (1, 2) and node.getInput("alpha") else None
        if alpha is None:
            return {"value": [1.0]}
        if mode == 2:
            return alpha
        limit = (self._term(node.getInput("alpha_cutoff"), spot, "float") if node.getInput("alpha_cutoff") else None) or {"value": [0.5]}
        if "value" in alpha and "value" in limit:
            return {"value": [1.0 if alpha["value"][0] >= limit["value"][0] else 0.0]}
        made = self._add("ifgreater", "Number", None, [self._input("value1", limit), self._input("value2", alpha), {"name": "in1", "value": [0.0]}, {"name": "in2", "value": [1.0]}], "holes")
        return {"from": made["id"]}

    def _other_surface(self, node, spot, category):
        definition = node.getNodeDef()
        inputs = [{"name": name, "value": [number]} for name, number in FIXED.get(category, {}).items()]
        usual_ours = library().getNodeDef("ND_standard_surface_surfaceshader")
        for ours, theirs in SURFACES[category].items():
            theirs, factor = theirs if isinstance(theirs, tuple) else (theirs, 1)
            entry = node.getInput(theirs)
            is_alpha = category == "gltf_pbr" and ours == "opacity"
            term = self._opacity(node, spot) if is_alpha else self._term(entry, spot, entry.getType()) if entry else None
            if category == "UsdPreviewSurface" and ours == "normal":
                # That is seen from the surface, with parts from -1 to 1.
                if term is None or term.get("value") == [0.0, 0.0, 1.0]:
                    continue
                half = self._add("multiply", "Vector", None, [self._input("in1", term), {"name": "in2", "value": [0.5]}], "normal_half")
                whole = self._add("add", "Vector", None, [{"name": "in1", "from": half["id"]}, {"name": "in2", "value": [0.5]}], "normal_whole")
                inputs.append({"name": "normal", "from": self._add("normalmap", None, None, [{"name": "in", "from": whole["id"]}], "normal_image")["id"]})
                continue
            if term is None:
                # Nothing is said, so it is as usual there, which can be something else here.
                usual = definition.getActiveInput(theirs) if definition else None
                term = self._value(usual) if usual is not None else None
                here = usual_ours.getActiveInput(ours)
                if term is None or here is not None and self._value(here) == term:
                    continue
            if factor != 1:
                if "value" in term:
                    term = {"value": [part * factor for part in term["value"]]}
                else:
                    term = {"from": self._add("multiply", "Number", None, [self._input("in1", term), {"name": "in2", "value": [factor]}], f"{ours}_strength")["id"]}
            made = self._input(ours, term)
            if made:
                inputs.append(made)
        return {"from": self._add(SURFACE, None, node, inputs)["id"], "type": "surfaceshader"}

    def _bare_surface(self, node, spot, category):
        """A color that is seen as it is, or a surface that is made of single ways to scatter light."""
        if category == "convert":
            entry = self._term(node.getInput("in"), spot, "color3") if node.getInput("in") else None
            made = self._input("emission_color", entry)
            inputs = [{"name": "base", "value": [0.0]}, {"name": "specular", "value": [0.0]}, {"name": "emission", "value": [1.0]}, *([made] if made else [])]
            return {"from": self._add(SURFACE, None, node, inputs)["id"], "type": "surfaceshader"}
        self.note("It is made of single ways to scatter light. Only its colors are shown")
        inputs, waiting, seen = {}, [(node.getInput("bsdf"), spot)], 0
        while waiting and seen < DEEPEST:
            entry, at = waiting.pop(0)
            seen += 1
            inner = self._node_of(entry, at)
            if inner is None:
                continue
            made, at = inner
            for name, ours in ({"color": "base_color", "roughness": "specular_roughness"} if "diffuse" in made.getCategory() else {"roughness": "specular_roughness"}).items():
                part = made.getInput(name)
                if part is not None and ours not in inputs and part.getType() in ("float", "color3"):
                    inputs[ours] = self._input(ours, self._term(part, at, part.getType()))
            waiting.extend((part, at) for part in made.getActiveInputs() if part.getType() == "BSDF")
        return {"from": self._add(SURFACE, None, node, [entry for entry in inputs.values() if entry])["id"], "type": "surfaceshader"}

    def _node_of(self, entry, spot):
        """The node that an input is wired to, wherever that is."""
        for _ in range(DEEPEST):
            if entry is None:
                return None
            if entry.hasInterfaceName():
                if spot.node is None:
                    return None
                entry, spot = spot.node.getInput(entry.getInterfaceName()), spot.around
                continue
            if entry.hasNodeGraphString():
                graph = entry.getDocument().getNodeGraph(entry.getNodeGraphString())
                entry = graph.getOutput(entry.getOutputString()) if graph and entry.getOutputString() else graph.getOutputs()[0] if graph and graph.getOutputs() else None
                continue
            around = entry.getParent() if entry.isA(mx.Output) else entry.getParent().getParent()
            node = around.getChild(entry.getNodeName()) if entry.getNodeName() else None
            if node is None or not node.isA(mx.Node):
                return None
            definition = node.getNodeDef()
            graph = definition.getImplementation() if definition else None
            if graph is not None and graph.isA(mx.NodeGraph) and graph.getOutputs():
                entry, spot = graph.getOutputs()[0], _Spot(node, spot)
                continue
            return node, spot
        return None


def reason(error):
    """Why a material can't be read. Files have mistakes of every kind, and one bad material shouldn't take the others with it."""
    return str(error) if isinstance(error, Unknown) else "Something in it can't be read"


def _graph_of(entry):
    while entry is not None and not entry.isA(mx.NodeGraph):
        entry = entry.getParent()
    return entry


def materials_of(document):
    """All materials of a file, with what they are called."""
    found = [node for node in document.getNodes("surfacematerial")]
    return [(node, node.getAttribute("uiname") or node.getName()) for node in found if not node.hasSourceUri() or node.getActiveSourceUri() == document.getSourceUri()] or [(node, node.getName()) for node in found]


class File:
    """An image as files name it, with where it is."""

    def __init__(self, path, resolved):
        self.path = path
        self.resolvedPath = resolved


def beside(folder):
    """Finds images that a file names from where it is itself."""

    def find(path, entry):
        whole = path if os.path.isabs(path) else os.path.join(folder, path)
        if "<UDIM>" in whole:
            return File(whole, "")
        return File(path, whole if os.path.isfile(whole) else "")

    return find


def described(path):
    """The nodes of the app, from the file that it writes for this."""
    with open(path, encoding="utf-8") as file:
        return json.load(file)


def read(path, folder, described):
    """Reads the materials of a MaterialX file for the app: their networks, copies of their images, and what isn't shown."""
    from .materials import Textures

    missing = Missing()
    kinds = Kinds(described)
    document = open_file(path)
    textures, find = Textures(folder, missing), beside(os.path.dirname(os.path.abspath(path)))
    result = []
    for node, name in materials_of(document)[:200]:
        notes = Missing()
        try:
            network = Network(kinds, lambda asset, entry, where: textures.take(find(asset, entry), where), notes, name).of(node, name)
        except Exception as error:
            missing.add(name, reason(error), "gone")
            continue
        for note in notes.list:
            missing.add(note["path"], note["words"], note["kind"])
        result.append(network)
    if not result and not missing.list:
        raise Unknown("There is no material in it.")
    with open(os.path.join(folder, "materials.json"), "x", encoding="utf-8") as to:
        named = {name: re.split(r"[/\\\[]", source.rstrip("]"))[-1] for source, name in textures.known.items() if name}
        json.dump({"materials": result, "images": named, "missing": missing.list}, to, allow_nan=False)
    return {"materials": len(result), "missing": len(missing.list)}


# From USD

FORMER = re.compile(r"ND_(swizzle|normalmap)(?:_(float|color3|color4|vector2|vector3|vector4)_(float|color3|vector2|vector3))?")
# What a surface can have to be shown without nodes.
PLAIN_INPUTS = {"base", "base_color", "metalness", "specular_roughness", "normal", "emission", "emission_color"}


def of_file(document, name, find, kinds, take, missing, where, change):
    """The same as below, for a material that is in a MaterialX file which the stage refers to."""
    node = document.getNode(name)
    if node is None:
        raise Unknown("It isn't in its file any more")
    if document.getAttribute(LEFT_OUT):
        missing.add(where, "What its MaterialX file includes isn't read from a package", "gone")
    network = Network(kinds, lambda path, entry, _: take(find(path, entry), where), missing, where)
    return _whole(network, network.of(node, name), kinds, change)


def of_material(material, time, kinds, take, missing, where, change):
    """The network of a material of USD that is made of MaterialX's nodes, or None when it has none.

    With it is said whether it is no more than values and images, and what it needs from the object. change turns places
    of the stage into places of the app.
    """
    document = mx.createDocument()
    document.setDataLibrary(library())
    shader = material.ComputeSurfaceSource("mtlx")[0]
    if not shader or not (shader.GetIdAttr().Get() or "").startswith("ND_"):
        return None
    assets, done = {}, {}

    def node_of(prim):
        path = prim.GetPath()
        if path in done:
            return done[path]
        kind = UsdShade.Shader(prim).GetIdAttr().Get() or ""
        definition = library().getNodeDef(kind)
        former = FORMER.fullmatch(kind) if definition is None else None
        if former:
            return older(prim, path, former)
        if definition is None:
            missing.add(where, f"What {kind or 'an unknown node'} makes isn't shown", "gone")
            done[path] = None
            return None
        if len(done) > MOST_NODES * 2:
            raise Unknown(f"It has more than {MOST_NODES} nodes")
        name = document.createValidChildName(prim.GetName())
        node = done[path] = document.addNodeInstance(definition, name)
        if prim.GetCustomDataByKey(BETWEEN_MARK):
            node.setAttribute(BETWEEN_MARK, "true")
        for entry in UsdShade.Shader(prim).GetInputs():
            wanted = definition.getActiveInput(entry.GetBaseName())
            if wanted is None:
                continue
            found = UsdShade.Utils.GetValueProducingAttributes(entry)
            if not found:
                continue
            source = found[0]
            if UsdShade.Utils.GetType(source.GetName()) == UsdShade.AttributeType.Output:
                if entry.GetBaseName() == "normal" and source.GetPrim().GetCustomDataByKey(OWN_MARK) == "normal" and UsdShade.Shader(source.GetPrim()).GetIdAttr().Get() == "ND_normal_vector3":
                    # The app left room there for bumps that the object doesn't have.
                    continue
                inner = node_of(source.GetPrim())
                if inner is not None:
                    to = node.addInput(entry.GetBaseName(), wanted.getType())
                    to.setNodeName(inner.getName())
                    if inner.getNodeDef() is not None and len(inner.getNodeDef().getActiveOutputs()) > 1:
                        to.setOutputString(UsdShade.Output(source).GetBaseName())
                continue
            value = source.Get(time)
            if value is None:
                continue
            to = node.addInput(entry.GetBaseName(), wanted.getType())
            if isinstance(value, Sdf.AssetPath):
                assets[to.getNamePath()] = _anchored(source, value, time)
                to.setValueString(value.path)
            elif isinstance(value, (bool, str)):
                to.setValueString(str(value).lower() if isinstance(value, bool) else value)
            elif isinstance(value, (int, float)):
                to.setValueString(repr(value))
            elif hasattr(value, "__len__") or hasattr(value, "GetColumn"):
                to.setValueString(", ".join(repr(float(part)) for part in np.asarray(value, dtype=float).ravel()[:16]))
            else:
                node.removeInput(entry.GetBaseName())
                continue
            space = source.GetColorSpace() if source.HasColorSpace() else entry.GetAttr().GetColorSpace()
            if space:
                to.setAttribute("colorspace", {"sRGB": "srgb_texture", "raw": "none", "auto": ""}.get(str(space), str(space)))
        return node

    def older(prim, path, former):
        """Nodes that MaterialX had until 1.38, said with those of today."""
        name, category = document.createValidChildName(prim.GetName()), former[1]
        node = done[path] = document.addNode("normalmap" if category == "normalmap" else "combine3", name, "vector3")
        source = UsdShade.Shader(prim)
        inner, output = None, ""
        for entry in source.GetInputs():
            found = UsdShade.Utils.GetValueProducingAttributes(entry)
            if found and UsdShade.Utils.GetType(found[0].GetName()) == UsdShade.AttributeType.Output and entry.GetBaseName() == "in":
                inner, output = node_of(found[0].GetPrim()), UsdShade.Output(found[0]).GetBaseName()
        if category == "normalmap":
            node.setType("vector3")
            if inner is not None:
                node.addInput("in", "vector3").setNodeName(inner.getName())
            scale = source.GetInput("scale").Get(time) if source.GetInput("scale") else None
            if isinstance(scale, float):
                node.addInput("scale", "float").setValueString(repr(scale))
            return node
        channels = str(source.GetInput("channels").Get(time) or "") if source.GetInput("channels") else ""
        node.setCategory({"float": "extract", "vector2": "combine2"}.get(former[3], "combine3"))
        node.setType(former[3])
        places = [{"r": 0, "g": 1, "b": 2, "a": 3, "x": 0, "y": 1, "z": 2, "w": 3}.get(letter) for letter in channels]
        parts = {"float": 1, "vector2": 2}.get(former[3], 3)
        if inner is None or len(places) < parts or None in places[:parts]:
            missing.add(where, "One of its nodes can't be read", "gone")
            return node
        width = former[2]
        for number, place in enumerate(places[:parts]):
            part = node if parts == 1 else document.addNode("extract", document.createValidChildName(f"{name}_{'xyz'[number]}"), "float")
            part.addInput("in", width).setNodeName(inner.getName())
            if output not in ("", "out"):
                part.getInput("in").setOutputString(output)
            part.addInput("index", "integer").setValueString(str(place))
            if parts > 1:
                node.addInput(f"in{number + 1}", "float").setNodeName(part.getName())
        return node

    surface = node_of(shader.GetPrim())
    if surface is None:
        raise Unknown("Its surface isn't one of MaterialX")
    end = document.addMaterialNode("material_of_all", surface)
    moved = material.GetDisplacementOutput("mtlx")
    if moved and moved.HasConnectedSource():
        missing.add(where, "Surfaces that are moved by a pattern stay flat", "approximated")
    network = Network(kinds, lambda path, entry, _: take(assets.get(entry.getNamePath()) or File(path, ""), where), missing, where, is_usd=True)
    return _whole(network, network.of(end, material.GetPrim().GetName()), kinds, change)


# These are told which way a surface faces in the world, or say so themselves.
FACING = (SURFACE, "bump", "normalmap", "facingratio")


def _whole(network, made, kinds, change):
    if network.needs_alpha:
        raise Unknown("Its holes come from an image")
    _place(made["nodes"], change)
    given = {(node["kind"], entry["given"]) for node in made["nodes"] for entry in kinds.known.get(node["kind"], {"inputs": {}})["inputs"].values()
             if entry.get("given") and not any(there["name"] == entry["name"] for there in node["inputs"])}
    needs_points = any(where == "Point" for _, where in given) or any(node["kind"] in ("position", "normal") and _space_of(node) == 0 for node in made["nodes"])
    needs_places = any(where == "Place" for _, where in given) or any(node["kind"] == "texcoord" for node in made["nodes"])
    by_default = any(where == "Place" for _, where in given) or any(node["kind"] == "texcoord" and node["id"] not in network.placed for node in made["nodes"])
    if network.has_places and by_default and network.places != "st":
        network.note("Its images lie on the object by different places. Only one of these is used")
    is_plain = not network.missing.list and all(node["kind"] in ("surfacematerial", SURFACE, "image", "tiledimage", "normalmap") for node in made["nodes"]) and all(
        entry["name"] in PLAIN_INPUTS and not (entry["name"] in ("base", "emission") and "from" in entry) for node in made["nodes"] if node["kind"] == SURFACE for entry in node["inputs"]) and all(
        entry["name"] in ("file", "in") for node in made["nodes"] if node["kind"] in ("image", "tiledimage", "normalmap") for entry in node["inputs"])
    return {"network": {"id": made["id"], "name": made["name"], "nodes": made["nodes"]}, "is_plain": is_plain, "needs_points": needs_points, "places": network.places if needs_places else None}


def _space_of(node):
    return next((entry["value"][0] for entry in node["inputs"] if entry["name"] == "space" and entry.get("value")), 0)


def _place(nodes, change):
    """Places in the world of the app become those of the stage, which can be larger and have another axis that points up.

    Where the app is told which way a surface faces, that is in its own world again.
    """
    back = np.linalg.inv(change[:3, :3])
    if np.allclose(back, np.eye(3)):
        return
    forth = change[:3, :3] / np.linalg.norm(change[:3, :3], axis=0)
    facing = [entry for node in nodes if node["kind"] in FACING for entry in node["inputs"] if entry["name"] == "normal"]
    # What is a direction in the world of the app already, and goes as it is to where the app wants one.
    ready = {node["id"] for node in nodes if node["kind"] in ("bump", "normalmap") or node["kind"] == "normal" and _space_of(node) == 1}
    for node in [node for node in nodes if node["id"] in ready or node["kind"] == "position" and _space_of(node) == 1]:
        others = [entry for other in nodes for entry in other["inputs"] if entry.get("from") == node["id"] and not (node["id"] in ready and any(entry is known for known in facing))]
        if others:
            _turn(nodes, node, back if node["kind"] == "position" else back / np.linalg.norm(back, axis=0), "of_stage", others)
    by_name, ways = {node["id"]: node for node in nodes}, {}
    for entry in facing:
        if entry.get("value"):
            whole = entry["value"] * 3 if len(entry["value"]) == 1 else [*entry["value"], 0.0, 0.0]
            entry["value"] = [float(part) for part in np.array(whole[:3]) @ forth]
        elif entry.get("from") in by_name and entry["from"] not in ready:
            ways.setdefault((entry["from"], entry.get("output")), []).append(entry)
    for (name, _), entries in ways.items():
        _turn(nodes, by_name[name], forth, "of_app", entries)


def _turn(nodes, node, rows, called, entries):
    """Puts nodes behind another that turn what it makes, for some that use it. Returns the name of the last."""
    made = []
    for number in range(3):
        source = {"name": "in1", "from": node["id"], **({"output": entries[0]["output"]} if entries[0].get("output") else {})}
        made.append({"id": f"{node['id']}_{called}_{'xyz'[number]}", "kind": "dotproduct", "type": "Vector", "x": node["x"], "y": node["y"] + 160 * number,
                     "inputs": [source, {"name": "in2", "value": [float(part) for part in rows[:, number]]}]})
    whole = {"id": f"{node['id']}_{called}", "kind": "combine3", "type": "Vector", "x": node["x"], "y": node["y"], "inputs": [{"name": f"in{number + 1}", "from": part["id"]} for number, part in enumerate(made)]}
    if len(nodes) + 4 > MOST_NODES or {entry["id"] for entry in nodes} & {entry["id"] for entry in (*made, whole)}:
        raise Unknown(f"It has more than {MOST_NODES} nodes")
    for entry in entries:
        entry["from"] = whole["id"]
        entry.pop("output", None)
    nodes.extend((*made, whole))
    return whole["id"]


def _anchored(attribute, value, time):
    if value.resolvedPath or "<UDIM>" not in value.path:
        return value
    for spec in attribute.GetPropertyStack(time):
        if spec.HasDefaultValue() and spec.default.path:
            return File(Sdf.ComputeAssetPathRelativeToLayer(spec.layer, spec.default.path), "")
    return value
