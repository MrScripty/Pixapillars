"""Surfaces as triangles."""

import math

import numpy as np

# Smooth surfaces are divided until they would have more faces than this.
MOST_DIVIDED = 120_000
SHARPEST = 10.0


class Damaged(ValueError):
    """The numbers of a surface don't fit together."""


class Surface:
    """Faces with any number of corners. Values are kept for each point and for each corner."""

    def __init__(self, points, counts, indices, on_points=None, on_corners=None, faces=None):
        self.points = points
        self.counts = counts
        self.indices = indices
        self.on_points = on_points or {}
        self.on_corners = on_corners or {}
        self.faces = np.arange(len(counts)) if faces is None else faces
        self.check()

    def check(self):
        if self.points.ndim != 2 or self.points.shape[1] != 3 or not np.isfinite(self.points).all():
            raise Damaged("its points can't be read")
        if len(self.counts) == 0 or (self.counts < 0).any() or self.counts.sum() != len(self.indices):
            raise Damaged("its faces don't fit its corners")
        if (self.indices < 0).any() or (self.indices >= len(self.points)).any():
            raise Damaged("its faces name points that aren't there")
        for name, values in self.on_points.items():
            if len(values) != len(self.points):
                raise Damaged(f"it doesn't have as many {name} as points")
        for name, values in self.on_corners.items():
            if len(values) != len(self.indices):
                raise Damaged(f"it doesn't have as many {name} as corners")

    @property
    def starts(self):
        return np.concatenate([[0], np.cumsum(self.counts)[:-1]])

    def without_lines(self):
        """The same without faces that have fewer than three corners."""
        if (self.counts >= 3).all():
            return self
        keep = self.counts >= 3
        if not keep.any():
            raise Damaged("it has no faces")
        corners = np.repeat(keep, self.counts)
        return Surface(self.points, self.counts[keep], self.indices[corners], self.on_points,
                       {name: values[corners] for name, values in self.on_corners.items()}, self.faces[keep])

    def around(self):
        """For each corner the next and the last one of its face."""
        corner = np.arange(len(self.indices))
        first = np.repeat(self.starts, self.counts)
        count = np.repeat(self.counts, self.counts)
        return first + (corner - first + 1) % count, first + (corner - first - 1) % count

    def triangles(self):
        """Three corners for each triangle, and the face it is of. Each face is a fan from its first corner."""
        each = self.counts - 2
        face = np.repeat(np.arange(len(self.counts)), each)
        step = np.arange(len(face)) - np.repeat(np.concatenate([[0], np.cumsum(each)[:-1]]), each)
        first = self.starts[face]
        return np.stack([first, first + step + 1, first + step + 2], axis=1), face


