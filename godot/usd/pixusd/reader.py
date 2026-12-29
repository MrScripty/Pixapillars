"""Reads a file and writes what the app needs of it into a folder: a description, a GLB file for each shape, and images."""

import hashlib
import itertools
import json
import os
import re

import numpy as np
from pxr import Kind, Sdf, Usd, UsdGeom, UsdLux, UsdShade, UsdUtils

from . import VERSION, cameras, glb, lights, mtlx_files, networks, places
from .geometry import Geometry, bound_box, is_solid, pose
from .materials import Materials, Textures
from .missing import Missing

INSIDE = Usd.TraverseInstanceProxies(Usd.PrimDefaultPredicate)
MOST_TRIANGLES = 12_000_000
MOST_PRIMS = 2_000_000
UNSHOWN = {
    "BasisCurves": "Curves, such as hair, can't be shown", "NurbsCurves": "Curves can't be shown", "HermiteCurves": "Curves can't be shown",
    "Points": "Points can't be shown", "NurbsPatch": "NURBS surfaces can't be shown", "TetMesh": "Solids made of tetrahedra can't be shown",
    "Volume": "Volumes, such as smoke, can't be shown", "ParticleField": "Splats can't be shown", "ParticleField3DGaussianSplat": "Splats can't be shown", "GenerativeProcedural": "What is made by a program can't be shown", "SpatialAudio": "Sound isn't played",
    "MeshLight": "Shining surfaces don't light others here", "PortalLight": "Light portals can't be shown", "GeometryLight": "Shining surfaces don't light others here",
}


class Unreadable(ValueError):
    """The file can't be used."""


def open_stage(path):
    if not os.path.isfile(path):
        raise Unreadable("The file isn't there.")
    try:
        stage = Usd.Stage.Open(path, Usd.Stage.LoadAll)
    except Exception as error:
        raise Unreadable(f"OpenUSD can't read this file. {first_line(error)}") from error
    if not stage:
        raise Unreadable("OpenUSD can't read this file.")
    return stage


def first_line(error):
    lines = [re.sub(r"^Error in '.*' at line \d+ in file \S+\s*:\s*", "", line.strip()).strip("' ") for line in str(error).splitlines()]
    lines = [line for line in lines if line]
    return lines[0][:300] if lines else ""


def time_of(stage):
    return Usd.TimeCode(stage.GetStartTimeCode()) if stage.HasAuthoredTimeCodeRange() else Usd.TimeCode.EarliestTime()


class Branch:
    """A prim that has something to show, at it or under it."""

    def __init__(self, prim):
        self.prim = prim
        self.inner = []
        self.is_solid = is_solid(prim) or prim.IsA(UsdGeom.PointInstancer)
        self.count = 0


def tree(prim):
    purpose = UsdGeom.Imageable(prim).GetPurposeAttr().Get() if prim.IsA(UsdGeom.Imageable) else None
    if purpose in (UsdGeom.Tokens.proxy, UsdGeom.Tokens.guide):
        return None
    branch = Branch(prim)
    if not branch.is_solid or not prim.IsA(UsdGeom.PointInstancer):
        for child in prim.GetFilteredChildren(INSIDE):
            grown = tree(child)
            if grown:
                branch.inner.append(grown)
    branch.count = int(branch.is_solid) + sum(inner.count for inner in branch.inner)
    return branch if branch.count else None


def is_whole(branch, by_part):
    """Whether a prim is one object, so that what is in it isn't taken apart."""
    if branch.is_solid or not branch.inner:
        return True
    return not by_part and (branch.prim.IsInstance() or Kind.Registry.IsA(Usd.ModelAPI(branch.prim).GetKind(), Kind.Tokens.component))


def cut(stage, by_part, most):
    """The prims that become objects. Where there would be too many, several stay together."""
    root = tree(stage.GetPseudoRoot())
    if root is None:
        return [], False
    front, done, short = list(root.inner), [], False
    while front:
        front.sort(key=lambda branch: branch.count)
        branch = front.pop()
        if is_whole(branch, by_part):
            done.append(branch)
        elif len(front) + len(done) + len(branch.inner) > most:
            done.append(branch)
            short = True
        else:
            front.extend(branch.inner)
    wanted = {str(branch.prim.GetPath()) for branch in done}
    order = {path: number for number, path in enumerate(str(prim.GetPath()) for prim in Usd.PrimRange(stage.GetPseudoRoot(), INSIDE)) if path in wanted}
    return sorted((branch.prim for branch in done), key=lambda prim: order[str(prim.GetPath())]), short


