"""Shapes as GLB files, which the app reads anyway."""

import json
import struct

import numpy as np

FLOAT, WHOLE = 5126, 5125
POINTS, CORNERS = 34962, 34963


def write(path, name, surfaces, materials):
    """surfaces has for each a material's number and its lists. The app replaces materials by what their names say."""
    views, accessors, blocks, at = [], [], [], 0

    def add(values, kind, target, component, bounds=False):
        nonlocal at
        block = np.ascontiguousarray(values).tobytes()
        views.append({"buffer": 0, "byteOffset": at, "byteLength": len(block), "target": target})
        entry = {"bufferView": len(views) - 1, "componentType": component, "count": len(values) if kind != "SCALAR" else values.size, "type": kind}
        if bounds:
            entry["min"], entry["max"] = values.min(axis=0).tolist(), values.max(axis=0).tolist()
        accessors.append(entry)
        blocks.append(block)
        at += len(block)
        return len(accessors) - 1

    used, primitives = [], []
    for material, lists in surfaces:
        if material not in used:
            used.append(material)
        attributes = {"POSITION": add(lists["points"], "VEC3", POINTS, FLOAT, True), "NORMAL": add(lists["normals"], "VEC3", POINTS, FLOAT)}
        if "places" in lists:
            attributes["TEXCOORD_0"] = add(lists["places"], "VEC2", POINTS, FLOAT)
        if "colors" in lists:
            attributes["COLOR_0"] = add(lists["colors"], "VEC3", POINTS, FLOAT)
        if "home" in lists:
            # The app gets these as four numbers and four more.
            for number, name in ((2, "home"), (4, "home_normals")):
                values = np.concatenate([lists[name], np.zeros((len(lists[name]), 1), "<f4")], axis=1).astype("<f4")
                attributes[f"TEXCOORD_{number}"] = add(values[:, :2], "VEC2", POINTS, FLOAT)
                attributes[f"TEXCOORD_{number + 1}"] = add(values[:, 2:], "VEC2", POINTS, FLOAT)
        primitives.append({"attributes": attributes, "indices": add(lists["corners"], "SCALAR", CORNERS, WHOLE), "material": used.index(material)})

    document = {
        "asset": {"version": "2.0", "generator": "Pixapillars"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": [{"mesh": 0, "name": name}],
        "meshes": [{"name": name, "primitives": primitives}],
        "materials": [_plain(materials[number]) for number in used],
        "buffers": [{"byteLength": at}],
        "bufferViews": views,
        "accessors": accessors,
    }
    text = json.dumps(document, separators=(",", ":"), allow_nan=False).encode()
    text += b" " * (-len(text) % 4)
    with open(path, "xb") as to:
        to.write(struct.pack("<4sII", b"glTF", 2, 12 + 8 + len(text) + 8 + at))
        to.write(struct.pack("<I4s", len(text), b"JSON"))
        to.write(text)
        to.write(struct.pack("<I4s", at, b"BIN\0"))
        for block in blocks:
            to.write(block)


def _plain(material):
    """What other programs see of a material: its name and its plain color."""
    color = material.get("color", {}).get("value") or [0.8, 0.8, 0.8]
    return {
        "name": f"usd-{material['id']}",
        "doubleSided": True,
        "pbrMetallicRoughness": {
            "baseColorFactor": [*[min(1.0, max(0.0, part)) for part in color], 1.0],
            "metallicFactor": min(1.0, max(0.0, material.get("metal", {}).get("value") or 0.0)),
            "roughnessFactor": min(1.0, max(0.0, material.get("roughness", {}).get("value", 0.5) or 0.0)),
        },
    }
