"""Paints a beast by Studio's painter: its sculpt is drawn in clay from exact places, Nano Banana paints each sheet of four views after the
approved turnaround, and what was painted is laid back on the sculpt. Every sheet after the first starts from what the earlier ones
already show, so that they agree.

  paint.py SCULPT.npz BRIEF.json OUT     paints the sheets there are none of yet, then writes OUT/skin.npy, a colour for each place asked

SCULPT holds the sculpt's points P and triangles I, the head's middle and reach `head`, and the places and ways to colour, p and n.
Run with Studio's Open3D python."""

import json
import os
import sys
from pathlib import Path

import numpy as np
import open3d as o3d
from PIL import Image
from scipy.ndimage import binary_erosion, distance_transform_edt
from scipy.spatial import cKDTree

STUDIO = Path(os.environ.get("ASSET_STUDIO_ROOT") or Path.home() / "dev/asset-studio")
sys.path.insert(0, str(STUDIO / "workers/py/gsplat_suite/painted"))
import painted_views as studio  # noqa: E402

SIZE = 1920
CORNERS = ("top-left", "top-right", "bottom-left", "bottom-right")
SIDES = {0: "from the front", 90: "its left side", 180: "from behind", 270: "its right side"}
# around from its nose toward its left, and up from level, in degrees
SHEETS = {
    "round": [(0, 6), (90, 6), (180, 6), (270, 6)],
    "corners": [(40, 18), (140, 18), (220, 18), (320, 18)],
    "above": [(0, 62), (180, 62), (60, -42), (240, -42)],
    "face": [(0, 6), (52, 8), (308, 8), (0, 44)],
}
RULES = (
    " PLACEMENT LOCK: every animal keeps the exact position, scale, pose, proportions and viewing angle of its clay tile; do not move, resize,"
    " turn or re-pose anything, and keep the 2x2 layout exactly. Paint the finished animal over the clay with real eyes, nose, teeth, claws and"
    " skin or fur; hair may reach a little past the clay outline, but every large shape stays on its clay. All four tiles show ONE animal at ONE"
    " instant, with the same colours and markings seen from each side. LIGHT: soft even ambient light from all directions, identical in every"
    " tile, with gentle shading only in folds and creases; no directional light, no highlights that move with the viewer, no cast shadows, no"
    " ground. No text, labels, borders or grid lines. Fully transparent background."
)


class Sculpt:
    def __init__(s, P, I):
        s.P, s.I = P.astype(np.float32), I
        s.scene = o3d.t.geometry.RaycastingScene()
        s.scene.add_triangles(o3d.core.Tensor(s.P), o3d.core.Tensor(I.astype(np.uint32)))
        s.N = studio.vertex_normals(P.astype(float), I).astype(np.float32)
        s.size = float(np.ptp(P, axis=0).max())
        s.open = studio.occlusion(s.scene, s.P, s.N, rays=64, reach=0.2 * s.size)

    def seen(s, view, K):
        """what each texel of a view shows: whether it shows the sculpt, where, its way, how open it lies and how far off it is"""
        R, t = view[:3, :3].astype(float), view[:3, 3].astype(float)
        u = np.arange(SIZE) + 0.5
        d = np.stack(np.broadcast_arrays(((u - K[0, 2]) / K[0, 0])[None], ((u - K[1, 2]) / K[1, 1])[:, None], 1.0), -1) @ R
        eye = -R.T @ t
        hit = s.scene.cast_rays(o3d.core.Tensor(np.concatenate([np.broadcast_to(eye, d.shape), d], -1).astype(np.float32)))
        far, tri, uv = (hit[k].numpy() for k in ("t_hit", "primitive_ids", "primitive_uvs"))
        on = np.isfinite(far)
        w = np.concatenate([1 - uv.sum(-1, keepdims=True), uv], -1)
        I = s.I[np.where(on, tri, 0)]
        n = (s.N[I] * w[..., None]).sum(-2)
        return on, eye + d * np.where(on, far, 0)[..., None], n / np.maximum(np.linalg.norm(n, axis=-1, keepdims=True), 1e-9), (s.open[I] * w).sum(-1), np.where(on, far, np.inf)