def read(path, folder, by_part=False, most=480, say=lambda done, total, words: None, kinds=None):
    stage = open_stage(path)
    if sum(1 for _ in itertools.islice(Usd.PrimRange(stage.GetPseudoRoot(), INSIDE), MOST_PRIMS + 1)) > MOST_PRIMS:
        raise Unreadable("This file is made of too many parts.")
    missing, time = Missing(), time_of(stage)
    layer = stage.GetRootLayer()
    meters = UsdGeom.GetStageMetersPerUnit(stage)
    if not 1e-9 < meters < 1e9:
        meters = 0.01
    change = places.to_app(UsdGeom.GetStageUpAxis(stage), meters)
    # What follows is only for looking and is never saved.
    stage.SetEditTarget(stage.GetSessionLayer())
    if kinds:
        mtlx_files.bring_in(stage, folder)
    for bones in pose(stage, time):
        missing.add(bones, "What bones move is shown in one pose", "moving")

    say(0, 1, "Looking through the file")
    chosen, is_short = cut(stage, by_part, most)
    if not by_part and len(chosen) == 1:
        chosen, is_short = cut(stage, True, most)
    if is_short:
        missing.add("/", f"It has more than {most} parts, so some of them are one object here", "approximated")

    textures = Textures(folder, missing)
    materials = Materials(textures, missing, time, networks.Kinds(kinds) if kinds else None, change)
    geometry = Geometry(stage, time, materials, missing)
    geometry.steps = _steps(chosen, time)
    models, objects, known, triangles = [], [], {}, 0
    for number, prim in enumerate(chosen):
        name = str(prim.GetPath())
        say(number, len(chosen), prim.GetName())
        home = geometry.world(prim)
        bend, size, rigid = places.split(home @ change)
        is_flat = size == 0 or abs(np.linalg.det(home[:3, :3])) < 1e-30
        if is_flat:
            missing.add(name, "It has no size", "gone")
            continue
        bent = np.eye(4)
        bent[:3, :3] = bend
        parts = [part.moved(bent) for part in geometry.parts(prim)]
        parts = [part for part in parts if len(part.corners)]
        if not parts:
            continue
        triangles += sum(len(part.corners) for part in parts)
        if triangles > MOST_TRIANGLES:
            missing.add(name, "This file has too many triangles. This and what follows isn't shown", "gone")
            break
        model = _model(parts, models, known, materials, folder, name)
        shown = UsdGeom.Imageable(prim)
        entry = {
            "path": name,
            "name": prim.GetDisplayName() or prim.GetName(),
            "model": model,
            "place": rigid.reshape(-1).tolist(),
            "size": size,
            "hidden": bool(shown) and shown.ComputeVisibility(time) == UsdGeom.Tokens.invisible,
            "parts": [part.path for part in parts][:400],
        }
        if prim.IsInstanceProxy():
            entry["instance"] = True
        objects.append(entry)

    shining, seeing = _others(stage, geometry, objects, change, meters, time, textures, missing)
    for prim in _missing_files(stage):
        missing.add(*prim, "gone")
    say(1, 1, "Done")
    result = {
        "version": VERSION,
        "file": os.path.basename(path),
        "up": str(UsdGeom.GetStageUpAxis(stage)),
        "meters": meters,
        "frame": None if time.IsEarliestTime() else time.GetValue(),
        "comment": layer.comment[:500],
        "models": models,
        "materials": materials.list,
        "objects": objects,
        "lights": shining,
        "cameras": seeing,
        "missing": missing.list,
    }
    with open(os.path.join(folder, "scene.json"), "x", encoding="utf-8") as to:
        json.dump(result, to, allow_nan=False)
    return {"objects": len(objects), "models": len(models), "lights": len(shining), "cameras": len(seeing), "missing": len(missing.list)}


def _model(parts, models, known, materials, folder, name):
    """Writes the surfaces of an object, unless another one has the very same. Those of one material become one."""
    joined = {}
    for part in parts:
        joined.setdefault((part.material, frozenset(part.extra)), []).append(part)
    ready, digest = [], hashlib.sha256()
    for (material, _), same in joined.items():
        starts = np.cumsum([0, *[len(part.points) for part in same[:-1]]])
        lists = {
            "points": np.concatenate([part.points for part in same]).astype("<f4"),
            "normals": np.concatenate([part.normals for part in same]).astype("<f4"),
            "corners": np.concatenate([part.corners + start for part, start in zip(same, starts)]).astype("<u4"),
        }
        for extra in same[0].extra:
            lists[extra] = np.concatenate([part.extra[extra] for part in same]).astype("<f4")
        if "places" in lists:
            # Images begin at the top there.
            lists["places"][:, 1] = 1 - lists["places"][:, 1]
        digest.update(materials.list[material]["id"].encode())
        for key in sorted(lists):
            digest.update(key.encode())
            digest.update(lists[key].tobytes() if key == "corners" else (np.round(lists[key], 5) + 0.0).tobytes())
        ready.append((material, lists))
    key = digest.hexdigest()[:32]
    if key not in known:
        low, high = bound_box(parts)
        known[key] = len(models)
        glb.write(os.path.join(folder, f"{key}.glb"), name.rsplit("/", 1)[-1], ready, materials.list)
        models.append({
            "name": name.rsplit("/", 1)[-1],
            "key": key,
            "low": low.tolist(),
            "high": high.tolist(),
            "points": sum(len(lists["points"]) for _, lists in ready),
            "triangles": sum(len(lists["corners"]) for _, lists in ready),
            "materials": [material for material, _ in ready],
        })
    return known[key]


