#!/usr/bin/env python3
"""splat-heraldry: a plain-tabard knight in each house's arms, painted once per house in a parahuman tabard's UV (rusty-dagger #11268).

A knight is baked with a plain, flat tabard, so the splats there carry only its folds and light. A house is one texture in
the UV of the parahuman tabard (rusty-parahuman's garment.tabard): the house's field everywhere and its charge on the chest of
the front and back panels, cut from its banner in media/heraldry. The same texture serves any knight fitted to the parahuman.
Each house ships as a variant of the knight, worn by seed like the townspeople's colour variants (#11269).

  fit ID          exports the parahuman from authoring/specs/people/heraldry.json (asset-studio `studio parahuman export-glb`)
                  and reposes its tabard onto the knight's shipped body: MPFB weights roll up to the body's Mixamo joints
                  (rusty-parahuman data/bone-map.json); the torso moves as one, each limb bone turns onto its target and
                  stretches along its own axis.
  label ID NPZ    takes the tabard label made on the shipped body (asset-pipeline tools/splat-rig/garment_recolour.py vote,
                  with label_fill.py's filled Gaussians): `share` per Gaussian in the body's order, and `label` counted as
                  wholly tabard where given.
  publish         writes each character's houses into the art pack, media/splat-people/heraldry/ID/HOUSE.glb and
                  hybrid/heraldry/ID/HOUSE.glb, and states them as the character's `variants` with their own palettes. Each
                  tabard Gaussian takes the house texel at its nearest point on the fitted shell, times its own shading
                  (its lightness over its colour cluster's median), on _COLOR and _ALBEDO alike; the hybrid base mesh's
                  tabard vertices take the house's field times their own shading, so thin splats show no other colour.
                  The GLBs are art: they never live in Git. Commit the payload, then ship them with
                  `scripts/data-sync.sh ship art`. Rerun fit, label and publish after splat-people.py or splat-hybrids.py
                  replaces a body: a fit or label made on other Gaussians is refused.

A character's variants have one owner: one listed here takes none from splat-variants.py, which refuses it too.

    authoring/tools/people/splat-heraldry.py fit npc-557
    authoring/tools/people/splat-heraldry.py label npc-557 tabard-32k-v2.npz
    authoring/tools/people/splat-heraldry.py publish
"""
import argparse
import importlib.util
import json
import os
import subprocess
import sys
from pathlib import Path

import numpy as np
from numba import njit
from PIL import Image
from scipy.spatial import cKDTree

spec_variants = importlib.util.spec_from_file_location('splat_variants', Path(__file__).with_name('splat-variants.py'))
splat_variants = importlib.util.module_from_spec(spec_variants)
spec_variants.loader.exec_module(splat_variants)
sv = splat_variants
read_glb, write_glb, palette = sv.read_glb, sv.write_glb, sv.palette

ROOT, PACK, MEDIA = sv.ROOT, sv.PACK, sv.MEDIA
SPEC = ROOT / 'authoring/specs/people/heraldry.json'
WORK = Path(os.environ.get('DAGGER_HERALDRY_WORK') or Path.home() / 'dev/rusty-dagger/local/art/heraldry')
BONE_MAP = Path(os.environ.get('RUSTY_PARAHUMAN') or Path.home() / 'dev/rusty-parahuman') / 'data/bone-map.json'
STUDIO = Path(os.environ.get('ASSET_STUDIO') or Path.home() / 'dev/asset-studio')   # studio runs its node worker from there
TEXTURE = 1024
DEVICE_HEIGHT, DEVICE_TOP = 0.36, 0.13   # the charge's height, and its top below the panel's top, on the raw parahuman (metres)


def load_spec():
    return json.loads(SPEC.read_text())


# ---------------------------------------------------------------- colour

def s2l(c):
    c = np.asarray(c, np.float64)
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)


def l2s(c):
    c = np.clip(c, 0, 1)
    return np.where(c <= 0.0031308, c * 12.92, 1.055 * c ** (1 / 2.4) - 0.055)


def smooth(a, b, x):
    t = np.clip((x - a) / (b - a), 0, 1)
    return t * t * (3 - 2 * t)


