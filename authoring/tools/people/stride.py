"""How fast a travelling clip carries a body, measured from its planted feet, and the refusal of one that carries it backwards."""
import numpy as np
from scipy.spatial.transform import Rotation

# How near its lowest a foot counts as planted, in metres.
PLANTED = 0.015


class Backwards(Exception):
    """A clip's planted feet slide forward under the body, which therefore travels against the way it faces (+z)."""


def travel(gltf, accessor, animation, feet, hips):
    """The metres a second the clip travels forward (+z) when played in place, its body carried at an even pace: how fast its
    planted feet, the joints named feet, slide back under it. A clip that carries its hips along is held in place first."""
    nodes = gltf['nodes']
    parent = {child: index for index, node in enumerate(nodes) for child in node.get('children', [])}
    named = {node.get('name'): index for index, node in enumerate(nodes)}
    seconds = max(accessor(s['input'])[-1, 0] for s in animation['samplers'])
    times = np.arange(0, seconds, 1 / 120)
    keyed = {}
    for channel in animation['channels']:
        sampler = animation['samplers'][channel['sampler']]
        at, values = accessor(sampler['input'])[:, 0], accessor(sampler['output'])
        if channel['target']['path'] == 'rotation':
            values = values * np.where(np.cumprod(np.r_[1, np.sign((values[1:] * values[:-1]).sum(1))]) < 0, -1, 1)[:, None]
        keyed[channel['target']['node'], channel['target']['path']] = np.stack([np.interp(times, at, v) for v in values.T], axis=1)
    worlds = {}

    def world(node):
        """The node's turns and places over the clip."""
        if node not in worlds:
            turn = keyed.get((node, 'rotation'), np.tile(nodes[node].get('rotation', [0, 0, 0, 1]), (len(times), 1)))
            place = keyed.get((node, 'translation'), np.tile(nodes[node].get('translation', [0, 0, 0]), (len(times), 1)))
            turn = Rotation.from_quat(turn)
            if node in parent:
                above, origin = world(parent[node])
                turn, place = above * turn, above.apply(place) + origin
            worlds[node] = turn, place
        return worlds[node]

    way = world(named[hips])[1][:, 2]
    carried = (way[-1] - way[0]) / (times[-1] - times[0])
    paths = [world(named[foot])[1] for foot in feet]
    # How fast the body leaves each foot behind it, and how far each is off its lowest.
    leaves = np.array([carried - np.gradient(path[:, 2], times) for path in paths])
    lifts = np.array([path[:, 1] - path[:, 1].min() for path in paths])
    lower = np.median(np.take_along_axis(leaves, lifts.argmin(0)[None], 0))
    if lower <= 0:
        raise Backwards(f'its planted feet slide forward at {-lower:.2f} m/s, so it travels backwards')
    # A foot swinging forward is not planted, however low: a trotting hoof's joint is lowest as it lands.
    return float(np.mean([np.median(leave[back][lift[back] < lift[back].min() + PLANTED])
                          for leave, lift in zip(leaves, lifts) for back in [leave > 0]]))
