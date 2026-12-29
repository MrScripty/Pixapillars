"""Files that are damaged or far too large, and what can't be shown of others."""

import os
import subprocess
import sys
import time

import numpy as np
from test_reader import Case, board
from test_reader import cube as smooth
from test_sharing import bind, material

from pxr import Gf, Sdf, Usd, UsdGeom, UsdLux, UsdShade

from pixusd import geometry, reader

NAN, FAR = float("nan"), float("inf")


def cube(stage, path):
    made = smooth(stage, path)
    made.CreateSubdivisionSchemeAttr("none")
    return made


class Limits(Case):
    def scattered(self, stage, path, target, count):
        copies = UsdGeom.PointInstancer.Define(stage, path)
        copies.CreatePrototypesRel().SetTargets([target])
        copies.CreateProtoIndicesAttr([0] * count)
        copies.CreatePositionsAttr([Gf.Vec3f(number, 0, 0) for number in range(count)])
        return copies

    def test_many_copies_of_much_are_cut(self):
        stage = self.stage()
        cube(stage, "/World/Kinds/Stone")
        self.scattered(stage, "/World/Field", "/World/Kinds/Stone", 100)
        most = geometry.MOST_IN_COPIES
        try:
            geometry.MOST_IN_COPIES = 12 * 40
            read = self.read(stage)
        finally:
            geometry.MOST_IN_COPIES = most
        self.assertEqual(480, read.scene["models"][read.object("Field")["model"]]["triangles"])
        self.assertIn("Only 40 of its 100 copies are shown", read.words("/World/Field"))

    def test_copies_in_copies(self):
        stage = self.stage()
        cube(stage, "/World/Field/Stone")
        self.scattered(stage, "/World/Field/Row", "/World/Field/Stone", 3)
        self.scattered(stage, "/World/Field", "/World/Field/Row", 4)
        read = self.read(stage)
        self.assertEqual(144, sum(read.scene["models"][entry["model"]]["triangles"] for entry in read.scene["objects"]))

    def test_copies_of_themselves_end(self):
        stage = self.stage()
        self.scattered(stage, "/World/Field", "/World/Around", 3)
        cube(stage, "/World/Around/Stone")
        self.scattered(stage, "/World/Around/Inner", "/World/Around", 3)
        self.assertIn("It makes copies of itself", self.read(stage).words())

    def test_copies_of_what_is_only_described(self):
        for kind in (Sdf.SpecifierClass, Sdf.SpecifierOver):
            self.count += 1
            stage = self.stage(f"test{self.count}.usda")
            cube(stage, "/World/Kinds/Stone")
            stage.GetRootLayer().GetPrimAtPath("/World/Kinds").specifier = kind
            self.scattered(stage, "/World/Field", "/World/Kinds/Stone", 5)
            read = self.read(stage)
            self.assertEqual([60], [read.scene["models"][entry["model"]]["triangles"] for entry in read.scene["objects"]])

    def test_too_many_parts_are_refused_at_once(self):
        stage = self.stage()
        cube(stage, "/World/Kind0/Stone")
        for level in range(1, 8):
            for number in range(10):
                prim = stage.DefinePrim(f"/World/Kind{level}/Copy{number}", "Xform")
                prim.GetReferences().AddInternalReference(f"/World/Kind{level - 1}")
                prim.SetInstanceable(True)
        most, start = reader.MOST_PRIMS, time.monotonic()
        try:
            reader.MOST_PRIMS = 100_000
            with self.assertRaises(reader.Unreadable):
                self.read(stage)
        finally:
            reader.MOST_PRIMS = most
        self.assertLess(time.monotonic() - start, 10)

    def test_numbers_that_are_none(self):
        stage = self.stage()
        for name, value in (("intensity", NAN), ("intensity", FAR), ("radius", NAN), ("exposure", 2000.0)):
            lamp = UsdLux.SphereLight.Define(stage, f"/World/Lamp{len(stage.GetPrimAtPath('/World').GetChildren())}")
            lamp.GetPrim().GetAttribute(f"inputs:{name}").Set(value)
        UsdLux.SphereLight.Define(stage, "/World/Good")
        camera = UsdGeom.Camera.Define(stage, "/World/Eye")
        camera.CreateFocusDistanceAttr(FAR)
        damaged = material(stage, "/World/Looks/Damaged", (NAN, 0, 0))
        surface = UsdShade.Shader(stage.GetPrimAtPath("/World/Looks/Damaged/Surface"))
        surface.CreateInput("roughness", Sdf.ValueTypeNames.Float).Set(NAN)
        image = UsdShade.Shader.Define(stage, "/World/Looks/Damaged/Image")
        image.CreateIdAttr("UsdUVTexture")
        image.CreateInput("file", Sdf.ValueTypeNames.Asset).Set("./none.png")
        image.CreateInput("scale", Sdf.ValueTypeNames.Float4).Set(Gf.Vec4f(NAN, 1, 1, 1))
        surface.CreateInput("emissiveColor", Sdf.ValueTypeNames.Color3f).ConnectToSource(image.CreateOutput("rgb", Sdf.ValueTypeNames.Float3))
        bind(cube(stage, "/World/One"), damaged)
        UsdGeom.PrimvarsAPI(cube(stage, "/World/Two")).CreatePrimvar("displayColor", Sdf.ValueTypeNames.Color3fArray, "constant").Set([Gf.Vec3f(NAN, 1, 1)])
        read = self.read(stage)
        self.assertEqual((2, 1, 1), (read.summary["objects"], read.summary["lights"], read.summary["cameras"]))
        self.assertEqual(4, read.words().count("This light is damaged"))

    def test_what_changes_or_cannot_be_shown_is_said(self):
        stage = self.stage()
        thing = cube(stage, "/World/Thing")
        bind(thing, material(stage, "/World/Looks/Red"))
        lamp, camera = UsdLux.SphereLight.Define(stage, "/World/Lamp"), UsdGeom.Camera.Define(stage, "/World/Eye")
        for at in (1, 2):
            thing.CreateVisibilityAttr().Set("inherited", at)
            lamp.CreateIntensityAttr().Set(float(at), at)
            camera.CreateFocalLengthAttr().Set(float(30 * at), at)
            stage.GetPrimAtPath("/World/Looks/Red/Surface").GetAttribute("inputs:diffuseColor").Set(Gf.Vec3f(at / 2, 0, 0), at)
        for kind in ("ParticleField3DGaussianSplat", "GenerativeProcedural"):
            stage.DefinePrim(f"/World/{kind}", kind)
        read = self.read(stage)
        for path in ("/World/Thing", "/World/Lamp", "/World/Eye", "/World/Looks/Red", "/World/ParticleField3DGaussianSplat", "/World/GenerativeProcedural"):
            self.assertTrue(read.words(path), path)

    def test_a_material_for_one_use_is_shown(self):
        for purpose in (UsdShade.Tokens.full, UsdShade.Tokens.preview):
            stage = self.stage(f"{purpose}.usda")
            bind(cube(stage, "/World/Thing"), material(stage, "/World/Looks/Red"), materialPurpose=purpose)
            self.assertNear([1, 0, 0], self.read(stage).scene["materials"][0]["color"]["value"])

    def test_written_normals_of_faces_that_go_around_the_other_way(self):
        for way in ("primvar", "attribute"):
            stage = self.stage(f"{way}.usda")
            mesh = board(stage, "/World/Board")
            mesh.CreateOrientationAttr("leftHanded")
            if way == "primvar":
                UsdGeom.PrimvarsAPI(mesh).CreatePrimvar("normals", Sdf.ValueTypeNames.Normal3fArray, "vertex").Set([Gf.Vec3f(0, 0, -1)] * 4)
            else:
                mesh.CreateNormalsAttr([Gf.Vec3f(0, 0, -1)] * 4)
                mesh.SetNormalsInterpolation("vertex")
                mesh.CreateSubdivisionSchemeAttr("catmullClark")
            self.assertNear([0, 0, -1], self.read(stage).scene["models"][0]["surfaces"][0]["normals"][0])

    def test_a_panorama_that_stands_upright_by_itself(self):
        for up in ("Y", "Z"):
            stage = self.stage(f"{up}.usda", up)
            cube(stage, "/World/Thing")
            stage.DefinePrim("/World/Sky", "DomeLight_1")
            read = self.read(stage)
            self.assertNear(np.eye(4).reshape(-1), read.scene["lights"][0]["place"])
            self.assertEqual([], read.words("/World/Sky"))

    def test_images_in_tiles_are_found_beside_the_file(self):
        stage = self.stage()
        bind(cube(stage, "/World/Thing"), material(stage, "/World/Looks/Red"))
        with open(self.path("w.1001.png"), "wb") as file:
            file.write(b"tile")
        image = UsdShade.Shader.Define(stage, "/World/Looks/Red/Image")
        image.CreateIdAttr("UsdUVTexture")
        image.CreateInput("file", Sdf.ValueTypeNames.Asset).Set("./w.<UDIM>.png")
        UsdShade.Shader(stage.GetPrimAtPath("/World/Looks/Red/Surface")).GetInput("diffuseColor").ConnectToSource(image.CreateOutput("rgb", Sdf.ValueTypeNames.Float3))
        self.assertIn("image", self.read(stage).scene["materials"][0]["color"])

    def test_a_broken_file_says_what_is_wrong(self):
        with open(self.path("a.usda"), "w", encoding="utf-8") as file:
            file.write('#usda 1.0\ndef Xform "A" {\n  !!\n}\n')
        with self.assertRaises(reader.Unreadable) as raised:
            self.read_file(self.path("a.usda"))
        self.assertGreater(len(str(raised.exception)), len("OpenUSD can't read this file. ") + 10)
        self.assertNotIn("Error in", str(raised.exception))

    def test_it_ends_and_cleans_up_when_nobody_wants_it_any_more(self):
        stage = self.stage()
        for number in range(400):
            cube(stage, f"/World/Thing{number}")
        stage.Save()
        os.mkdir(self.path("out"))
        program = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "pixusd")
        with subprocess.Popen([sys.executable, "-I", "-B", program, "read", self.path("test.usda"), self.path("out")], stdin=subprocess.PIPE, stdout=subprocess.DEVNULL) as process:
            process.stdin.close()
            self.assertEqual(4, process.wait(20))