def shading(lin):
    """Each colour's luma over the median luma of its colour cluster (two clusters by OKLab hue, one if they sit close):
    the folds and light, without the field's colour."""
    lab = np.cbrt(lin @ sv.M1.T) @ sv.M2.T; ab = lab[:, 1:]
    centres = np.stack([np.percentile(ab, 10, 0), np.percentile(ab, 90, 0)])
    for _ in range(20):
        cluster = ((ab[:, None] - centres[None]) ** 2).sum(-1).argmin(1)
        centres = np.stack([ab[cluster == j].mean(0) if (cluster == j).any() else centres[j] for j in range(2)])
    if np.linalg.norm(centres[0] - centres[1]) < 0.04:
        cluster = np.zeros(len(ab), int)
    Y = lin @ np.array([0.2126, 0.7152, 0.0722]); s = np.ones(len(Y))
    for j in np.unique(cluster):
        m = cluster == j; s[m] = Y[m] / max(np.median(Y[m]), 1e-4)
    return np.clip(s, 0.2, 1.8)


# ---------------------------------------------------------------- the house texture

def charge(banner):
    """The banner's charge (linear rgb and alpha) and its field (linear rgb): the field is the banner's top band, the charge
    whatever inside the banner's border differs from it."""
    im = np.asarray(Image.open(banner).convert('RGBA'), np.float64) / 255
    H, W = im.shape[:2]
    lin = s2l(im[..., :3]); lab = np.cbrt(lin @ sv.M1.T) @ sv.M2.T
    band = (slice(int(H * 0.05), int(H * 0.09)), slice(int(W * 0.1), int(W * 0.9)))
    field_lab = np.median(lab[band].reshape(-1, 3), 0); field = np.median(lin[band].reshape(-1, 3), 0)
    inner = np.zeros((H, W), bool); inner[int(H * 0.04):int(H * 0.76), int(W * 0.07):int(W * 0.93)] = True
    a = smooth(0.06, 0.14, np.linalg.norm(lab - field_lab, axis=-1)) * inner * (im[..., 3] > 0.5)
    ys, xs = np.where(a > 0.5)
    y0, y1, x0, x1 = ys.min(), ys.max() + 1, xs.min(), xs.max() + 1
    return np.concatenate([lin[y0:y1, x0:x1], a[y0:y1, x0:x1, None]], -1), field


def sample(img, u, v):
    """Bilinear sample of img (h, w, c) at u, v in 0..1; zeros outside."""
    h, w = img.shape[:2]
    x = u * w - 0.5; y = v * h - 0.5
    inside = (u >= 0) & (u <= 1) & (v >= 0) & (v <= 1)
    x0 = np.clip(np.floor(x).astype(int), 0, w - 1); y0 = np.clip(np.floor(y).astype(int), 0, h - 1)
    x1 = np.clip(x0 + 1, 0, w - 1); y1 = np.clip(y0 + 1, 0, h - 1)
    fx = np.clip(x - x0, 0, 1)[:, None]; fy = np.clip(y - y0, 0, 1)[:, None]
    out = img[y0, x0] * (1 - fx) * (1 - fy) + img[y0, x1] * fx * (1 - fy) + img[y1, x0] * (1 - fx) * fy + img[y1, x1] * fx * fy
    return out * inside[:, None]


@njit(cache=True)
def _raster(UV, V, F, T, pos, hit):
    """Each texel of a T x T texture its surface point, through the UV triangles (a little past each edge, so seams get paint)."""
    for f in range(F.shape[0]):
        i, j, k = F[f, 0], F[f, 1], F[f, 2]
        ax, ay = UV[i, 0] * T, UV[i, 1] * T; bx, by = UV[j, 0] * T, UV[j, 1] * T; cx, cy = UV[k, 0] * T, UV[k, 1] * T
        d = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy)
        if abs(d) < 1e-12:
            continue
        x0 = max(0, int(min(ax, bx, cx))); x1 = min(T - 1, int(max(ax, bx, cx)) + 1)
        y0 = max(0, int(min(ay, by, cy))); y1 = min(T - 1, int(max(ay, by, cy)) + 1)
        for y in range(y0, y1 + 1):
            for x in range(x0, x1 + 1):
                px, py = x + 0.5, y + 0.5
                l0 = ((by - cy) * (px - cx) + (cx - bx) * (py - cy)) / d
                l1 = ((cy - ay) * (px - cx) + (ax - cx) * (py - cy)) / d
                l2 = 1 - l0 - l1
                if l0 < -0.02 or l1 < -0.02 or l2 < -0.02:
                    continue
                if hit[y, x] and min(l0, l1, l2) < 0:
                    continue
                for c in range(3):
                    pos[y, x, c] = l0 * V[i, c] + l1 * V[j, c] + l2 * V[k, c]
                hit[y, x] = True


