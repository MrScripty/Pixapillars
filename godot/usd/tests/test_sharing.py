"""Changes one thing in files where others are made of it, and looks whether those stay as they were."""

import itertools
import json
import os
from unittest import mock

import numpy as np
from test_reader import cube
from test_writer import Changing, moved

from pixusd import writer
from pxr import Gf, Kind, Sdf, Usd, UsdGeom, UsdLux, UsdShade


def material(stage, path, color=(1, 0, 0), kind="UsdPreviewSurface"):
    made = UsdShade.Material.Define(stage, path)
    shader = UsdShade.Shader.Define(stage, f"{path}/Surface")
    shader.CreateIdAttr(kind)
    shader.CreateInput("diffuseColor" if kind == "UsdPreviewSurface" else "base_color", Sdf.ValueTypeNames.Color3f).Set(Gf.Vec3f(*color))
    made.CreateSurfaceOutput("mtlx" if kind.startswith("ND_") else "").ConnectToSource(shader.CreateOutput("surface" if kind == "UsdPreviewSurface" else "out", Sdf.ValueTypeNames.Token))
    return made


def bind(prim, made, **more):
    UsdShade.MaterialBindingAPI.Apply(prim.GetPrim()).Bind(made, **more)


def bound(stage, path, purpose=UsdShade.Tokens.allPurpose):
    found = UsdShade.MaterialBindingAPI(stage.GetPrimAtPath(path)).ComputeBoundMaterial(purpose)[0]
    return str(found.GetPath()) if found else None


def world(stage, path):
    return np.array(UsdGeom.Xformable(stage.GetPrimAtPath(path)).ComputeLocalToWorldTransform(0))


