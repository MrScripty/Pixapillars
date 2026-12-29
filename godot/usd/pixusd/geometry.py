"""Collects the surfaces of an object from everything that it is made of."""

import numpy as np
from pxr import Gf, Usd, UsdGeom, UsdShade, UsdSkel, Vt

from . import meshes, places

SOLIDS = {"Cube", "Sphere", "Cylinder", "Cylinder_1", "Cone", "Capsule", "Capsule_1", "Plane"}
MOST_COPIES = 20_000
MOST_IN_COPIES = 4_000_000
# Copies are often made of what isn't there by itself, since it is only described or of a class.
IN_COPIES = Usd.PrimIsActive & Usd.PrimIsLoaded


def is_solid(prim):
    return prim.IsA(UsdGeom.Mesh) or prim.GetTypeName() in SOLIDS


def bound_material(prim):
    """The material of a surface, also when the file only has one for a certain use."""
    binding = UsdShade.MaterialBindingAPI(prim)
    for purpose in (UsdShade.Tokens.allPurpose, UsdShade.Tokens.full, UsdShade.Tokens.preview):
        material = binding.ComputeBoundMaterial(purpose)[0]
        if material:
            return material
    return None


def numbers(value, width=None):
    if value is None:
        return None
    result = np.array(value, dtype=np.float64)
    return result.reshape(-1, width) if width else result


class Part:
    """Triangles with one material."""

    def __init__(self, path, material, points, normals, extra, corners):
        self.path = path
        self.material = material
        self.points = points
        self.normals = normals
        self.extra = extra
        self.corners = corners

    def moved(self, place):
        if np.array_equal(place, np.eye(4)):
            return self
        turn = np.linalg.pinv(place[:3, :3]).T
        corners = self.corners[:, ::-1] if places.is_mirrored(place) else self.corners
        return Part(self.path, self.material, places.move(self.points, place), meshes.unit(self.normals @ turn), self.extra, corners)