def paint(raw, banner):
    """The house's texture in tabard UV (linear rgb) and its field: the field everywhere, the charge placed by metres on the
    chest of each panel of the raw parahuman tabard, upright and facing out."""
    V, UV, F = raw
    crop, field = charge(banner)
    pos = np.zeros((TEXTURE, TEXTURE, 3)); hit = np.zeros((TEXTURE, TEXTURE), np.bool_)
    _raster(UV, V, F.astype(np.int64), TEXTURE, pos, hit)
    img = np.tile(field, (TEXTURE, TEXTURE, 1)).astype(np.float64)
    zc = np.median(V[:, 2]); width = DEVICE_HEIGHT * crop.shape[1] / crop.shape[0]
    ys, xs = np.where(hit); p = pos[ys, xs]
    for front in (True, False):
        side = (p[:, 2] > zc) if front else (p[:, 2] <= zc)
        panel = V[(V[:, 2] > zc) if front else (V[:, 2] <= zc)]
        top = panel[:, 1].max() - DEVICE_TOP; cx = np.median(panel[:, 0])
        # the charge's column grows to the viewer's right (+x seen from the front, -x from behind), its row downward
        cu = (p[:, 0] - cx) * (1 if front else -1) / width + 0.5; cv = (top - p[:, 1]) / DEVICE_HEIGHT
        m = side & (cu >= 0) & (cu <= 1) & (cv >= 0) & (cv <= 1)
        c = sample(crop, cu[m], cv[m])
        img[ys[m], xs[m]] = img[ys[m], xs[m]] * (1 - c[:, 3:]) + c[:, :3] * c[:, 3:]
    return img, field


# ---------------------------------------------------------------- fit

CHILD = {'Hips': 'Spine', 'Spine': 'Spine1', 'Spine1': 'Spine2', 'Spine2': 'Neck', 'Neck': 'Head',
         'LeftShoulder': 'LeftArm', 'LeftArm': 'LeftForeArm', 'LeftForeArm': 'LeftHand',
         'RightShoulder': 'RightArm', 'RightArm': 'RightForeArm', 'RightForeArm': 'RightHand',
         'LeftUpLeg': 'LeftLeg', 'LeftLeg': 'LeftFoot', 'LeftFoot': 'LeftToeBase',
         'RightUpLeg': 'RightLeg', 'RightLeg': 'RightFoot', 'RightFoot': 'RightToeBase'}
TERMINAL = {'Head': 'Neck', 'LeftHand': 'LeftForeArm', 'RightHand': 'RightForeArm', 'LeftToeBase': 'LeftFoot', 'RightToeBase': 'RightFoot'}
TORSO = {'Hips', 'Spine', 'Spine1', 'Spine2', 'Neck', 'Head', 'LeftShoulder', 'RightShoulder'}


def tabard_of(gltf, binary):
    """The parahuman's garment.tabard: positions, UVs, triangles, and its node."""
    node = next(n for n in gltf['nodes'] if n.get('name') == 'garment.tabard')
    prim = gltf['meshes'][node['mesh']]['primitives'][0]; attrs = prim['attributes']
    V = sv.accessor(gltf, binary, attrs['POSITION']).astype(np.float64)
    UV = sv.accessor(gltf, binary, attrs['TEXCOORD_0']).astype(np.float64)
    return (V, UV, sv.accessor(gltf, binary, prim['indices']).reshape(-1, 3)), node, attrs


def bind_joints(gltf, binary, skin):
    """A skin's joint names and their bind matrices (joint to model)."""
    s = gltf['skins'][skin]
    inverse = sv.accessor(gltf, binary, s['inverseBindMatrices']).reshape(-1, 4, 4).transpose(0, 2, 1)
    return [gltf['nodes'][n]['name'] for n in s['joints']], np.linalg.inv(inverse)


def rot_between(a, b):
    a = a / np.linalg.norm(a); b = b / np.linalg.norm(b); v = np.cross(a, b); c = float(a @ b)
    if np.linalg.norm(v) < 1e-9:
        return np.eye(3) if c > 0 else -np.eye(3)
    K = np.array([[0, -v[2], v[1]], [v[2], 0, -v[0]], [-v[1], v[0], 0]])
    return np.eye(3) + K + K @ K / (1 + c)