def divide(surface, creases=(), corners=(), keeps_boundary=True):
    """Divides a smooth surface once, by the rules of Catmull and Clark.

    creases has pairs of points between which the surface stays sharp, and corners has points that stay where they are.
    """
    points, counts, indices = surface.points, surface.counts, surface.indices
    following, _ = surface.around()
    face = np.repeat(np.arange(len(counts)), counts)
    ends = np.sort(np.stack([indices, indices[following]], axis=1), axis=1)
    edges, edge = np.unique(ends, axis=0, return_inverse=True)
    edge = edge.reshape(-1)
    uses = np.bincount(edge, minlength=len(edges))
    sharp = uses != 2
    if len(creases):
        wanted = np.sort(np.asarray(creases).reshape(-1, 2), axis=1)
        width = len(points)
        sharp |= np.isin(edges[:, 0] * width + edges[:, 1], wanted[:, 0] * width + wanted[:, 1])

    names = list(surface.on_points)
    widths = [surface.on_points[name].shape[1] for name in names]
    values = np.concatenate([points, *[surface.on_points[name] for name in names]], axis=1)

    middles = _sum(face, values[indices], len(counts)) / counts[:, None]
    halves = (values[edges[:, 0]] + values[edges[:, 1]]) / 2
    beside = _sum(edge, middles[face], len(edges)) / np.maximum(uses, 1)[:, None]
    on_edges = np.where(sharp[:, None], halves, (halves + beside) / 2)

    near = np.bincount(indices, minlength=len(points))
    around = _sum(indices, middles[face], len(points)) / np.maximum(near, 1)[:, None]
    both = edges.reshape(-1)
    degree = np.bincount(both, minlength=len(points))
    spokes = _sum(both, np.repeat(halves, 2, axis=0), len(points)) / np.maximum(degree, 1)[:, None]
    count = np.maximum(near, 1)[:, None]
    smooth = (around + 2 * spokes + (count - 3) * values) / count
    sharp_ends = edges[sharp]
    sharp_count = np.bincount(sharp_ends.reshape(-1), minlength=len(points))
    others = _sum(sharp_ends.reshape(-1), values[sharp_ends[:, ::-1].reshape(-1)], len(points))
    creased = (6 * values + others) / 8
    moved = np.where((sharp_count < 2)[:, None], smooth, np.where((sharp_count == 2)[:, None], creased, values))
    stays = near == 0
    if len(corners):
        stays[np.asarray(corners)] = True
    if keeps_boundary:
        # Where only one face is, a corner stays a corner.
        stays |= (near == 1) & (sharp_count == 2)
    moved = np.where(stays[:, None], values, moved)

    total = np.concatenate([moved, on_edges, middles])
    first_edge, first_middle = len(points), len(points) + len(edges)
    _, before = surface.around()
    quads = np.stack([indices, first_edge + edge, first_middle + face, first_edge + edge[before]], axis=1)
    fresh = {}
    for name, old in surface.on_corners.items():
        middle = _sum(face, old, len(counts)) / counts[:, None]
        fresh[name] = np.stack([old, (old + old[following]) / 2, middle[face], (old + old[before]) / 2], axis=1).reshape(-1, old.shape[1])
    kept, at = {}, 3
    for name, width in zip(names, widths):
        kept[name] = total[:, at:at + width]
        at += width
    half_edges = np.stack([np.stack([edges[:, 0], first_edge + np.arange(len(edges))], axis=1),
                           np.stack([edges[:, 1], first_edge + np.arange(len(edges))], axis=1)], axis=1)
    known = np.isin(np.arange(len(edges)), np.nonzero(sharp & (uses == 2))[0])
    result = Surface(total[:, :3], np.full(len(quads), 4), quads.reshape(-1), kept, fresh, surface.faces[face])
    return result, half_edges[known].reshape(-1, 2)


def _sum(place, values, length):
    return np.stack([np.bincount(place, weights=values[:, part], minlength=length) for part in range(values.shape[1])], axis=1)


def smooth_normals(surface):
    """A normal for each point: that of the faces around it, the larger ones more."""
    corners, _ = surface.triangles()
    three = surface.points[surface.indices[corners]]
    across = np.cross(three[:, 1] - three[:, 0], three[:, 2] - three[:, 0])
    total = _sum(surface.indices[corners].reshape(-1), np.repeat(across, 3, axis=0), len(surface.points))
    return unit(total)


def flat_normals(surface):
    """A normal for each corner: that of its face."""
    corners, face = surface.triangles()
    three = surface.points[surface.indices[corners]]
    total = _sum(face, np.cross(three[:, 1] - three[:, 0], three[:, 2] - three[:, 0]), len(surface.counts))
    return unit(total)[np.repeat(np.arange(len(surface.counts)), surface.counts)]


def unit(vectors):
    length = np.linalg.norm(vectors, axis=1, keepdims=True)
    return np.where(length > 1e-20, vectors / np.maximum(length, 1e-20), [[0.0, 1.0, 0.0]])