class Geometry:
    def __init__(self, stage, time, materials, missing):
        self.stage = stage
        self.time = time
        self.materials = materials
        self.missing = missing
        self.spaces = UsdGeom.XformCache(time)
        self.known = {}
        self.within = []
        # How often smooth surfaces are divided.
        self.steps = 2

    def world(self, prim):
        return places.matrix(self.spaces.GetLocalToWorldTransform(prim))

    def parts(self, prim):
        """What is at a prim and under it, seen from the prim."""
        result = []
        self.home = self.world(prim)
        self._collect(prim, np.eye(4), result)
        return result

    def _own(self, prim, within):
        """Where a prim is, seen from the object. It goes down step by step, so that copies come out exactly the same."""
        if not prim.IsA(UsdGeom.Xformable):
            return within
        local, starts_anew = self.spaces.GetLocalTransformation(prim)
        if starts_anew:
            self.missing.add(prim.GetPath(), "It doesn't follow what it is in, but does here", "approximated")
            return self.world(prim) @ np.linalg.inv(self.home)
        return places.matrix(local) @ within

    def _collect(self, prim, place, result, within=False, of=Usd.PrimDefaultPredicate):
        shown = UsdGeom.Imageable(prim)
        if shown and shown.GetPurposeAttr().Get() in (UsdGeom.Tokens.proxy, UsdGeom.Tokens.guide):
            return
        if within and shown and shown.GetVisibilityAttr().Get(self.time) == UsdGeom.Tokens.invisible:
            self.missing.add(prim.GetPath(), "It is hidden in the file")
            return
        if prim.IsA(UsdGeom.PointInstancer):
            self._copies(prim, place, result)
            return
        if is_solid(prim):
            result.extend(part.moved(place) for part in self.solid(prim))
        for child in prim.GetFilteredChildren(Usd.TraverseInstanceProxies(of)):
            self._collect(child, self._own(child, place), result, True, of)

    def _copies(self, prim, outer, result):
        copies = UsdGeom.PointInstancer(prim)
        kinds = numbers(copies.GetProtoIndicesAttr().Get(self.time))
        targets = copies.GetPrototypesRel().GetTargets()
        where = copies.ComputeInstanceTransformsAtTime(self.time, self.time, UsdGeom.PointInstancer.ExcludeProtoXform, UsdGeom.PointInstancer.IgnoreMask)
        mask = copies.ComputeMaskAtTime(self.time)
        if kinds is None or where is None or len(where) != len(kinds):
            self.missing.add(prim.GetPath(), "Its copies can't be read", "gone")
            return
        prototypes, shown, parts, triangles = {}, 0, 0, 0
        for number, (kind, place) in enumerate(zip(kinds.astype(int), where)):
            if (len(mask) and not mask[number]) or not 0 <= kind < len(targets):
                continue
            if kind not in prototypes:
                prototypes[kind] = []
                source = self.stage.GetPrimAtPath(targets[kind])
                if not source or not source.IsActive():
                    self.missing.add(prim.GetPath(), f"What it makes copies of ({targets[kind]}) isn't there", "gone")
                elif prim.GetPath() in self.within:
                    self.missing.add(prim.GetPath(), "It makes copies of itself", "gone")
                else:
                    self.within.append(prim.GetPath())
                    # The place that a prototype itself has counts too, but not that of what it is in.
                    self._collect(source, self._own(source, np.eye(4)), prototypes[kind], of=IN_COPIES)
                    self.within.pop()
            parts += len(prototypes[kind])
            triangles += sum(len(part.corners) for part in prototypes[kind])
            # One is always shown, as it would be if it weren't a copy.
            if shown and (parts > MOST_COPIES or triangles > MOST_IN_COPIES):
                self.missing.add(prim.GetPath(), f"Only {shown} of its {len(kinds)} copies are shown", "approximated")
                break
            shown += 1
            result.extend(part.moved(places.matrix(place) @ outer) for part in prototypes[kind])

    def solid(self, prim):
        """The parts of one mesh, in its own space. Copies in instances share them."""
        source = prim.GetPrimInPrototype() if prim.IsInstanceProxy() else prim
        bound = bound_material(prim)
        key = (source.GetPath(), bound.GetPath() if bound else None, self._color_of(prim))
        if key not in self.known:
            try:
                self.known[key] = self._mesh(prim, bound) if prim.IsA(UsdGeom.Mesh) else self._shape(prim, bound)
            except (meshes.Damaged, ValueError, IndexError) as error:
                self.missing.add(prim.GetPath(), f"This surface is damaged: {error}", "gone")
                self.known[key] = []
        return self.known[key]

    def _color_of(self, prim):
        color = UsdGeom.PrimvarsAPI(prim).FindPrimvarWithInheritance("displayColor")
        value = color.ComputeFlattened(self.time) if color and color.HasValue() else None
        return tuple(round(float(part), 5) for part in value[0]) if value is not None and len(value) == 1 and np.isfinite(value[0]).all() else None

    def _shape(self, prim, bound):
        get = lambda name, usual: prim.GetAttribute(name).Get(self.time) if prim.GetAttribute(name) and prim.GetAttribute(name).Get(self.time) is not None else usual
        kind, axis = prim.GetTypeName(), get("axis", "Z")
        if kind == "Cube":
            surface, normals = meshes.cube(get("size", 2.0))
        elif kind == "Sphere":
            surface, normals = meshes.ball(get("radius", 1.0))
        elif kind == "Plane":
            surface, normals = meshes.plane(get("width", 2.0), get("length", 2.0), axis)
        elif kind == "Cone":
            surface, normals = meshes.cylinder(get("radius", 1.0), get("height", 2.0), axis, 0.0)
        elif kind == "Cylinder_1":
            surface, normals = meshes.cylinder(get("radiusBottom", 1.0), get("height", 2.0), axis, get("radiusTop", 1.0))
        elif kind == "Capsule_1":
            surface, normals = meshes.capsule(max(get("radiusBottom", 0.5), get("radiusTop", 0.5)), get("height", 1.0), axis)
        elif kind == "Capsule":
            surface, normals = meshes.capsule(get("radius", 0.5), get("height", 1.0), axis)
        else:
            surface, normals = meshes.cylinder(get("radius", 1.0), get("height", 2.0), axis)
        surface = surface.without_lines()
        on_corners = meshes.flat_normals(surface) if normals is None else normals[surface.indices]
        material = self.materials.of(bound, self._color_of(prim) if not bound else None)
        packed = meshes.pack(surface, np.ones(len(surface.counts), bool), on_corners, {})
        return [self._part(str(prim.GetPath()), material, packed)]

    def _mesh(self, prim, bound):
        mesh = UsdGeom.Mesh(prim)
        points = numbers(mesh.GetPointsAttr().Get(self.time), 3)
        counts = numbers(mesh.GetFaceVertexCountsAttr().Get(self.time))
        indices = numbers(mesh.GetFaceVertexIndicesAttr().Get(self.time))
        if points is None or counts is None or indices is None or len(counts) == 0:
            raise meshes.Damaged("it has no faces")
        surface = meshes.Surface(points, counts.astype(np.int64), indices.astype(np.int64))
        holes = numbers(mesh.GetHoleIndicesAttr().Get(self.time))

        subsets = self._subsets(mesh, len(counts), bound)
        used = [self.materials.list[number] for _, number, _ in subsets]
        wanted = next((part["places"] for material in used for part in material.values() if isinstance(part, dict) and "places" in part), None)
        needs_places = any(isinstance(part, dict) and "image" in part for material in used for part in material.values())
        self._carry(surface, prim, wanted, needs_places)
        scheme = mesh.GetSubdivisionSchemeAttr()
        normals = self._normals(mesh, surface)
        is_smooth = scheme.Get(self.time) == UsdGeom.Tokens.catmullClark and (scheme.HasAuthoredValue() or normals is None) and scheme.Get(self.time) != UsdGeom.Tokens.none
        if scheme.Get(self.time) == UsdGeom.Tokens.loop:
            self.missing.add(prim.GetPath(), "This kind of smooth surface (Loop) is shown with its faces as they are", "approximated")

        surface = surface.without_lines()
        if is_smooth and len(surface.faces) == len(counts):
            surface = self._divide(mesh, surface)
            normals = None
        is_made = normals is None or len(normals) != len(surface.indices)
        if is_made:
            bilinear = scheme.Get(self.time) in (UsdGeom.Tokens.none, UsdGeom.Tokens.bilinear)
            normals = meshes.flat_normals(surface) if bilinear else meshes.smooth_normals(surface)[surface.indices]

        extra = dict(surface.on_corners)
        extra.update({name: values[surface.indices] for name, values in surface.on_points.items()})
        is_left = mesh.GetOrientationAttr().Get(self.time) == UsdGeom.Tokens.leftHanded
        if is_left and is_made:
            normals = -normals
        result = []
        for path, material, faces in subsets:
            chosen = faces.copy()
            if holes is not None and len(holes):
                chosen[holes[holes < len(chosen)].astype(int)] = False
            packed = meshes.pack(surface, chosen[surface.faces], normals, extra)
            if packed:
                result.append(self._part(path, material, packed, is_left))
        return result

    def _part(self, path, material, packed, is_left=False):
        points, normals, extra, corners = packed
        if self.materials.list[material].get("uses", {}).get("measured"):
            # Its patterns lie in the mesh's own space, which is lost when it becomes a part of an object.
            extra = {**extra, "home": points.copy(), "home_normals": normals.copy()}
        return Part(path, material, points, normals, extra, corners[:, ::-1] if is_left else corners)

    def _divide(self, mesh, surface):
        creases, lengths, sharpness = (numbers(attribute.Get(self.time)) for attribute in (mesh.GetCreaseIndicesAttr(), mesh.GetCreaseLengthsAttr(), mesh.GetCreaseSharpnessesAttr()))
        pairs, strength = np.zeros((0, 2), np.int64), np.zeros(0)
        if creases is not None and lengths is not None and len(creases) and lengths.sum() == len(creases):
            ends = np.cumsum(lengths).astype(int)
            inner = np.setdiff1d(np.arange(len(creases) - 1), ends - 1)
            pairs = np.stack([creases[inner], creases[inner + 1]], axis=1).astype(np.int64)
            line = np.searchsorted(ends, inner, side="right")
            if sharpness is not None and len(sharpness) == len(lengths):
                strength = sharpness[line]
            elif sharpness is not None and len(sharpness) == len(inner):
                strength = sharpness
            else:
                strength = np.full(len(inner), meshes.SHARPEST)
        corner, hard = numbers(mesh.GetCornerIndicesAttr().Get(self.time)), numbers(mesh.GetCornerSharpnessesAttr().Get(self.time))
        fixed = corner.astype(np.int64) if corner is not None and hard is not None and len(corner) == len(hard) else np.zeros(0, np.int64)
        hard = hard if len(fixed) else np.zeros(0)
        keeps = mesh.GetInterpolateBoundaryAttr().Get(self.time) != UsdGeom.Tokens.edgeOnly
        known = pairs
        for step in range(self.steps):
            if len(surface.indices) > meshes.MOST_DIVIDED:
                break
            # A crease that isn't quite sharp is so for the first steps only.
            is_sharp = strength > step
            if step:
                known = known if strength.size and is_sharp.all() else np.zeros((0, 2), np.int64)
            surface, known = meshes.divide(surface, known[is_sharp] if step == 0 else known, fixed[hard > step], keeps)
        return surface

    def _normals(self, mesh, surface):
        """The normals that are written in the file, for each corner."""
        primvar = UsdGeom.PrimvarsAPI(mesh).GetPrimvar("normals")
        if primvar and primvar.HasValue():
            values, kind = numbers(primvar.ComputeFlattened(self.time), 3), primvar.GetInterpolation()
        else:
            values, kind = numbers(mesh.GetNormalsAttr().Get(self.time), 3), mesh.GetNormalsInterpolation()
        if values is None or not len(values):
            return None
        spread = self._spread(surface, values, kind)
        if spread is None:
            self.missing.add(mesh.GetPath(), "Its normals don't fit its faces and were made anew", "approximated")
            return None
        name, values = spread
        return meshes.unit(values if name == "corners" else values[surface.indices])

    @staticmethod
    def _spread(surface, values, kind):
        """Values as USD lays them out, for each point or for each corner."""
        if not np.isfinite(values).all():
            return None
        if kind in ("vertex", "varying") and len(values) == len(surface.points):
            return "points", values
        if kind == "faceVarying" and len(values) == len(surface.indices):
            return "corners", values
        if kind == "uniform" and len(values) == len(surface.counts):
            return "corners", np.repeat(values, surface.counts, axis=0)
        if kind == "constant" and len(values) == 1:
            return "corners", np.repeat(values, len(surface.indices), axis=0)
        return None

    def _carry(self, surface, prim, wanted, needs_places):
        """Takes along where images go, and colors that points have."""
        api = UsdGeom.PrimvarsAPI(prim)
        names = []
        if needs_places or wanted:
            places_of = [primvar for primvar in api.FindPrimvarsWithInheritance() if primvar.GetTypeName().type.typeName in ("VtArray<GfVec2f>", "VtArray<GfVec2d>", "VtArray<GfVec2h>")]
            chosen = next((primvar for primvar in places_of if primvar.GetPrimvarName() == wanted), None)
            chosen = chosen or next((primvar for primvar in places_of if primvar.GetPrimvarName() in ("st", "UVMap", "uv", "map1")), None) or (places_of[0] if places_of else None)
            if chosen:
                names.append(("places", chosen, 2))
            else:
                self.missing.add(prim.GetPath(), "It has images but doesn't say where they go", "approximated")
        color = api.FindPrimvarWithInheritance("displayColor")
        if color and color.HasValue() and self._color_of(prim) is None:
            names.append(("colors", color, 3))
        for name, primvar, width in names:
            values = numbers(primvar.ComputeFlattened(self.time), width)
            spread = None if values is None else self._spread(surface, values, primvar.GetInterpolation())
            if spread:
                (surface.on_points if spread[0] == "points" else surface.on_corners)[name] = spread[1]
            elif values is not None and len(values):
                self.missing.add(prim.GetPath(), f"Its {name} don't fit its faces", "approximated")

    def _subsets(self, mesh, faces, bound):
        """Which faces have which material."""
        prim = mesh.GetPrim()
        rest, result = np.ones(faces, bool), []
        for subset in UsdShade.MaterialBindingAPI(prim).GetMaterialBindSubsets():
            material = bound_material(subset.GetPrim())
            chosen = np.zeros(faces, bool)
            indices = numbers(subset.GetIndicesAttr().Get(self.time))
            if indices is None:
                continue
            chosen[indices[(indices >= 0) & (indices < faces)].astype(int)] = True
            chosen &= rest
            rest &= ~chosen
            if chosen.any():
                result.append((str(subset.GetPath()), self.materials.of(material or bound, None), chosen))
        if rest.any():
            result.append((str(prim.GetPath()), self.materials.of(bound, None if bound else self._color_of(prim)), rest))
        return result


def pose(stage, time):
    """Bends skinned surfaces into the pose they have at a time. Returns the paths of what has bones."""
    result = []
    for prim in Usd.PrimRange(stage.GetPseudoRoot(), Usd.PrimDefaultPredicate):
        if prim.IsA(UsdSkel.Root):
            result.append(str(prim.GetPath()))
            at = 0 if time.IsDefault() or time.IsEarliestTime() else time.GetValue()
            UsdSkel.BakeSkinning(UsdSkel.Root(prim), Gf.Interval(at, at))
    return result


def bound_box(parts):
    points = np.concatenate([part.points for part in parts])
    return points.min(axis=0), points.max(axis=0)