def frame(up, lateral):
    u = up / np.linalg.norm(up); l = lateral - (lateral @ u) * u; l /= np.linalg.norm(l)
    return np.stack([l, u, np.cross(l, u)], 1)


def fitted_tabard(parahuman, body):
    """The parahuman tabard reposed onto the body's bind skeleton: (posed V, UV, F)."""
    P, Pbin = read_glb(parahuman); T, Tbin = read_glb(body)
    bone_map = json.loads(BONE_MAP.read_text())
    names, TB = bind_joints(T, Tbin, 0)
    bare = [n.split(':', 1)[-1] for n in names]; target = {b: TB[i][:3, 3] for i, b in enumerate(bare)}
    primary, to_mixamo = {}, {}
    for joint in bone_map['joints']:
        b = joint['id'].split(':', 1)[1]
        if b in bare:
            primary[b] = joint['mpfb'][0] if joint['mpfb'][0] != 'Root' else 'pelvis'
            to_mixamo.update({m: b for m in joint['mpfb']})
    parent = {P['nodes'][c]['name']: n['name'] for n in P['nodes'] for c in n.get('children', [])}

    def rollup(name):
        while name is not None and name not in to_mixamo:
            name = parent.get(name)
        return to_mixamo.get(name, 'Hips')
    heads = {}
    for s in range(len(P['skins'])):
        for n, B in zip(*bind_joints(P, Pbin, s)):
            heads.setdefault(n, B[:3, 3])
    source = {b: heads[primary[b]] for b in primary}
    Rt = frame(target['Neck'] - target['Hips'], target['LeftArm'] - target['RightArm']) @ \
        frame(source['Neck'] - source['Hips'], source['LeftArm'] - source['RightArm']).T
    g = np.linalg.norm(target['Neck'] - target['Hips']) / np.linalg.norm(source['Neck'] - source['Hips'])
    X = np.zeros((len(bare), 4, 4)); linear = {}
    for i, b in enumerate(bare):
        if b in TORSO:
            L = g * Rt; head_p, head_t = source['Hips'], target['Hips']
        elif b in CHILD:
            dp = source[CHILD[b]] - source[b]; dt = target[CHILD[b]] - target[b]; d = dp / np.linalg.norm(dp)
            L = rot_between(dp, dt) @ (g * (np.eye(3) - np.outer(d, d)) + np.linalg.norm(dt) / np.linalg.norm(dp) * np.outer(d, d))
            head_p, head_t = source[b], target[b]
        else:
            continue
        linear[b] = L; X[i] = np.eye(4); X[i][:3, :3] = L; X[i][:3, 3] = head_t - L @ head_p
    for i, b in enumerate(bare):
        if b in TERMINAL:   # hands and toes take their parent's turn at their own head, unstretched
            R = linear[TERMINAL[b]]; R = R / np.cbrt(abs(np.linalg.det(R))) * g
            X[i] = np.eye(4); X[i][:3, :3] = R; X[i][:3, 3] = target[b] - R @ source[b]
    (V, UV, F), node, attrs = tabard_of(P, Pbin)
    skin = P['skins'][node['skin']]; to_target = np.array([bare.index(rollup(P['nodes'][k]['name'])) for k in skin['joints']])
    J = np.concatenate([sv.accessor(P, Pbin, attrs[k]).astype(int) for k in ('JOINTS_0', 'JOINTS_1') if k in attrs], 1)
    W = []
    for k in ('WEIGHTS_0', 'WEIGHTS_1'):
        if k in attrs:
            top = {5126: 1.0, 5121: 255.0, 5123: 65535.0}[P['accessors'][attrs[k]]['componentType']]
            W.append(sv.accessor(P, Pbin, attrs[k]).astype(np.float64) / top)
    W = np.concatenate(W, 1); Jt = to_target[J]
    weights = np.zeros((len(V), len(bare)))
    np.add.at(weights, (np.repeat(np.arange(len(V)), Jt.shape[1]), Jt.ravel()), W.ravel())
    top4 = np.argsort(-weights, 1)[:, :4]; w4 = np.take_along_axis(weights, top4, 1); w4 /= np.maximum(w4.sum(1, keepdims=True), 1e-9)
    Xv = np.einsum('vk,vkab->vab', w4, X[top4])
    print('torso scale', round(float(g), 3))
    return np.einsum('vab,vb->va', Xv[:, :3, :3], V) + Xv[:, :3, 3], UV, F


