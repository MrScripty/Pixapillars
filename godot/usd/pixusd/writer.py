"""Writes what was changed in the app as a layer that lies on top of a file. The file itself is only read.

What isn't mentioned in the layer stays as the file has it, also what the app can't show.
"""

import json
import os
import shutil
import uuid

import numpy as np
from pxr import Gf, Kind, Sdf, Usd, UsdGeom, UsdShade, UsdSkel, UsdValidation

from . import VERSION, cameras, lights, looks, places
from .reader import INSIDE, Unreadable, first_line, open_stage, time_of

MARK = "pixapillars"
OP = "pixapillars"
MOST_NAMES = 1000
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


def write(description, say=lambda done, total, words: None):
    """Writes the layer that a description in JSON asks for."""
    with open(description, encoding="utf-8") as file:
        edits = json.load(file)
    if edits.get("version") != VERSION:
        raise Unreadable("This was written by another version of the app.")
    before = open_stage(edits["source"])
    problem = None
    for folder in edits["folders"]:
        try:
            os.makedirs(folder, exist_ok=True)
            return _Writer(edits, before, os.path.realpath(folder), os.path.dirname(os.path.abspath(description)), say).write()
        except (PermissionError, FileExistsError, NotADirectoryError) as error:
            problem = error
        except OSError as error:
            # A disk that can only be read.
            if error.errno != 30:
                raise
            problem = error
    raise Unreadable(f"The changes can't be written. {problem}")