def pack(surface, chosen, normals, extra):
    """The triangles of some faces with one point for each different corner.

    normals and what is in extra belong to corners. Returns points, normals, the extras, and three numbers for each triangle.
    """
    corners, face = surface.triangles()
    corners = corners[chosen[face]]
    if len(corners) == 0:
        return None
    flat = corners.reshape(-1)
    columns = [surface.indices[flat][:, None].astype(np.float64), np.round(normals[flat], 5), *[values[flat] for values in extra.values()]]
    keys = np.ascontiguousarray(np.concatenate(columns, axis=1).astype(np.float32 if len(surface.points) < 1 << 23 else np.float64)) + 0.0
    _, first, places = np.unique(keys.view([("", keys.dtype)] * keys.shape[1]).reshape(-1), return_index=True, return_inverse=True)
    at = flat[first]
    return surface.points[surface.indices[at]], normals[at], {name: values[at] for name, values in extra.items()}, places.reshape(-1, 3)


# Shapes that a file only names.

def _lathe(profile, axis, closed_normals, around=48):
    """Turns a line of (radius, height) pairs around an axis."""
    angle = np.linspace(0, 2 * math.pi, around, endpoint=False)
    rings = len(profile)
    radius = np.array([pair[0] for pair in profile])
    height = np.array([pair[1] for pair in profile])
    points = np.stack([np.outer(radius, np.cos(angle)), np.outer(radius, np.sin(angle)), np.repeat(height[:, None], around, axis=1)], axis=2).reshape(-1, 3)
    normals = np.stack([np.outer([n[0] for n in closed_normals], np.cos(angle)), np.outer([n[0] for n in closed_normals], np.sin(angle)),
                        np.repeat(np.array([n[1] for n in closed_normals])[:, None], around, axis=1)], axis=2).reshape(-1, 3)
    ring, step = np.meshgrid(np.arange(rings - 1), np.arange(around), indexing="ij")
    after = (step + 1) % around
    faces = np.stack([ring * around + step, ring * around + after, (ring + 1) * around + after, (ring + 1) * around + step], axis=2).reshape(-1)
    order = {"X": [2, 0, 1], "Y": [1, 2, 0], "Z": [0, 1, 2]}[axis]
    return Surface(points[:, order].astype(np.float64), np.full(len(faces) // 4, 4), faces), unit(normals[:, order])


def ball(radius):
    angle = np.linspace(-math.pi / 2, math.pi / 2, 25)
    normals = [(math.cos(a), math.sin(a)) for a in angle]
    return _lathe([(radius * n[0], radius * n[1]) for n in normals], "Z", normals)


def cylinder(radius, height, axis, top=None):
    top = radius if top is None else top
    half = height / 2
    side = (height, radius - top)
    profile = [(0, -half), (radius, -half), (radius, -half), (top, half), (top, half), (0, half)]
    return _lathe(profile, axis, [(0, -1), (0, -1), side, side, (0, 1), (0, 1)])


def capsule(radius, height, axis):
    low = [(math.cos(a), math.sin(a)) for a in np.linspace(-math.pi / 2, 0, 13)]
    high = [(math.cos(a), math.sin(a)) for a in np.linspace(0, math.pi / 2, 13)]
    profile = [(radius * n[0], radius * n[1] - height / 2) for n in low] + [(radius * n[0], radius * n[1] + height / 2) for n in high]
    return _lathe(profile, axis, low + high)


def cube(size):
    half = size / 2
    points = np.array([[x, y, z] for x in (-half, half) for y in (-half, half) for z in (-half, half)], dtype=np.float64)
    faces = np.array([[0, 1, 3, 2], [4, 6, 7, 5], [0, 4, 5, 1], [2, 3, 7, 6], [0, 2, 6, 4], [1, 5, 7, 3]])
    return Surface(points, np.full(6, 4), faces.reshape(-1)), None


def plane(width, length, axis):
    x, y = width / 2, length / 2
    flat = np.array([[-x, -y, 0], [x, -y, 0], [x, y, 0], [-x, y, 0]], dtype=np.float64)
    order = {"X": [2, 1, 0], "Y": [0, 2, 1], "Z": [0, 1, 2]}[axis]
    points = flat[:, order]
    if axis != "Z":
        points = points[::-1]
    return Surface(points.copy(), np.array([4]), np.arange(4)), None
