"""Reads files that OpenUSD writes here, and looks at what the app gets of them."""

import json
import math
import os
import struct
import sys
import tempfile
import unittest

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from pxr import Gf, Kind, Sdf, Usd, UsdGeom, UsdLux, UsdShade, UsdSkel, UsdUtils, Vt  # noqa: E402

from pixusd import lights, meshes, places, reader  # noqa: E402

PIXEL = bytes.fromhex("89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000d49444154789c63f8cfc0f01f0005000201"
                      "5b9a3b0d0000000049454e44ae426082")


class Read:
    """What was written into the folder for the app."""

    def __init__(self, path, folder, **options):
        os.mkdir(folder)
        self.folder = folder
        self.summary = reader.read(path, folder, **options)
        with open(os.path.join(folder, "scene.json"), encoding="utf-8") as file:
            self.scene = json.load(file)
        for model in self.scene["models"]:
            model["surfaces"] = self.surfaces(model)

    def surfaces(self, model):
        """What is in the GLB file of a shape, with triangles that go around as the file has them."""
        with open(os.path.join(self.folder, f"{model['key']}.glb"), "rb") as file:
            content = file.read()
        magic, version, length = struct.unpack_from("<4sII", content)
        assert (magic, version, length) == (b"glTF", 2, len(content))
        size = struct.unpack_from("<I", content, 12)[0]
        document, start = json.loads(content[20:20 + size]), 20 + size + 8

        def values(number):
            accessor = document["accessors"][number]
            width = {"SCALAR": 3, "VEC2": 2, "VEC3": 3}[accessor["type"]]
            count = accessor["count"] * (1 if accessor["type"] == "SCALAR" else width)
            at = start + document["bufferViews"][accessor["bufferView"]]["byteOffset"]
            return np.frombuffer(content, {5126: "<f4", 5125: "<u4"}[accessor["componentType"]], count, at).reshape(-1, width)

        names = {"POSITION": "points", "NORMAL": "normals", "TEXCOORD_0": "places", "COLOR_0": "colors", **{f"TEXCOORD_{number}": f"four{number}" for number in range(2, 6)}}
        result = [{"material": material, "corners": values(part["indices"]), **{names[key]: values(number) for key, number in part["attributes"].items()}}
                  for material, part in zip(model["materials"], document["meshes"][0]["primitives"])]
        for part in (part for part in result if "four2" in part):
            part["home"], part["home_normals"] = (np.concatenate([part[f"four{number}"], part[f"four{number + 1}"]], axis=1)[:, :3] for number in (2, 4))
        return result

    def object(self, name):
        return next(entry for entry in self.scene["objects"] if entry["name"] == name)

    def points(self, entry):
        """All points of an object, where the app shows them."""
        place = np.array(entry["place"]).reshape(4, 4)
        shown = [surface["points"] for surface in self.scene["models"][entry["model"]]["surfaces"]]
        return np.concatenate(shown) * entry["size"] @ place[:3, :3] + place[3, :3]

    def words(self, path=None):
        return [entry["words"] for entry in self.scene["missing"] if path in (None, entry["path"])]


def board(stage, path, points=((0, 0, 0), (2, 0, 0), (2, 1, 0), (0, 1, 0))):
    mesh = UsdGeom.Mesh.Define(stage, path)
    mesh.CreatePointsAttr([Gf.Vec3f(*point) for point in points])
    mesh.CreateFaceVertexCountsAttr([4])
    mesh.CreateFaceVertexIndicesAttr([0, 1, 2, 3])
    mesh.CreateSubdivisionSchemeAttr("none")
    return mesh


def cube(stage, path):
    points, _ = meshes.cube(2.0)
    mesh = UsdGeom.Mesh.Define(stage, path)
    mesh.CreatePointsAttr(Vt.Vec3fArray.FromNumpy(points.points.astype(np.float32)))
    mesh.CreateFaceVertexCountsAttr(points.counts.tolist())
    mesh.CreateFaceVertexIndicesAttr(points.indices.tolist())
    return mesh


