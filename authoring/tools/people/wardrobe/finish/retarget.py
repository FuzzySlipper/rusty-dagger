"""A classic villager's standing clip (Mixamo joints) carried onto a parahuman's own skeleton, bone direction by bone direction."""

from pathlib import Path

import numpy as np
from scipy.spatial.transform import Rotation as Ro

from glb import open_glb, read

X = np.newaxis


def world(j, b, anim=None, T=None):
    N = j["nodes"]
    par = {c: i for i, n in enumerate(N) for c in n.get("children", [])}
    n = 1 if T is None else len(T)
    ch = {}
    if anim:
        for c in anim["channels"]:
            s = anim["samplers"][c["sampler"]]
            ch[(c["target"]["node"], c["target"]["path"])] = (
                read(j, b, s["input"]).ravel().astype(float),
                read(j, b, s["output"]).astype(float),
            )

    def at(k):
        t, v = ch[k]
        v = v.copy()
        if k[1] == "rotation":
            for i in range(1, len(v)):
                if v[i] @ v[i - 1] < 0:
                    v[i] *= -1
        o = np.stack([np.interp(T, t, v[:, d]) for d in range(v.shape[1])], 1)
        return o / np.linalg.norm(o, axis=1, keepdims=True) if k[1] == "rotation" else o

    R, P = {}, {}

    def go(i):
        if i in R:
            return
        q = N[i]
        r = Ro.from_quat(
            at((i, "rotation")) if (i, "rotation") in ch else np.tile(q.get("rotation", [0, 0, 0, 1]), (n, 1))
        )
        p = (
            at((i, "translation"))
            if (i, "translation") in ch
            else np.tile(np.array(q.get("translation", [0, 0, 0]), float), (n, 1))
        )
        if i in par:
            go(par[i])
            R[i] = R[par[i]] * r
            P[i] = P[par[i]] + R[par[i]].apply(p)
        else:
            R[i] = r
            P[i] = p

    for i in range(len(N)):
        go(i)
    return {q.get("name"): i for i, q in enumerate(N)}, R, P, par


