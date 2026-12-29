"""Writes changes on top of files, and reads the result as the app and as other programs do."""

import hashlib
import json
import math
import os
import unittest

import numpy as np
from test_networks import KINDS
from test_networks import material as mtlx
from test_reader import PIXEL, Case, cube

from pxr import Gf, Kind, Sdf, Usd, UsdGeom, UsdLux, UsdShade, UsdUtils

from pixusd import places, reader, writer


def moved(x=0.0, y=0.0, z=0.0, turn=0.0, size=1.0):
    """A place in the app, for row vectors."""
    angle = math.radians(turn)
    result = np.eye(4)
    result[:3, :3] = np.array([[math.cos(angle), 0, -math.sin(angle)], [0, 1, 0], [math.sin(angle), 0, math.cos(angle)]]) * size
    result[3, :3] = [x, y, z]
    return result


class Changing(Case):
    def edit(self, path, changes=None, scene="one", **more):
        """Changes what the app has of a file, and returns what was written and what the app reads then."""
        first = self.read_file(path)
        changes = dict(changes or {})
        self.before = first
        everything = {kind: [{"path": entry["path"], **changes.pop(entry["path"], {})} for entry in first.scene[kind]] for kind in ("objects", "lights", "cameras")}
        self.assertEqual({}, changes)
        for entry, known in zip(everything["objects"] + everything["lights"], first.scene["objects"] + first.scene["lights"]):
            if "by" in entry:
                start = np.array(known["place"]).reshape(4, 4)
                start[:3, :3] *= known.get("size", 1)
                entry["from"], entry["to"] = start.reshape(-1).tolist(), (start @ entry.pop("by")).reshape(-1).tolist()
        folder = self.path(f"edits{self.count}")
        os.mkdir(folder)
        if "files" in more:
            os.mkdir(os.path.join(folder, "new"))
            for name, text in more["files"].items():
                with open(os.path.join(folder, "new", name), "wb" if isinstance(text, bytes) else "w") as file:
                    file.write(text)
            more["files"] = "new"
        with open(os.path.join(folder, "edits.json"), "w", encoding="utf-8") as file:
            json.dump({"version": 1, "source": path, "scene": scene, "folders": [os.path.dirname(path)], **everything, **more}, file)
        with open(path, "rb") as file:
            whole = hashlib.sha256(file.read()).hexdigest()
        # OpenUSD would give the layer from before again while someone still has it.
        self.stage_after = None
        self.said = writer.write(os.path.join(folder, "edits.json"))
        with open(path, "rb") as file:
            self.assertEqual(whole, hashlib.sha256(file.read()).hexdigest(), "the file itself was changed")
        self.assertEqual([], [name for name in os.listdir(os.path.dirname(path)) if name.startswith(".")])
        self.stage_after = Usd.Stage.Open(self.said["file"])
        self.assertEqual([], self.stage_after.GetCompositionErrors())
        return self.read_file(self.said["file"])

    def saved(self, stage):
        stage.Save()
        return stage.GetRootLayer().realPath

    def assertPlaced(self, after, path, by, within=1e-4):
        """Whether all points of an object went where they should."""
        old, new = (next(entry for entry in read.scene["objects"] if entry["path"] == path) for read in (self.before, after))
        points = self.before.points(old)
        self.assertNear(points @ by[:3, :3] + by[3, :3], after.points(new), within)


