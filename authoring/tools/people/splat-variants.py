#!/usr/bin/env python3
"""splat-variants: the townspeople's colour variants, one garment or two recoloured on a shipped body (rusty-dagger #11269).

A street shows the same villager in different colours. A variant is the character's shipped body with one or two large,
plain garments recoloured in OKLCH, with nothing rebaked: binding, rig, eyes, modesty groups, skirt and fits stay the
character's own. The garments and edits are authored in authoring/specs/people/garment-variants.json, which says, per
character, each garment's SAM3 text prompt and each variant's edits, and which variants Patch kept.

  label ID [GARMENT...]   finds each garment on the shipped body (media/splat-people/ID.glb): the body is rendered from
                          VIEWS around it (the same EWA splatting the game approximates, on the CPU), SAM3.1 masks the
                          garment in every view from its prompt on the lab ComfyUI, and every Gaussian is labelled garment
                          when more than half its visible weight (T x alpha) in the voting views falls inside the masks;
                          never-seen ones take their 8 nearest seen neighbours' share. The held-out views score it (IoU
                          against their masks); a label under MIN_IOU is reported and its variants refused. A label
                          holds while the body's Gaussians do (a rebinding that rewrites only skin weights keeps it).
  make ID                 writes each variant: the labelled Gaussians' _COLOR and _ALBEDO edited (hue set or turned, chroma
                          scaled, lightness moved about the garment's mean with its spread scaled; saturated trim of
                          another hue kept), on the plain body and the hybrid body's splats alike, and the hybrid base
                          mesh's colour texture edited the same way where the garment lies over it (texels take the label
                          of the Gaussians nearest their surface point). Then a sheet of the original beside its variants.
  review DIR [ID...]      writes one image per variant into DIR, the original beside it, for Patch to mark on the Hub
                          (studio review create --dir DIR); mark the ones he keeps "kept": true in the spec.
  publish                 writes every kept variant into the art pack, media/splat-people/variants/ID/NAME.glb and
                          hybrid/variants/ID/NAME.glb (a content path takes no ~), and states it in the character's `variants` with its own palette.
                          A character in authoring/specs/people/heraldry.json takes its variants from splat-heraldry.py instead.
                          The GLBs are art: they never live in Git. Commit the payload, then ship them with
                          `scripts/data-sync.sh ship art`. Rerun it after splat-people.py or splat-hybrids.py replace a
                          body, since a variant is made from the body as it stands.

What holds (asset-pipeline docs/splat-garment-recolour.md): hue turns at about the same lightness and light-to-dark
changes are clean; high chroma clips in sRGB, worst for yellows; dark to light flattens the cloth, so keep lifts small.

    authoring/tools/people/splat-variants.py label 392 blouse
    authoring/tools/people/splat-variants.py make 392
"""
import argparse
import hashlib
import importlib.util
import io
import json
import os
import shutil
import struct
import sys
import time
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

import numpy as np
from numba import njit
from PIL import Image, ImageDraw, ImageFont
from scipy.spatial import cKDTree

ROOT = Path(__file__).resolve().parents[3]
PACK = ROOT / 'content/worldrpg/packs/daggerfall.art-replacements'
MEDIA = PACK / 'media/splat-people'
SPEC = ROOT / 'authoring/specs/people/garment-variants.json'
WORK = Path(os.environ.get('DAGGER_VARIANTS_WORK') or Path.home() / 'dev/rusty-dagger/local/art/garment-variants')
LAB = os.environ.get('DAGGER_SAM3_LAB', 'http://192.168.1.20:8188')
# Views: (elevation, azimuths) about the body, which faces +z. The voting views see it all round and from above and
# below; the held-out ones sit between them and only score the label.
VOTE = [(0, range(0, 360, 22)), (30, range(11, 360, 45)), (-25, range(11, 360, 45)), (60, range(0, 360, 90))]
HELD = [(12, range(22, 360, 45))]
SIZE, FOV, AIM = 768, 30.0, (0.0, 0.89, 0.0)
MIN_IOU = 0.85
TRIM_CHROMA = 0.06
BACKDROP = (0.5, 0.5, 0.5)
spec_people = importlib.util.spec_from_file_location('splat_people', Path(__file__).with_name('splat-people.py'))
splat_people = importlib.util.module_from_spec(spec_people)
sys.path.insert(0, str(Path(__file__).parent))
spec_people.loader.exec_module(splat_people)
read_glb, write_glb, palette = splat_people.read_glb, splat_people.write_glb, splat_people.palette


# ---------------------------------------------------------------- colour (OKLab, sRGB)