class Sharing(Changing):
    def stage(self):
        self.made = getattr(self, "made", 0) + 1
        return super().stage(f"test{self.made}.usda")

    def copies(self):
        """One object, with others that are made of it in all the ways that a file has for that."""
        stage = self.stage()
        first = cube(stage, "/World/First")
        first.AddTranslateOp().Set(Gf.Vec3d(1, 0, 0))
        bind(first, material(stage, "/World/Looks/Red"))
        lamp = UsdLux.SphereLight.Define(stage, "/World/First/Lamp")
        lamp.CreateIntensityAttr(5.0)
        lamp.AddTranslateOp().Set(Gf.Vec3d(0, 3, 0))
        for name, arc in (("Referred", "GetReferences"), ("Inherited", "GetInherits"), ("Special", "GetSpecializes")):
            prim = stage.DefinePrim(f"/World/{name}")
            getattr(prim, arc)().AddInternalReference("/World/First") if name == "Referred" else getattr(prim, arc)().AddInherit("/World/First") if name == "Inherited" \
                else prim.GetSpecializes().AddSpecialize("/World/First")
        far = stage.DefinePrim("/World/Second")
        far.GetReferences().AddInternalReference("/World/Referred")
        shared = stage.DefinePrim("/World/Shared", "Xform")
        shared.GetReferences().AddInternalReference("/World/Group")
        shared.SetInstanceable(True)
        UsdGeom.Xform.Define(stage, "/World/Group").GetPrim().CreateRelationship("nothing")
        stage.DefinePrim("/World/Group/Inner").GetReferences().AddInternalReference("/World/First")
        return stage, ["/World/Referred", "/World/Inherited", "/World/Special", "/World/Second", "/World/Group/Inner", "/World/Shared/Inner"]

    def test_what_is_made_of_a_changed_thing_stays(self):
        stage, others = self.copies()
        path = self.saved(stage)
        at = {other: world(stage, other) for other in others}
        self.edit(path, {"/World/First": {"by": moved(4, 1, 0), "look": {"paint": [0, 0, 1], "cover": 1}, "name": "Moved"},
                         "/World/First/Lamp": {"light": {"strength": 0.5}}})
        self.assertEqual([], self.said["missed"])
        self.assertEqual([], self.said["problems"])
        now = self.stage_after
        self.assertIn("PixapillarsLooks", bound(now, "/World/First"))
        self.assertNear([5, 1, 0], world(now, "/World/First")[3, :3])
        self.assertNear([1, 3, 0], world(now, "/World/First/Lamp")[3, :3])
        for other in others:
            self.assertNear(at[other], world(now, other), message=other)
            self.assertEqual("/World/Looks/Red", bound(now, other), other)
            self.assertNear(5.0, now.GetPrimAtPath(f"{other}/Lamp").GetAttribute("inputs:intensity").Get(), message=other)
            self.assertNotEqual("Moved", now.GetPrimAtPath(other).GetDisplayName())

    def test_what_is_made_of_a_hidden_or_removed_thing_stays(self):
        for change in ({"hidden": True}, {"gone": True}):
            stage, others = self.copies()
            self.edit(self.saved(stage), {"/World/First": change, "/World/First/Lamp": change})
            now = self.stage_after
            first = now.GetPrimAtPath("/World/First")
            self.assertTrue(not first or not first.IsActive() or UsdGeom.Imageable(first).ComputeVisibility() == UsdGeom.Tokens.invisible)
            for other in others:
                self.assertTrue(now.GetPrimAtPath(other).IsActive(), other)
                self.assertEqual(UsdGeom.Tokens.inherited, UsdGeom.Imageable(now.GetPrimAtPath(other)).ComputeVisibility(), other)
                self.assertTrue(now.GetPrimAtPath(f"{other}/Lamp"), other)

    def test_both_a_thing_and_what_is_made_of_it_can_change(self):
        for first, second in (("/World/A", "/World/B"), ("/World/B", "/World/A")):
            stage = self.stage()
            cube(stage, first).AddTranslateOp().Set(Gf.Vec3d(1, 0, 0))
            prim = stage.DefinePrim(second)
            prim.GetReferences().AddInternalReference(first)
            changes = {first: {"by": moved(4, 1, 0), "look": {"paint": [0, 0, 1], "cover": 1}}, second: {"by": moved(0, 0, 7), "look": {"paint": [0, 1, 0], "cover": 1}}}
            after = self.edit(self.saved(stage), changes)
            self.assertPlaced(after, first, moved(4, 1, 0))
            self.assertPlaced(after, second, moved(0, 0, 7))
            self.assertNotEqual(bound(self.stage_after, first), bound(self.stage_after, second))

    def test_what_had_no_material_goes_on_without_looking_other(self):
        stage = self.stage()
        first = cube(stage, "/World/First")
        UsdGeom.PrimvarsAPI(first).CreatePrimvar("displayColor", Sdf.ValueTypeNames.Color3fArray, "constant").Set([Gf.Vec3f(0, 1, 0)])
        stage.DefinePrim("/World/Second").GetReferences().AddInternalReference("/World/First")
        after = self.edit(self.saved(stage), {"/World/First": {"look": {"paint": [0, 0, 1], "cover": 1}}})
        self.assertEqual([], self.said["problems"])
        colors = [after.scene["materials"][after.scene["models"][after.object(name)["model"]]["materials"][0]]["color"]["value"] for name in ("First", "Second")]
        self.assertNear([[0, 0, 1], [0, 1, 0]], colors)

    def instancers(self):
        stage = self.stage()
        cube(stage, "/World/Stone").AddTranslateOp().Set(Gf.Vec3d(0, 1, 0))
        bind(stage.GetPrimAtPath("/World/Stone"), material(stage, "/World/Looks/Gray", (.5, .5, .5)))
        for name in ("Left", "Right"):
            copies = UsdGeom.PointInstancer.Define(stage, f"/World/{name}")
            copies.CreatePrototypesRel().SetTargets(["/World/Stone"])
            copies.CreateProtoIndicesAttr([0, 0])
            copies.CreatePositionsAttr([Gf.Vec3f(5, 0, 0), Gf.Vec3f(9, 0, 0)])
        return stage

    def test_scattered_copies_stay_when_what_they_copy_changes(self):
        for change in ({"by": moved(0, 0, 8)}, {"gone": True}, {"hidden": True}, {"look": {"paint": [0, 0, 1], "cover": 1}}):
            after = self.edit(self.saved(self.instancers()), {"/World/Stone": change})
            self.assertEqual([], self.said["missed"])
            self.assertEqual([], self.said["problems"])
            for name in ("Left", "Right"):
                self.assertPlaced(after, f"/World/{name}", np.eye(4))
                target = UsdGeom.PointInstancer(self.stage_after.GetPrimAtPath(f"/World/{name}")).GetPrototypesRel().GetTargets()[0]
                self.assertTrue(self.stage_after.GetPrimAtPath(target).IsActive())
                self.assertEqual("/World/Looks/Gray", bound(self.stage_after, target))

    def test_what_isnt_said_stays_as_the_rule_has_it(self):
        stage = self.stage()
        cube(stage, "/World/Box")
        UsdLux.SphereLight.Define(stage, "/World/A/L").CreateRadiusAttr(0.1)
        stage.DefinePrim("/World/B").GetReferences().AddInternalReference("/World/A")
        path = self.saved(stage)
        self.edit(path, {"/World/A/L": {"light": {"strength": 1, "link": {"mode": "only", "prims": []}, "cone": 40, "edge": 0}}})
        lamp = self.stage_after.GetPrimAtPath("/World/B/L")
        self.assertTrue(UsdLux.LightAPI(lamp).GetLightLinkCollectionAPI().ComputeMembershipQuery().IsPathIncluded("/World/Box"))
        self.assertFalse(UsdLux.LightAPI(self.stage_after.GetPrimAtPath("/World/A/L")).GetLightLinkCollectionAPI().ComputeMembershipQuery().IsPathIncluded("/World/Box"))
        self.assertEqual(180.0, lamp.GetAttribute("inputs:shaping:cone:angle").Get())

    def test_colors_in_a_group_stay_in_what_is_made_of_it(self):
        for shared, second in itertools.product((False, True), ((1, 0, 0), (0, 1, 0))):
            stage = self.stage()
            Usd.ModelAPI(UsdGeom.Xform.Define(stage, "/World/A")).SetKind(Kind.Tokens.component)
            for name, color in (("M", (1, 0, 0)), ("N", second)):
                UsdGeom.PrimvarsAPI(cube(stage, f"/World/A/{name}")).CreatePrimvar("displayColor", Sdf.ValueTypeNames.Color3fArray, "constant").Set([Gf.Vec3f(*color)])
            other = stage.DefinePrim("/World/B")
            other.GetReferences().AddInternalReference("/World/A")
            other.SetInstanceable(shared)
            after = self.edit(self.saved(stage), {"/World/A": {"look": {"paint": [0, 0, 1], "cover": 1}}})
            used = after.scene["models"][after.object("B")["model"]]["materials"]
            self.assertNear(sorted({(1, 0, 0), second}), sorted(after.scene["materials"][number]["color"]["value"] for number in used))
            self.assertEqual([], self.said["problems"])

    def scattered(self, stage, path, target, x=5.0):
        copies = UsdGeom.PointInstancer.Define(stage, path)
        copies.CreatePrototypesRel().SetTargets([target])
        copies.CreateProtoIndicesAttr([0, 0])
        copies.CreatePositionsAttr([Gf.Vec3f(x, 0, 0), Gf.Vec3f(x + 4, 0, 0)])

    def test_scattered_groups_of_scattered_things_stay(self):
        stage = self.stage()
        cube(stage, "/World/Tree").AddTranslateOp().Set(Gf.Vec3d(0, 1, 0))
        self.scattered(stage, "/World/Outer", "/World/Inner", 100)
        self.scattered(stage, "/World/Inner", "/World/Tree")
        after = self.edit(self.saved(stage), {"/World/Tree": {"by": moved(50)}, "/World/Inner": {"by": moved(0, 0, 9)}})
        self.assertPlaced(after, "/World/Outer", np.eye(4))
        self.assertPlaced(after, "/World/Inner", moved(0, 0, 9))
        self.assertPlaced(after, "/World/Tree", moved(50))

    def test_shared_parts_of_scattered_things_stay(self):
        stage = self.stage()
        cube(stage, "/World/Leaf/M")
        cube(stage, "/World/Tree/Trunk")
        leaf = stage.DefinePrim("/World/Tree/L1")
        leaf.GetReferences().AddInternalReference("/World/Leaf")
        leaf.SetInstanceable(True)
        self.scattered(stage, "/World/I", "/World/Tree")
        after = self.edit(self.saved(stage), {"/World/Leaf/M": {"by": moved(50)}, "/World/Tree/Trunk": {"by": moved(0, 0, 9)}})
        self.assertPlaced(after, "/World/I", np.eye(4))

    def test_what_is_in_a_class_stays(self):
        for change in ({"by": moved(50)}, {"gone": True}):
            stage = self.stage()
            cube(stage, "/World/Tree")
            stage.CreateClassPrim("/World/Protos")
            stage.DefinePrim("/World/Protos/P").GetReferences().AddInternalReference("/World/Tree")
            self.scattered(stage, "/World/I", "/World/Protos/P")
            self.assertPlaced(self.edit(self.saved(stage), {"/World/Tree": change}), "/World/I", np.eye(4))

    def test_materials_of_scattered_things_stay_when_their_home_goes(self):
        stage = self.stage()
        Usd.ModelAPI(UsdGeom.Xform.Define(stage, "/World/Kinds")).SetKind(Kind.Tokens.component)
        bark, green = material(stage, "/World/Kinds/Looks/Bark"), material(stage, "/World/Kinds/Looks/Green", (0, 1, 0))
        bind(cube(stage, "/World/Kinds/Tree/Trunk"), bark)
        bind(cube(stage, "/World/Kinds/Tree/Leaves"), green)
        self.scattered(stage, "/World/I", "/World/Kinds/Tree")
        self.edit(self.saved(stage), {"/World/Kinds": {"gone": True}})
        self.assertEqual([], self.said["problems"])
        target = UsdGeom.PointInstancer(self.stage_after.GetPrimAtPath("/World/I")).GetPrototypesRel().GetTargets()[0]
        self.assertEqual(["/World/Kinds/Looks/Bark", "/World/Kinds/Looks/Green"], [bound(self.stage_after, f"{target}/{name}") for name in ("Trunk", "Leaves")])

    def test_scattered_things_are_painted_wherever_they_come_from(self):
        for in_class in (False, True):
            stage = self.stage()
            if in_class:
                stage.CreateClassPrim("/World/Kinds")
            cube(stage, "/World/Kinds/Tree/Trunk")
            self.scattered(stage, "/World/I", "/World/Kinds/Tree")
            after = self.edit(self.saved(stage), {"/World/I": {"look": {"paint": [0, 0, 1], "cover": 1}}})
            self.assertEqual([], self.said["missed"])
            colors = [after.scene["materials"][number]["color"]["value"] for number in after.scene["models"][after.object("I")["model"]]["materials"]]
            self.assertNear([[0, 0, 1]], colors)

    def test_a_link_that_stays_keeps_what_isnt_shown(self):
        stage = self.stage()
        cube(stage, "/World/Body")
        cube(stage, "/World/Other")
        UsdGeom.BasisCurves.Define(stage, "/World/Hair")
        lamp = UsdLux.SphereLight.Define(stage, "/World/Lamp")
        link = UsdLux.LightAPI(lamp).GetLightLinkCollectionAPI()
        link.CreateIncludeRootAttr().Set(False)
        link.CreateIncludesRel().SetTargets(["/World/Body", "/World/Hair", "/World/Pixapillars"])
        made = '#usda 1.0\n(\n    defaultPrim = "Objects"\n)\ndef Xform "Objects"\n{\n    def Cube "Lit"\n    {\n    }\n    def Cube "Dark"\n    {\n    }\n}\n'
        self.edit(self.saved(stage), {"/World/Lamp": {"light": {"strength": 1, "link": {"mode": "only", "prims": ["/World/Body"], "added": ["Lit"], "others": ["Dark"], "isAsBefore": True}}}},
                  files={"objects.usda": made}, new={"objects": "objects.usda"})
        query = UsdLux.LightAPI(self.stage_after.GetPrimAtPath("/World/Lamp")).GetLightLinkCollectionAPI().ComputeMembershipQuery()
        new = "/World/Pixapillars/Objects"
        self.assertEqual([True, True, False, True, False], [query.IsPathIncluded(path) for path in ("/World/Body", "/World/Hair", "/World/Other", f"{new}/Lit", f"{new}/Dark")])

    def test_a_folder_that_is_reached_by_a_link(self):
        os.mkdir(self.path("real"))
        os.symlink(self.path("real"), self.path("link"))
        stage = Usd.Stage.CreateNew(self.path("real/r.usda"))
        cube(stage, "/World/Thing")
        stage.Save()
        for source, folder in (("link", "link"), ("link", "real"), ("real", "link")):
            with open(self.path("edits.json"), "w", encoding="utf-8") as file:
                json.dump({"version": 1, "source": self.path(f"{source}/r.usda"), "scene": "one", "folders": [self.path(folder)], "objects": [], "lights": [], "cameras": []}, file)
            layer = Sdf.Layer.OpenAsAnonymous(writer.write(self.path("edits.json"))["file"])
            self.assertEqual(["./r.usda"], list(layer.subLayerPaths))

    def test_a_stop_right_after_the_layer_got_its_name(self):
        stage = self.stage()
        cube(stage, "/World/Thing")
        path = self.saved(stage)
        made = '#usda 1.0\n(\n    defaultPrim = "Objects"\n)\ndef Xform "Objects"\n{\n}\n'

        def stopped(old, new, replace=os.replace):
            replace(old, new)
            raise KeyboardInterrupt

        with mock.patch("pixusd.writer.os.replace", stopped), self.assertRaises(KeyboardInterrupt):
            self.edit(path, {}, files={"objects.usda": made}, new={"objects": "objects.usda"})
        layers = [os.path.join(self.temporary.name, name) for name in os.listdir(self.temporary.name) if name.endswith("edits.usda")]
        self.assertEqual(1, len(layers))
        after = Usd.Stage.Open(layers[0])
        self.assertTrue(after.GetPrimAtPath("/World/Pixapillars/Objects"))
        self.assertTrue(any(name.endswith(" files") for name in os.listdir(self.temporary.name)))

    def test_one_copy_of_something_large_is_shown(self):
        stage = self.stage()
        cube(stage, "/World/Tree/A")
        cube(stage, "/World/Tree/B")
        self.scattered(stage, "/World/I", "/World/Tree")
        with mock.patch("pixusd.geometry.MOST_COPIES", 1):
            read = self.read_file(self.saved(stage))
        self.assertTrue(read.object("I"))
        self.assertTrue(any("Only 1 of its 2" in note["words"] for note in read.scene["missing"]))

    def test_one_group_of_scattered_copies_is_painted_alone(self):
        self.edit(self.saved(self.instancers()), {"/World/Left": {"look": {"paint": [0, 0, 1], "cover": 1}}})
        self.assertEqual([], self.said["missed"])
        left, right = (UsdGeom.PointInstancer(self.stage_after.GetPrimAtPath(f"/World/{name}")).GetPrototypesRel().GetTargets()[0] for name in ("Left", "Right"))
        self.assertIn("PixapillarsLooks", bound(self.stage_after, left))
        self.assertEqual(("/World/Stone", "/World/Looks/Gray"), (str(right), bound(self.stage_after, right)))
        self.assertEqual("/World/Looks/Gray", bound(self.stage_after, "/World/Stone"))

    def test_a_material_in_something_removed_stays_for_others(self):
        for is_mesh in (False, True):
            stage = self.stage()
            if is_mesh:
                cube(stage, "/World/Table")
            else:
                Usd.ModelAPI(UsdGeom.Xform.Define(stage, "/World/Table")).SetKind(Kind.Tokens.component)
                cube(stage, "/World/Table/Top")
            wood = material(stage, "/World/Table/Looks/Wood")
            bind(cube(stage, "/World/Chair"), wood)
            after = self.edit(self.saved(stage), {"/World/Table": {"gone": True}})
            self.assertEqual("/World/Table/Looks/Wood", bound(self.stage_after, "/World/Chair"))
            self.assertEqual([], self.said["missed"])
            self.assertEqual([], self.said["problems"])
            self.assertEqual(["/World/Chair"], [entry["path"] for entry in after.scene["objects"] if not entry["hidden"]])

    def test_paint_goes_only_on_what_is_shown(self):
        stage = self.stage()
        Usd.ModelAPI(UsdGeom.Xform.Define(stage, "/World/Char")).SetKind(Kind.Tokens.component)
        bind(cube(stage, "/World/Char/Body"), material(stage, "/World/Looks/Skin"))
        bind(UsdGeom.BasisCurves.Define(stage, "/World/Char/Hair"), material(stage, "/World/Looks/Hair", (0, 0, 0)))
        cube(stage, "/World/Other")
        self.edit(self.saved(stage), {"/World/Char": {"look": {"paint": [0, 0, 1], "cover": 1}}})
        self.assertIn("PixapillarsLooks", bound(self.stage_after, "/World/Char/Body"))
        self.assertEqual("/World/Looks/Hair", bound(self.stage_after, "/World/Char/Hair"))

    def test_paint_is_also_there_for_the_last_rendering(self):
        stage = self.stage()
        thing = cube(stage, "/World/Thing")
        bind(thing, material(stage, "/World/Looks/Fast"))
        bind(thing, material(stage, "/World/Looks/Fine"), materialPurpose=UsdShade.Tokens.full)
        self.edit(self.saved(stage), {"/World/Thing": {"look": {"paint": [0, 0, 1], "cover": 1}}})
        for purpose in (UsdShade.Tokens.allPurpose, UsdShade.Tokens.full, UsdShade.Tokens.preview):
            self.assertIn("PixapillarsLooks", bound(self.stage_after, "/World/Thing", purpose), purpose)
        self.assertEqual([], self.said["missed"])

    def test_other_kinds_of_materials_can_be_painted(self):
        for kind in ("ND_standard_surface_surfaceshader", "ND_unheard_of"):
            stage = self.stage()
            bind(cube(stage, "/World/Thing"), material(stage, "/World/Looks/Net", (0, 1, 0), kind))
            after = self.edit(self.saved(stage), {"/World/Thing": {"look": {"paint": [0, 0, 1], "cover": 1}}})
            self.assertEqual(1, len(self.said["missed"]))
            made = after.scene["materials"][after.scene["models"][after.scene["objects"][0]["model"]]["materials"][0]]
            self.assertNear([0, 0, 1], made["color"]["value"])

    def test_a_lamp_with_something_in_it_goes_dark(self):
        for change in ({"gone": True}, {"hidden": True}):
            stage = self.stage()
            UsdLux.SphereLight.Define(stage, "/World/Lamp").CreateIntensityAttr().Set(30.0)
            stage.GetPrimAtPath("/World/Lamp").GetAttribute("inputs:intensity").Set(40.0, 1)
            cube(stage, "/World/Lamp/Bulb")
            after = self.edit(self.saved(stage), {"/World/Lamp": change})
            self.assertEqual(0, after.scene["lights"][0]["strength"])
            self.assertEqual(1, len(after.scene["objects"]))

    def test_something_in_what_comes_and_goes_can_be_shown(self):
        stage = self.stage()
        around = UsdGeom.Xform.Define(stage, "/World/Around")
        for time, word in ((1, "invisible"), (5, "inherited")):
            around.CreateVisibilityAttr().Set(word, time)
        cube(stage, "/World/Around/Thing")
        after = self.edit(self.saved(stage), {"/World/Around/Thing": {"hidden": False}})
        self.assertFalse(after.object("Thing")["hidden"])

    def test_what_others_added_to_a_saved_layer_stays(self):
        stage = self.stage()
        cube(stage, "/World/Thing")
        path = self.saved(stage)
        new = {"files": {"objects.usda": '#usda 1.0\n(\n    defaultPrim = "Objects"\n)\ndef Xform "Objects"\n{\n    def Cube "Fresh"\n    {\n    }\n}\n'},
               "new": {"objects": "objects.usda"}}
        self.edit(path, {"/World/Thing": {"by": moved(1, 0, 0)}}, **new)
        first = self.said["file"]
        folder = next(name for name in os.listdir(self.temporary.name) if name.endswith(" files"))
        # The same again replaces it.
        self.edit(path, {"/World/Thing": {"by": moved(2, 0, 0)}}, **new)
        self.assertEqual(first, self.said["file"])
        with open(os.path.join(self.temporary.name, folder.replace(" files", " files 2") if not os.path.isdir(os.path.join(self.temporary.name, folder)) else folder, "note.txt"), "w", encoding="utf-8") as file:
            file.write("mine")
        self.stage_after = None
        other = Usd.Stage.Open(first)
        UsdGeom.Cube.Define(other, "/World/HandMade")
        other.Save()
        del other
        self.edit(path, {"/World/Thing": {"by": moved(3, 0, 0)}}, **new)
        self.assertNotEqual(first, self.said["file"])
        with open(first, encoding="utf-8") as file:
            self.assertIn("HandMade", file.read())
        notes = [os.path.join(inner, name) for inner, _, names in os.walk(self.temporary.name) for name in names if name == "note.txt"]
        self.assertEqual(1, len(notes))

    def test_new_errors_are_told_from_those_of_the_file(self):
        stage = self.stage()
        cube(stage, "/World/Broken").GetPrim().CreateRelationship("material:binding").SetTargets(["/World/Nowhere"])
        cube(stage, "/World/Fine")
        self.edit(self.saved(stage), {"/World/Fine": {"by": moved(1, 0, 0)}})
        self.assertEqual([], self.said["problems"])
        self.assertGreater(self.said["old"], 0)

    def test_what_was_wrong_in_a_material_is_not_new_in_a_painted_one(self):
        stage = self.stage()
        red = material(stage, "/World/Looks/Red")
        reader = UsdShade.Shader.Define(stage, "/World/Looks/Red/Reader")
        reader.CreateIdAttr("UsdPrimvarReader_float2")
        reader.CreateInput("varname", Sdf.ValueTypeNames.Token).Set("st")
        bind(cube(stage, "/World/Thing"), red)
        self.edit(self.saved(stage), {"/World/Thing": {"look": {"paint": [0, 0, 1], "cover": 1}}})
        self.assertEqual([], self.said["problems"])
        self.assertGreater(self.said["old"], 0)

    def test_folders_with_brackets_and_links_to_files(self):
        folder = self.path("Pro [2024]")
        os.makedirs(os.path.join(folder, "sub"))
        inner = Usd.Stage.CreateNew(os.path.join(folder, "sub", "x.usda"))
        cube(inner, "/Thing")
        inner.SetDefaultPrim(inner.GetPrimAtPath("/Thing"))
        inner.Save()
        os.mkdir(self.path("store"))
        outer = Usd.Stage.CreateNew(os.path.join(folder, "r.usda"))
        outer.DefinePrim("/World/Thing").GetReferences().AddReference("./sub/x.usda")
        outer.Save()
        del outer, inner
        # As programs do that keep files under a number.
        os.rename(os.path.join(folder, "r.usda"), self.path("store/abc123.usda"))
        os.symlink(self.path("store/abc123.usda"), os.path.join(folder, "r.usda"))
        after = self.edit(os.path.join(folder, "r.usda"), {"/World/Thing": {"by": moved(1, 0, 0)}})
        self.assertPlaced(after, "/World/Thing", moved(1, 0, 0))
        self.assertEqual(["./r.usda"], list(self.stage_after.GetRootLayer().subLayerPaths))