def cmd_fit(a):
    spec = load_spec(); body = sv.body_path(a.id); out = WORK / a.id; out.mkdir(parents=True, exist_ok=True)
    config = WORK / 'parahuman.json'; parahuman = WORK / 'parahuman.glb'
    config.write_text(json.dumps(spec['parahuman']))
    subprocess.run(['studio', 'parahuman', 'export-glb', '--config-json', str(config), '--surface', 'styled', '--quality', 'medium',
                    '--out', str(parahuman)], check=True, stdout=subprocess.DEVNULL, cwd=STUDIO)
    V, UV, F = fitted_tabard(parahuman, body)
    raw, _, _ = tabard_of(*read_glb(parahuman))
    np.savez(out / 'fit.npz', V=V, UV=UV, F=F, raw=raw[0], gaussians_sha256=sv.gaussians_digest(*read_glb(body)))
    print(a.id, 'tabard', len(V), 'vertices fitted to', body.name)


def cmd_label(a):
    body = sv.body_path(a.id); gltf, binary = read_glb(body); n = gltf['accessors'][sv.primitives(gltf)[0]['attributes']['POSITION']]['count']
    given = np.load(a.npz); share = given['share'].astype(np.float64)
    if len(share) != n:
        raise SystemExit(f'{a.npz} labels {len(share)} Gaussians; {a.id} has {n}')
    if 'label' in given:
        share = np.maximum(share, given['label'].astype(np.float64))
    out = WORK / a.id; out.mkdir(parents=True, exist_ok=True)
    np.savez(out / 'tabard.npz', share=share.astype(np.float32), gaussians_sha256=sv.gaussians_digest(gltf, binary))
    print(a.id, 'tabard', int((share > 0.5).sum()), 'of', n, 'Gaussians')


# ---------------------------------------------------------------- publish

def made_on(path, body, what):
    data = np.load(path)
    if str(data['gaussians_sha256']) != sv.gaussians_digest(*read_glb(body)):
        raise SystemExit(f'{path} was made on other Gaussians: run {what} again')
    return data


def shell_uv(fit, points):
    """Each point's UV at its nearest point on the fitted shell (dense samples of it), and the distance."""
    V, UV, F = fit['V'], fit['UV'], fit['F']
    rng = np.random.default_rng(0)
    area = 0.5 * np.linalg.norm(np.cross(V[F[:, 1]] - V[F[:, 0]], V[F[:, 2]] - V[F[:, 0]]), axis=1)
    tri = rng.choice(len(F), 400000, p=area / area.sum()); r1 = np.sqrt(rng.random(len(tri))); r2 = rng.random(len(tri))
    b = np.stack([1 - r1, r1 * (1 - r2), r1 * r2], 1)
    near_d, near = cKDTree(np.einsum('nk,nkd->nd', b, V[F[tri]])).query(points, workers=-1)
    return np.einsum('nk,nkd->nd', b, UV[F[tri]])[near], near_d


def dress(source, target, tex, field, guv, share):
    """source's body in one house: the tabard Gaussians' _COLOR and _ALBEDO, and a hybrid base mesh's tabard vertices."""
    gltf, binary = read_glb(source); binary = bytearray(binary); splat, mesh = sv.primitives(gltf)
    attrs = splat['attributes']; weight = smooth(0.35, 0.65, share)[:, None]; house = sample(tex, guv[:, 0], guv[:, 1])
    for attribute in ('_COLOR', '_ALBEDO'):
        values = sv.accessor(gltf, binary, attrs[attribute]); lin = s2l(values[:, :3] / 255)
        shade = np.ones(len(lin)); on = share > 0.05; shade[on] = shading(lin[on])
        values[:, :3] = np.round(l2s(lin * (1 - weight) + house * shade[:, None] * weight) * 255)
        sv.put(gltf, binary, attrs[attribute], values)
    if mesh is not None:
        if 'baseColorTexture' in gltf['materials'][mesh['material']].get('pbrMetallicRoughness', {}):
            raise SystemExit(f'{source} has a textured base mesh; this paints vertex-coloured ones (COLOR_0) only')
        colour = sv.accessor(gltf, binary, attrs['_COLOR']); means = sv.accessor(gltf, binary, attrs['POSITION']).astype(np.float64)
        positions = sv.accessor(gltf, binary, mesh['attributes']['POSITION']).astype(np.float64)
        a = gltf['accessors'][mesh['attributes']['COLOR_0']]; top = {5126: 1.0, 5121: 255.0, 5123: 65535.0}[a['componentType']]
        values = sv.accessor(gltf, binary, mesh['attributes']['COLOR_0']).astype(np.float64); lin = values[:, :3] / top   # linear
        # a vertex is as much tabard as the 8 nearest opaque Gaussians within 4 cm say, nearer ones counting more
        opaque = colour[:, 3] > 0.3 * 255
        near_d, near = cKDTree(means[opaque]).query(positions, k=8, distance_upper_bound=0.04)
        found = np.isfinite(near_d); near = np.where(found, near, 0); w = np.where(found, 1 / np.maximum(near_d, 0.004), 0)
        vertex = smooth(0.35, 0.65, (share[opaque][near] * w).sum(1) / np.maximum(w.sum(1), 1e-9)) * found.any(1)
        shade = np.ones(len(lin)); on = vertex > 0.01; shade[on] = shading(lin[on])
        values[:, :3] = (lin * (1 - vertex[:, None]) + field * shade[:, None] * vertex[:, None]) * top
        sv.put(gltf, binary, mesh['attributes']['COLOR_0'], values if top == 1.0 else np.round(values))
    target.parent.mkdir(parents=True, exist_ok=True); write_glb(target, gltf, bytes(binary))