M1 = np.array([[0.4122214708, 0.5363325363, 0.0514459929], [0.2119034982, 0.6806995451, 0.1073969566], [0.0883024619, 0.2817188376, 0.6299787005]])
M2 = np.array([[0.2104542553, 0.7936177850, -0.0040720468], [1.9779984951, -2.4285922050, 0.4505937099], [0.0259040371, 0.7827717662, -0.8086757660]])


def to_oklab(rgb):
    c = np.clip(np.asarray(rgb, float), 0, 1)
    return np.cbrt(np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4) @ M1.T) @ M2.T


def linear_of(lab):
    return ((lab @ np.linalg.inv(M2).T) ** 3) @ np.linalg.inv(M1).T


def to_rgb(lab):
    c = np.clip(linear_of(lab), 0, 1)
    return np.where(c <= 0.0031308, 12.92 * c, 1.055 * np.power(c, 1 / 2.4) - 0.055)


def lch(lab):
    return lab[..., 0], np.hypot(lab[..., 1], lab[..., 2]), np.degrees(np.arctan2(lab[..., 2], lab[..., 1])) % 360


def edit(rgb, inside, edit_spec, reference=None):
    """rgb (N,3 in 0..1) with the inside ones recoloured by one edit: hue set (to_hue) or turned (hue), chroma scaled (and
    raised by C_shift), lightness
    moved by L_shift about the garment's mean with its spread scaled by L_scale. Trim stays: saturated, more than keep_trim
    degrees of hue from the garment, or more saturated than keep_vivid whatever its hue. The garment's mean hue and lightness come from reference (rgb of the garment) when given.
    Returns the new rgb, how many changed and how many left the sRGB gamut before clipping."""
    lab = to_oklab(rgb); L, C, h = lch(lab)
    ref = to_oklab(reference) if reference is not None else lab[inside]
    sel = inside.copy()
    if (trim := edit_spec.get('keep_trim')) is not None:
        mean_hue = float(np.degrees(np.arctan2(np.median(ref[:, 2]), np.median(ref[:, 1]))) % 360)
        sel &= ~((np.abs((h - mean_hue + 180) % 360 - 180) > trim) & (C > TRIM_CHROMA))
    if (vivid := edit_spec.get('keep_vivid')) is not None:   # bright trim of the garment's own hue family (a white tunic's orange hem)
        sel &= ~(C > vivid)
    L2, C2, h2 = L.copy(), C.copy(), h.copy()
    if 'to_hue' in edit_spec:
        h2[sel] = edit_spec['to_hue']
    else:
        h2[sel] = (h[sel] + edit_spec.get('hue', 0)) % 360
    C2[sel] = C[sel] * edit_spec.get('chroma', 1.0) + edit_spec.get('C_shift', 0.0)   # a shift tints white and grey cloth
    shift, spread = edit_spec.get('L_shift', 0.0), edit_spec.get('L_scale', 1.0)
    if shift or spread != 1:
        mean = float(ref[:, 0].mean()); L2[sel] = mean + shift + (L[sel] - mean) * spread
    lab2 = np.stack([L2, C2 * np.cos(np.radians(h2)), C2 * np.sin(np.radians(h2))], -1)
    lin = linear_of(lab2[sel])
    clipped = int(((lin < -0.01) | (lin > 1.01)).any(1).sum())
    out = rgb.copy(); out[sel] = to_rgb(lab2[sel])
    return out, int(sel.sum()), clipped


# ---------------------------------------------------------------- GLB

COMPONENTS = {5121: np.uint8, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}
WIDTH = {'SCALAR': 1, 'VEC2': 2, 'VEC3': 3, 'VEC4': 4, 'MAT4': 16}


def accessor(gltf, binary, index):
    a = gltf['accessors'][index]; view = gltf['bufferViews'][a['bufferView']]
    start = view.get('byteOffset', 0) + a.get('byteOffset', 0)
    return np.frombuffer(binary, COMPONENTS[a['componentType']], a['count'] * WIDTH[a['type']], start).reshape(a['count'], -1).copy()


def put(gltf, binary, index, values):
    """Writes values over an accessor of the same size, in place (binary is a bytearray)."""
    a = gltf['accessors'][index]; view = gltf['bufferViews'][a['bufferView']]
    if view.get('byteStride') not in (None, values.itemsize * values.shape[1]):
        raise SystemExit(f'accessor {index} is interleaved; this writes only packed accessors')
    data = np.ascontiguousarray(values, COMPONENTS[a['componentType']]).tobytes()
    start = view.get('byteOffset', 0) + a.get('byteOffset', 0)
    binary[start:start + len(data)] = data