def aimed(P, az, up):
    """the camera from that side that the points just fill"""
    at, dist = (P.min(0) + P.max(0)) / 2, 2.5 * float(np.linalg.norm(np.ptp(P, axis=0)))
    for _ in range(6):
        view, K = studio.camera(az, up, dist, 24, at, SIZE)
        c = P @ view[:3, :3].T + view[:3, 3]
        q = c[:, :2] / c[:, 2:]
        lo, hi = q.min(0), q.max(0)
        at = at + view[:3, :3].T @ np.array([*((lo + hi) / 2 * dist), 0])
        dist *= (hi - lo).max() * K[0, 0] / (0.90 * SIZE)
    return studio.camera(az, up, dist, 24, at, SIZE)


class Painted:
    """one painted view, to be laid back on the sculpt"""

    def __init__(s, view, K, on, far, picture, weight):
        s.view, s.K, s.far, s.weight = view.astype(np.float32), K, far, weight
        rgba = np.asarray(picture.convert("RGBA").resize((SIZE, SIZE), Image.LANCZOS), np.float32) / 255
        good = binary_erosion(on & (rgba[..., 3] > 0.9), iterations=3)
        s.edge = np.minimum(distance_transform_edt(good) / 24, 1).astype(np.float32)
        s.c = rgba[..., :3]

    def onto(s, p, n, near, c, w):
        """adds its colours to those of the places it shows, and how well it shows them"""
        R, t = s.view[:3, :3], s.view[:3, 3]
        ray = p + R.T @ t
        face = -np.einsum("pc,pc->p", n, ray)
        k = np.flatnonzero(face > 0)
        face = face[k] / np.linalg.norm(ray[k], axis=1)
        k, face = k[face > 0.12], face[face > 0.12]
        q = p[k] @ R.T + t
        xy = q[:, :2] / q[:, 2:] * s.K[0, 0] + SIZE / 2 - 0.5
        i = np.clip(np.round(xy).astype(int), 0, SIZE - 1)
        seen = (np.abs(xy - i).max(1) < 1) & (q[:, 2] < s.far[i[:, 1], i[:, 0]] + near) & (s.edge[i[:, 1], i[:, 0]] > 0)
        k, xy, i, face = k[seen], xy[seen], i[seen], face[seen]
        x = np.clip(np.floor(xy).astype(int), 0, SIZE - 2)
        f = np.clip(xy - x, 0, 1).astype(np.float32)
        col = sum(s.c[x[:, 1] + b, x[:, 0] + a] * ((f[:, 0] if a else 1 - f[:, 0]) * (f[:, 1] if b else 1 - f[:, 1]))[:, None] for a in (0, 1) for b in (0, 1))
        sure = s.edge[i[:, 1], i[:, 0]] * ((face - 0.12) / 0.88) ** 5 * s.weight
        c[k] += col * sure[:, None]
        w[k] += sure


def laid(views, p, n, near):
    """the colours the views give places, and how sure they are"""
    p, n = p.astype(np.float32), n.astype(np.float32)
    c, w = np.zeros((len(p), 3), np.float32), np.zeros(len(p), np.float32)
    for v in views:
        v.onto(p, n, near, c, w)
    return c / np.maximum(w, 1e-6)[:, None], w


def words(sheet):
    tell = lambda az, up: SIDES.get(az) or f"three-quarter view from the {'front' if az < 90 or az > 270 else 'back'}, {'left' if az < 180 else 'right'} side toward us"
    high = lambda up: ", seen from high above" if up > 35 else ", seen from below, its belly toward us" if up < -20 else ""
    close = "a close-up of the head, " if sheet == "face" else ""
    return "; ".join(f"{c}: {close}{tell(*t)}{high(t[1])}" for c, t in zip(CORNERS, SHEETS[sheet]))