def cmd_publish(a):
    spec = load_spec(); coloured = sv.load_spec()['characters']
    payload_path = PACK / 'payload.json'; payload = json.loads(payload_path.read_text())
    characters = payload['artReplacements']['splatPeople']['characters']; stated = set()
    parahuman = WORK / 'parahuman.glb'
    raw = tabard_of(*read_glb(parahuman))[0]
    for cid, character in spec['characters'].items():
        if cid in coloured:
            raise SystemExit(f'{cid} has colour variants in {sv.SPEC.name}: a character takes its variants from one tool')
        body = sv.body_path(cid)
        fit = made_on(WORK / cid / 'fit.npz', body, 'fit'); share = made_on(WORK / cid / 'tabard.npz', body, 'label')['share'].astype(np.float64)
        if not np.array_equal(fit['raw'], raw[0]):
            raise SystemExit(f'{cid} was fitted to another parahuman: run fit again')
        gltf, binary = read_glb(body); means = sv.accessor(gltf, binary, sv.primitives(gltf)[0]['attributes']['POSITION']).astype(np.float64)
        guv, gap = shell_uv(fit, means)
        print(cid, 'tabard Gaussians', int((share > 0.5).sum()), 'from the shell: median mm', round(1000 * float(np.median(gap[share > 0.5])), 1))
        listed = []
        for house in character['houses']:
            tex, field = paint(raw, PACK / spec['houses'][house])
            Image.fromarray(np.round(l2s(tex) * 255).astype(np.uint8)).save(WORK / cid / f'{house}-tabard.png')
            plain, drawn = (MEDIA / folder / 'heraldry' / cid / f'{house}.glb' for folder in ('', 'hybrid'))
            dress(body, plain, tex, field, guv, share)
            item = {'name': house, 'body': sv.entry_of(plain)}
            if 'hybrid' in characters[cid]:
                hybrid = sv.body_path(cid, hybrid=True)
                if sv.gaussians_digest(*read_glb(hybrid)) != sv.gaussians_digest(*read_glb(body)):
                    raise SystemExit(f'{hybrid} carries other Gaussians than {body.name}: publish the hybrid again (splat-hybrids.py)')
                dress(hybrid, drawn, tex, field, guv, share)
                item['hybrid'] = sv.entry_of(drawn)
            item['palette'] = palette(plain)
            listed.append(item); stated |= {plain, drawn}
        characters[cid]['variants'] = listed
        print(cid, [v['name'] for v in listed])
    for folder in (MEDIA / 'heraldry', MEDIA / 'hybrid' / 'heraldry'):
        for stale in folder.rglob('*.glb') if folder.exists() else []:
            if stale not in stated:
                stale.unlink()
    payload_path.write_text(json.dumps(payload, indent=1, ensure_ascii=False) + '\n')


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest='cmd', required=True)
    sub.add_parser('fit').add_argument('id')
    p = sub.add_parser('label'); p.add_argument('id'); p.add_argument('npz')
    sub.add_parser('publish')
    a = ap.parse_args()
    {'fit': cmd_fit, 'label': cmd_label, 'publish': cmd_publish}[a.cmd](a)


if __name__ == '__main__':
    main()