class Case(unittest.TestCase):
    """A folder for one test, and how to read what is in it."""

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.count = 0

    def path(self, name):
        return os.path.join(self.temporary.name, name)

    def stage(self, name="test.usda", up="Y", meters=1.0):
        stage = Usd.Stage.CreateNew(self.path(name))
        UsdGeom.SetStageUpAxis(stage, up)
        UsdGeom.SetStageMetersPerUnit(stage, meters)
        root = UsdGeom.Xform.Define(stage, "/World")
        stage.SetDefaultPrim(root.GetPrim())
        return stage

    def read(self, stage, **options):
        stage.Save()
        return self.read_file(stage.GetRootLayer().realPath, **options)

    def read_file(self, path, **options):
        self.count += 1
        return Read(path, self.path(f"out{self.count}"), **options)

    def assertNear(self, one, other, within=1e-4, message=None):
        one, other = np.asarray(one, dtype=float), np.asarray(other, dtype=float)
        self.assertEqual(one.shape, other.shape, message)
        self.assertLess(np.abs(one - other).max(), within, message)


class Files(Case):
    def test_all_kinds_of_files(self):
        for name in ("a.usd", "a.usda", "a.usdc"):
            stage = self.stage(name)
            board(stage, "/World/Board")
            self.assertEqual(self.read(stage).summary["objects"], 1, name)
        self.assertTrue(UsdUtils.CreateNewUsdzPackage(Sdf.AssetPath(self.path("a.usdc")), self.path("a.usdz")))
        self.assertEqual(self.read_file(self.path("a.usdz")).summary["objects"], 1)

    def test_up_and_units(self):
        stage = self.stage(up="Z", meters=0.01)
        mesh = board(stage, "/World/Board", ((0, 0, 0), (200, 0, 0), (200, 0, 100), (0, 0, 100)))
        UsdGeom.XformCommonAPI(mesh).SetTranslate((0, 300, 0))
        read = self.read(stage)
        points = read.points(read.scene["objects"][0])
        # What is 3 m further along Y is 3 m behind here, and what is high stays high.
        self.assertNear(points.min(axis=0), (0, 0, -3))
        self.assertNear(points.max(axis=0), (2, 1, -3))

    def test_places_with_bends(self):
        change = places.to_app("Z", 0.01)
        random = np.random.default_rng(5)
        for number in range(200):
            place = np.eye(4)
            place[:3, :3] = random.normal(size=(3, 3)) * random.uniform(0.1, 9)
            place[3, :3] = random.normal(size=3) * 50
            if number % 5 == 0:
                place[:3, :3] = np.diag(random.uniform(0.5, 2, 3) * (-1, 1, 1))
            whole = place @ change
            bend, size, rigid = places.split(whole)
            self.assertNear(bend * size @ rigid[:3, :3], whole[:3, :3])
            self.assertAlmostEqual(np.linalg.det(rigid[:3, :3]), 1, 5)
            self.assertNear(rigid[:3, :3] @ rigid[:3, :3].T, np.eye(3))

    def test_sharing(self):
        stage = self.stage()
        model = UsdGeom.Xform.Define(stage, "/Prototype")
        cube(stage, "/Prototype/Body")
        model.GetPrim().SetSpecifier(Sdf.SpecifierClass)
        for number, scale in enumerate((1, 1, 2.5)):
            copy = UsdGeom.Xform.Define(stage, f"/World/Copy{number}")
            copy.GetPrim().GetReferences().AddInternalReference("/Prototype")
            copy.GetPrim().SetInstanceable(number < 2)
            UsdGeom.XformCommonAPI(copy).SetTranslate((number * 5, 0, 0))
            UsdGeom.XformCommonAPI(copy).SetRotate((0, 30 * number, 0))
            UsdGeom.XformCommonAPI(copy).SetScale((scale, scale, scale))
        read = self.read(stage)
        self.assertEqual((read.summary["objects"], read.summary["models"]), (3, 1))
        self.assertEqual([round(entry["size"], 3) for entry in read.scene["objects"]], [1, 1, 2.5])
        self.assertEqual(read.scene["objects"][0]["path"], "/World/Copy0")

    def test_mirrored(self):
        stage = self.stage()
        mesh = board(stage, "/World/Board")
        mesh.AddScaleOp().Set((-1, 1, 1))
        read = self.read(stage)
        entry = read.scene["objects"][0]
        surface = read.scene["models"][0]["surfaces"][0]
        points = read.points(entry)
        self.assertNear((points.min(axis=0)[0], points.max(axis=0)[0]), (-2, 0))
        # Its front still looks at us: seen from there, a triangle goes around the other way than a clock.
        corners = surface["corners"]
        for a, b, c in points[corners]:
            self.assertGreater(np.cross(b - a, c - a)[2], 0)
        self.assertNear(surface["normals"] @ np.array(entry["place"]).reshape(4, 4)[:3, :3], [[0, 0, 1]] * len(surface["points"]))

    def test_what_is_one_object(self):
        stage = self.stage()
        for chair in ("Chair", "Table"):
            whole = UsdGeom.Xform.Define(stage, f"/World/Room/{chair}")
            Usd.ModelAPI(whole).SetKind(Kind.Tokens.component)
            for part in ("Leg", "Top"):
                board(stage, f"/World/Room/{chair}/{part}")
        board(stage, "/World/Room/Floor")
        self.assertEqual([entry["name"] for entry in self.read(stage).scene["objects"]], ["Chair", "Table", "Floor"])
        parts = self.read(stage, by_part=True).scene["objects"]
        self.assertEqual([entry["path"] for entry in parts],
                         ["/World/Room/Chair/Leg", "/World/Room/Chair/Top", "/World/Room/Table/Leg", "/World/Room/Table/Top", "/World/Room/Floor"])
        few = self.read(stage, by_part=True, most=3)
        self.assertEqual(few.summary["objects"], 3)
        self.assertTrue(any("more than 3 parts" in words for words in few.words()))

    def test_one_component_is_taken_apart(self):
        stage = self.stage()
        Usd.ModelAPI(stage.GetDefaultPrim()).SetKind(Kind.Tokens.component)
        board(stage, "/World/A")
        board(stage, "/World/B")
        self.assertEqual(self.read(stage).summary["objects"], 2)

    def test_hidden_and_helpers(self):
        stage = self.stage()
        board(stage, "/World/Seen")
        UsdGeom.Imageable(board(stage, "/World/Hidden")).MakeInvisible()
        board(stage, "/World/Guide").CreatePurposeAttr("guide")
        board(stage, "/World/Proxy").CreatePurposeAttr("proxy")
        board(stage, "/World/Off").GetPrim().SetActive(False)
        read = self.read(stage)
        self.assertEqual([(entry["name"], entry["hidden"]) for entry in read.scene["objects"]], [("Seen", False), ("Hidden", True)])

    def test_copies(self):
        stage = self.stage()
        copies = UsdGeom.PointInstancer.Define(stage, "/World/Grass")
        board(stage, "/World/Grass/Kinds/Blade")
        copies.CreatePrototypesRel().SetTargets(["/World/Grass/Kinds/Blade"])
        copies.CreateProtoIndicesAttr([0, 0, 0])
        copies.CreatePositionsAttr([Gf.Vec3f(number * 10, 0, 0) for number in range(3)])
        read = self.read(stage)
        self.assertEqual(read.summary["objects"], 1)
        self.assertNear(read.points(read.scene["objects"][0]).max(axis=0), (22, 1, 0))
        self.assertEqual(read.scene["models"][0]["triangles"], 6)

    def test_shapes_by_name(self):
        stage = self.stage()
        UsdGeom.Cube.Define(stage, "/World/Cube").CreateSizeAttr(4)
        UsdGeom.Sphere.Define(stage, "/World/Sphere").CreateRadiusAttr(3)
        UsdGeom.Cylinder.Define(stage, "/World/Cylinder").CreateHeightAttr(6)
        UsdGeom.Cone.Define(stage, "/World/Cone").CreateAxisAttr("Y")
        UsdGeom.Capsule.Define(stage, "/World/Capsule").CreateHeightAttr(2)
        UsdGeom.Plane.Define(stage, "/World/Plane").CreateAxisAttr("Y")
        read = self.read(stage)
        highest = {"Cube": (2, 2, 2), "Sphere": (3, 3, 3), "Cylinder": (1, 1, 3), "Cone": (1, 1, 1), "Capsule": (0.5, 0.5, 1.5), "Plane": (1, 0, 1)}
        for name, high in highest.items():
            points = read.points(read.object(name))
            self.assertNear(points.max(axis=0), high, 0.01)
            self.assertNear(points.min(axis=0), [-value for value in high], 0.01)
            # The outside is outside.
            surface = read.scene["models"][read.object(name)["model"]]["surfaces"][0]
            model, corners, normals = surface["points"], surface["corners"], surface["normals"]
            a, b, c = (model[corners[:, number]] for number in range(3))
            around = np.cross(b - a, c - a)
            large = np.linalg.norm(around, axis=1) > 1e-6
            self.assertTrue(((around * normals[corners[:, 0]]).sum(axis=1)[large] > 0).all(), name)
            if name != "Plane":
                self.assertTrue(((around * (a + b + c)).sum(axis=1)[large] > 0).all(), name)

    def test_smooth_surfaces(self):
        stage = self.stage()
        cube(stage, "/World/Ball").CreateSubdivisionSchemeAttr("catmullClark")
        sharp = cube(stage, "/World/Sharp")
        sharp.CreateSubdivisionSchemeAttr("catmullClark")
        edges = sorted({tuple(sorted(pair)) for face in np.array(sharp.GetFaceVertexIndicesAttr().Get()).reshape(-1, 4) for pair in zip(face, np.roll(face, -1))})
        sharp.CreateCreaseIndicesAttr([int(end) for edge in edges for end in edge])
        sharp.CreateCreaseLengthsAttr([2] * 12)
        sharp.CreateCreaseSharpnessesAttr([10.0] * 12)
        cube(stage, "/World/Cube").CreateSubdivisionSchemeAttr("none")
        read = self.read(stage)
        self.assertEqual(sum(len(surface["corners"]) for surface in read.scene["models"][read.object("Ball")["model"]]["surfaces"]), 6 * 16 * 2)
        self.assertLess(np.linalg.norm(read.points(read.object("Ball")), axis=1).max(), 1.25)
        self.assertNear(read.points(read.object("Sharp")).max(axis=0), (1, 1, 1))
        self.assertEqual(sum(len(surface["corners"]) for surface in read.scene["models"][read.object("Cube")["model"]]["surfaces"]), 12)

    def test_dividing_as_catmull_and_clark(self):
        # Of a cube with corners at 1, the first step puts the corners at 5/9 and the middles of the edges at 3/4.
        cube_surface, _ = meshes.cube(2.0)
        once, _ = meshes.divide(cube_surface)
        self.assertNear(np.abs(once.points[:8]), np.full((8, 3), 5 / 9))
        self.assertNear(np.sort(np.abs(once.points[8:20]), axis=1), np.tile([0, 0.75, 0.75], (12, 1)))
        self.assertNear(np.sort(np.abs(once.points[20:]), axis=1), np.tile([0, 0, 1], (6, 1)))
        self.assertEqual(len(once.counts), 24)

    def test_damaged(self):
        stage = self.stage()
        board(stage, "/World/Good")
        board(stage, "/World/Outside").GetFaceVertexIndicesAttr().Set([0, 1, 2, 99])
        board(stage, "/World/Short").GetFaceVertexCountsAttr().Set([5])
        board(stage, "/World/Empty").GetPointsAttr().Set([])
        board(stage, "/World/Endless").GetPointsAttr().Set([(math.inf, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0)])
        flat = board(stage, "/World/Nothing")
        flat.AddScaleOp().Set((0, 0, 0))
        read = self.read(stage)
        self.assertEqual([entry["name"] for entry in read.scene["objects"]], ["Good"])
        for name in ("Outside", "Short", "Empty", "Endless", "Nothing"):
            self.assertTrue(read.words(f"/World/{name}"), name)

    def test_unreadable(self):
        with open(self.path("not.usda"), "w", encoding="utf-8") as file:
            file.write("This isn't a scene.")
        for name in ("gone.usda", "not.usda"):
            with self.assertRaises(reader.Unreadable):
                self.read_file(self.path(name))

    def test_what_moves(self):
        stage = self.stage()
        stage.SetStartTimeCode(10)
        stage.SetEndTimeCode(20)
        move = board(stage, "/World/Moving").AddTranslateOp()
        for frame in (1, 10, 20):
            move.Set((frame, 0, 0), frame)
        read = self.read(stage)
        self.assertNear(read.points(read.scene["objects"][0]).min(axis=0), (10, 0, 0))
        self.assertTrue(any("moves in the file" in words for words in read.words("/World/Moving")))
        self.assertEqual(read.scene["frame"], 10)

    def test_bones(self):
        stage = self.stage()
        UsdSkel.Root.Define(stage, "/World/Figure")
        skeleton = UsdSkel.Skeleton.Define(stage, "/World/Figure/Bones")
        skeleton.CreateJointsAttr(["A"])
        skeleton.CreateBindTransformsAttr([Gf.Matrix4d(1)])
        skeleton.CreateRestTransformsAttr([Gf.Matrix4d(1).SetTranslate((0, 7, 0))])
        mesh = board(stage, "/World/Figure/Skin")
        binding = UsdSkel.BindingAPI.Apply(mesh.GetPrim())
        binding.CreateSkeletonRel().SetTargets([skeleton.GetPath()])
        binding.CreateJointIndicesPrimvar(True, 1).Set([0])
        binding.CreateJointWeightsPrimvar(True, 1).Set([1.0])
        read = self.read(stage)
        self.assertNear(read.points(read.scene["objects"][0]).min(axis=0), (0, 7, 0))
        self.assertTrue(any("bones" in words for words in read.words()))

    def test_unshown_is_listed(self):
        stage = self.stage()
        board(stage, "/World/Board")
        UsdGeom.BasisCurves.Define(stage, "/World/Hair")
        UsdGeom.Points.Define(stage, "/World/Dust")
        stage.DefinePrim("/World/Far").GetReferences().AddReference("./gone.usda")
        read = self.read(stage)
        self.assertTrue(read.words("/World/Hair") and read.words("/World/Dust"))
        self.assertTrue(any("gone.usda" in words for words in read.words()))

    def test_unreadable_materials_are_listed(self):
        with open(self.path("look.mtlx"), "w", encoding="utf-8") as file:
            file.write('<materialx version="1.38"/>')
        stage = self.stage()
        board(stage, "/World/Board")
        stage.DefinePrim("/World/Looks").GetReferences().AddReference("./look.mtlx", "/MaterialX")
        self.assertTrue(any("MaterialX" in words for words in self.read(stage).words("/World/Looks")))

    def test_the_file_stays_as_it_is(self):
        stage = self.stage()
        board(stage, "/World/Board")
        stage.Save()
        with open(self.path("test.usda"), "rb") as file:
            before = file.read()
        self.read_file(self.path("test.usda"))
        with open(self.path("test.usda"), "rb") as file:
            self.assertEqual(file.read(), before)