def _steps(chosen, time):
    """How often smooth surfaces can be divided without making too much of them. Each time makes four times as many faces."""
    corners = 0
    for prim in chosen:
        for inner in Usd.PrimRange(prim, INSIDE):
            if inner.IsA(UsdGeom.Mesh) and UsdGeom.Mesh(inner).GetSubdivisionSchemeAttr().Get(time) == UsdGeom.Tokens.catmullClark:
                corners += len(UsdGeom.Mesh(inner).GetFaceVertexIndicesAttr().Get(time) or ())
    return 2 if corners < 250_000 else 1 if corners < 1_500_000 else 0


def _others(stage, geometry, objects, change, meters, time, textures, missing):
    shining, seeing, paths = [], [], [entry["path"] for entry in objects]
    changes = lambda prim, words: any(attribute.ValueMightBeTimeVarying() for attribute in prim.GetAuthoredAttributes() if attribute.GetName().startswith(words))
    for prim in Usd.PrimRange(stage.GetPseudoRoot(), INSIDE):
        path, kind = str(prim.GetPath()), str(prim.GetTypeName())
        if kind in UNSHOWN:
            missing.add(path, UNSHOWN[kind])
        if lights.is_light(prim):
            light = lights.read(prim, geometry.world(prim), change, meters, time, textures, missing)
            if light:
                light["hidden"] = UsdGeom.Imageable(prim).ComputeVisibility(time) == UsdGeom.Tokens.invisible
                light["only"] = lights.link(prim, paths, stage)
                shining.append(light)
        elif prim.IsA(UsdGeom.Camera):
            camera = cameras.read(prim, geometry.world(prim), change, meters, time, missing)
            if camera:
                seeing.append(camera)
        if prim.HasVariantSets() and not prim.IsInstanceProxy():
            for name in prim.GetVariantSets().GetNames():
                chosen = prim.GetVariantSets().GetVariantSelection(name)
                others = len(prim.GetVariantSets().GetVariantSet(name).GetVariantNames())
                if others > 1:
                    missing.add(path, f"Of its {others} versions in “{name}” only “{chosen}” is shown" if chosen else f"None of its versions in “{name}” is chosen", "choice")
        if any(schema.startswith("Physics") for schema in prim.GetAppliedSchemas()) or kind.startswith("Physics"):
            missing.add(path, "How it moves by itself (physics) isn't shown", "moving")
        if kind == "SkelRoot" and prim.IsInstanceProxy():
            missing.add(path, "What bones move in copies is shown unbent", "moving")
        if changes(prim, "visibility"):
            missing.add(path, "It appears and disappears in the file and is shown as it is at the start", "moving")
        if changes(prim, "primvars:displayColor") or (lights.is_light(prim) and changes(prim, "inputs:")):
            missing.add(path, "Its light or color changes in the file and is shown in one state", "moving")
        if prim.IsA(UsdGeom.Camera) and changes(prim, ("focal", "focus", "fStop", "horizontal", "vertical")):
            missing.add(path, "Its lens changes in the file and is shown in one state", "moving")
        if prim.IsA(UsdGeom.Xformable) and UsdGeom.Xformable(prim).TransformMightBeTimeVarying():
            missing.add(path, "It moves in the file and stands still here", "moving")
        elif prim.IsA(UsdGeom.PointBased) and UsdGeom.PointBased(prim).GetPointsAttr().ValueMightBeTimeVarying():
            missing.add(path, "It changes its shape in the file and is shown in one", "moving")
    return shining, seeing


def _missing_files(stage):
    """Files that the stage is made of and that aren't there or can't be read."""
    result = {}
    for error in stage.GetCompositionErrors():
        found = re.search(r"asset @([^@]*)@", str(error))
        asset, path = found[1] if found else "", str(error.rootSite.path or "/")
        if not asset:
            result[(path, f"It isn't put together as it should be: {first_line(error)}")] = None
        elif asset.lower().endswith(".mtlx"):
            result[(path, "Its materials are in a MaterialX file, which can't be read here")] = None
        else:
            result[(path, f"The file {os.path.basename(asset)} can't be read")] = None
    _, _, gone = UsdUtils.ComputeAllDependencies(Sdf.AssetPath(stage.GetRootLayer().identifier))
    for asset in sorted({str(asset) for asset in gone}):
        if os.path.splitext(asset)[1].lower().startswith(".usd") and not any(os.path.basename(asset) in words for _, words in result):
            result[("/", f"The file {os.path.basename(asset)} isn't there")] = None
    return list(result)
