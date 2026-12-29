"""Reads MaterialX files as other programs write them."""

import json
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from pixusd import networks  # noqa: E402

PIXEL = bytes.fromhex("89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000d49444154789c63f8cfc0f01f0005000201"
                      "5b9a3b0d0000000049454e44ae426082")
ALL = [{"name": "Number", "type": "float"}, {"name": "Place", "type": "vector2"}, {"name": "Vector", "type": "vector3"}, {"name": "Color", "type": "color3"}]


def kind(name, inputs, outputs=(("out", None),), types=ALL):
    """A few of the nodes that the app has, described as it does."""
    return {"name": name, "types": types, "outputs": [{"name": output, "type": of} for output, of in outputs],
            "inputs": [{"name": entry, "type": of, "use": use, "given": {"position": "Point", "texcoord": "Place"}.get(entry)} for entry, of, use in inputs]}


KINDS = [
    kind("standard_surface", [(name, of, "value") for name, of in (
        ("base", "float"), ("base_color", "color3"), ("specular", "float"), ("specular_roughness", "float"), ("specular_IOR", "float"), ("specular_anisotropy", "float"),
        ("metalness", "float"), ("transmission", "float"), ("subsurface", "float"), ("subsurface_color", "color3"), ("sheen", "float"), ("sheen_color", "color3"),
        ("sheen_roughness", "float"), ("coat", "float"), ("coat_color", "color3"), ("coat_roughness", "float"), ("emission", "float"), ("emission_color", "color3"),
        ("opacity", "color3"), ("normal", "vector3"))], types=[]),
    kind("multiply", [("in1", None, "value"), ("in2", None, "value")]),
    kind("subtract", [("in1", None, "value"), ("in2", None, "value")]),
    kind("constant", [("value", None, "value")]),
    kind("image", [("file", None, "image"), ("texcoord", "vector2", "value")]),
    kind("noise3d", [("amplitude", None, "value"), ("pivot", "float", "value"), ("position", "vector3", "value")]),
    kind("position", [("space", "float", "choice")], [("out", "vector3")], []),
    kind("normal", [("space", "float", "choice")], [("out", "vector3")], []),
    kind("dotproduct", [("in1", None, "value"), ("in2", None, "value")], [("out", "float")], ALL[1:3]),
    kind("combine3", [("in1", "float", "value"), ("in2", "float", "value"), ("in3", "float", "value")], types=ALL[2:]),
    kind("normalmap", [("in", "vector3", "value"), ("scale", "float", "value")], [("out", "vector3")], []),
    kind("texcoord", [], [("out", "vector2")], []),
    kind("separate3", [("in", "color3", "value")], [("outr", "float"), ("outg", "float"), ("outb", "float")], []),
    kind("magnitude", [("in", None, "value")], [("out", "float")], ALL[1:3]),
    kind("mix_surface", [("fg", "surfaceshader", "value"), ("bg", "surfaceshader", "value"), ("mix", "float", "value")], [("out", "surfaceshader")], []),
]


def material(body, surface="s", kind_of="standard_surface"):
    return f"""<?xml version="1.0"?><materialx version="1.39" colorspace="lin_rec709">{body}
      <surfacematerial name="M" type="material"><input name="surfaceshader" type="surfaceshader" nodename="{surface}"/></surfacematerial></materialx>"""