class Looks(Case):
    def material(self, stage, name="Red", **values):
        material = UsdShade.Material.Define(stage, f"/World/Looks/{name}")
        shader = UsdShade.Shader.Define(stage, f"/World/Looks/{name}/Surface")
        shader.CreateIdAttr("UsdPreviewSurface")
        for key, (kind, value) in values.items():
            shader.CreateInput(key, kind).Set(value)
        material.CreateSurfaceOutput().ConnectToSource(shader.ConnectableAPI(), "surface")
        return material, shader

    def texture(self, stage, shader, entry, output, name="Image", **values):
        with open(self.path("pixel.png"), "wb") as file:
            file.write(PIXEL)
        texture = UsdShade.Shader.Define(stage, f"/World/Looks/{name}")
        texture.CreateIdAttr("UsdUVTexture")
        texture.CreateInput("file", Sdf.ValueTypeNames.Asset).Set("./pixel.png")
        for key, (kind, value) in values.items():
            texture.CreateInput(key, kind).Set(value)
        kind = Sdf.ValueTypeNames.Float3 if output == "rgb" else Sdf.ValueTypeNames.Float
        shader.CreateInput(entry, Sdf.ValueTypeNames.Color3f if output == "rgb" else kind).ConnectToSource(texture.CreateOutput(output, kind))
        return texture

    def test_values(self):
        stage = self.stage()
        material, _ = self.material(stage, diffuseColor=(Sdf.ValueTypeNames.Color3f, (0.5, 0.1, 0.2)), roughness=(Sdf.ValueTypeNames.Float, 0.25),
                                    metallic=(Sdf.ValueTypeNames.Float, 1.0), emissiveColor=(Sdf.ValueTypeNames.Color3f, (0, 2, 0)))
        UsdShade.MaterialBindingAPI.Apply(board(stage, "/World/Board").GetPrim()).Bind(material)
        read = self.read(stage)
        found = read.scene["materials"][read.scene["models"][0]["surfaces"][0]["material"]]
        self.assertNear(found["color"]["value"], (0.5, 0.1, 0.2))
        self.assertNear(found["glow"]["value"], (0, 2, 0))
        self.assertEqual((found["roughness"]["value"], found["metal"]["value"], found["path"]), (0.25, 1.0, "/World/Looks/Red"))

    def test_images(self):
        stage = self.stage()
        material, shader = self.material(stage)
        texture = self.texture(stage, shader, "diffuseColor", "rgb", scale=(Sdf.ValueTypeNames.Float4, (1, 0.5, 1, 1)))
        self.texture(stage, shader, "roughness", "g", "Rough", sourceColorSpace=(Sdf.ValueTypeNames.Token, "raw"))
        where = UsdShade.Shader.Define(stage, "/World/Looks/Where")
        where.CreateIdAttr("UsdPrimvarReader_float2")
        where.CreateInput("varname", Sdf.ValueTypeNames.String).Set("second")
        moved = UsdShade.Shader.Define(stage, "/World/Looks/Moved")
        moved.CreateIdAttr("UsdTransform2d")
        moved.CreateInput("scale", Sdf.ValueTypeNames.Float2).Set((3, 4))
        moved.CreateInput("in", Sdf.ValueTypeNames.Float2).ConnectToSource(where.CreateOutput("result", Sdf.ValueTypeNames.Float2))
        texture.CreateInput("st", Sdf.ValueTypeNames.Float2).ConnectToSource(moved.CreateOutput("result", Sdf.ValueTypeNames.Float2))
        mesh = board(stage, "/World/Board")
        api = UsdGeom.PrimvarsAPI(mesh)
        api.CreatePrimvar("st", Sdf.ValueTypeNames.TexCoord2fArray, "vertex").Set([(9, 9)] * 4)
        api.CreatePrimvar("second", Sdf.ValueTypeNames.TexCoord2fArray, "faceVarying").Set([(0, 0), (1, 0), (1, 1), (0, 1)])
        UsdShade.MaterialBindingAPI.Apply(mesh.GetPrim()).Bind(material)
        read = self.read(stage)
        found = read.scene["materials"][0]
        self.assertEqual((found["color"]["channel"], found["roughness"]["channel"], found["roughness"]["space"]), ("rgb", "g", "raw"))
        self.assertEqual(found["color"]["scale"], [1, 0.5, 1, 1])
        self.assertEqual(found["color"]["moved"], [3, 4, 0, 0, 0])
        self.assertEqual(found["color"]["image"], found["roughness"]["image"])
        with open(os.path.join(read.folder, found["color"]["image"]), "rb") as file:
            self.assertEqual(file.read(), PIXEL)
        surface = read.scene["models"][0]["surfaces"][0]
        at = {tuple(point[:2]): tuple(place) for point, place in zip(surface["points"].round(3).tolist(), surface["places"].tolist())}
        # The app counts images from the top.
        self.assertEqual(at[(0, 0)], (0, 1))
        self.assertEqual(at[(2, 1)], (1, 0))

    def test_images_in_packages(self):
        stage = self.stage("packed.usda")
        material, shader = self.material(stage)
        self.texture(stage, shader, "diffuseColor", "rgb")
        UsdShade.MaterialBindingAPI.Apply(board(stage, "/World/Board").GetPrim()).Bind(material)
        stage.Save()
        self.assertTrue(UsdUtils.CreateNewUsdzPackage(Sdf.AssetPath(self.path("packed.usda")), self.path("packed.usdz")))
        read = self.read_file(self.path("packed.usdz"))
        with open(os.path.join(read.folder, read.scene["materials"][0]["color"]["image"]), "rb") as file:
            self.assertEqual(file.read(), PIXEL)

    def test_faces_with_other_materials(self):
        stage = self.stage()
        mesh = cube(stage, "/World/Cube")
        mesh.CreateSubdivisionSchemeAttr("none")
        first, second = self.material(stage, "First")[0], self.material(stage, "Second")[0]
        UsdShade.MaterialBindingAPI.Apply(mesh.GetPrim()).Bind(first)
        subset = UsdGeom.Subset.CreateGeomSubset(mesh, "Lid", "face", [0, 1], "materialBind")
        UsdShade.MaterialBindingAPI.Apply(subset.GetPrim()).Bind(second)
        read = self.read(stage)
        shown = {read.scene["materials"][surface["material"]]["name"]: len(surface["corners"]) for surface in read.scene["models"][0]["surfaces"]}
        self.assertEqual(shown, {"First": 8, "Second": 4})
        self.assertEqual(sorted(read.scene["objects"][0]["parts"]), ["/World/Cube", "/World/Cube/Lid"])

    def test_colors_of_points(self):
        stage = self.stage()
        mesh = board(stage, "/World/Many")
        mesh.CreateDisplayColorPrimvar("vertex").Set([(1, 0, 0), (0, 1, 0), (0, 0, 1), (1, 1, 1)])
        board(stage, "/World/One").CreateDisplayColorPrimvar("constant").Set([(0.25, 0.5, 0.75)])
        read = self.read(stage)
        many = read.scene["models"][read.object("Many")["model"]]["surfaces"][0]
        self.assertEqual(read.scene["materials"][many["material"]]["color"], {"points": True})
        self.assertEqual(sorted(many["colors"].tolist()), [[0, 0, 1], [0, 1, 0], [1, 0, 0], [1, 1, 1]])
        one = read.scene["models"][read.object("One")["model"]]["surfaces"][0]
        self.assertNear(read.scene["materials"][one["material"]]["color"]["value"], (0.25, 0.5, 0.75))

    def test_unknown_surfaces(self):
        stage = self.stage()
        material = UsdShade.Material.Define(stage, "/World/Looks/Own")
        shader = UsdShade.Shader.Define(stage, "/World/Looks/Own/Surface")
        shader.CreateIdAttr("SomeOtherSurface")
        material.CreateSurfaceOutput().ConnectToSource(shader.ConnectableAPI(), "surface")
        UsdShade.MaterialBindingAPI.Apply(board(stage, "/World/Board").GetPrim()).Bind(material)
        self.assertTrue(any("SomeOtherSurface" in words for words in self.read(stage).words("/World/Looks/Own")))


