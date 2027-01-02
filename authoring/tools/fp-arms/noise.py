"""Smooth noise with numpy alone, for the fur the claw arms wear."""
import numpy as np


def lattice_noise(points, cell, seed):
    """Smooth noise from 0 to 1 at `points` (N, 3), its features about `cell` across on each axis."""
    grid = np.random.default_rng(seed).random((64, 64, 64))
    scaled = points / cell
    low = np.floor(scaled).astype(int)
    t = scaled - low
    t = t * t * (3 - 2 * t)
    total = np.zeros(len(points))
    for corner in range(8):
        offset = np.array([corner & 1, corner >> 1 & 1, corner >> 2 & 1])
        at = (low + offset) % 64
        total += np.prod(np.where(offset, t, 1 - t), axis=1) * grid[at[:, 0], at[:, 1], at[:, 2]]
    return total
