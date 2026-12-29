"""Writes what was changed in the app as a layer that lies on top of a file. The file itself is only read.

What isn't mentioned in the layer stays as the file has it, also what the app can't show.
"""

import hashlib
import json
import os
import re
import shutil
import tempfile
import time
import uuid

import numpy as np
from pxr import Ar, Gf, Kind, Sdf, Usd, UsdGeom, UsdLux, UsdSkel, UsdValidation

from . import ENDING, VERSION, cameras, lights, looks, mtlx_files, networks, places
from .reader import INSIDE, Unreadable, first_line, open_stage, time_of
from .sharing import Sharing

MARK = "pixapillars"
OP = "pixapillars"
MOST_NAMES = 1000
LONG_AGO = 3600
# What a stage says of itself is only read from its uppermost layer, so it is said there again.
OF_STAGE = ("defaultPrim", "upAxis", "metersPerUnit", "kilogramsPerUnit", "timeCodesPerSecond", "framesPerSecond", "startTimeCode", "endTimeCode",
            "autoPlay", "playbackMode", "renderSettingsPrimPath", "colorConfiguration", "colorManagementSystem", "expressionVariables")
CLOSE = 1e-6


class Missed:
    """What couldn't be written, for the user."""

    def __init__(self):
        self.list = []

    def add(self, path, words):
        entry = {"path": str(path), "words": words}
        if entry not in self.list:
            self.list.append(entry)


def write(description, say=lambda done, total, words: None, kinds=None):
    """Writes the layer that a description in JSON asks for."""
    with open(description, encoding="utf-8") as file:
        edits = json.load(file)
    if edits.get("version") != VERSION:
        raise Unreadable("This was written by another version of the app.")
    before = open_stage(edits["source"])
    with tempfile.TemporaryDirectory(prefix="pixapillars-") as own:
        # Materials that are in files of MaterialX are found by that. The layer only says where the file is that refers to them.
        mtlx_files.bring_in(before, own)
        return _written(edits, before, os.path.dirname(os.path.abspath(description)), say, kinds)


def _written(edits, before, own, say, kinds):
    problem = None
    for folder in edits["folders"]:
        try:
            os.makedirs(folder, exist_ok=True)
            return _Writer(edits, before, os.path.abspath(folder), own, say, kinds).write()
        except (PermissionError, FileExistsError, NotADirectoryError) as error:
            problem = error
        except OSError as error:
            # A disk that can only be read.
            if error.errno != 30:
                raise
            problem = error
    raise Unreadable(f"The changes can't be written. {problem}")


def _sum(layer):
    """What tells whether a layer is still as it was made. The sum itself isn't part of that."""
    copy = Sdf.Layer.CreateAnonymous(".usda")
    copy.TransferContent(layer)
    data = dict(copy.customLayerData)
    data[MARK] = {key: value for key, value in dict(data.get(MARK) or {}).items() if key != "sum"}
    copy.customLayerData = data
    return hashlib.sha256(copy.ExportToString().encode()).hexdigest()


def _sums(folder):
    result = {}
    for inner, _, names in os.walk(folder):
        for name in names:
            path = os.path.join(inner, name)
            if name != f".{MARK}" and os.path.isfile(path) and not os.path.islink(path):
                with open(path, "rb") as file:
                    result[os.path.relpath(path, folder)] = hashlib.file_digest(file, "sha256").hexdigest()
    return result