class Lights(Case):
    def strength(self, read, name):
        return next(light["strength"] for light in read.scene["lights"] if light["name"] == name)

    def test_strengths(self):
        """A white surface that faces a light at a distance of one meter gives back what falls on it, divided by pi."""
        stage = self.stage(meters=0.01)
        sun = UsdLux.DistantLight.Define(stage, "/World/Sun")
        sun.CreateIntensityAttr(50000)
        sun.CreateAngleAttr(0.53)
        ball = UsdLux.SphereLight.Define(stage, "/World/Ball")
        ball.CreateIntensityAttr(100)
        ball.CreateRadiusAttr(10)
        ball.CreateExposureAttr(1)
        even = UsdLux.SphereLight.Define(stage, "/World/Even")
        even.CreateIntensityAttr(4 * math.pi * 5 * 100 * 100)
        even.CreateNormalizeAttr(True)
        window = UsdLux.RectLight.Define(stage, "/World/Window")
        window.CreateIntensityAttr(20)
        window.CreateWidthAttr(100)
        window.CreateHeightAttr(50)
        window.AddScaleOp().Set((2, 1, 1))
        read = self.read(stage)
        self.assertNear(self.strength(read, "Sun"), 50000 * math.sin(math.radians(0.265)) ** 2)
        self.assertNear(self.strength(read, "Ball"), 200 * 0.1 ** 2)
        self.assertNear(self.strength(read, "Even"), 5)
        self.assertNear(self.strength(read, "Window"), 20 * 2 * 0.5 / math.pi)
        self.assertNear(next(light["sides"] for light in read.scene["lights"] if light["name"] == "Window"), (2, 0.5))

    def test_what_lights_have(self):
        stage = self.stage(up="Z")
        spot = UsdLux.SphereLight.Define(stage, "/World/Spot")
        spot.CreateColorAttr((2, 1, 0))
        spot.CreateIntensityAttr(1)
        spot.CreateNormalizeAttr(True)
        shaping = UsdLux.ShapingAPI.Apply(spot.GetPrim())
        shaping.CreateShapingConeAngleAttr(20)
        shaping.CreateShapingConeSoftnessAttr(0.5)
        UsdLux.ShadowAPI.Apply(spot.GetPrim()).CreateShadowEnableAttr(False)
        read = self.read(stage)
        light = read.scene["lights"][0]
        self.assertEqual((light["cone"], light["edge"], light["shadow"], light["color"]), (40, 0.5, False, [1, 0.5, 0]))
        self.assertNear(light["strength"], 2 / (4 * math.pi))
        # Lights shine along their own -Z, which is down in this file.
        self.assertNear(np.array(light["place"]).reshape(4, 4)[2, :3], (0, 1, 0))

    def test_what_they_fall_on(self):
        stage = self.stage()
        board(stage, "/World/Lit")
        board(stage, "/World/Dark")
        light = UsdLux.SphereLight.Define(stage, "/World/Lamp")
        UsdLux.SphereLight.Define(stage, "/World/All")
        linked = UsdLux.LightAPI(light.GetPrim()).GetLightLinkCollectionAPI()
        linked.CreateIncludeRootAttr(False)
        linked.CreateIncludesRel().SetTargets(["/World/Lit"])
        read = self.read(stage)
        self.assertEqual({light["name"]: light["only"] for light in read.scene["lights"]}, {"Lamp": ["/World/Lit"], "All": None})

    def test_all_around(self):
        with open(self.path("sky.png"), "wb") as file:
            file.write(PIXEL)
        stage = self.stage()
        dome = UsdLux.DomeLight.Define(stage, "/World/Sky")
        dome.CreateTextureFileAttr("./sky.png")
        dome.CreateIntensityAttr(0.5)
        dome.CreateExposureAttr(2)
        light = self.read(stage).scene["lights"][0]
        self.assertEqual((light["kind"], light["strength"], light["image"]), ("dome", 2, "image-1.png"))

    def test_kinds_that_cannot_be_shown(self):
        stage = self.stage()
        stage.DefinePrim("/World/Portal", "PortalLight")
        read = self.read(stage)
        self.assertEqual(read.summary["lights"], 0)
        self.assertTrue(read.words("/World/Portal"))