def carry(j, b, clip, open_=0.0, close=0.0):
    """times, {node:(path,values)} of clip on j's skeleton; open_ turns the upper arms out from the body, in degrees"""
    sj, sb = open_glb(clip)
    a = sj["animations"][0]
    T = read(sj, sb, a["samplers"][0]["input"]).ravel().astype(float)
    T = np.arange(0, T.max() + 1e-4, 1 / 30) if len(T) < 3 else T
    sn, sR0, sP0, _ = world(sj, sb)
    _, sR, sP, _ = world(sj, sb, a, T)
    tn, tR0, tP0, par = world(j, b)
    m = "mixamorig:"
    M = [
        ("pelvis", "Hips", 0),
        ("spine_01", "Spine", 0),
        ("spine_02", "Spine1", 0),
        ("spine_03", "Spine2", 0),
        ("spine_04", "Spine2", 0),
        ("neck_01", "Neck", 0),
        ("head", "Head", 0),
    ]
    for x, S in (("l", "Left"), ("r", "Right")):
        M += [
            ("clavicle_" + x, S + "Shoulder", 0),
            ("upperarm_" + x, S + "Arm", ("lowerarm_" + x, S + "ForeArm")),
            ("lowerarm_" + x, S + "ForeArm", ("hand_" + x, S + "Hand")),
            ("hand_" + x, S + "Hand", ("middle_01_" + x, S + "HandMiddle1")),
            ("thigh_" + x, S + "UpLeg", ("calf_" + x, S + "Leg")),
            ("calf_" + x, S + "Leg", ("foot_" + x, S + "Foot")),
            ("foot_" + x, S + "Foot", 0),
            ("ball_" + x, S + "ToeBase", 0),
        ]
        for f in ("index", "middle", "ring", "pinky", "thumb"):
            for k in (1, 2, 3):
                F = S + "Hand" + f.capitalize()
                M.append((f"{f}_0{k}_{x}", F + str(k), (f"{f}_0{k + 1}_{x}" if k < 3 else None, F + str(k + 1))))
    want = {}
    for t, s, d in M:
        i, k = tn[t], sn[m + s]
        D = sR[k] * sR0[k].inv()
        A = Ro.identity()
        if d and d[0] in tn:
            u = tP0[tn[d[0]]][0] - tP0[i][0]
            v = sP0[sn[m + d[1]]][0] - sP0[k][0]
            u /= np.linalg.norm(u)
            v /= np.linalg.norm(v)
            c = np.cross(u, v)
            q = np.r_[c, 1 + u @ v]
            A = Ro.from_quat(q / np.linalg.norm(q))
            if t[:5] == "hand_":
                # the whole hand is laid on the source's, palm to palm, not only its direction
                y = t[-1]
                S = {"l": "Left", "r": "Right"}[y]

                def frame(P, h, a, b2, c):
                    f = P[c][0] - P[h][0]
                    f /= np.linalg.norm(f)
                    n = np.cross(P[a][0] - P[h][0], P[b2][0] - P[h][0])
                    n -= f * (n @ f)
                    n /= np.linalg.norm(n)
                    return np.stack([f, n, np.cross(f, n)], 1)

                A = Ro.from_matrix(
                    frame(sP0, k, *(sn[m + S + "Hand" + q + "1"] for q in ("Index", "Pinky", "Middle")))
                    @ frame(tP0, i, *(tn[q + "_01_" + y] for q in ("index", "pinky", "middle"))).T
                )
                print("    hand", y, "laid by deg", round(np.degrees(A.magnitude())))
            elif d[1][-1].isdigit():
                H = want[tn["hand_" + t[-1]]][1]
                u = H.apply(u)
                c = np.cross(u, v)
                q = np.r_[c, 1 + u @ v]
                A = Ro.from_quat(q / np.linalg.norm(q)) * H
        elif d:
            A = want[par[i]][1]  # a last finger joint is laid as the one before it
        W = D * A * tR0[i]
        if t[:8] == "upperarm" and open_:
            W = Ro.from_euler("z", (1 if t[-1] == "l" else -1) * open_, degrees=True) * W
        want[i] = (W, A)
    # lower arm and hand follow an opened upper arm
    if open_:
        for x, sg in (("l", 1), ("r", -1)):
            z = Ro.from_euler("z", sg * open_ * 0.35, degrees=True)
            for i in list(want):
                nm = j["nodes"][i]["name"]
                if nm.endswith("_" + x) and nm.split("_")[0] in (
                    "lowerarm",
                    "hand",
                    "index",
                    "middle",
                    "ring",
                    "pinky",
                    "thumb",
                ):
                    want[i] = (z * want[i][0], want[i][1])
    # hands set on the hips come in to a waist narrower than the clip's own
    if close:
        for x, sg in (("l", 1), ("r", -1)):
            z = Ro.from_euler("z", -sg * close, degrees=True)
            for i in list(want):
                nm = j["nodes"][i]["name"]
                if nm.endswith("_" + x) and nm.split("_")[0] in (
                    "lowerarm",
                    "hand",
                    "index",
                    "middle",
                    "ring",
                    "pinky",
                    "thumb",
                ):
                    want[i] = (z * want[i][0], want[i][1])
    out = {}
    R = {}

    def rot(i):
        if i in R:
            return R[i]
        p = par.get(i)
        pr = rot(p) if p is not None else Ro.from_quat(np.tile([0, 0, 0, 1.0], (len(T), 1)))
        if i in want:
            R[i] = want[i][0]
            out[i] = [("rotation", (pr.inv() * R[i]).as_quat())]
        else:
            R[i] = pr * Ro.from_quat(j["nodes"][i].get("rotation", [0, 0, 0, 1]))
        return R[i]

    for i in range(len(j["nodes"])):
        rot(i)
    # the forearm's twist joints take their share of the hand's turn about the arm
    for x in "lr":
        h = tn["hand_" + x]
        hq = j["nodes"][h]
        ax = np.array(hq["translation"], float)
        L = np.linalg.norm(ax)
        ax /= L
        rel = Ro.from_quat(out[h][0][1]) * Ro.from_quat(hq.get("rotation", [0, 0, 0, 1])).inv()
        q = rel.as_quat()
        tw = 2 * np.arctan2(q[:, :3] @ ax, q[:, 3])
        tw = (tw + np.pi) % (2 * np.pi) - np.pi
        for k in ("01", "02"):
            i = tn[f"lowerarm_twist_{k}_{x}"]
            n = j["nodes"][i]
            f = np.clip(np.array(n.get("translation", [0, 0, 0])) @ ax / L, 0, 1)
            out[i] = [
                (
                    "rotation",
                    (Ro.from_rotvec((tw * f)[:, X] * ax) * Ro.from_quat(n.get("rotation", [0, 0, 0, 1]))).as_quat(),
                )
            ]
    p = tn["pelvis"]
    k = sn[m + "Hips"]
    s = tP0[p][0, 1] / sP0[k][0, 1]
    mv = (sP[k] - sP0[k][0]) * s
    mv[:, [0, 2]] -= mv[:, [0, 2]].mean(0)

    def feet(mv):
        P = {}

        def pos(i):
            if i not in P:
                q = par.get(i)
                P[i] = (
                    np.tile(np.array(j["nodes"][i].get("translation", [0, 0, 0]), float), (len(T), 1))
                    if q is None
                    else pos(q) + R[q].apply(np.array(j["nodes"][i].get("translation", [0, 0, 0]), float))
                )
                P[i] = P[i] + mv if i == p else P[i]
            return P[i]

        return np.minimum.reduce(
            [pos(tn[f])[:, 1] - tP0[tn[f]][0, 1] for f in ("foot_l", "foot_r", "ball_l", "ball_r")]
        )

    mv[:, 1] -= feet(mv)
    pr = R[par[p]]
    out[p].append(("translation", np.array(j["nodes"][p].get("translation", [0, 0, 0]), float) + pr.inv().apply(mv)))
    for i in out:
        for c, (path, v) in enumerate(out[i]):
            if path == "rotation":
                for f in range(1, len(v)):
                    if v[f] @ v[f - 1] < 0:
                        v[f] *= -1
    gap = max(Ro.from_quat(v[0][1][-1]).inv().__mul__(Ro.from_quat(v[0][1][0])).magnitude() for v in out.values())
    print(
        "   carried",
        Path(clip).stem,
        "seconds",
        round(T[-1], 2),
        "joints",
        len(out),
        "loop gap deg",
        round(np.degrees(gap), 2),
    )
    return T, out