def painted(body, brief, head, out):
    out.mkdir(parents=True, exist_ok=True)
    refs = [Path(r) for r in brief["refs"]]
    views, turn = [], None
    near = 0.006 * body.size
    log = json.loads((out / "log.json").read_text()) if (out / "log.json").exists() else {}
    for sheet, tiles in SHEETS.items():
        P = body.P if sheet != "face" else body.P[np.linalg.norm(body.P - head[:3], axis=1) < head[3]]
        cams = [aimed(P, *t) for t in tiles]
        looks = [body.seen(*c) for c in cams]
        made = out / f"{sheet}.png"
        if not made.exists():
            grid = np.full((2 * SIZE, 2 * SIZE, 3), 0.5, np.float32)
            for k, (on, p, n, open_, far) in enumerate(looks):
                clay = np.repeat((0.80 * (0.30 + 0.70 * open_) * (0.72 + 0.28 * (0.5 + 0.5 * n[..., 1])))[..., None], 3, -1)
                if views:
                    c, w = laid(views, p[on], n[on], near)
                    sure = np.clip(w / 0.04, 0, 1)[:, None]
                    clay[on] = clay[on] * (1 - sure) + c * sure
                grid[k // 2 * SIZE :, k % 2 * SIZE :][:SIZE, :SIZE][on] = clay[on]
            Image.fromarray((grid * 255).round().astype(np.uint8)).save(out / f"{sheet}-clay.png")
            what = f"Images 1 to {len(refs)} are the approved paintings of one animal ({brief['who']}): the LOCKED DESIGN AND ART STYLE, its colours, markings, eyes, teeth and the painted medium. "
            if views:
                what += f"Image {len(refs) + 1} is a 2x2 grid of four views of it ({words(sheet)}). Where it is coloured it was ALREADY painted: keep those colours, markings and features exactly where they are and only sharpen them. Paint what is still grey clay to match. "
            else:
                what += f"Image {len(refs) + 1} is a 2x2 grid of four grey clay views of that same animal ({words(sheet)}). Repaint the grid as four finished paintings of it in exactly that style. "
            answer = studio.gemini(what + RULES + " " + brief.get("note", ""), [*refs, out / f"{sheet}-clay.png"], made)
            log[sheet] = {"asked": what + brief.get("note", ""), "answer": str(answer)[:300]}
            (out / "log.json").write_text(json.dumps(log, indent=1))
        picture = Image.open(made).convert("RGBA").resize((2 * SIZE, 2 * SIZE), Image.LANCZOS)
        for k, (cam, (on, _, _, _, far)) in enumerate(zip(cams, looks)):
            x, y = k % 2 * SIZE, k // 2 * SIZE
            tile = picture.crop((x, y, x + SIZE, y + SIZE))
            solid = np.asarray(tile)[..., 3] > 128
            print(f"  {sheet} {k}: outline {(solid & on).sum() / (solid | on).sum():.3f}", flush=True)
            views.append(Painted(*cam, on, far, tile, 6.0 if sheet == "face" else 1.0))
    return views, near


def main(sculpt, brief, out):
    q, out = np.load(sculpt), Path(out)
    body = Sculpt(q["P"], q["I"])
    views, near = painted(body, json.loads(Path(brief).read_text()), q["head"], out)
    p, n = q["p"], q["n"]
    c, w = laid(views, p, n, near)
    # what no view shows takes after the nearest place that one does
    unsure = w < 0.01
    near_, i = cKDTree(p[~unsure]).query(p[unsure], 12, workers=4)
    k = 1 / (near_ + 1e-3) ** 2 * np.clip(np.einsum("vc,vkc->vk", n[unsure], n[~unsure][i]) + 1.05, 0.05, None)
    c[unsure] = (c[~unsure][i] * k[..., None]).sum(1) / k.sum(1)[:, None]
    print(f"  {unsure.mean():.1%} of it was seen by no view")
    np.save(out / "skin.npy", c.astype(np.float32))


if __name__ == "__main__":
    main(*sys.argv[1:])