class Cameras(Case):
    def test_lenses(self):
        stage = self.stage(up="Z", meters=0.01)
        camera = UsdGeom.Camera.Define(stage, "/World/Camera")
        camera.CreateFocalLengthAttr(35)
        camera.CreateHorizontalApertureAttr(24)
        camera.CreateVerticalApertureAttr(12)
        camera.CreateFocusDistanceAttr(500)
        camera.AddTranslateOp().Set((0, 0, 200))
        flat = UsdGeom.Camera.Define(stage, "/World/Flat")
        flat.CreateProjectionAttr("orthographic")
        read = self.read(stage)
        self.assertEqual(read.summary["cameras"], 1)
        found = read.scene["cameras"][0]
        self.assertEqual((found["lens"], found["aspect"], round(found["focus"], 6)), (70, 2, 5))
        self.assertNear(np.array(found["place"]).reshape(4, 4)[3, :3], (0, 2, 0))
        self.assertTrue(read.words("/World/Flat"))


class Helpers(unittest.TestCase):
    def test_measures_scale_with_lights(self):
        stage = Usd.Stage.CreateInMemory()
        tube = UsdLux.CylinderLight.Define(stage, "/Tube")
        tube.CreateLengthAttr(2)
        tube.CreateRadiusAttr(0.1)
        size, sides = lights.area(tube.GetPrim(), "tube", np.array([2.0, 1.0, 1.0]), Usd.TimeCode.Default())
        self.assertAlmostEqual(size, 2 * math.pi * 0.1 * 4, 5)
        self.assertEqual([round(side, 5) for side in sides["sides"]], [4, 0.2])


if __name__ == "__main__":
    unittest.main()