class Writing(Changing):
    def test_things_move_and_the_rest_stays(self):
        for up, meters in (("Y", 1.0), ("Z", 0.01)):
            stage = self.stage(f"room{up}.usda", up, meters)
            room = UsdGeom.Xform.Define(stage, "/World/Room")
            room.AddTranslateOp().Set(Gf.Vec3d(10, 20, 30))
            room.AddRotateXYZOp().Set(Gf.Vec3f(20, 40, 10))
            room.AddScaleOp().Set(Gf.Vec3f(1, 2, 3))
            cube(stage, "/World/Room/One")
            other = cube(stage, "/World/Room/Two")
            other.AddTranslateOp().Set(Gf.Vec3d(5, 0, 0))
            by = moved(1, 2, 3, 30, 1.5)
            after = self.edit(self.saved(stage), {"/World/Room/One": {"by": by}})
            self.assertPlaced(after, "/World/Room/One", by)
            self.assertPlaced(after, "/World/Room/Two", np.eye(4))
            self.assertEqual([], self.said["problems"])
            self.assertEqual([], self.said["missed"])
            self.assertFalse(self.stage_after.GetRootLayer().GetPrimAtPath("/World/Room/Two"))
            self.assertEqual((up, meters), (UsdGeom.GetStageUpAxis(self.stage_after), UsdGeom.GetStageMetersPerUnit(self.stage_after)))
            self.assertEqual("/World", str(self.stage_after.GetDefaultPrim().GetPath()))

    def test_what_is_in_something_moved_stays_unless_it_moves_too(self):
        stage = self.stage()
        cube(stage, "/World/Table").AddTranslateOp().Set(Gf.Vec3d(1, 0, 0))
        UsdLux.SphereLight.Define(stage, "/World/Table/Candle").AddTranslateOp().Set(Gf.Vec3d(0, 4, 0))
        by = moved(5, 0, 0, 90)
        after = self.edit(self.saved(stage), {"/World/Table": {"by": by}})
        self.assertPlaced(after, "/World/Table", by)
        self.assertNear(self.before.scene["lights"][0]["place"], after.scene["lights"][0]["place"])

    def test_what_moves_in_the_file_goes_on(self):
        stage = self.stage()
        stage.SetStartTimeCode(1)
        stage.SetEndTimeCode(10)
        op = cube(stage, "/World/Ball").AddTranslateOp()
        op.Set(Gf.Vec3d(0, 0, 0), 1)
        op.Set(Gf.Vec3d(9, 0, 0), 10)
        after = self.edit(self.saved(stage), {"/World/Ball": {"by": moved(0, 5, 0)}})
        self.assertPlaced(after, "/World/Ball", moved(0, 5, 0))
        place = UsdGeom.Xformable(self.stage_after.GetPrimAtPath("/World/Ball")).ComputeLocalToWorldTransform(10)
        self.assertNear([9, 5, 0], list(place.ExtractTranslation()))
        self.assertEqual((1, 10), (self.stage_after.GetStartTimeCode(), self.stage_after.GetEndTimeCode()))

    def test_one_of_many_copies_is_changed_alone(self):
        stage = self.stage()
        cube(stage, "/World/Kinds/Leg/Shape")
        UsdGeom.Xform.Define(stage, "/World/Kinds/Table")
        for number in range(2):
            leg = UsdGeom.Xform.Define(stage, f"/World/Kinds/Table/Leg{number}")
            leg.AddTranslateOp().Set(Gf.Vec3d(5 * number, 0, 0))
            leg.GetPrim().GetReferences().AddInternalReference("/World/Kinds/Leg")
            leg.GetPrim().SetInstanceable(True)
        for number in range(2):
            table = UsdGeom.Xform.Define(stage, f"/World/Table{number}")
            table.AddTranslateOp().Set(Gf.Vec3d(0, 0, 9 * number))
            table.GetPrim().GetReferences().AddInternalReference("/World/Kinds/Table")
            table.GetPrim().SetInstanceable(True)
        path = self.saved(stage)
        by = moved(0, 2, 0)
        self.read_file(path)
        parts = reader.read(path, self.folder("parts"), by_part=True)
        self.assertEqual(7, parts["objects"])
        after = self.edit(path, {"/World/Table1": {"by": by}})
        self.assertPlaced(after, "/World/Table1", by)
        self.assertPlaced(after, "/World/Table0", np.eye(4))
        self.assertTrue(self.stage_after.GetPrimAtPath("/World/Table1").IsInstance())

    def test_a_part_inside_of_a_copy_is_changed_alone(self):
        stage = self.stage()
        cube(stage, "/World/Kind/Shape")
        for number in range(2):
            copy = UsdGeom.Xform.Define(stage, f"/World/Copy{number}")
            copy.AddTranslateOp().Set(Gf.Vec3d(9 + 9 * number, 0, 0))
            copy.GetPrim().GetReferences().AddInternalReference("/World/Kind")
            copy.GetPrim().SetInstanceable(True)
        path = self.saved(stage)
        by = moved(0, 2, 0)
        folder = self.folder("alone")
        with open(os.path.join(folder, "edits.json"), "w", encoding="utf-8") as file:
            json.dump({"version": 1, "source": path, "scene": "x", "folders": [os.path.dirname(path)], "lights": [], "cameras": [], "objects": [
                {"path": "/World/Copy0/Shape", "from": np.eye(4).reshape(-1).tolist(), "to": by.reshape(-1).tolist()}, {"path": "/World/Copy1/Shape"}]}, file)
        after = Usd.Stage.Open(writer.write(os.path.join(folder, "edits.json"))["file"])
        height = lambda name: UsdGeom.XformCache().GetLocalToWorldTransform(after.GetPrimAtPath(name)).ExtractTranslation()[1]
        self.assertEqual((2, 0), (height("/World/Copy0/Shape"), height("/World/Copy1/Shape")))
        self.assertFalse(after.GetPrimAtPath("/World/Copy0").IsInstance())
        self.assertTrue(after.GetPrimAtPath("/World/Copy1").IsInstance())

    def test_places_that_start_anew_and_prims_without_a_place(self):
        stage = self.stage()
        UsdGeom.Xformable(stage.GetPrimAtPath("/World")).AddTranslateOp().Set(Gf.Vec3d(100, 0, 0))
        free = cube(stage, "/World/Free")
        free.AddTranslateOp().Set(Gf.Vec3d(0, 1, 0))
        free.SetResetXformStack(True)
        scope = UsdGeom.Scope.Define(stage, "/World/Set")
        Usd.ModelAPI(scope.GetPrim()).SetKind(Kind.Tokens.component)
        Usd.ModelAPI(stage.GetPrimAtPath("/World")).SetKind(Kind.Tokens.assembly)
        cube(stage, "/World/Set/A")
        cube(stage, "/World/Set/B").AddTranslateOp().Set(Gf.Vec3d(3, 0, 0))
        by = moved(1, 0, 0, 45)
        after = self.edit(self.saved(stage), {"/World/Free": {"by": by}, "/World/Set": {"by": by}})
        self.assertPlaced(after, "/World/Free", by)
        self.assertPlaced(after, "/World/Set", by)

    def test_things_are_hidden_shown_and_taken_out(self):
        stage = self.stage()
        for name in ("Seen", "Unseen", "Gone", "Holder"):
            cube(stage, f"/World/{name}")
        UsdLux.SphereLight.Define(stage, "/World/Holder/Inner")
        UsdGeom.Imageable(stage.GetPrimAtPath("/World/Unseen")).MakeInvisible()
        after = self.edit(self.saved(stage), {"/World/Seen": {"hidden": True}, "/World/Unseen": {"hidden": False}, "/World/Gone": {"gone": True}, "/World/Holder/Inner": {"gone": True}})
        self.assertEqual({"Seen": True, "Unseen": False, "Holder": False}, {entry["name"]: entry["hidden"] for entry in after.scene["objects"]})
        self.assertTrue(self.stage_after.GetPrimAtPath("/World/Gone"))
        after = self.edit(self.path("test.usda"), {"/World/Holder": {"gone": True}}, scene="two")
        self.assertEqual(["/World/Holder/Inner"], [entry["path"] for entry in after.scene["lights"]])
        self.assertEqual(["It stays, since something in it does"], [entry["words"] for entry in self.said["missed"]])

    def test_lights_have_the_strength_that_the_app_shows(self):
        stage = self.stage(up="Z", meters=0.01)
        ball = UsdLux.SphereLight.Define(stage, "/World/Ball")
        ball.CreateRadiusAttr(5)
        ball.CreateIntensityAttr(1000)
        ball.CreateExposureAttr(2)
        ball.CreateEnableColorTemperatureAttr(True)
        ball.CreateColorTemperatureAttr(3000)
        sheet = UsdLux.RectLight.Define(stage, "/World/Sheet")
        sheet.CreateWidthAttr(200)
        sheet.CreateIntensityAttr(50)
        UsdLux.DistantLight.Define(stage, "/World/Sun").CreateIntensityAttr(3)
        UsdLux.DomeLight.Define(stage, "/World/Sky")
        cube(stage, "/World/A")
        cube(stage, "/World/B")
        after = self.edit(self.saved(stage), {
            "/World/Ball": {"by": moved(1, 0, 0, 0, 2.0), "light": {"strength": 7.0, "cone": 40.0, "edge": 0.25, "shadow": False}},
            "/World/Sheet": {"light": {"strength": 3.0, "color": [1.0, 0.5, 0.25], "diffuse": 0.5, "specular": 0.0, "link": {"mode": "only", "prims": ["/World/A"]}}},
            "/World/Sun": {"place": moved(0, 0, 0, 30).reshape(-1).tolist(), "turns": True, "light": {"strength": 2.5, "angle": 4.0}},
            "/World/Sky": {"by": moved(turn=70), "light": {"strength": 0.3}},
        })
        found = {entry["name"]: entry for entry in after.scene["lights"]}
        old = {entry["name"]: entry for entry in self.before.scene["lights"]}
        self.assertNear([7, 3, 2.5, 0.3], [found[name]["strength"] for name in ("Ball", "Sheet", "Sun", "Sky")], 1e-4)
        self.assertNear(old["Ball"]["color"], found["Ball"]["color"])
        self.assertNear([0.1, 40, 0.25], [found["Ball"]["radius"], found["Ball"]["cone"], found["Ball"]["edge"]])
        self.assertFalse(found["Ball"]["shadow"])
        self.assertNear([1, 0.5, 0.25], found["Sheet"]["color"])
        self.assertEqual((0.5, 0.0, ["/World/A"]), (found["Sheet"]["diffuse"], found["Sheet"]["specular"], found["Sheet"]["only"]))
        self.assertNear(moved(turn=30)[:3, :3], np.array(found["Sun"]["place"]).reshape(4, 4)[:3, :3])
        self.assertAlmostEqual(4, found["Sun"]["angle"], 4)
        self.assertNear((np.array(old["Sky"]["place"]).reshape(4, 4) @ moved(turn=70))[:3, :3], np.array(found["Sky"]["place"]).reshape(4, 4)[:3, :3])
        self.assertEqual([], self.said["problems"])

    def test_cameras(self):
        stage = self.stage(up="Z", meters=0.01)
        cube(stage, "/World/A")
        eye = UsdGeom.Camera.Define(stage, "/World/Eye")
        eye.CreateFocalLengthAttr(35)
        eye.CreateVerticalApertureAttr(24)
        eye.CreateHorizontalApertureAttr(36)
        UsdGeom.Camera.Define(stage, "/World/Old")
        place = moved(1, 2, 3, 40)
        after = self.edit(self.saved(stage), {"/World/Eye": {"place": place.reshape(-1).tolist(), "lens": 85.0, "focus": 2.5, "stop": 2.8, "aspect": 1.0}, "/World/Old": {"gone": True}},
                          new={"cameras": [{"name": "New one", "place": place.reshape(-1).tolist(), "lens": 50.0, "focus": 4.0, "stop": 0.0, "aspect": 16 / 9}]})
        eye, fresh = after.scene["cameras"]
        self.assertNear(place, np.array(eye["place"]).reshape(4, 4))
        self.assertNear([85, 1, 2.5, 2.8], [eye[name] for name in ("lens", "aspect", "focus", "stop")])
        self.assertNear(place, np.array(fresh["place"]).reshape(4, 4))
        self.assertNear([50, 16 / 9, 4], [fresh[name] for name in ("lens", "aspect", "focus")])
        self.assertEqual("New one", self.stage_after.GetPrimAtPath(fresh["path"]).GetDisplayName())
        self.assertEqual([], self.said["problems"])

    def material(self, stage, name="Paint", image=None, **inputs):
        material = UsdShade.Material.Define(stage, f"/World/Looks/{name}")
        surface = UsdShade.Shader.Define(stage, f"/World/Looks/{name}/Surface")
        surface.CreateIdAttr("UsdPreviewSurface")
        material.CreateSurfaceOutput().ConnectToSource(surface.CreateOutput("surface", Sdf.ValueTypeNames.Token))
        for key, value in inputs.items():
            surface.CreateInput(key, Sdf.ValueTypeNames.Color3f if isinstance(value, tuple) else Sdf.ValueTypeNames.Float).Set(value)
        if image:
            node = UsdShade.Shader.Define(stage, f"/World/Looks/{name}/Image")
            node.CreateIdAttr("UsdUVTexture")
            node.CreateInput("file", Sdf.ValueTypeNames.Asset).Set(image)
            surface.CreateInput("diffuseColor", Sdf.ValueTypeNames.Color3f).ConnectToSource(node.CreateOutput("rgb", Sdf.ValueTypeNames.Float3))
        return material

    def test_looks_change_materials_only_where_they_should(self):
        stage = self.stage()
        with open(self.path("wood.png"), "wb") as file:
            file.write(PIXEL)
        plain, wood = self.material(stage, diffuseColor=(1.0, 0.0, 0.0), roughness=0.6, ior=1.7), self.material(stage, "Wood", "./wood.png", metallic=0.2)
        for name, material in (("A", plain), ("B", plain), ("C", wood), ("D", None)):
            mesh = cube(stage, f"/World/{name}")
            if material:
                UsdShade.MaterialBindingAPI.Apply(mesh.GetPrim()).Bind(material)
        UsdGeom.Gprim(stage.GetPrimAtPath("/World/D")).CreateDisplayColorAttr([Gf.Vec3f(0, 1, 0)])
        after = self.edit(self.saved(stage), {
            "/World/A": {"look": {"paint": [0.0, 0.0, 1.0], "cover": 0.25, "gloss": 0.2, "metal": 0.5}},
            "/World/C": {"look": {"paint": [1.0, 1.0, 1.0], "cover": 0.5, "glow": 2.0, "varnish": 0.7}},
            "/World/D": {"look": {"paint": [0.0, 0.0, 1.0], "cover": 0.5}},
        })
        surface = lambda name: after.scene["materials"][after.scene["models"][after.object(name)["model"]]["materials"][0]]
        self.assertNear([0.75, 0, 0.25], surface("A")["color"]["value"])
        self.assertNear([0.4, 0.5], [surface("A")["roughness"]["value"], surface("A")["metal"]["value"]])
        self.assertNear([1, 0, 0], surface("B")["color"]["value"])
        self.assertNear([0.5, 0.5, 0.5, 1], surface("C")["color"]["scale"])
        self.assertNear([0.5, 0.5, 0.5, 0], surface("C")["color"]["bias"])
        self.assertNear([1, 1, 1], surface("C")["glow"]["scale"][:3])
        self.assertNear([0, 0.5, 0.5], surface("D")["color"]["value"])
        self.assertEqual([], [entry for entry in after.words() if "isn't there" in entry])
        self.assertEqual([], self.said["problems"])
        bound = UsdShade.MaterialBindingAPI(self.stage_after.GetPrimAtPath("/World/A")).ComputeBoundMaterial()[0]
        self.assertAlmostEqual(1.7, UsdShade.Shader(bound.GetPrim().GetChild("Surface")).GetInput("ior").Get(), 5)

    def test_materials_made_of_nodes(self):
        """The file with them is as the app writes it, which a test there makes sure of."""
        with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "materials.usda"), encoding="utf-8") as file:
            made = file.read()
        home = moved(-0.5, 0, 0) @ moved(size=0.25)

        def look(name, has_own, **more):
            return {"look": {"material": {"file": "materials.usda", "path": f"/Pixapillars/Materials/{name}", "own": has_own, "home": home.reshape(-1).tolist()}, **more}}

        for up, meters in (("Y", 1.0), ("Z", 0.01)):
            stage = self.stage(f"nodes{up}.usda", up, meters)
            with open(self.path("wood.png"), "wb") as file:
                file.write(PIXEL)
            wood = self.material(stage, "Wood", "./wood.png", metallic=0.2)
            image = next(UsdShade.Shader(prim) for prim in wood.GetPrim().GetChildren() if UsdShade.Shader(prim).GetIdAttr().Get() == "UsdUVTexture")
            turn = UsdShade.Shader.Define(stage, wood.GetPath().AppendChild("Turn"))
            turn.CreateIdAttr("UsdTransform2d")
            turn.CreateInput("scale", Sdf.ValueTypeNames.Float2).Set(Gf.Vec2f(3, 2))
            turn.CreateInput("rotation", Sdf.ValueTypeNames.Float).Set(30)
            image.CreateInput("st", Sdf.ValueTypeNames.Float2).ConnectToSource(turn.CreateOutput("result", Sdf.ValueTypeNames.Float2))
            for name in ("A", "B", "C", "D"):
                cube(stage, f"/World/{name}").AddTranslateOp().Set(Gf.Vec3d(0, 0, 300))
            for name in ("A", "B"):
                UsdShade.MaterialBindingAPI.Apply(stage.GetPrimAtPath(f"/World/{name}")).Bind(wood)
            UsdGeom.Gprim(stage.GetPrimAtPath("/World/C")).CreateDisplayColorAttr([Gf.Vec3f(0, 1, 0)])
            after = self.edit(self.saved(stage), {
                "/World/A": look("Marble", False), "/World/B": look("Snow_on_top", True, glow=0.5), "/World/C": look("Snow_on_top", True),
                "/World/D": {"by": moved(5, 0, 0), **look("Marble", False)},
            }, files={"materials.usda": made})
            self.assertEqual([], self.said["problems"])
            self.assertEqual([], self.said["missed"])

            def bound(name):
                prim = self.stage_after.GetPrimAtPath(f"/World/{name}")
                return UsdShade.MaterialBindingAPI(prim).ComputeBoundMaterial()[0], places.matrix(UsdGeom.Xformable(prim).ComputeLocalToWorldTransform(0))

            change = places.to_app(up, meters)
            for name in "ABCD":
                material, world = bound(name)
                surface = material.ComputeSurfaceSource("mtlx")[0]
                self.assertTrue(surface.GetIdAttr().Get().startswith("ND_"), name)
                self.assertEqual("UsdPreviewSurface", material.ComputeSurfaceSource()[0].GetIdAttr().Get())
                graph = UsdShade.NodeGraph(material.GetPrim().GetChild("MaterialX"))
                point = np.array([10.0, 20.0, 30.0, 1.0])
                told = [np.dot(point[:3], graph.GetInput(f"object_{axis}").Get()) for axis in "xyz"] + np.array(graph.GetInput("object_shift").Get())
                self.assertNear((point @ world @ change @ home)[:3], told, 1e-3, name)
                if name in "BC":
                    up_there = np.array([0.0, 1.0, 0.0]) @ np.linalg.inv(change[:3, :3])
                    told = np.array([np.dot(up_there, graph.GetInput(f"scene_n{axis}").Get()) for axis in "xyz"])
                    self.assertNear([0, 1, 0], told / np.linalg.norm(told), 1e-3, "up in the scene")
            self.assertNotEqual(bound("A")[0].GetPath(), bound("D")[0].GetPath(), "it stands elsewhere")

            nodes = {prim.GetName(): UsdShade.Shader(prim) for prim in bound("B")[0].GetPrim().GetChild("MaterialX").GetChildren()}
            self.assertTrue(nodes["Own_color_image"].GetInput("file").Get().resolvedPath.endswith("wood.png"))
            self.assertEqual("srgb_texture", nodes["Own_color_image"].GetInput("file").GetAttr().GetColorSpace())
            self.assertNotIn("Own_color", nodes)
            self.assertNear([3, 2], nodes["Own_color_image_sized"].GetInput("in2").Get())
            self.assertAlmostEqual(-30, nodes["Own_color_image_turned"].GetInput("amount").Get())
            self.assertAlmostEqual(0.2, nodes["Own_metalness"].GetInput("value").Get(), 5)
            plain = [entry for entry in after.scene["materials"] if entry["path"] == str(bound("B")[0].GetPath())][0]
            self.assertIn("image", plain["color"], "programs without nodes show what it has of its own")
            green = [prim for prim in bound("C")[0].GetPrim().GetChild("MaterialX").GetChildren() if prim.GetName() == "Own_color"][0]
            self.assertNear([0, 1, 0], UsdShade.Shader(green).GetInput("value").Get())

            again = self.read_file(self.said["file"], kinds=KINDS)
            kinds = {entry["path"]: {node["kind"] for node in entry.get("network", {"nodes": []})["nodes"]} for entry in again.scene["materials"]}
            self.assertIn("fractal3d", kinds[str(bound("A")[0].GetPath())])
            self.assertTrue({"image", "mix_surface"} <= kinds[str(bound("B")[0].GetPath())])

    def test_nodes_over_all_that_an_object_can_have(self):
        with open(os.path.join(os.path.dirname(__file__), "materials.usda"), encoding="utf-8") as file:
            made = file.read()
        look = lambda name, own: {"look": {"material": {"file": "materials.usda", "path": f"/Pixapillars/Materials/{name}", "own": own, "home": np.eye(4).reshape(-1).tolist()}}}
        with open(self.path("wood.png"), "wb") as file:
            file.write(PIXEL)
        stage = self.stage()
        stretched = cube(stage, "/World/Stretched")
        stretched.AddScaleOp().Set(Gf.Vec3f(10, 1, 1))
        points = self.material(stage, "Points", metallic=0.0)
        reader_of = UsdShade.Shader.Define(stage, points.GetPath().AppendChild("Reader"))
        reader_of.CreateIdAttr("UsdPrimvarReader_float3")
        reader_of.CreateInput("varname", Sdf.ValueTypeNames.String).Set("displayColor")
        surface = points.ComputeSurfaceSource()[0]
        surface.CreateInput("diffuseColor", Sdf.ValueTypeNames.Color3f).ConnectToSource(reader_of.CreateOutput("result", Sdf.ValueTypeNames.Float3))
        leaf = self.material(stage, "Leaf", "./wood.png", opacityThreshold=0.4)
        image = next(UsdShade.Shader(prim) for prim in leaf.GetPrim().GetChildren() if UsdShade.Shader(prim).GetIdAttr().Get() == "UsdUVTexture")
        leaf.ComputeSurfaceSource()[0].CreateInput("opacity", Sdf.ValueTypeNames.Float).ConnectToSource(image.CreateOutput("a", Sdf.ValueTypeNames.Float))
        for name, material in (("Points", points), ("Leaf", leaf)):
            UsdShade.MaterialBindingAPI.Apply(cube(stage, f"/World/{name}").GetPrim()).Bind(material)
        self.edit(self.saved(stage), {"/World/Stretched": look("Marble", False), "/World/Points": look("Snow_on_top", True), "/World/Leaf": look("Snow_on_top", True)}, files={"materials.usda": made})
        self.assertEqual([], self.said["problems"])
        self.assertEqual([], self.said["missed"])

        def nodes(name):
            material = UsdShade.MaterialBindingAPI(self.stage_after.GetPrimAtPath(f"/World/{name}")).ComputeBoundMaterial()[0]
            return {prim.GetName(): UsdShade.Shader(prim) for prim in material.GetPrim().GetChild("MaterialX").GetChildren()}

        self.assertEqual("ND_geompropvalue_color3", nodes("Points")["PointColors"].GetIdAttr().Get())
        again = self.read_file(self.said["file"], kinds=KINDS)
        marble = next(entry["network"]["nodes"] for entry in again.scene["materials"] if "Marble" in entry["path"])
        self.assertNotIn("normal", {node["kind"] for node in marble}, "room for bumps that aren't there is no node")
        self.assertAlmostEqual(0.4, nodes("Leaf")["Own_opacity_image_cut"].GetInput("value1").Get(), 5)

    def test_directions_come_back_as_they_were(self):
        with open(os.path.join(os.path.dirname(__file__), "materials.usda"), encoding="utf-8") as file:
            made = file.read()
        for up, meters in (("Y", 1.0), ("Z", 0.01)):
            stage = self.stage(f"facing{up}.usda", up, meters)
            cube(stage, "/World/A").AddRotateXYZOp().Set(Gf.Vec3f(20, 30, 40))
            home = moved(1, 2, 3, turn=0, size=0.5)
            after = self.edit(self.saved(stage), {"/World/A": {"look": {"material": {"file": "materials.usda", "path": "/Pixapillars/Materials/Facing", "own": False, "home": home.reshape(-1).tolist()}}}},
                              files={"materials.usda": made})
            self.assertEqual([], self.said["problems"])
            after = self.read_file(self.said["file"], kinds=KINDS)
            network = next(entry["network"] for entry in after.scene["materials"] if "network" in entry)
            nodes = {node["id"]: node for node in network["nodes"]}
            self.assertNotIn("luminance", {node["kind"] for node in nodes.values()}, "the app does this by itself")
            world = places.matrix(UsdGeom.Xformable(self.stage_after.GetPrimAtPath("/World/A")).ComputeLocalToWorldTransform(0))
            of_mesh, bumps = np.array([0.48, 0.6, 0.64]), np.array([0.8, 0.0, 0.6])
            of_object = of_mesh @ np.linalg.inv((world @ places.to_app(up, meters) @ home)[:3, :3]).T
            expected = 0.25 * bumps + 0.75 * of_object / np.linalg.norm(of_object)

            def of(name, output=None):
                node = nodes[name]
                given = {entry["name"]: of(entry["from"], entry.get("output")) if entry.get("from") else np.array(entry["value"]) for entry in node["inputs"]}
                return {"normalmap": lambda: bumps, "normal": lambda: of_mesh, "dotproduct": lambda: np.dot(given["in1"], given["in2"]), "constant": lambda: given["value"],
                        "combine3": lambda: np.array([given[f"in{number}"] for number in (1, 2, 3)]).reshape(3), "normalize": lambda: given["in"] / np.linalg.norm(given["in"]),
                        "separate3": lambda: given["in"][["outr", "outg", "outb"].index(output or "outr")], "multiply": lambda: given["in1"] * given["in2"],
                        "add": lambda: given["in1"] + given["in2"], "mix": lambda: given["fg"] * given["mix"] + given["bg"] * (1 - given["mix"])}[node["kind"]]()

            surface = next(node for node in nodes.values() if node["kind"] == "standard_surface")
            told = of(next(entry["from"] for entry in surface["inputs"] if entry["name"] == "normal"))
            self.assertNear(expected / np.linalg.norm(expected), told / np.linalg.norm(told), 1e-4, up)

    def test_a_surface_that_is_stretched_faces_the_other_way_round(self):
        with open(os.path.join(os.path.dirname(__file__), "materials.usda"), encoding="utf-8") as file:
            made = file.read().replace("inputs:scene_n", "inputs:object_n").replace("float3 inputs:scene_x", "float3 inputs:object_x")
        stage = self.stage()
        cube(stage, "/World/A").AddScaleOp().Set(Gf.Vec3f(10, 1, 1))
        self.edit(self.saved(stage), {"/World/A": {"look": {"material": {"file": "materials.usda", "path": "/Pixapillars/Materials/Snow_on_top", "own": True, "home": np.eye(4).reshape(-1).tolist()}}}},
                  files={"materials.usda": made})
        material = UsdShade.MaterialBindingAPI(self.stage_after.GetPrimAtPath("/World/A")).ComputeBoundMaterial()[0]
        graph = UsdShade.NodeGraph(material.GetPrim().GetChild("MaterialX"))
        self.assertNear([0.1, 0, 0], graph.GetInput("object_nx").Get(), 1e-5)
        self.assertNear([0, 1, 0], graph.GetInput("object_ny").Get(), 1e-5)

    def test_a_look_on_what_a_materialx_file_has(self):
        with open(self.path("red.mtlx"), "w", encoding="utf-8") as file:
            file.write(mtlx("""<standard_surface name="s" type="surfaceshader"><input name="base_color" type="color3" value="1, 0, 0"/></standard_surface>"""))
        stage = self.stage()
        stage.DefinePrim("/World/Looks").GetReferences().AddReference("./red.mtlx")
        UsdShade.MaterialBindingAPI.Apply(cube(stage, "/World/A").GetPrim()).GetPrim().CreateRelationship("material:binding").SetTargets(["/World/Looks/Materials/M"])
        path = self.saved(stage)
        with open(self.path("edits.json"), "w", encoding="utf-8") as file:
            json.dump({"version": 1, "source": path, "scene": "one", "folders": [os.path.dirname(path)], "lights": [], "cameras": [],
                       "objects": [{"path": "/World/A", "look": {"gloss": 0.1}}]}, file)
        said = writer.write(self.path("edits.json"), kinds=KINDS)
        after = Usd.Stage.Open(said["file"])
        shader = UsdShade.MaterialBindingAPI(after.GetPrimAtPath("/World/A")).ComputeBoundMaterial()[0].ComputeSurfaceSource()[0]
        self.assertNear([1, 0, 0], shader.GetInput("diffuseColor").Get())
        self.assertEqual(1, len(said["missed"]), "it is said that it is simpler now")
        with open(said["file"], encoding="utf-8") as file:
            self.assertNotIn("materials-1.usda", file.read(), "what only was in memory isn't in the file")

    def test_a_look_on_nodes_with_a_plain_surface_says_what_is_lost(self):
        stage = self.stage()
        red = self.material(stage, "Red", diffuseColor=(1.0, 0.0, 0.0))
        nodes = UsdShade.Shader.Define(stage, red.GetPath().AppendChild("Nodes"))
        nodes.CreateIdAttr("ND_standard_surface_surfaceshader")
        red.CreateSurfaceOutput("mtlx").ConnectToSource(nodes.CreateOutput("out", Sdf.ValueTypeNames.Token))
        UsdShade.MaterialBindingAPI.Apply(cube(stage, "/World/A").GetPrim()).Bind(red)
        self.edit(self.saved(stage), {"/World/A": {"look": {"gloss": 0.2}}})
        self.assertIn("nodes from MaterialX", str(self.said["missed"]))

    def test_faces_with_their_own_materials_keep_them_apart(self):
        stage = self.stage()
        red, blue = self.material(stage, "Red", diffuseColor=(1.0, 0.0, 0.0)), self.material(stage, "Blue", diffuseColor=(0.0, 0.0, 1.0))
        mesh = cube(stage, "/World/Box")
        api = UsdShade.MaterialBindingAPI.Apply(mesh.GetPrim())
        api.Bind(red)
        subset = api.CreateMaterialBindSubset("Lid", [0, 1])
        UsdShade.MaterialBindingAPI.Apply(subset.GetPrim()).Bind(blue)
        after = self.edit(self.saved(stage), {"/World/Box": {"look": {"paint": [0.0, 1.0, 0.0], "cover": 0.5}}})
        colors = sorted(tuple(np.round(material["color"]["value"], 3)) for material in after.scene["materials"])
        self.assertEqual([(0.0, 0.5, 0.5), (0.5, 0.5, 0.0)], colors)

    def test_new_things_come_with_the_layer_and_go_with_it(self):
        fresh = self.path("fresh.usda")
        for up, meters in (("Y", 1.0), ("Z", 0.01)):
            stage = self.stage(f"set{up}.usda", up, meters)
            UsdGeom.Xformable(stage.GetPrimAtPath("/World")).AddTranslateOp().Set(Gf.Vec3d(7, 0, 0))
            cube(stage, "/World/A")
            made = Usd.Stage.CreateNew(fresh.replace("fresh", f"fresh{up}"))
            UsdGeom.SetStageMetersPerUnit(made, 1)
            UsdGeom.SetStageUpAxis(made, "Y")
            made.SetDefaultPrim(UsdGeom.Xform.Define(made, "/Things").GetPrim())
            cube(made, "/Things/Objects/Pot").AddTranslateOp().Set(Gf.Vec3d(1, 2, 3))
            lamp = {"kind": "disc", "strength": 5.0, "color": [1.0, 1.0, 1.0], "sides": [0.5, 0.5], "link": {"mode": "only", "prims": ["/World/A"], "added": ["Objects/Pot"]}}
            more = {"new": {"objects": "new.usda", "lights": [{"name": "Lamp 1", "place": moved(0, 3, 0).reshape(-1).tolist(), "light": lamp}]},
                    "files": {"new.usda": made.GetRootLayer().ExportToString()}}
            after = self.edit(self.saved(stage), **more)
            pot = next(entry for entry in after.scene["objects"] if entry["name"] == "Pot")
            self.assertNear([1, 2, 3], np.array(pot["place"]).reshape(4, 4)[3, :3])
            points, own = after.points(pot), after.points(after.object("A")) / meters
            self.assertNear(own.max(axis=0) - own.min(axis=0), points.max(axis=0) - points.min(axis=0))
            light = after.scene["lights"][0]
            self.assertNear([5, 0.5, 0.5], [light["strength"], *light["sides"]])
            self.assertNear([0, 3, 0], np.array(light["place"]).reshape(4, 4)[3, :3])
            self.assertIsNone(light["only"])
            made_light = UsdLux.LightAPI(self.stage_after.GetPrimAtPath(light["path"]))
            self.assertFalse(made_light.GetNormalizeAttr().Get())
            self.assertAlmostEqual(5 * math.pi / (math.pi * 0.25 ** 2), made_light.GetIntensityAttr().Get(), 3)
            self.assertAlmostEqual(0.25, self.stage_after.GetPrimAtPath(light["path"]).GetAttribute("inputs:radius").Get(), 5)
            self.assertEqual([], self.said["problems"])
            files = lambda: [name for name in os.listdir(self.temporary.name) if name.startswith(f"set{up} edits") and "files" in name]
            self.assertEqual(1, len(files()))
            first = self.said["file"]
            self.edit(self.path(f"set{up}.usda"), **{**more, "files": {"new.usda": made.GetRootLayer().ExportToString()}})
            self.assertEqual((first, 1), (self.said["file"], len(files())))
            self.edit(self.path(f"set{up}.usda"))
            self.assertEqual((first, 0), (self.said["file"], len(files())))

    def test_nothing_of_others_is_replaced(self):
        stage = self.stage()
        cube(stage, "/World/A")
        path = self.saved(stage)
        with open(self.path("test edits.usda"), "w", encoding="utf-8") as file:
            file.write("#usda 1.0\n")
        self.edit(path, scene="one")
        self.assertEqual("test edits 2.usda", os.path.basename(self.said["file"]))
        self.edit(path, scene="two")
        self.assertEqual("test edits 3.usda", os.path.basename(self.said["file"]))
        self.edit(path, scene="one")
        self.assertEqual("test edits 2.usda", os.path.basename(self.said["file"]))

    def test_a_package_and_a_binary_file_can_be_changed(self):
        stage = self.stage("box.usda")
        with open(self.path("wood.png"), "wb") as file:
            file.write(PIXEL)
        mesh = cube(stage, "/World/A")
        UsdShade.MaterialBindingAPI.Apply(mesh.GetPrim()).Bind(self.material(stage, "Wood", "./wood.png"))
        stage.Save()
        stage.Export(self.path("bin.usdc"))
        UsdUtils.CreateNewUsdzPackage(Sdf.AssetPath(stage.GetRootLayer().realPath), self.path("pack.usdz"))
        by = moved(0, 1, 0)
        for name in ("pack.usdz", "bin.usdc"):
            after = self.edit(self.path(name), {"/World/A": {"by": by, "look": {"paint": [1.0, 1.0, 1.0], "cover": 0.5}}})
            self.assertPlaced(after, "/World/A", by)
            material = after.scene["materials"][0]
            self.assertIn("image", material["color"], after.words())
            self.assertEqual([], self.said["problems"])

    def test_a_missing_folder_or_one_that_cannot_be_written_leads_to_the_next(self):
        stage = self.stage()
        cube(stage, "/World/A")
        path = self.saved(stage)
        folder = self.folder("other")
        os.mkdir(os.path.join(folder, "locked"))
        os.chmod(os.path.join(folder, "locked"), 0o500)
        with open(os.path.join(folder, "edits.json"), "w", encoding="utf-8") as file:
            json.dump({"version": 1, "source": path, "scene": "x", "folders": [os.path.join(folder, "locked"), os.path.join(folder, "Fine")], "objects": [{"path": "/World/A", "hidden": True}],
                       "lights": [], "cameras": []}, file)
        said = writer.write(os.path.join(folder, "edits.json"))
        self.assertEqual("Fine", os.path.basename(os.path.dirname(said["file"])))
        after = Usd.Stage.Open(said["file"])
        self.assertTrue(after.GetPrimAtPath("/World/A"))

    def folder(self, name):
        path = self.path(name)
        os.mkdir(path)
        return path


if __name__ == "__main__":
    unittest.main()
