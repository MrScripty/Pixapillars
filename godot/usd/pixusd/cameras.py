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
    _, _, rigid = places.split(world @ change)
    if abs(rigid[0, 1]) > 0.01:
        missing.add(path, "It is tilted to the side in the file and stands upright here", "approximated")
    return {
        "path": path,
        "name": prim.GetName(),
        "place": rigid.reshape(-1).tolist(),
        "lens": length * FILM / high,
        "aspect": wide / high,
        "focus": max(0.0, seen.focusDistance * meters),
        "stop": max(0.0, seen.fStop),
    }