def with_view(gltf, binary, view_index, data):
    """The binary with one buffer view's bytes replaced (any length): views are laid out again in order, 4-byte aligned."""
    views = gltf['bufferViews']; out = bytearray()
    for i, view in enumerate(views):
        start = view.get('byteOffset', 0)
        chunk = data if i == view_index else binary[start:start + view['byteLength']]
        out += b'\0' * (-len(out) % 4)
        view['byteOffset'] = len(out); view['byteLength'] = len(chunk); out += chunk
    gltf['buffers'][0]['byteLength'] = len(out)
    return out


def primitives(gltf):
    """The splat primitive (points with _COLOR) and the hybrid base mesh's (triangles), or None."""
    splat = mesh = None
    for m in gltf['meshes']:
        for p in m['primitives']:
            if p.get('mode') == 0 and '_COLOR' in p['attributes']:
                splat = p
            elif p.get('mode', 4) == 4:
                mesh = p
    return splat, mesh


def splats(gltf, binary):
    """The body's Gaussians at rest, in the renderer's terms (quaternions w first, log scales, logit opacities, rgb 0..1)."""
    attrs = primitives(gltf)[0]['attributes']
    colour = accessor(gltf, binary, attrs['_COLOR']).astype(np.float64) / 255
    q = accessor(gltf, binary, attrs['_ROTATION']).astype(np.float64)
    alpha = np.clip(colour[:, 3], 1e-4, 1 - 1e-4)
    return {'means': accessor(gltf, binary, attrs['POSITION']).astype(np.float64), 'quats': q[:, [3, 0, 1, 2]],
            'scales': np.log(np.maximum(accessor(gltf, binary, attrs['_SCALE']).astype(np.float64), 1e-9)),
            'opacities': np.log(alpha / (1 - alpha)), 'rgb': colour[:, :3]}


def gaussians_digest(gltf, binary):
    """The digest of what a label is made from: the Gaussians' positions, rotations, scales and colours, not their skin."""
    attrs = primitives(gltf)[0]['attributes']
    digest = hashlib.sha256()
    for name in ('POSITION', '_ROTATION', '_SCALE', '_COLOR'):
        digest.update(np.ascontiguousarray(accessor(gltf, binary, attrs[name])).tobytes())
    return digest.hexdigest()


# ---------------------------------------------------------------- rasteriser (asset-pipeline garment_recolour.py's)

def camera(elevation, azimuth, size=SIZE):
    """OpenCV view matrix (x right, y down, z forward) and intrinsics, looking at AIM from elevation/azimuth degrees."""
    e, z = np.radians(elevation), np.radians(azimuth)
    f = size / 2 / np.tan(np.radians(FOV) / 2); distance = 1.15 / np.tan(np.radians(FOV) / 2)
    aim = np.array(AIM); eye = aim + distance * np.array([np.sin(z) * np.cos(e), np.sin(e), np.cos(z) * np.cos(e)])
    forward = (aim - eye) / np.linalg.norm(aim - eye)
    right = np.cross(forward, [0, 1, 0]); right /= np.linalg.norm(right); down = np.cross(forward, right)
    vm = np.eye(4); vm[:3, :3] = np.stack([right, down, forward]); vm[:3, 3] = -vm[:3, :3] @ eye
    return vm, np.array([[f, 0, size / 2], [0, f, size / 2], [0, 0, 1]])


def views(rings):
    return [(e, a) for e, azimuths in rings for a in azimuths]


def project(sp, vm, K):
    R, t = vm[:3, :3], vm[:3, 3]
    p = sp['means'] @ R.T + t; z = p[:, 2]
    fx, fy, cx, cy = K[0, 0], K[1, 1], K[0, 2], K[1, 2]
    q = sp['quats'] / np.linalg.norm(sp['quats'], axis=1, keepdims=True); w, x, y, zq = q.T
    Rq = np.stack([1 - 2 * (y * y + zq * zq), 2 * (x * y - w * zq), 2 * (x * zq + w * y),
                   2 * (x * y + w * zq), 1 - 2 * (x * x + zq * zq), 2 * (y * zq - w * x),
                   2 * (x * zq - w * y), 2 * (y * zq + w * x), 1 - 2 * (x * x + y * y)], 1).reshape(-1, 3, 3)
    M = R[None] @ Rq * np.exp(sp['scales'])[:, None, :]
    cov = M @ M.transpose(0, 2, 1); zs = np.maximum(z, 1e-6)
    J = np.zeros((len(z), 2, 3)); J[:, 0, 0] = fx / zs; J[:, 0, 2] = -fx * p[:, 0] / zs ** 2; J[:, 1, 1] = fy / zs; J[:, 1, 2] = -fy * p[:, 1] / zs ** 2
    c2 = J @ cov @ J.transpose(0, 2, 1); c2[:, 0, 0] += 0.3; c2[:, 1, 1] += 0.3
    det = c2[:, 0, 0] * c2[:, 1, 1] - c2[:, 0, 1] ** 2
    conic = np.stack([c2[:, 1, 1] / det, -c2[:, 0, 1] / det, c2[:, 0, 0] / det], 1)
    mid = 0.5 * (c2[:, 0, 0] + c2[:, 1, 1]); lam = mid + np.sqrt(np.maximum(0.1, mid * mid - det))
    return np.stack([fx * p[:, 0] / zs + cx, fy * p[:, 1] / zs + cy], 1), conic, np.minimum(np.ceil(3 * np.sqrt(lam)), 64), z