class _Writer:
    def __init__(self, edits, before, folder, own, say):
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
        self.path = os.path.join(self.folder, f".{uuid.uuid4().hex}.usda")
        copied = None
        try:
            if self.edits.get("files"):
                copied = os.path.join(self.folder, files)
                shutil.copytree(os.path.join(self.own, self.edits["files"]), copied)
                with open(os.path.join(copied, f".{MARK}"), "w", encoding="utf-8") as mark:
                    mark.write("Pixapillars replaces this folder when the changes are saved again.\n")
            self.files = files
            self._begin(files if copied else "")
            self._change()
            self.layer.Save()
            result = self._check()
            old = self._files_of(target)
            os.replace(self.path, target)
        except BaseException:
            if copied:
                shutil.rmtree(copied, ignore_errors=True)
            raise
        finally:
            if os.path.exists(self.path):
                os.remove(self.path)
        if old and old != files:
            self._remove(old)
        return {"file": target, "missed": self.missed.list, **result}

    # Files

    def _names(self):
        """The first name that is free, or that has what this scene wrote there before."""
        stem = os.path.splitext(os.path.basename(self.edits["source"]))[0]
        for number in range(1, MOST_NAMES):
            name = f"{stem} edits" + (f" {number}" if number > 1 else "")
            target = os.path.join(self.folder, f"{name}.usda")
            if not os.path.lexists(target) or self._mark_of(target).get("scene") == self.edits["scene"]:
                break
        else:
            raise Unreadable("There are too many files with these names.")
        for number in range(1, MOST_NAMES):
            files = f"{name} files" + (f" {number}" if number > 1 else "")
            if not os.path.lexists(os.path.join(self.folder, files)):
                return target, files
        raise Unreadable("There are too many folders with these names.")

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

    def _remove(self, name):
        """Removes the objects of the layer that was just replaced, but only a folder that the app made."""
        old = os.path.join(self.folder, name)
        if os.path.basename(name) == name and os.path.isfile(os.path.join(old, f".{MARK}")) and not os.path.islink(old):
            shutil.rmtree(old, ignore_errors=True)

    def near(self, path):
        """A path as it is written in the layer: from its folder on when it is in there, and else the whole."""
        outer, bracket, inner = path.partition("[")
        if "://" in outer or not os.path.isabs(outer):
            return path
        near = os.path.relpath(outer, self.folder)
        return (outer if near.startswith("..") else f"./{near}") + bracket + inner

    def _begin(self, files):
        source = self.before.GetRootLayer()
        self.layer = Sdf.Layer.CreateNew(self.path)
        if not self.layer:
            raise PermissionError(f"Nothing can be written into {self.folder}.")
        self.layer.subLayerPaths.append(self.near(os.path.realpath(self.edits["source"])))
        known = source.pseudoRoot.ListInfoKeys()
        for key in OF_STAGE:
            if key in known:
                self.layer.pseudoRoot.SetInfo(key, source.pseudoRoot.GetInfo(key))
        self.layer.documentation = f"Changes made in Pixapillars. They lie on top of {os.path.basename(self.edits['source'])}, which stays as it is."
        self.layer.customLayerData = {**source.customLayerData, MARK: {"scene": self.edits["scene"], "files": files}}
        self.stage = Usd.Stage.Open(self.layer, Usd.Stage.LoadAll)
        self.stage.SetEditTarget(self.layer)

    # What was changed

    def _change(self):
        objects, lamps, views = self.edits["objects"], self.edits["lights"], self.edits["cameras"]
        self.all = {entry["path"]: entry for entry in (*objects, *lamps, *views)}
        gone = [entry for entry in self.all.values() if not self.before.GetPrimAtPath(entry["path"])]
        for entry in gone:
            self.missed.add(entry["path"], "It isn't in the file any more")
            del self.all[entry["path"]]
        in_order = sorted(self.all.values(), key=lambda entry: entry["path"].count("/"))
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
        for entry in views:
            if entry["path"] in self.all and not entry.get("gone"):
                cameras.write(self.own_prim(entry["path"]) if len(entry) > 1 else None, entry, self.meters, self.time)
        self.say(2, 4, "Looks")
        looks.Looks(self).write([entry for entry in objects if entry["path"] in self.all and entry.get("look") and not entry.get("gone")])
        for entry in self.all.values():
            if entry.get("name"):
                self.own_prim(entry["path"]).SetDisplayName(entry["name"])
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

    def _world_around(self, prim):
        return places.matrix(UsdGeom.Imageable(prim).ComputeParentToWorldTransform(self.time))

    def _show(self, in_order):
        """Hides, shows and takes out. What is in something hidden can't be seen either, so that is said when it matters."""
        for entry in in_order:
            if entry.get("hidden") is False and not entry.get("gone"):
                UsdGeom.Imageable(self.own_prim(entry["path"])).MakeVisible(self.time if self._varies(entry["path"]) else Usd.TimeCode.Default())
        for entry in in_order:
            path = entry["path"]
            is_gone = bool(entry.get("gone"))
            if not is_gone and not entry.get("hidden"):
                continue
            inner = [other for other in self.all if other.startswith(path + "/") and not self.all[other].get("gone") and (is_gone or not self.all[other].get("hidden"))]
            for prim in self._without(self.stage.GetPrimAtPath(path), inner):
                prim = self.own_prim(prim)
                if prim and is_gone:
                    prim.SetActive(False)
                elif prim and prim.IsA(UsdGeom.Imageable):
                    UsdGeom.Imageable(prim).CreateVisibilityAttr().Set(UsdGeom.Tokens.invisible)

    def _varies(self, path):
        shown = UsdGeom.Imageable(self.before.GetPrimAtPath(path))
        return bool(shown) and shown.GetVisibilityAttr().ValueMightBeTimeVarying()

    def _without(self, prim, inner):
        """The paths to take away so that only what is in inner stays."""
        if not prim:
            return []
        path = str(prim.GetPath())
        if not inner:
            return [path]
        if prim.IsA(UsdGeom.Gprim):
            self.missed.add(path, "It stays, since something in it does")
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
        if self.added:
            result.extend(self.added.AppendPath(Sdf.Path(path)) for path in link.get("added", ()))
        return result

    # What came of it

    def _check(self):
        """Looks at the result as another program would. What the file had wrong before isn't counted."""
        stage = Usd.Stage.Open(self.path, Usd.Stage.LoadAll)
        validators = UsdValidation.ValidationRegistry().GetOrLoadAllValidators()
        old = {self._name(error) for error in UsdValidation.ValidationContext(validators).Validate(self.before)}
        found = UsdValidation.ValidationContext(validators).Validate(stage)
        fresh = [error for error in found if self._name(error) not in old]
        # A layer is named by its temporary file until it is whole.
        words = [first_line(error.GetMessage()).replace(os.path.basename(self.path), "the new file") for error in fresh]
        return {"problems": sorted(set(words))[:20], "old": len(found) - len(fresh), "checks": len(validators)}

    @staticmethod
    def _name(error):
        return error.GetIdentifier() if hasattr(error, "GetIdentifier") else error.GetName()