class _Writer:
    def __init__(self, edits, before, folder, own, say, kinds=None):
        self.kinds = networks.Kinds(kinds) if kinds else None
        self.edits = edits
        self.before = before
        self.folder = folder
        self.own = own
        self.say = say
        self.time = time_of(before)
        self.missed = Missed()
        self.spaces = UsdGeom.XformCache(self.time)
        meters = UsdGeom.GetStageMetersPerUnit(before)
        self.meters = meters if 1e-9 < meters < 1e9 else 0.01
        self.change = places.to_app(UsdGeom.GetStageUpAxis(before), self.meters)
        self.back = np.linalg.inv(self.change)

    def write(self):
        if not os.access(self.folder, os.W_OK | os.X_OK):
            raise PermissionError(f"Nothing can be written into {self.folder}.")
        target, files = self._names()
        # Beside its later place, so that everything it refers to by a relative path is found from the start.
        self._sweep()
        self.path = os.path.join(self.folder, f".{MARK}-{uuid.uuid4().hex}.usda")
        copied, is_saved = None, False
        try:
            if self.edits.get("files"):
                copied = os.path.join(self.folder, files)
                shutil.copytree(os.path.join(self.own, self.edits["files"]), copied)
                made = _sums(copied)
                with open(os.path.join(copied, f".{MARK}"), "w", encoding="utf-8") as mark:
                    json.dump({"about": "Pixapillars replaces these files when the changes are saved again.", "scene": self.edits["scene"], "files": made}, mark)
            self.files = files
            self._begin(files if copied else "")
            self._change()
            self.layer.customLayerData = {**self.layer.customLayerData, MARK: {**self.layer.customLayerData[MARK], "sum": _sum(self.layer)}}
            self.layer.Save()
            result = self._check()
            old = self._files_of(target)
            is_saved = True
            with ENDING:
                os.replace(self.path, target)
        except BaseException:
            # It can be stopped right after the layer got its name. Then it is whole and needs what it refers to.
            if copied and (not is_saved or os.path.exists(self.path)):
                shutil.rmtree(copied, ignore_errors=True)
            raise
        finally:
            if os.path.exists(self.path):
                os.remove(self.path)
        self._remove(old, files, target)
        return {"file": target, "missed": self.missed.list, **result}

    # Files

    def _names(self):
        """The first name that is free, or that has just what this scene wrote there before. What others added to that stays."""
        stem = os.path.splitext(os.path.basename(self.edits["source"]))[0]
        for number in range(1, MOST_NAMES):
            name = f"{stem} edits" + (f" {number}" if number > 1 else "")
            target = os.path.join(self.folder, f"{name}.usda")
            if not os.path.lexists(target) or self._is_ours(target):
                break
        else:
            raise Unreadable("There are too many files with these names.")
        for number in range(1, MOST_NAMES):
            files = f"{name} files" + (f" {number}" if number > 1 else "")
            if not os.path.lexists(os.path.join(self.folder, files)):
                return target, files
        raise Unreadable("There are too many folders with these names.")

    def _is_ours(self, path):
        mark = self._mark_of(path)
        if mark.get("scene") != self.edits["scene"] or os.path.islink(path):
            return False
        try:
            return mark.get("sum") == _sum(Sdf.Layer.OpenAsAnonymous(path))
        except Exception:
            return False

    @staticmethod
    def _mark_of(path):
        """What the app wrote about a layer of its own. Files of others have nothing there."""
        try:
            layer = Sdf.Layer.OpenAsAnonymous(path, metadataOnly=True)
        except Exception:
            return {}
        mark = layer.customLayerData.get(MARK) if layer else None
        return mark if isinstance(mark, dict) else {}

    def _files_of(self, target):
        return str(self._mark_of(target).get("files", "")) if os.path.exists(target) else ""

    def _sweep(self):
        """Removes layers that weren't finished because the app was gone in the middle. Those of now are left alone."""
        for name in os.listdir(self.folder):
            path = os.path.join(self.folder, name)
            if name.startswith(f".{MARK}-") and name.endswith(".usda") and os.path.isfile(path) and not os.path.islink(path) and time.time() - os.path.getmtime(path) > LONG_AGO:
                os.remove(path)

    def _remove(self, old, now, target):
        """Removes the objects of the layer that was just replaced, but only folders that the app made for this scene and that no other file here uses."""
        for name in os.listdir(self.folder):
            path = os.path.join(self.folder, name)
            note = os.path.join(path, f".{MARK}")
            if name == now or os.path.islink(path) or not os.path.isfile(note):
                continue
            try:
                with open(note, encoding="utf-8") as file:
                    mark = json.load(file)
                if (mark["scene"] != self.edits["scene"] and name != old) or self._is_used(name, target):
                    continue
                now_there = _sums(path)
                for made, content in mark["files"].items():
                    # Only what is still as it was made. Others may have put something there.
                    if now_there.get(made) == content:
                        os.remove(os.path.join(path, made))
                os.remove(note)
                for inner, _, _ in os.walk(path, topdown=False):
                    if not os.listdir(inner):
                        os.rmdir(inner)
            except (OSError, ValueError, KeyError, AttributeError, TypeError):
                # Something else than the app wrote it, or it is in use. It stays.
                continue

    def _is_used(self, folder, target):
        """Whether another layer here refers to something in a folder. Someone could have made a copy of one of ours."""
        for name in os.listdir(self.folder):
            path = os.path.join(self.folder, name)
            if path == target or not name.lower().endswith((".usd", ".usda", ".usdc")) or not os.path.isfile(path):
                continue
            try:
                layer = Sdf.Layer.OpenAsAnonymous(path)
                if any(folder in str(used).replace("\\", "/").split("/") for used in layer.GetCompositionAssetDependencies()) or folder in layer.ExportToString():
                    return True
            except Exception:
                # What can't be read could use it.
                return True
        return False

    def near(self, path):
        """A path as it is written in the layer: from its folder on when it is in there, and else the whole."""
        outer, inner = path, ""
        if Ar.IsPackageRelativePath(outer):
            outer, inner = Ar.SplitPackageRelativePathOuter(outer)
        if "://" in outer or not os.path.isabs(outer):
            return path
        # A folder can have several paths by links. The name of the file is left as it is.
        real = os.path.join(os.path.realpath(os.path.dirname(outer)), os.path.basename(outer))
        ways = (os.path.relpath(outer, self.folder), os.path.relpath(real, os.path.realpath(self.folder)))
        near = next((f"./{way}" for way in ways if way != ".." and not way.startswith(f"..{os.sep}")), outer)
        return Ar.JoinPackageRelativePath(near, inner) if inner else near

    def _begin(self, files):
        source = self.before.GetRootLayer()
        self.layer = Sdf.Layer.CreateNew(self.path)
        if not self.layer:
            raise PermissionError(f"Nothing can be written into {self.folder}.")
        self.layer.subLayerPaths.append(self.near(os.path.abspath(self.edits["source"])))
        known = source.pseudoRoot.ListInfoKeys()
        for key in OF_STAGE:
            if key in known:
                self.layer.pseudoRoot.SetInfo(key, source.pseudoRoot.GetInfo(key))
        self.layer.documentation = f"Changes made in Pixapillars. They lie on top of {os.path.basename(self.edits['source'])}, which stays as it is."
        self.layer.customLayerData = {**source.customLayerData, MARK: {"scene": self.edits["scene"], "files": files}}
        self.stage = Usd.Stage.Open(self.layer, Usd.Stage.LoadAll)
        self.stage.SetEditTarget(self.layer)
        self.sharing = Sharing(self)
        self.looks = looks.Looks(self)

    # What was changed

    def _change(self):
        objects, lamps, views = self.edits["objects"], self.edits["lights"], self.edits["cameras"]
        self.all = {entry["path"]: entry for entry in (*objects, *lamps, *views)}
        gone = [entry for entry in self.all.values() if not self.before.GetPrimAtPath(entry["path"])]
        for entry in gone:
            self.missed.add(entry["path"], "It isn't in the file any more")
            del self.all[entry["path"]]
        in_order = sorted(self.all.values(), key=lambda entry: entry["path"].count("/"))
        self.sharing.part(in_order)
        self.say(0, 4, "Places")
        for entry in in_order:
            if not entry.get("gone"):
                self._move(entry)
        self.say(1, 4, "What is new")
        # Before the lights, since they can be linked to what is new.
        self._add()
        for entry in lamps:
            if entry["path"] in self.all and "light" in entry and not entry.get("gone"):
                prim = self.own_prim(entry["path"])
                lights.write(prim, entry["light"], self._world(prim), self.meters, self.time, self)
                self.sharing.keep(entry["path"])
        for entry in views:
            if entry["path"] in self.all and not entry.get("gone"):
                cameras.write(self.own_prim(entry["path"]) if len(entry) > 1 else None, entry, self.meters, self.time)
                self.sharing.keep(entry["path"])
        self.say(2, 4, "Looks")
        self.looks.write([entry for entry in objects if entry["path"] in self.all and entry.get("look") and not entry.get("gone")])
        for entry in self.all.values():
            if entry.get("name"):
                self.own_prim(entry["path"]).SetDisplayName(entry["name"])
                self.sharing.keep(entry["path"])
        self._show(in_order)
        self.say(3, 4, "Checking")

    def own_prim(self, path):
        """The prim at a path, where it can be changed: what is in a copy is taken out of the sharing first."""
        while True:
            prim = self.stage.GetPrimAtPath(path)
            if not prim or not prim.IsInstanceProxy():
                return prim
            outer = prim
            while not outer.IsInstance() or outer.IsInstanceProxy():
                outer = outer.GetParent()
            outer.SetInstanceable(False)
            self.sharing.keep(outer.GetPath())

    def _world(self, prim):
        return places.matrix(UsdGeom.Xformable(prim).ComputeLocalToWorldTransform(self.time)) if prim.IsA(UsdGeom.Xformable) else np.eye(4)

    def _move(self, entry):
        """Puts a prim where it is to be in the world. That also holds one in its place whose parent was moved."""
        prim = self.before.GetPrimAtPath(entry["path"])
        if "place" in entry:
            place = np.array(entry["place"], dtype=np.float64).reshape(4, 4)
            world = np.eye(4)
            turn = self.back[:3, :3] * self.meters
            world[:3, :3] = place[:3, :3] @ turn
            if prim.GetTypeName() == "DomeLight_1":
                world = np.linalg.inv(lights.upright(prim, self.time)) @ world
            world[3, :3] = self.spaces.GetLocalToWorldTransform(prim).ExtractTranslation() if entry.get("turns") else (place @ self.back)[3, :3]
            self._put(entry["path"], world)
            return
        by = np.eye(4)
        if "to" in entry:
            start, end = (np.array(entry[name], dtype=np.float64).reshape(4, 4) for name in ("from", "to"))
            by = self.change @ np.linalg.inv(start) @ end @ self.back
            if any(inner.IsA(UsdGeom.PointBased) and UsdSkel.BindingAPI(inner).GetJointIndicesAttr().HasAuthoredValue() for inner in Usd.PrimRange(prim, INSIDE)) \
                    and not any(inner.IsA(UsdSkel.Root) for inner in Usd.PrimRange(prim, INSIDE)):
                self.missed.add(entry["path"], "Bones move it, so other programs may show it where it was")
        self._carry(prim, by)

    def _carry(self, prim, by):
        if prim.IsA(UsdGeom.Xformable):
            self._put(str(prim.GetPath()), places.matrix(self.spaces.GetLocalToWorldTransform(prim)) @ by)
            return
        # It has no place of its own, so what is in it is moved.
        for child in prim.GetFilteredChildren(INSIDE):
            self._carry(child, by)

    def _put(self, path, world):
        prim = self.stage.GetPrimAtPath(path)
        now = self._world(prim)
        reach = max(np.abs(world[3, :3]).max(), np.abs(world[:3, :3]).max(), 1e-12)
        if np.abs(now[:3, :3] - world[:3, :3]).max() <= CLOSE * max(np.abs(world[:3, :3]).max(), 1e-12) and np.abs(now[3, :3] - world[3, :3]).max() <= CLOSE * reach:
            return
        prim = self.own_prim(path)
        shape = UsdGeom.Xformable(prim)
        local = places.matrix(shape.GetLocalTransformation(self.time))
        outer = np.eye(4) if shape.GetResetXformStack() else self._world_around(prim)
        if min(abs(np.linalg.det(local[:3, :3])), abs(np.linalg.det(outer[:3, :3]))) < 1e-30:
            self.missed.add(path, "It has no size in the file, so it can't be moved")
            return
        extra = np.linalg.inv(local) @ world @ np.linalg.inv(outer)
        ops, resets = shape.GetOrderedXformOps(), shape.GetResetXformStack()
        name, number = OP, 2
        while prim.HasAttribute(f"xformOp:transform:{name}"):
            name, number = f"{OP}{number}", number + 1
        op = shape.AddTransformOp(UsdGeom.XformOp.PrecisionDouble, name)
        op.Set(Gf.Matrix4d(*extra.reshape(-1).tolist()))
        # The first in the order is the last that happens, so whatever moves in the file goes on doing so.
        shape.SetXformOpOrder([op, *ops], resets)
        self.sharing.keep(path)

    def _world_around(self, prim):
        return places.matrix(UsdGeom.Imageable(prim).ComputeParentToWorldTransform(self.time))

    def _show(self, in_order):
        """Hides, shows and takes out. What is in something hidden can't be seen either, so that is said when it matters."""
        for entry in in_order:
            if entry.get("hidden") is False and not entry.get("gone"):
                self._reveal(entry["path"])
        gone = [entry["path"] for entry in in_order if entry.get("gone")]
        for entry in in_order:
            path = entry["path"]
            is_gone = bool(entry.get("gone"))
            if not is_gone and not entry.get("hidden"):
                continue
            inner = [other for other in self.all if other.startswith(path + "/") and not self.all[other].get("gone") and (is_gone or not self.all[other].get("hidden"))]
            if is_gone:
                inner.extend(sorted(self.sharing.needed(path, gone) - set(inner)))
            for prim in self._without(self.stage.GetPrimAtPath(path), inner):
                prim = self.own_prim(prim)
                if prim and is_gone:
                    prim.SetActive(False)
                    self.sharing.keep(prim.GetPath())
                elif prim and prim.IsA(UsdGeom.Imageable):
                    self._hide(prim)

    def _hide(self, prim):
        shown = UsdGeom.Imageable(prim).CreateVisibilityAttr()
        shown.Set(UsdGeom.Tokens.invisible)
        if shown.GetNumTimeSamples():
            shown.Set(UsdGeom.Tokens.invisible, self.time)
        self.sharing.keep(prim.GetPath())

    def _reveal(self, path):
        """Shows something, and with it what it is in. What else is in there stays hidden."""
        prim = self.own_prim(path)
        around = [prim.GetStage().GetPrimAtPath(prefix) for prefix in prim.GetPath().GetPrefixes()]
        varies = any(UsdGeom.Imageable(outer) and UsdGeom.Imageable(outer).GetVisibilityAttr().ValueMightBeTimeVarying() for outer in around)
        UsdGeom.Imageable(prim).MakeVisible(self.time if varies else Usd.TimeCode.Default())
        for outer in around:
            for changed in (outer, *outer.GetParent().GetChildren()):
                self.sharing.keep(changed.GetPath())

    def _without(self, prim, inner):
        """The paths to take away so that only what is in inner stays."""
        if not prim:
            return []
        path = str(prim.GetPath())
        if not inner:
            return [path]
        if prim.HasAPI(UsdLux.LightAPI):
            # Darkness is as good as being gone.
            lamp = UsdLux.LightAPI(self.own_prim(path)).CreateIntensityAttr()
            lamp.Set(0.0)
            if lamp.GetNumTimeSamples():
                lamp.Set(0.0, self.time)
            self.sharing.keep(path)
        elif prim.IsA(UsdGeom.Gprim) or prim.IsA(UsdGeom.PointInstancer):
            if any(self.stage.GetPrimAtPath(other).IsA(UsdGeom.Imageable) for other in inner):
                self.missed.add(path, "It stays, since something in it does")
            else:
                # Others use a material that is in it.
                self._hide(self.own_prim(path))
        return [found for child in prim.GetFilteredChildren(INSIDE) if str(child.GetPath()) not in inner
                for found in self._without(child, [other for other in inner if other.startswith(str(child.GetPath()) + "/")])]

    # What is new

    def home(self, name, is_scope=False):
        """Where something new goes: into the prim that stands for the whole file, if that can have more in it."""
        whole = self.stage.GetDefaultPrim()
        base = Sdf.Path.absoluteRootPath
        if whole and not whole.IsInstance() and not whole.IsA(UsdGeom.Gprim) and (is_scope or not Kind.Registry.IsA(Usd.ModelAPI(whole).GetKind(), Kind.Tokens.component)):
            base = whole.GetPath()
        path, number = base.AppendChild(name), 2
        while self.stage.GetPrimAtPath(path):
            path, number = base.AppendChild(f"{name}_{number}"), number + 1
        return (UsdGeom.Scope if is_scope else UsdGeom.Xform).Define(self.stage, path).GetPath()

    def _add(self):
        fresh = self.edits.get("new") or {}
        self.added = None
        if not (fresh.get("objects") or fresh.get("lights") or fresh.get("cameras")):
            return
        home = self.home("Pixapillars")
        if fresh.get("objects"):
            self.added = home.AppendChild("Objects")
            around = UsdGeom.Xform.Define(self.stage, self.added)
            around.GetPrim().GetReferences().AddReference(f"./{self.files}/{fresh['objects']}")
            extra = self.back @ np.linalg.inv(self._world_around(around.GetPrim()))
            op = around.AddTransformOp(UsdGeom.XformOp.PrecisionDouble, OP)
            op.Set(Gf.Matrix4d(*extra.reshape(-1).tolist()))
            around.SetXformOpOrder([op])
        for entry in fresh.get("lights", ()):
            path = self._free(home, entry["name"])
            prim = self.stage.DefinePrim(path, lights.TYPES[entry["light"]["kind"]])
            # Described in meters and scaled as a whole, since not all programs scale the radius of a lamp by itself.
            self._put(str(path), self._placed(entry, 1 / self.meters))
            lights.write(prim, entry["light"], self._world(prim), self.meters, self.time, self, is_new=True)
            prim.SetDisplayName(entry["name"])
        for entry in fresh.get("cameras", ()):
            path = self._free(home, entry["name"])
            prim = UsdGeom.Camera.Define(self.stage, path).GetPrim()
            self._put(str(path), self._placed(entry))
            cameras.write(prim, entry, self.meters, self.time, is_new=True)
            prim.SetDisplayName(entry["name"])

    def _placed(self, entry, size=1.0):
        place = np.array(entry["place"], dtype=np.float64).reshape(4, 4)
        world = np.eye(4)
        world[:3, :3] = place[:3, :3] @ (self.back[:3, :3] * self.meters * size)
        world[3, :3] = (place @ self.back)[3, :3]
        return world

    def _free(self, home, name):
        plain = Sdf.Path.StripNamespace("".join(letter if letter.isascii() and (letter.isalnum() or letter == "_") else "_" for letter in name)) or "Unnamed"
        plain = plain if not plain[0].isdigit() else f"_{plain}"
        path, number = home.AppendChild(plain), 2
        while self.stage.GetPrimAtPath(path):
            path, number = home.AppendChild(f"{plain}_{number}"), number + 1
        return path

    def targets(self, link):
        """The paths that a light is linked to: those of the file, and of what is new."""
        result = [Sdf.Path(path) for path in link.get("prims", ()) if self.stage.GetPrimAtPath(path)]
        return [*result, *self.new_paths(link.get("added", ()))]

    def new_paths(self, names):
        return [self.added.AppendPath(Sdf.Path(name)) for name in names] if self.added else []

    # What came of it

    def _check(self):
        """Looks at the result as another program would. What the file had wrong before isn't counted."""
        stage = Usd.Stage.Open(self.path, Usd.Stage.LoadAll)
        validators = UsdValidation.ValidationRegistry().GetOrLoadAllValidators()
        old = {self._name(error) for error in UsdValidation.ValidationContext(validators).Validate(self.before)}
        found = [error for error in UsdValidation.ValidationContext(validators).Validate(stage) if not self._is_known(error)]
        fresh = [error for error in found if self._name(error) not in old]
        # A layer is named by its temporary file until it is whole.
        words = [first_line(error.GetMessage()).replace(os.path.basename(self.path), "the new file") for error in fresh]
        return {"problems": sorted(set(words))[:20], "old": len(found) - len(fresh), "checks": len(validators)}

    @staticmethod
    def _is_known(error):
        """OpenUSD can't look up the nodes of MaterialX here, so that is done with MaterialX itself."""
        words = re.search(r"'(ND_\w+)'", error.GetMessage()) if error.GetName() == "MissingShaderIdInRegistry" else None
        return bool(words) and networks.library().getNodeDef(words[1]) is not None

    def _name(self, error):
        name = error.GetIdentifier() if hasattr(error, "GetIdentifier") else error.GetName()
        places_of = sorted(str(site.GetPrim().GetPath()) if site.IsPrim() else str(site.GetProperty().GetPath()) if site.IsProperty() else "" for site in error.GetSites())
        # What was wrong in a material is so in the one that was made of it, too.
        for number, path in enumerate(places_of):
            site = Sdf.Path(path) if path else Sdf.Path.emptyPath
            made = next((made for made in site.GetPrefixes() if made in self.sharing.origins), None)
            places_of[number] = str(site.ReplacePrefix(made, self.sharing.origins[made])) if made else path
        return (str(name), *sorted(places_of))