@njit(cache=True)
def _raster(order, uv, conic, rad, op, col, H, W, mask, img, Tbuf, wsum, msum):
    for k in range(order.shape[0]):
        i = order[k]
        u, v, r = uv[i, 0], uv[i, 1], int(rad[i])
        x0, x1 = max(0, int(u) - r), min(W - 1, int(u) + r); y0, y1 = max(0, int(v) - r), min(H - 1, int(v) + r)
        a_, b_, c_ = conic[i, 0], conic[i, 1], conic[i, 2]
        for y in range(y0, y1 + 1):
            dy = y + 0.5 - v
            for x in range(x0, x1 + 1):
                Tp = Tbuf[y, x]
                if Tp < 1e-4:
                    continue
                dx = x + 0.5 - u
                pw = -0.5 * (a_ * dx * dx + c_ * dy * dy) - b_ * dx * dy
                if pw > 0:
                    continue
                al = min(0.99, op[i] * np.exp(pw))
                if al < 1.0 / 255:
                    continue
                w = Tp * al
                for ch in range(col.shape[1]):
                    img[y, x, ch] += w * col[i, ch]
                wsum[i] += w
                msum[i] += w * mask[y, x]
                Tbuf[y, x] = Tp * (1 - al)


def render(sp, view, colours=None, mask=None, size=SIZE):
    """Front-to-back compositing of every Gaussian: image, alpha, each Gaussian's visible weight and its weight inside mask."""
    vm, K = camera(*view, size)
    uv, conic, rad, z = project(sp, vm, K)
    ok = (z > 1e-3) & (uv[:, 0] + rad >= 0) & (uv[:, 0] - rad < size) & (uv[:, 1] + rad >= 0) & (uv[:, 1] - rad < size)
    order = np.where(ok)[0]; order = order[np.argsort(z[order], kind='stable')]
    col = np.ascontiguousarray(sp['rgb'] if colours is None else colours, dtype=np.float64)
    col = col[:, None] if col.ndim == 1 else col
    img = np.zeros((size, size, col.shape[1])); T = np.ones((size, size)); ws = np.zeros(len(z)); ms = np.zeros(len(z))
    m = np.zeros((size, size)) if mask is None else np.ascontiguousarray(mask, dtype=np.float64)
    _raster(order.astype(np.int64), uv, conic, rad, 1 / (1 + np.exp(-sp['opacities'])), col, size, size, m, img, T, ws, ms)
    return img, 1 - T, ws, ms


def picture(sp, view, size=SIZE, backdrop=BACKDROP):
    img, alpha, _, _ = render(sp, view, size=size)
    return np.clip(img + (1 - alpha[..., None]) * np.array(backdrop), 0, 1)


def png(rgb):
    buf = io.BytesIO(); Image.fromarray((np.clip(rgb, 0, 1) * 255 + 0.5).astype(np.uint8)).save(buf, 'PNG'); return buf.getvalue()


# ---------------------------------------------------------------- SAM3 on the lab ComfyUI

def lab_get(path):
    return urllib.request.urlopen(LAB + path, timeout=120).read()


def lab_post(path, body, ctype='application/json'):
    req = urllib.request.Request(LAB + path, data=body, headers={'Content-Type': ctype})
    return json.loads(urllib.request.urlopen(req, timeout=300).read() or b'{}')


def upload(data, stem):
    name = f'{stem}-{hashlib.sha256(data).hexdigest()[:12]}.png'; b = uuid.uuid4().hex
    body = (f'--{b}\r\nContent-Disposition: form-data; name="image"; filename="{name}"\r\nContent-Type: image/png\r\n\r\n').encode() + data + f'\r\n--{b}--\r\n'.encode()
    return lab_post('/upload/image', body, f'multipart/form-data; boundary={b}')['name']


