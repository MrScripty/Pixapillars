"""Lights as the app has them.

The app measures a light by what a white surface that faces it gives back at a distance of one meter. USD measures how
bright the light itself is.
"""

import math

import numpy as np
from pxr import Sdf, Usd, UsdGeom, UsdLux

from . import places

KINDS = {"DistantLight": "sun", "SphereLight": "ball", "RectLight": "rectangle", "DiskLight": "disc", "CylinderLight": "tube", "DomeLight": "dome", "DomeLight_1": "dome"}
# How much of its light one side of a surface gets that faces it, and how much goes elsewhere.
SPREAD = {"ball": 4.0, "tube": math.pi}


def is_light(prim):
    return prim.HasAPI(UsdLux.LightAPI) or prim.GetTypeName() in KINDS


def area(prim, kind, scale, time):
    """The surface of a light in the units of the stage. scale has how much longer each of its own axes is."""
    get = lambda name, usual: float(prim.GetAttribute(f"inputs:{name}").Get(time) if prim.GetAttribute(f"inputs:{name}").Get(time) is not None else usual)
    if kind == "ball":
        radius = get("radius", 0.5) * float(np.cbrt(scale.prod()))
        return 4 * math.pi * radius * radius, {"radius": radius}
    if kind == "rectangle":
        sides = get("width", 1) * scale[0], get("height", 1) * scale[1]
        return sides[0] * sides[1], {"sides": sides}
    if kind == "disc":
        radii = get("radius", 0.5) * scale[0], get("radius", 0.5) * scale[1]
        return math.pi * radii[0] * radii[1], {"sides": (radii[0] * 2, radii[1] * 2)}
    if kind == "tube":
        length, radius = get("length", 1) * scale[0], get("radius", 0.5) * math.sqrt(scale[1] * scale[2])
        return 2 * math.pi * radius * length, {"sides": (length, radius * 2)}
    angle = math.radians(min(get("angle", 0.53), 180)) / 2
    return math.pi * math.sin(angle) ** 2, {"angle": math.degrees(angle) * 2}


def factor(prim, kind, scale, meters, time):
    """What the strength in the app is for an intensity of one."""
    size, _ = area(prim, kind, scale, time)
    is_point = kind == "ball" and prim.GetAttribute("treatAsPoint").Get(time)
    is_even = bool(prim.GetAttribute("inputs:normalize").Get(time)) or size <= 0 or is_point
    exposure = 2.0 ** float(prim.GetAttribute("inputs:exposure").Get(time) or 0)
    whole = 1.0 if is_even else size
    return exposure * whole * (1 if kind == "sun" else meters * meters) / (math.pi * SPREAD.get(kind, 1.0))


def read(prim, world, change, meters, time, textures, missing):
    """world is where the light is in the stage, and change leads from the stage to the app."""
    kind = KINDS.get(prim.GetTypeName())
    path = str(prim.GetPath())
    if kind is None:
        missing.add(path, "This kind of light can't be shown")
        return None
    api = UsdLux.LightAPI(prim)
    scale = np.linalg.norm(world[:3, :3], axis=1)
    color = np.array(api.GetColorAttr().Get(time) or (1, 1, 1), dtype=np.float64)
    if api.GetEnableColorTemperatureAttr().Get(time):
        color *= np.array(UsdLux.BlackbodyTemperatureAsRgb(api.GetColorTemperatureAttr().Get(time)))
    color = np.maximum(color, 0)
    most = color.max()
    result = {"path": path, "name": prim.GetName(), "kind": kind, "color": (color / most if most > 0 else np.ones(3)).tolist()}
    intensity = float(api.GetIntensityAttr().Get(time) if api.GetIntensityAttr().Get(time) is not None else 1) * most
    placed = world @ change
    _, _, rigid = places.split(placed)
    result["place"] = rigid.reshape(-1).tolist()
    if kind == "dome":
        result["strength"] = intensity * 2.0 ** float(api.GetExposureAttr().Get(time) or 0)
        file = prim.GetAttribute("inputs:texture:file").Get(time)
        if isinstance(file, Sdf.AssetPath) and file.path:
            layout = prim.GetAttribute("inputs:texture:format").Get(time) or "automatic"
            if layout not in ("automatic", "latlong"):
                missing.add(path, f"A panorama of the kind {layout} can't be shown")
            else:
                result["image"] = textures.take(file, path)
        up = _unit(placed[1, :3])
        if up[1] < 0.999:
            missing.add(path, "The panorama is tilted in the file and stands upright here", "approximated")
        return result

    result["strength"] = intensity * factor(prim, kind, scale, meters, time)
    _, size = area(prim, kind, scale, time)
    result.update({name: (value if name == "angle" else [side * meters for side in value] if name == "sides" else value * meters) for name, value in size.items()})
    for name in ("diffuse", "specular"):
        value = prim.GetAttribute(f"inputs:{name}").Get(time)
        result[name] = 1.0 if value is None else float(value)
    result["shadow"] = prim.GetAttribute("inputs:shadow:enable").Get(time) is not False
    if prim.HasAPI(UsdLux.ShapingAPI):
        shaping = UsdLux.ShapingAPI(prim)
        angle = shaping.GetShapingConeAngleAttr().Get(time)
        if angle is not None and angle < 90:
            if kind == "ball":
                result["cone"] = float(angle) * 2
                result["edge"] = float(shaping.GetShapingConeSoftnessAttr().Get(time) or 0)
            else:
                missing.add(path, "Its cone isn't shown, since only round lamps have one here", "approximated")
        if shaping.GetShapingIesFileAttr().Get(time) or (shaping.GetShapingFocusAttr().Get(time) or 0) > 0:
            missing.add(path, "How its light is spread isn't shown", "approximated")
    file = prim.GetAttribute("inputs:texture:file").Get(time) if kind == "rectangle" else None
    if isinstance(file, Sdf.AssetPath) and file.path:
        result["image"] = textures.take(file, path)
    if len(prim.GetRelationship("light:filters").GetTargets() if prim.GetRelationship("light:filters") else []):
        missing.add(path, "Its filters aren't shown")
    return result


def _unit(vector):
    length = np.linalg.norm(vector)
    return vector / length if length > 0 else np.array([0.0, 1.0, 0.0])


def link(prim, objects, stage):
    """Which objects a light falls on: None for all, or the paths of those it does."""
    collection = UsdLux.LightAPI(prim).GetLightLinkCollectionAPI()
    if not collection:
        return None
    query = collection.ComputeMembershipQuery()
    lit = [path for path in objects if query.IsPathIncluded(Sdf.Path(path)) or _any_inside(query, stage.GetPrimAtPath(path))]
    return None if len(lit) == len(objects) else lit


def _any_inside(query, prim):
    return any(query.IsPathIncluded(inner.GetPath()) for inner in Usd.PrimRange(prim, Usd.TraverseInstanceProxies(Usd.PrimDefaultPredicate)) if inner.IsA(UsdGeom.Gprim))
