"""
The arms' pixel paint: flat texels in a few hand-set ramps, as the classic sprites were, on an atlas of its own.

Each part of the arms is one material, so nothing has to be guessed from a map: the parts' normals give the light to paint
in, from over the back of the hand, the side of the arm the view sees most, and the parahuman's own texture gives the small
forms (nails, creases, seams) as light and dark.
"""
import numpy as np


def ramp(*colours):
    return np.array(colours, dtype=np.float32) / 255


# Each material's ramp from dark to light, sRGB 0-1. Skin follows the refreshed paper doll's arm, its shadows warmed.
RAMPS = {
    "skin": ramp((46, 28, 22), (76, 48, 34), (104, 70, 48), (132, 94, 64), (160, 118, 84), (186, 144, 108), (212, 174, 140)),
    "cloth": ramp((44, 37, 37), (68, 57, 52), (92, 79, 68), (118, 103, 85), (142, 126, 103), (166, 150, 123), (190, 176, 146)),
    "wool": ramp((28, 25, 24), (42, 37, 33), (58, 51, 44), (74, 66, 55), (90, 80, 66)),
    "leather": ramp((24, 15, 13), (42, 26, 20), (62, 40, 28), (84, 56, 37), (108, 75, 49), (134, 98, 66)),
    "mail": ramp((30, 30, 34), (54, 54, 58), (84, 84, 88), (118, 118, 120), (156, 156, 154), (200, 200, 192)),
    "iron": ramp((26, 26, 30), (46, 46, 51), (70, 70, 75), (100, 100, 103), (138, 138, 137), (184, 184, 178)),
}
# How the tone of a texel is made: a floor, the light's share, and how far the part's own texture moves it.
LIGHT_FLOOR = .2
LIGHT_SHARE = .62
# The least of the light a part gets. A palm faces away from it, and unlifted turns up for a spell as if on another hand.
LIT = {"skin": .5}
DETAIL_SHARE = {"skin": .5, "cloth": .3, "wool": .2, "leather": .45, "mail": 0, "iron": .22}
# How deep a material folds, and how far apart its folds lie (metres, around the limb and down it).
FOLDS = {"cloth": .17, "wool": .14, "leather": .06}
FOLD_CELL = (.09, .09, .016)
DITHER = .1
# The rings of mail, as steps of the ramp in dotted rows that step sideways: anything bolder draws as a chequerboard.
RINGS = np.array(((1, 0, 0, 0), (-1, 0, -1, 0), (0, 0, 1, 0), (0, -1, 0, -1)))
BAYER = np.array(((0, 8, 2, 10), (12, 4, 14, 6), (3, 11, 1, 9), (15, 7, 13, 5)), dtype=np.float32) / 16 - .47


def inside(image, here, radius):
    """`image` blurred over the texels `here` alone."""
    weight = here.astype(np.float32)
    total = image * weight
    for _ in range(2):
        for axis in (0, 1):
            total = sum(np.roll(total, shift, axis) for shift in range(-radius, radius + 1))
            weight = sum(np.roll(weight, shift, axis) for shift in range(-radius, radius + 1))
    return total / np.maximum(weight, 1e-6)


def clusters(steps, here):
    """`steps` with lone texels gone: each takes the median of itself and its four neighbours, which keeps thin lines."""
    around = [steps]
    for shift in (-1, 1):
        for axis in (0, 1):
            around.append(np.where(np.roll(here, shift, axis), np.roll(steps, shift, axis), steps))
    return np.median(around, axis=0).astype(int)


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


def paint(kinds, light, detail, along):
    """
    The painted atlas, sRGB 0-1, its empty texels filled from their neighbours: `kinds` names each texel's material (empty
    where no mesh is), `light` is how squarely it faces the light (-1 to 1), `detail` its own texture's value (0 to 1) and
    `along` where it lies on its limb, the last axis down it (metres), for the folds.
    """
    size = kinds.shape[0]
    tile = (size // 4, size // 4)
    out, filled = np.zeros((size, size, 3), dtype=np.float32), kinds != ""
    for kind, colours in RAMPS.items():
        here = kinds == kind
        if not here.any():
            continue
        # Small forms only: what the texture is against its own surroundings, as a share of it.
        around = inside(detail, here, 6)
        small = np.clip((detail - around) / np.maximum(around, .05), -1, 1)
        least = LIT.get(kind, 0)
        tone = LIGHT_FLOOR + (least + (1 - least) * (inside(light, here, 1) * .5 + .5)) * LIGHT_SHARE + small * DETAIL_SHARE[kind]
        if kind in FOLDS:
            points = along[here]
            # Folds run slantwise round the limb, so they never read as rings.
            slant = points + np.stack([np.zeros(len(points)), np.zeros(len(points)), points[:, 0] * .35], axis=1)
            tone[here] += (lattice_noise(slant, np.array(FOLD_CELL), 7) - .5) * 2 * FOLDS[kind]
        steps = np.clip(tone * (len(colours) - 1) + np.tile(BAYER, tile) * DITHER, 0, len(colours) - 1).round().astype(int)
        steps = clusters(steps, here)
        if kind == "mail":
            steps = np.clip(steps + np.tile(RINGS, tile), 0, len(colours) - 1)
        out[here] = colours[steps[here]]
    # A texel beside an island takes its colour, so the nearest sample at its edge never reads the empty sheet.
    for _ in range(3):
        grown = filled.copy()
        for axis, shift in ((0, 1), (0, -1), (1, 1), (1, -1)):
            near = np.roll(filled, shift, axis) & ~grown
            out[near] = np.roll(out, shift, axis)[near]
            grown |= near
        filled = grown
    return out