def sam3(images, prompt, stem, threshold=0.5):
    """SAM3.1 masks of prompt in each image (PNG bytes), one graph on the lab's shared queue: float masks, 0..1."""
    g = {'1': {'class_type': 'CheckpointLoaderSimple', 'inputs': {'ckpt_name': 'sam3.1_multiplex_fp16.safetensors'}},
         '2': {'class_type': 'CLIPTextEncode', 'inputs': {'clip': ['1', 1], 'text': prompt}}}
    for i, data in enumerate(images):
        n = 10 + 10 * i
        g[str(n)] = {'class_type': 'LoadImage', 'inputs': {'image': upload(data, f'{stem}-{i:03d}')}}
        g[str(n + 1)] = {'class_type': 'SAM3_Detect', 'inputs': {'model': ['1', 0], 'image': [str(n), 0], 'conditioning': ['2', 0], 'threshold': threshold,
                                                                 'refine_iterations': 2, 'individual_masks': False}}
        g[str(n + 2)] = {'class_type': 'MaskToImage', 'inputs': {'mask': [str(n + 1), 0]}}
        g[str(n + 3)] = {'class_type': 'SaveImage', 'inputs': {'images': [str(n + 2), 0], 'filename_prefix': f'garment-variants/{stem}-{i:03d}'}}
    p = lab_post('/prompt', json.dumps({'prompt': g, 'client_id': 'splat-variants'}).encode())
    if p.get('node_errors') or not p.get('prompt_id'):
        raise SystemExit(f'the lab refused the SAM3 graph: {p}')
    pid = p['prompt_id']
    while not ((h := json.loads(lab_get('/history/' + pid)).get(pid)) and h.get('status', {}).get('completed') is not None):
        time.sleep(3)
    if h['status'].get('status_str') != 'success':
        raise SystemExit(f"SAM3 on the lab failed: {json.dumps(h['status'])[:800]}")
    masks = []
    for i in range(len(images)):
        [o] = h['outputs'][str(10 + 10 * i + 3)]['images']
        masks.append(np.asarray(Image.open(io.BytesIO(lab_get('/view?' + urllib.parse.urlencode(o)))).convert('L'), float) / 255)
    return masks


# ---------------------------------------------------------------- label

def load_spec():
    return json.loads(SPEC.read_text())


def body_path(cid, hybrid=False):
    path = MEDIA / ('hybrid' if hybrid else '') / f'{cid}.glb'
    if not path.exists():
        raise SystemExit(f'{path} is missing: run scripts/data-sync.sh art (or splat-people.py / splat-hybrids.py) first')
    return path


