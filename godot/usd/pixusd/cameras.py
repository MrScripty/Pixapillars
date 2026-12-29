"""Cameras as the app has them: one place to look at, and a lens for a film that is 24 millimeters high."""

import numpy as np
from pxr import Gf, UsdGeom

from . import places

FILM = 24.0


def read(prim, world, change, meters, time, missing):
    path = str(prim.GetPath())
    camera = UsdGeom.Camera(prim)
    seen = camera.GetCamera(time)
    if seen.projection == Gf.Camera.Orthographic:
        missing.add(path, "Cameras without perspective can't be shown")
        return None
    high, wide, length = seen.verticalAperture, seen.horizontalAperture, seen.focalLength
    if not (high > 0 and wide > 0 and length > 0 and np.isfinite([high, wide, length]).all()):
        missing.add(path, "This camera is damaged", "gone")
        return None
    if abs(seen.horizontalApertureOffset) > 1e-6 or abs(seen.verticalApertureOffset) > 1e-6:
        missing.add(path, "Its picture isn't shifted here", "approximated")
    if not np.isfinite([seen.focusDistance, seen.fStop]).all():
        missing.add(path, "How sharp it sees at which distance isn't said in numbers", "approximated")
    near = lambda value: max(0.0, value) if np.isfinite(value) else 0.0
    _, _, rigid = places.split(world @ change)
    if abs(rigid[0, 1]) > 0.01:
        missing.add(path, "It is tilted to the side in the file and stands upright here", "approximated")
    return {
        "path": path,
        "name": prim.GetName(),
        "place": rigid.reshape(-1).tolist(),
        "lens": length * FILM / high,
        "aspect": wide / high,
        "focus": near(seen.focusDistance * meters),
        "stop": near(seen.fStop),
    }


def write(prim, view, meters, time, is_new=False):
    """Writes what was changed about a camera. Its film keeps its height unless it is new."""
    if prim is None:
        return
    camera = UsdGeom.Camera(prim)
    if is_new:
        # Film and lens are given in tenths of a unit.
        camera.CreateVerticalApertureAttr().Set(FILM / 1000 / meters * 10)
        near, far = max(0.01, view["focus"] * 0.02), max(300.0, view["focus"] * 30)
        camera.CreateClippingRangeAttr().Set(Gf.Vec2f(near / meters, far / meters))
        camera.CreateProjectionAttr().Set(UsdGeom.Tokens.perspective)
    high = float(camera.GetVerticalApertureAttr().Get(time))
    if "lens" in view:
        camera.CreateFocalLengthAttr().Set(view["lens"] / FILM * high)
    if "aspect" in view:
        camera.CreateHorizontalApertureAttr().Set(high * view["aspect"])
    if "focus" in view:
        camera.CreateFocusDistanceAttr().Set(view["focus"] / meters)
    if "stop" in view:
        camera.CreateFStopAttr().Set(view["stop"])