class Networks(unittest.TestCase):
    def read(self, text, **files):
        """The first material of a file, with its nodes by their kinds."""
        with tempfile.TemporaryDirectory() as folder:
            made, path, kinds = os.path.join(folder, "made"), os.path.join(folder, "a.mtlx"), os.path.join(folder, "kinds.json")
            os.mkdir(made)
            for name, content in {"a.mtlx": text.encode(), "kinds.json": json.dumps(KINDS).encode(), **{name + ".png": content for name, content in files.items()}}.items():
                with open(os.path.join(folder, name), "wb") as file:
                    file.write(content)
            networks.read(path, made, networks.described(kinds))
            with open(os.path.join(made, "materials.json"), encoding="utf-8") as file:
                self.result = json.load(file)
            self.images = sorted(name for name in os.listdir(made) if name != "materials.json")
        self.notes = [note["words"] for note in self.result["missing"]]
        self.nodes = {node["id"]: node for node in self.result["materials"][0]["nodes"]} if self.result["materials"] else {}
        return self.nodes

    def surface(self):
        return next(node for node in self.nodes.values() if node["kind"] == "standard_surface")

    @staticmethod
    def entry(node, name):
        return next((entry for entry in node["inputs"] if entry["name"] == name), None)

    def test_plain_values(self):
        self.read(material("""<standard_surface name="s" type="surfaceshader"><input name="base_color" type="color3" value="0.5, 0.25, 0"/><input name="metalness" type="float" value="1"/></standard_surface>"""))
        self.assertEqual([0.5, 0.25, 0], self.entry(self.surface(), "base_color")["value"])
        self.assertEqual([1], self.entry(self.surface(), "metalness")["value"])
        self.assertEqual([], self.notes)

    def test_colors_in_other_spaces_become_light(self):
        self.read(material("""<standard_surface name="s" type="surfaceshader"><input name="base_color" type="color3" value="0.5, 1, 0" colorspace="srgb_texture"/>
          <input name="emission_color" type="color3" value="1, 1, 1" colorspace="lin_ap1_scene"/></standard_surface>"""))
        self.assertAlmostEqual(0.21404, self.entry(self.surface(), "base_color")["value"][0], 4)
        for part in self.entry(self.surface(), "emission_color")["value"]:
            self.assertAlmostEqual(1, part, 3)
        self.assertEqual([], self.notes)

    def test_inner_nodes_are_taken_out(self):
        self.read(material("""
          <nodedef name="ND_twice" node="twice"><input name="in" type="float" value="0.25"/><output name="out" type="float"/></nodedef>
          <nodegraph name="NG_twice" nodedef="ND_twice"><multiply name="by_two" type="float"><input name="in1" type="float" interfacename="in"/><input name="in2" type="float" value="2"/></multiply>
            <output name="out" type="float" nodename="by_two"/></nodegraph>
          <nodegraph name="patterns"><input name="strength" type="float" value="0.75"/><noise3d name="spots" type="float"><input name="amplitude" type="float" interfacename="strength"/></noise3d>
            <twice name="more" type="float"><input name="in" type="float" nodename="spots"/></twice><twice name="usual" type="float"/>
            <output name="rough" type="float" nodename="more"/><output name="metal" type="float" nodename="usual"/></nodegraph>
          <standard_surface name="s" type="surfaceshader"><input name="specular_roughness" type="float" nodegraph="patterns" output="rough"/><input name="metalness" type="float" nodegraph="patterns" output="metal"/></standard_surface>"""))
        rough = self.nodes[self.entry(self.surface(), "specular_roughness")["from"]]
        metal = self.nodes[self.entry(self.surface(), "metalness")["from"]]
        self.assertEqual(("multiply", "multiply"), (rough["kind"], metal["kind"]))
        self.assertNotEqual(rough["id"], metal["id"])
        self.assertEqual([0.75], self.entry(self.nodes[self.entry(rough, "in1")["from"]], "amplitude")["value"])
        self.assertEqual([0.25], self.entry(metal, "in1")["value"])

    def test_what_the_app_has_no_node_for_is_made_of_others(self):
        # MaterialX has a graph for this one, of nodes that the app has.
        self.read(material("""<invert name="i" type="float"><input name="in" type="float" value="0.25"/></invert>
          <standard_surface name="s" type="surfaceshader"><input name="specular_roughness" type="float" nodename="i"/></standard_surface>"""))
        node = self.nodes[self.entry(self.surface(), "specular_roughness")["from"]]
        self.assertEqual(("subtract", [1.0], [0.25]), (node["kind"], self.entry(node, "in1")["value"], self.entry(node, "in2")["value"]))

    def test_what_is_unknown_stays_and_is_told(self):
        self.read(material("""<blackbody name="b" type="color3"><input name="temperature" type="float" value="3000"/></blackbody>
          <standard_surface name="s" type="surfaceshader"><input name="base_color" type="color3" nodename="b"/></standard_surface>"""))
        node = self.nodes[self.entry(self.surface(), "base_color")["from"]]
        self.assertEqual("blackbody", node["kind"])
        self.assertIn("What a node of the kind “blackbody” does isn't shown", self.notes)

    def test_images_are_copied(self):
        self.read(material("""<image name="i" type="color3"><input name="file" type="filename" value="wood.png" colorspace="srgb_texture"/></image>
          <image name="r" type="color3"><input name="file" type="filename" value="wood.png"/></image>
          <image name="gone" type="float"><input name="file" type="filename" value="../gone.png"/></image>
          <standard_surface name="s" type="surfaceshader"><input name="base_color" type="color3" nodename="i"/><input name="emission_color" type="color3" nodename="r"/><input name="metalness" type="float" nodename="gone"/></standard_surface>"""), wood=PIXEL)
        self.assertEqual(["image-1.png"], self.images)
        self.assertEqual({"image-1.png": "wood.png"}, self.result["images"])
        color, light = (self.nodes[self.entry(self.surface(), name)["from"]] for name in ("base_color", "emission_color"))
        self.assertEqual(("Color", "image-1.png"), (color["type"], self.entry(color, "file")["image"]))
        self.assertEqual("Vector", light["type"], "numbers that are light already aren't read as those of screens")
        self.assertIn("The image ../gone.png isn't there", self.notes)

    def test_multiplying_a_color_with_one_number(self):
        self.read(material("""<multiply name="m" type="color3"><input name="in1" type="color3" value="1, 0.5, 0"/><input name="in2" type="float" value="0.5"/></multiply>
          <standard_surface name="s" type="surfaceshader"><input name="base_color" type="color3" nodename="m"/></standard_surface>"""))
        node = self.nodes[self.entry(self.surface(), "base_color")["from"]]
        self.assertEqual(("multiply", "Color", [0.5]), (node["kind"], node["type"], self.entry(node, "in2")["value"]))

    def test_types_are_told_by_what_goes_in(self):
        self.read(material("""<magnitude name="m" type="float"><input name="in" type="vector2" value="3, 4"/></magnitude>
          <standard_surface name="s" type="surfaceshader"><input name="metalness" type="float" nodename="m"/></standard_surface>"""))
        self.assertEqual("Place", self.nodes[self.entry(self.surface(), "metalness")["from"]]["type"])

    def test_other_surfaces(self):
        self.read(material("""<open_pbr_surface name="s" type="surfaceshader"><input name="base_color" type="color3" value="1, 0, 0"/><input name="emission_luminance" type="float" value="500"/></open_pbr_surface>"""))
        self.assertEqual([0.5], self.entry(self.surface(), "emission")["value"])
        self.assertEqual([0.3], [round(part, 3) for part in self.entry(self.surface(), "specular_roughness")["value"]], "what is usual there isn't here")
        self.assertIn("A surface of the kind open_pbr_surface is shown as the nearest one here", self.notes)

    def test_wires_in_a_circle(self):
        self.read(material("""<multiply name="a" type="float"><input name="in1" type="float" nodename="b"/></multiply><multiply name="b" type="float"><input name="in1" type="float" nodename="a"/></multiply>
          <standard_surface name="s" type="surfaceshader"><input name="metalness" type="float" nodename="a"/></standard_surface>"""))
        self.assertIn("One of its wires goes in a circle and is left out", self.notes)

    def test_places_stay(self):
        self.read(material("""<constant name="c" type="color3" xpos="1" ypos="-0.5" uiname="Red"><input name="value" type="color3" value="1, 0, 0"/></constant>
          <standard_surface name="s" type="surfaceshader" xpos="2" ypos="0"><input name="base_color" type="color3" nodename="c"/></standard_surface>"""))
        self.assertTrue(self.result["materials"][0]["arranged"])
        self.assertEqual((280, -140, "Red"), (self.nodes["c"]["x"], self.nodes["c"]["y"], self.nodes["c"]["label"]))

    def test_what_isnt_a_material_is_refused(self):
        for text in ("", "nothing", "<usd/>", """<materialx version="1.39"></materialx>"""):
            with self.subTest(text=text), self.assertRaises(networks.Unknown):
                self.read(text)

    def test_too_many_nodes(self):
        chain = "".join(f"""<multiply name="m{number}" type="float"><input name="in1" type="float" nodename="m{number + 1}"/></multiply>""" for number in range(310))
        self.read(material(chain + """<multiply name="m310" type="float"/><standard_surface name="s" type="surfaceshader"><input name="metalness" type="float" nodename="m0"/></standard_surface>"""))
        self.assertEqual([], self.result["materials"])
        self.assertEqual(["It has more than 300 nodes"], self.notes)


if __name__ == "__main__":
    unittest.main()