def cmd_label(a):
    character = load_spec()['characters'][a.id]; glb = read_glb(body_path(a.id)); sp = splats(*glb)
    for garment in a.garments or list(character['garments']):
        prompt = character['garments'][garment]; out = WORK / a.id / garment; out.mkdir(parents=True, exist_ok=True)
        vote, held = views(VOTE), views(HELD); t0 = time.time()
        pictures = [picture(sp, v) for v in vote + held]
        masks = sam3([png(p) for p in pictures], prompt, f'{a.id}-{garment}')
        n = len(sp['means']); W = np.zeros(n); Min = np.zeros(n)
        for v, m in zip(vote, masks):
            _, _, ws, ms = render(sp, v, colours=np.zeros(n), mask=m); W += ws; Min += ms
        share = np.where(W > 0, Min / np.maximum(W, 1e-12), 0); seen = W > 0.02
        if (~seen).any():
            _, near = cKDTree(sp['means'][seen]).query(sp['means'][~seen], k=8); share[~seen] = share[seen][near].mean(1)
        label = share > 0.5
        tp = fp = fn = 0; rows = []
        for v, m, p in zip(held, masks[len(vote):], pictures[len(vote):]):
            truth = m > 0.5
            cover, alpha, _, _ = render(sp, v, colours=label.astype(float))
            said = (cover[..., 0] / np.maximum(alpha, 1e-6) > 0.5) & (alpha > 0.5)
            tp += (said & truth).sum(); fp += (said & ~truth).sum(); fn += (~said & truth & (alpha > 0.5)).sum()
            vis = p.copy(); vis[said & truth] = vis[said & truth] * 0.4 + [0, 0.6, 0]; vis[said & ~truth] = [1, 0, 1]; vis[~said & truth] = [1, 1, 0]
            rows.append(np.concatenate([p, vis], 1))
        sheet = np.concatenate([np.concatenate(rows[j:j + 4], 1) for j in range(0, len(rows), 4)], 0)
        Image.fromarray((sheet * 255).astype(np.uint8)).resize((sheet.shape[1] // 2, sheet.shape[0] // 2)).save(out / 'check.jpg', quality=88)
        for i, (p, m) in enumerate(zip(pictures, masks)):
            if i % 6 == 0:
                Image.fromarray((np.concatenate([p, np.repeat(m[..., None], 3, 2)], 1) * 255).astype(np.uint8)).save(out / f'mask-{i:02d}.jpg', quality=85)
        L, C, h = lch(to_oklab(sp['rgb'][label]))
        report = {'prompt': prompt, 'gaussians_sha256': gaussians_digest(*glb), 'gaussians': n, 'labelled': int(label.sum()),
                  'unseen': int((~seen).sum()), 'precision': round(tp / max(tp + fp, 1), 4), 'recall': round(tp / max(tp + fn, 1), 4),
                  'iou': round(tp / max(tp + fp + fn, 1), 4), 'garment': {'L': round(float(L.mean()), 3), 'C': round(float(C.mean()), 3),
                  'h': round(float(np.degrees(np.arctan2(np.sin(np.radians(h)).mean(), np.cos(np.radians(h)).mean())) % 360), 1)},
                  'seconds': round(time.time() - t0, 1)}
        np.savez(out / 'label.npz', label=label, share=share.astype(np.float32), seen=seen)
        (out / 'label.json').write_text(json.dumps(report, indent=1))
        print(a.id, garment, json.dumps(report), '' if report['iou'] >= MIN_IOU else f'UNDER {MIN_IOU}: review check.jpg or drop it', flush=True)


# ---------------------------------------------------------------- make

def entry_of(path, root=ROOT / 'content'):
    data = path.read_bytes()
    return {'path': path.relative_to(root).as_posix() if path.is_relative_to(root) else str(path), 'byteLength': len(data),
            'sha256': hashlib.sha256(data).hexdigest()}


def labels(cid, body):
    """Each garment's label and report, refused when it was made on other Gaussians. A Gaussian two garments claim (a mantle
    over a tunic's front) belongs to the one with the larger share of it."""
    shares, reports, made_on = {}, {}, gaussians_digest(*read_glb(body))
    for garment_dir in sorted((WORK / cid).iterdir()) if (WORK / cid).exists() else []:
        if (garment_dir / 'label.json').exists():
            reports[garment_dir.name] = json.loads((garment_dir / 'label.json').read_text())
            if reports[garment_dir.name]['gaussians_sha256'] != made_on:
                raise SystemExit(f'{cid} {garment_dir.name} was labelled on other Gaussians: label it again')
            shares[garment_dir.name] = np.load(garment_dir / 'label.npz')['share']
    if not shares:
        return {}
    names = list(shares); stack = np.stack([shares[name] for name in names]); best = stack.argmax(0)
    return {name: ((stack[k] > 0.5) & (best == k), reports[name]) for k, name in enumerate(names)}


@njit(cache=True)
def _texels(uv, tris, vertex_share, H, W, share, hit):
    """Each texel a triangle covers takes the triangle's vertex shares, interpolated."""
    for t in range(tris.shape[0]):
        a, b, c = tris[t, 0], tris[t, 1], tris[t, 2]
        ax, ay = uv[a, 0] * W - 0.5, uv[a, 1] * H - 0.5; bx, by = uv[b, 0] * W - 0.5, uv[b, 1] * H - 0.5; cx, cy = uv[c, 0] * W - 0.5, uv[c, 1] * H - 0.5
        det = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy)
        if abs(det) < 1e-12:
            continue
        for y in range(max(0, int(min(ay, by, cy)) - 1), min(H - 1, int(max(ay, by, cy)) + 2) + 1):
            for x in range(max(0, int(min(ax, bx, cx)) - 1), min(W - 1, int(max(ax, bx, cx)) + 2) + 1):
                l1 = ((by - cy) * (x - cx) + (cx - bx) * (y - cy)) / det; l2 = ((cy - ay) * (x - cx) + (ax - cx) * (y - cy)) / det; l3 = 1 - l1 - l2
                if l1 < -0.02 or l2 < -0.02 or l3 < -0.02:
                    continue
                share[y, x] = l1 * vertex_share[a] + l2 * vertex_share[b] + l3 * vertex_share[c]; hit[y, x] = True


def recolour_hybrid_mesh(gltf, binary, mesh, garments, edits, sp):
    """The hybrid base mesh's colours with each edit applied where its garment lies, as the splats over it say: its colour
    texture's texels, or its vertex colours (COLOR_0, linear) where it has no texture."""
    attrs = mesh['attributes']; pos = accessor(gltf, binary, attrs['POSITION']).astype(np.float64)
    near_d, near = cKDTree(sp['means']).query(pos, k=8)
    weights = 1 / np.maximum(near_d, 1e-4); weights /= weights.sum(1, keepdims=True)
    vertex_share = {e['garment']: (garments[e['garment']][0].astype(np.float64)[near] * weights).sum(1) for e in edits}
    if 'baseColorTexture' not in gltf['materials'][mesh['material']]['pbrMetallicRoughness']:
        a = gltf['accessors'][attrs['COLOR_0']]; values = accessor(gltf, binary, attrs['COLOR_0']).astype(np.float64)
        top = {5126: 1.0, 5121: 255.0, 5123: 65535.0}[a['componentType']]
        linear = np.clip(values[:, :3] / top, 0, 1); rgb = np.where(linear <= 0.0031308, 12.92 * linear, 1.055 * linear ** (1 / 2.4) - 0.055)
        report = {}
        for e in edits:
            rgb, changed, clipped = edit(rgb, vertex_share[e['garment']] > 0.5, e)
            report[e['garment']] = {'vertices': changed, 'clipped': clipped}
        values[:, :3] = np.where(rgb <= 0.04045, rgb / 12.92, ((rgb + 0.055) / 1.055) ** 2.4) * top
        put(gltf, binary, attrs['COLOR_0'], values if top == 1.0 else np.round(values))
        return binary, report
    uv = accessor(gltf, binary, attrs['TEXCOORD_0']).astype(np.float64)
    tris = accessor(gltf, binary, mesh['indices']).reshape(-1, 3).astype(np.int64)
    texture = gltf['materials'][mesh['material']]['pbrMetallicRoughness']['baseColorTexture']['index']
    view_index = gltf['images'][gltf['textures'][texture]['source']]['bufferView']; view = gltf['bufferViews'][view_index]
    start = view.get('byteOffset', 0); image = Image.open(io.BytesIO(bytes(binary[start:start + view['byteLength']])))
    mode = image.mode; rgba = np.asarray(image.convert('RGBA'), np.float64) / 255; H, W = rgba.shape[:2]
    rgb = rgba[..., :3].reshape(-1, 3); report = {}
    for e in edits:
        share = np.zeros((H, W)); hit = np.zeros((H, W), np.bool_)
        _texels(uv, tris, vertex_share[e['garment']], H, W, share, hit)
        texels = (share > 0.5).reshape(-1)
        rgb, changed, clipped = edit(rgb, texels, e)
        report[e['garment']] = {'texels': changed, 'clipped': clipped}
    rgba[..., :3] = rgb.reshape(H, W, 3)
    out = Image.fromarray((np.clip(rgba, 0, 1) * 255 + 0.5).astype(np.uint8), 'RGBA')
    buf = io.BytesIO(); (out if mode == 'RGBA' else out.convert(mode)).save(buf, 'PNG')
    return with_view(gltf, binary, view_index, buf.getvalue()), report


def recolour_glb(source, target, garments, edits):
    gltf, binary = read_glb(source); binary = bytearray(binary); splat, mesh = primitives(gltf)
    report = {}
    for attribute in ('_COLOR', '_ALBEDO'):
        values = accessor(gltf, binary, splat['attributes'][attribute]); rgb = values[:, :3].astype(np.float64) / 255
        for e in edits:
            rgb, changed, clipped = edit(rgb, garments[e['garment']][0], e)
            report.setdefault(attribute, {})[e['garment']] = {'gaussians': changed, 'clipped': clipped}
        values[:, :3] = np.clip(np.round(rgb * 255), 0, 255); put(gltf, binary, splat['attributes'][attribute], values)
    if mesh is not None:
        binary, report['mesh'] = recolour_hybrid_mesh(gltf, binary, mesh, garments, edits, splats(gltf, binary))
    target.parent.mkdir(parents=True, exist_ok=True); write_glb(target, gltf, bytes(binary))
    return report


SHEET_VIEWS = [(5, 0), (5, 180), (10, 35)]


def cmd_make(a):
    character = load_spec()['characters'][a.id]; plain, hybrid = body_path(a.id), MEDIA / 'hybrid' / f'{a.id}.glb'
    garments = labels(a.id, plain)
    for garment in {e['garment'] for variant in character['variants'] for e in variant['edits']} & set(garments):
        if (iou := garments[garment][1]['iou']) < MIN_IOU and not character.get('accepted', {}).get(garment):
            raise SystemExit(f'{a.id} {garment} scored IoU {iou}, under {MIN_IOU}: label it again, accept it after a look at its check.jpg, or drop its variants')
    columns = [('original', splats(*read_glb(plain)))]; out = WORK / a.id / 'variants'
    shutil.rmtree(out, ignore_errors=True)
    for variant in character['variants']:
        if missing := [e['garment'] for e in variant['edits'] if e['garment'] not in garments]:
            raise SystemExit(f'{a.id} {variant["name"]} edits {missing}, not labelled yet')
        report = {'plain': recolour_glb(plain, out / f'{a.id}~{variant["name"]}.glb', garments, variant['edits'])}
        if hybrid.exists():
            report['hybrid'] = recolour_glb(hybrid, out / 'hybrid' / f'{a.id}~{variant["name"]}.glb', garments, variant['edits'])
        (out / f'{variant["name"]}.json').write_text(json.dumps(report, indent=1))
        print(a.id, variant['name'], json.dumps(report), flush=True)
        columns.append((variant['name'], splats(*read_glb(out / f'{a.id}~{variant["name"]}.glb'))))
    font = ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf', 26)
    tiles = []
    for name, sp in columns:
        column = np.concatenate([picture(sp, v, backdrop=(0.21, 0.23, 0.26))[60:-40, 192:-192] for v in SHEET_VIEWS], 0)
        im = Image.fromarray((column * 255).astype(np.uint8)); ImageDraw.Draw(im).text((10, 8), name, fill=(255, 255, 255), font=font)
        tiles.append(np.asarray(im))
    Image.fromarray(np.concatenate(tiles, 1)).save(out / f'{a.id}-variants.png'); print(out / f'{a.id}-variants.png')


def cmd_review(a):
    """One image per variant, the original's column beside the variant's, for Patch to mark each on its own."""
    target = Path(a.dir); target.mkdir(parents=True, exist_ok=True); spec = load_spec()['characters']
    for cid in a.ids or list(spec):
        sheet = WORK / cid / 'variants' / f'{cid}-variants.png'
        if not sheet.exists():
            print(f'{cid}: no sheet yet (run make {cid})'); continue
        columns = np.split(np.asarray(Image.open(sheet)), len(spec[cid]['variants']) + 1, axis=1)
        for variant, column in zip(spec[cid]['variants'], columns[1:]):
            Image.fromarray(np.concatenate([columns[0], column], 1)).save(target / f'{cid}~{variant["name"]}.png')
    print(target)


# ---------------------------------------------------------------- publish

def cmd_publish(a):
    spec = load_spec()['characters']; payload_path = PACK / 'payload.json'
    payload = json.loads(payload_path.read_text()); characters = payload['artReplacements']['splatPeople']['characters']
    stated = set(); heraldic = json.loads((ROOT / 'authoring/specs/people/heraldry.json').read_text())['characters']
    for cid, character in spec.items():
        if cid in heraldic:
            raise SystemExit(f'{cid} wears house arms (heraldry.json, splat-heraldry.py): a character takes its variants from one tool')
        kept = [v for v in character['variants'] if v.get('kept')]
        if not kept:
            characters[cid].pop('variants', None); continue
        garments = labels(cid, body_path(cid)); listed = []
        for variant in kept:
            plain, drawn = (MEDIA / folder / 'variants' / cid / f'{variant["name"]}.glb' for folder in ('', 'hybrid'))
            plain.parent.mkdir(parents=True, exist_ok=True)
            recolour_glb(body_path(cid), plain, garments, variant['edits'])
            item = {'name': variant['name'], 'body': entry_of(plain)}
            if 'hybrid' in characters[cid]:
                drawn.parent.mkdir(parents=True, exist_ok=True)
                recolour_glb(body_path(cid, hybrid=True), drawn, garments, variant['edits'])
                item['hybrid'] = entry_of(drawn)
            item['palette'] = palette(plain)
            listed.append(item); stated |= {plain, drawn}
        characters[cid]['variants'] = listed
        print(cid, [v['name'] for v in listed])
    for folder in (MEDIA / 'variants', MEDIA / 'hybrid' / 'variants'):
        for stale in folder.rglob('*.glb') if folder.exists() else []:
            if stale not in stated:
                stale.unlink()
    payload_path.write_text(json.dumps(payload, indent=1, ensure_ascii=False) + '\n')


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest='cmd', required=True)
    p = sub.add_parser('label'); p.add_argument('id'); p.add_argument('garments', nargs='*')
    p = sub.add_parser('make'); p.add_argument('id')
    p = sub.add_parser('review'); p.add_argument('dir'); p.add_argument('ids', nargs='*')
    sub.add_parser('publish')
    a = ap.parse_args()
    {'label': cmd_label, 'make': cmd_make, 'review': cmd_review, 'publish': cmd_publish}[a.cmd](a)


if __name__ == '__main__':
    main()
