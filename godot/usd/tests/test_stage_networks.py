"""Reads materials made of nodes from USD files."""

import os
import sys
import unittest

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from pxr import Gf, Sdf, UsdGeom, UsdShade  # noqa: E402

from test_networks import KINDS, material  # noqa: E402
from test_reader import PIXEL, Case  # noqa: E402

TYPES = Sdf.ValueTypeNames


class StageNetworks(Case):
    def material(self, stage, *nodes, surface="ND_standard_surface_surfaceshader", preview=None):
        """Each node has a name, what it is, and its inputs: a type with a value, or the node that a wire comes from."""
        material = UsdShade.Material.Define(stage, "/World/Looks/Made")
        for name, kind, inputs in (*nodes[:-1], ("surface", surface, nodes[-1])):
            shader = UsdShade.Shader.Define(stage, f"/World/Looks/Made/{name}")
            shader.CreateIdAttr(kind)
            for entry, (of, value) in inputs.items():
                made = shader.CreateInput(entry, of)
                if isinstance(value, str) and of != TYPES.String:
                    source, _, output = value.partition(".")
                    made.ConnectToSource(UsdShade.Shader.Get(stage, f"/World/Looks/Made/{source}").CreateOutput(output or "out", of))
                else:
                    made.Set(value)
        material.CreateSurfaceOutput("mtlx").ConnectToSource(UsdShade.Shader.Get(stage, "/World/Looks/Made/surface").CreateOutput("out", TYPES.Token))
        if preview:
            shader = UsdShade.Shader.Define(stage, "/World/Looks/Made/preview")
            shader.CreateIdAttr("UsdPreviewSurface")
            shader.CreateInput("diffuseColor", TYPES.Color3f).Set(Gf.Vec3f(*preview))
            material.CreateSurfaceOutput().ConnectToSource(shader.CreateOutput("surface", TYPES.Token))
        cube = UsdGeom.Cube.Define(stage, "/World/Cube")
        UsdShade.MaterialBindingAPI.Apply(cube.GetPrim()).Bind(material)
        return cube

    def read_nodes(self, stage):
        return self.read(stage, kinds=KINDS)

    def test_a_pattern(self):
        stage = self.stage()
        self.material(stage, ("spots", "ND_noise3d_color3", {"amplitude": (TYPES.Float3, Gf.Vec3f(0.5, 0.25, 1))}), {"base_color": (TYPES.Color3f, "spots")}, preview=(0.2, 0.4, 0.6))
        read = self.read_nodes(stage)
        material = read.scene["materials"][0]
        nodes = {node["id"]: node for node in material["network"]["nodes"]}
        self.assertEqual(("noise3d", "Color"), (nodes["spots"]["kind"], nodes["spots"]["type"]))
        self.assertEqual([0.5, 0.25, 1], nodes["spots"]["inputs"][0]["value"])
        self.assertTrue(np.allclose([0.2, 0.4, 0.6], material["color"]["value"]), "the plain surface is there too")
        self.assertEqual([], read.scene["missing"])

    def test_patterns_go_by_the_mesh_itself(self):
        stage = self.stage(up="Z", meters=0.01)
        cube = self.material(stage, ("spots", "ND_noise3d_float", {}), {"specular_roughness": (TYPES.Float, "spots")})
        cube.CreateSizeAttr(300.0)
        cube.AddTranslateOp().Set(Gf.Vec3d(100, 200, 300))
        cube.AddRotateXYZOp().Set(Gf.Vec3f(0, 0, 30))
        read = self.read_nodes(stage)
        part = read.scene["models"][0]["surfaces"][0]
        self.assertTrue(np.allclose(150, np.abs(part["home"][:, :3])), "in the measure of the file, wherever it is")
        self.assertTrue(np.allclose(1, np.linalg.norm(part["home_normals"][:, :3], axis=1)))
        self.assertTrue(np.allclose(150, np.sum(part["home"] * part["home_normals"], axis=1)), "each side faces away from the middle")

    def test_others_dont_carry_that(self):
        stage = self.stage()
        self.material(stage, {"base_color": (TYPES.Color3f, Gf.Vec3f(1, 0, 0))})
        read = self.read_nodes(stage)
        self.assertNotIn("network", read.scene["materials"][0], "it is no more than a color")
        self.assertNotIn("home", read.scene["models"][0]["surfaces"][0])
        self.assertEqual([], read.scene["missing"])

    def test_places_in_the_world(self):
        stage = self.stage(up="Z", meters=0.01)
        self.material(stage, ("where", "ND_position_vector3", {"space": (TYPES.String, "world")}), ("high", "ND_convert_vector3_color3", {"in": (TYPES.Float3, "where")}), {"base_color": (TYPES.Color3f, "high")})
        nodes = {node["id"]: node for node in self.read_nodes(stage).scene["materials"][0]["network"]["nodes"]}
        surface = next(node for node in nodes.values() if node["kind"] == "standard_surface")
        whole = nodes[surface["inputs"][0]["from"]]
        # The app has (1, 2, 3) meters where the file has (100, -300, 200) centimeters.
        found = [np.dot([1, 2, 3], next(entry["value"] for entry in nodes[entry["from"]]["inputs"] if entry["name"] == "in2")) for entry in whole["inputs"]]
        self.assertTrue(np.allclose([100, -300, 200], found), str(found))

    def test_which_way_a_surface_faces(self):
        """The app is told that in its own world. What is calculated before that goes by the world of the file."""
        for between in ([], [("same", "ND_multiply_vector3FA", {"in1": (TYPES.Float3, "faces"), "in2": (TYPES.Float, 1.0)})]):
            stage = self.stage(f"faces{len(between)}.usda", up="Z", meters=0.01)
            self.material(stage, ("faces", "ND_normal_vector3", {"space": (TYPES.String, "world")}), *between, ("color", "ND_convert_vector3_color3", {"in": (TYPES.Float3, "faces")}),
                          {"normal": (TYPES.Float3, between[0][0] if between else "faces"), "base_color": (TYPES.Color3f, "color")})
            nodes = {node["id"]: node for node in self.read_nodes(stage).scene["materials"][0]["network"]["nodes"]}

            def made(name):
                node, known = nodes[name], np.array([0.6, 0.8, 0.0])
                given = {entry["name"]: made(entry["from"]) if "from" in entry else entry["value"] for entry in node["inputs"]}
                return {"normal": lambda: known, "dotproduct": lambda: np.dot(given["in1"], given["in2"]), "combine3": lambda: np.array([given["in1"], given["in2"], given["in3"]]),
                        "multiply": lambda: np.multiply(given["in1"], given["in2"])}[node["kind"]]()

            surface = next(node for node in nodes.values() if node["kind"] == "standard_surface")
            given = {entry["name"]: entry["from"] for entry in surface["inputs"]}
            self.assertTrue(np.allclose([0.6, 0.8, 0], made(given["normal"])), "what the app is told")
            self.assertNear([0.6, 0, 0.8], made(given["base_color"]), 1e-4, "what is seen of it goes by the file")

    def test_images(self):
        stage = self.stage()
        with open(self.path("wood.png"), "wb") as file:
            file.write(PIXEL)
        self.material(stage, ("places", "ND_geompropvalue_vector2", {"geomprop": (TYPES.String, "second")}),
                      ("twice", "ND_multiply_vector2FA", {"in1": (TYPES.Float2, "places"), "in2": (TYPES.Float, 2.0)}),
                      ("wood", "ND_image_color3", {"file": (TYPES.Asset, Sdf.AssetPath("./wood.png")), "texcoord": (TYPES.Float2, "twice")}),
                      {"base_color": (TYPES.Color3f, "wood")})
        read = self.read_nodes(stage)
        material = read.scene["materials"][0]
        wood = next(node for node in material["network"]["nodes"] if node["kind"] == "image")
        self.assertEqual({"image-1.png"}, {entry["image"] for entry in wood["inputs"] if "image" in entry})
        self.assertEqual("second", material["uses"]["places"])

    def test_holes_from_an_image_need_the_plain_surface(self):
        stage = self.stage()
        with open(self.path("leaf.png"), "wb") as file:
            file.write(PIXEL)
        self.material(stage, ("leaf", "ND_image_color4", {"file": (TYPES.Asset, Sdf.AssetPath("./leaf.png"))}), ("parts", "ND_separate4_color4", {"in": (TYPES.Color4f, "leaf")}),
                      ("holes", "ND_convert_float_color3", {"in": (TYPES.Float, "parts.outa")}), {"opacity": (TYPES.Color3f, "holes")}, preview=(1, 0, 0))
        read = self.read_nodes(stage)
        self.assertNotIn("network", read.scene["materials"][0])
        self.assertEqual([1, 0, 0], read.scene["materials"][0]["color"]["value"])
        self.assertTrue(any("holes" in words for words in read.words("/World/Looks/Made")))

    def test_older_nodes(self):
        stage = self.stage()
        self.material(stage, ("spots", "ND_noise3d_color3", {}), ("one", "ND_swizzle_color3_float", {"in": (TYPES.Color3f, "spots"), "channels": (TYPES.String, "g")}),
                      ("map", "ND_normalmap", {"in": (TYPES.Float3, Gf.Vec3f(0.5, 0.5, 1)), "scale": (TYPES.Float, 0.5)}),
                      {"specular_roughness": (TYPES.Float, "one"), "normal": (TYPES.Float3, "map")})
        nodes = {node["id"]: node for node in self.read_nodes(stage).scene["materials"][0]["network"]["nodes"]}
        surface = next(node for node in nodes.values() if node["kind"] == "standard_surface")
        rough, normal = (next(entry for entry in surface["inputs"] if entry["name"] == name) for name in ("specular_roughness", "normal"))
        self.assertEqual(("separate3", "outg"), (nodes[rough["from"]]["kind"], rough["output"]))
        self.assertEqual("normalmap", nodes[normal["from"]]["kind"])

    def test_the_same_nodes_are_the_same_material(self):
        stage = self.stage()
        self.material(stage, ("spots", "ND_noise3d_color3", {}), {"base_color": (TYPES.Color3f, "spots")})
        first = self.read_nodes(stage).scene["materials"][0]["id"]
        self.assertEqual(first, self.read_nodes(stage).scene["materials"][0]["id"])
        UsdShade.Shader.Get(stage, "/World/Looks/Made/spots").CreateInput("pivot", TYPES.Float).Set(0.5)
        self.assertNotEqual(first, self.read_nodes(stage).scene["materials"][0]["id"])

    def test_a_strange_node_takes_no_object_away(self):
        stage = self.stage()
        self.material(stage, ("turned", "ND_transformmatrix_vector3", {"mat": (TYPES.Matrix3d, Gf.Matrix3d(1))}), {"normal": (TYPES.Float3, "turned")})
        read = self.read_nodes(stage)
        self.assertEqual(1, len(read.scene["objects"]))

    def test_alpha_that_doesnt_count_takes_no_nodes_away(self):
        stage = self.stage()
        with open(self.path("wood.png"), "wb") as file:
            file.write(PIXEL)
        self.material(stage, ("spots", "ND_noise3d_color3", {}), ("i", "ND_image_color4", {"file": (TYPES.Asset, Sdf.AssetPath("./wood.png"))}), ("parts", "ND_separate4_color4", {"in": (TYPES.Color4f, "i")}),
                      {"base_color": (TYPES.Color3f, "spots"), "alpha": (TYPES.Float, "parts.outa")}, surface="ND_gltf_pbr_surfaceshader")
        self.assertIn("noise3d", {node["kind"] for node in self.read_nodes(stage).scene["materials"][0]["network"]["nodes"]})

    def test_what_a_plain_surface_doesnt_show_is_said(self):
        for name, of, value in (("thin_film_thickness", TYPES.Float, 500.0), ("specular_color", TYPES.Color3f, Gf.Vec3f(1, 0, 0))):
            stage = self.stage(f"{name}.usda")
            self.material(stage, {"base_color": (TYPES.Color3f, Gf.Vec3f(1, 0, 0)), name: (of, value)})
            self.assertIn(name.replace("_", " "), str(self.read_nodes(stage).scene["missing"]))

    def test_a_color_alone_is_as_strong_as_materialx_has_it(self):
        stage = self.stage()
        self.material(stage, {"base_color": (TYPES.Color3f, Gf.Vec3f(1, 0, 0))})
        self.assertEqual([1, 0, 0], self.read_nodes(stage).scene["materials"][0]["color"]["value"])

    def test_images_by_two_places_are_told_of(self):
        stage = self.stage()
        with open(self.path("wood.png"), "wb") as file:
            file.write(PIXEL)
        image = lambda by: {"file": (TYPES.Asset, Sdf.AssetPath("./wood.png")), "texcoord": (TYPES.Float2, by)}
        self.material(stage, ("one", "ND_geompropvalue_vector2", {"geomprop": (TYPES.String, "st")}), ("two", "ND_geompropvalue_vector2", {"geomprop": (TYPES.String, "st1")}),
                      ("a", "ND_image_color3", image("one")), ("b", "ND_image_float", image("two")), {"base_color": (TYPES.Color3f, "a"), "metalness": (TYPES.Float, "b")})
        self.assertIn("different places", str(self.read_nodes(stage).scene["missing"]))

    def test_facing_goes_by_the_app_where_the_file_has_another_axis(self):
        stage = self.stage(up="Z")
        self.material(stage, ("faces", "ND_normal_vector3", {"space": (TYPES.String, "world")}), ("rim", "ND_facingratio_float", {"normal": (TYPES.Float3, "faces")}), {"metalness": (TYPES.Float, "rim")})
        nodes = {node["id"]: node for node in self.read_nodes(stage).scene["materials"][0]["network"]["nodes"]}
        self.assertEqual("faces", next(entry for entry in nodes["rim"]["inputs"] if entry["name"] == "normal")["from"])

    def test_a_materialx_file(self):
        os.mkdir(self.path("maps"))
        for name, content in (("maps/wood.png", PIXEL), ("look.mtlx", material("""<image name="i" type="color3"><input name="file" type="filename" value="maps/wood.png" colorspace="srgb_texture"/></image>
                <noise3d name="n" type="float"/><standard_surface name="s" type="surfaceshader"><input name="base_color" type="color3" nodename="i"/><input name="metalness" type="float" value="1"/>
                <input name="specular_roughness" type="float" nodename="n"/></standard_surface>""").encode())):
            with open(self.path(name), "wb") as file:
                file.write(content)
        for target, bound in (("/MaterialX", "/World/Looks/Materials/M"), ("/MaterialX/Materials", "/World/Looks/M"), (None, "/World/Looks/Materials/M")):
            with self.subTest(target=target):
                stage = self.stage(f"scene{bound.count('/')}{target is None}.usda")
                references = stage.DefinePrim("/World/Looks").GetReferences()
                references.AddReference("./look.mtlx", target) if target else references.AddReference("./look.mtlx")
                cube = UsdGeom.Cube.Define(stage, "/World/Cube")
                UsdShade.MaterialBindingAPI.Apply(cube.GetPrim()).GetPrim().CreateRelationship("material:binding").SetTargets([bound])
                stage.Save()
                with open(stage.GetRootLayer().realPath, "rb") as file:
                    before = file.read()
                read = self.read_nodes(stage)
                found = read.scene["materials"][0]
                self.assertEqual([], read.scene["missing"])
                self.assertEqual({"surfacematerial", "standard_surface", "image", "noise3d"}, {node["kind"] for node in found["network"]["nodes"]})
                self.assertEqual({"value": 1.0}, found["metal"])
                self.assertIn("home", read.scene["models"][0]["surfaces"][0])
                self.assertIn("image-1.png", os.listdir(read.folder))
                with open(stage.GetRootLayer().realPath, "rb") as file:
                    self.assertEqual(before, file.read())


del Case

if __name__ == "__main__":
    unittest.main()
