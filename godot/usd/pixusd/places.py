"""Places in space. Matrices are for row vectors, as USD has them: a point goes on the left."""

import numpy as np

TINY = 1e-9


def matrix(value):
    """A USD matrix as numbers, or the identity when it can't be used."""
    result = np.array(value, dtype=np.float64).reshape(4, 4)
    return result if np.isfinite(result).all() else np.eye(4)


def to_app(up_axis, meters):
    """From a stage to the app, where Y points up and lengths are in meters."""
    turn = np.eye(4)
    if up_axis == "Z":
        turn[:3, :3] = [[1, 0, 0], [0, 0, -1], [0, 1, 0]]
    turn[:3, :3] *= meters
    return turn


def split(place):
    """Takes a matrix apart into what bends the shape itself, one size, and a turn with a place.

    A point goes through them in this order. The first is as near to nothing as it can be, so that copies of one
    object in several sizes share it.
    """
    linear = place[:3, :3]
    left, sizes, right = np.linalg.svd(linear)
    if sizes[0] < TINY:
        return np.eye(3), 0.0, np.eye(4)
    turn = left @ right
    if np.linalg.det(turn) < 0:
        # It is mirrored. That goes into the shape, since nothing can be turned into its mirror image.
        left = left.copy()
        left[:, 0] *= -1
        turn = left @ right
    bend = linear @ turn.T
    size = float(np.cbrt(sizes.prod())) if sizes[2] > sizes[0] * 1e-4 else float(sizes[0])
    bend = bend / size
    if np.abs(bend - np.eye(3)).max() < 1e-4:
        bend = np.eye(3)
    rigid = np.eye(4)
    rigid[:3, :3] = turn
    rigid[3, :3] = place[3, :3]
    return bend, size, rigid


def move(points, place):
    return points @ place[:3, :3] + place[3, :3]


def is_mirrored(linear):
    return np.linalg.det(linear[:3, :3]) < 0
