"""A clip made on another skeleton (Mixamo's joints, or another parahuman's) carried onto a parahuman's own, bone direction by
bone direction."""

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


SIDES = (("l", "Left"), ("r", "Right"))
FINGERS = ("index", "middle", "ring", "pinky", "thumb")


def joints():
    """each parahuman joint a clip turns, with the one its bone points at, and its name on Mixamo's skeleton"""
    M = {"pelvis": ("Hips", None), "spine_01": ("Spine", None), "spine_02": ("Spine1", None), "spine_03": ("Spine2", None)}
    M |= {"spine_04": ("Spine2", None), "neck_01": ("Neck", None), "head": ("Head", None)}
    for x, S in SIDES:
        M |= {f"wing_0{k}_{x}": (f"Wing_{k - 1}_{x.upper()}", f"wing_0{k + 1}_{x}") for k in (1, 2, 3)}
        for t, s, to in (
            ("clavicle", "Shoulder", None),
            ("upperarm", "Arm", "lowerarm"),
            ("lowerarm", "ForeArm", "hand"),
            ("hand", "Hand", "middle_01"),
            ("thigh", "UpLeg", "calf"),
            ("calf", "Leg", "foot"),
            ("foot", "Foot", None),
            ("ball", "ToeBase", None),
        ):
            M[f"{t}_{x}"] = (S + s, to and f"{to}_{x}")
        for f in FINGERS:
            for k in (1, 2, 3):
                M[f"{f}_0{k}_{x}"] = (f"{S}Hand{f.capitalize()}{k}", f"{f}_0{k + 1}_{x}")
    return M


def hand(x, P, n):
    """hand x at rest: the way its fingers point, the way its palm faces, and across it"""
    h = P[n["hand_" + x]][0]
    f = P[n["middle_01_" + x]][0] - h
    f /= np.linalg.norm(f)
    u = np.cross(P[n["index_01_" + x]][0] - h, P[n["pinky_01_" + x]][0] - h)
    u -= f * (u @ f)
    u /= np.linalg.norm(u)
    return np.stack([f, u, np.cross(f, u)], 1)


def palm(x, P, n, sP, sn):
    """the turn that lays hand x of one skeleton at rest on the other's, palm to palm"""
    return Ro.from_matrix(hand(x, sP, sn) @ hand(x, P, n).T)


def onto(u, v):
    """the least turn that lays one way on another"""
    u, v = (q / np.linalg.norm(q) for q in (np.asarray(u, float), np.asarray(v, float)))
    q = np.r_[np.cross(u, v), 1 + u @ v]
    return Ro.from_quat(q / np.linalg.norm(q))


def fist(P, n):
    """the middle of what the closed right hand holds, at rest, and the hand's own frame: ahead, out of the palm, to the index finger"""
    F = hand("r", P, n)
    return P[n["middle_01_r"]][0] + F @ [-0.004, 0.026, 0] * np.linalg.norm(P[n["middle_01_r"]][0] - P[n["hand_r"]][0]) / 0.095, F


def grip(want, tn, R0, P0):
    """closes the right hand on what it holds"""
    _, F = fist(P0, tn)
    H = want[tn["hand_r"]][0] * R0[tn["hand_r"]].inv()
    ahead, out, up = F.T
    for f in FINGERS[:4]:
        a = 0
        for k, by in ((1, 66), (2, 94), (3, 58)):
            a += by
            i = tn[f"{f}_0{k}_r"]
            want[i] = (H * Ro.from_rotvec(np.cross(ahead, out) * np.radians(a)) * R0[i], want[i][1])
    for k, way in ((1, 0.75 * ahead + 0.6 * out + 0.45 * up), (2, 0.55 * ahead + 0.85 * out - 0.1 * up), (3, 0.1 * ahead + 0.7 * out - 0.75 * up)):
        i = tn[f"thumb_0{k}_r"]
        u = P0[tn[f"thumb_0{min(k, 2) + 1}_r"]][0] - P0[tn[f"thumb_0{min(k, 2)}_r"]][0]
        want[i] = (H * onto(u, way) * R0[i], want[i][1])


def clawed(want, tn, R0, P0):
    """opens both hands, the fingers spread and hooked"""
    for x in "lr":
        F = hand(x, P0, tn)
        ahead, out, _ = F.T
        # out of the palm and toward the first finger
        side = P0[tn["index_01_" + x]][0] - P0[tn["pinky_01_" + x]][0]
        out = out * np.sign(np.cross(side, ahead) @ out) * (1 if x == "r" else -1)
        H = want[tn["hand_" + x]][0] * R0[tn["hand_" + x]].inv()
        for f, wide, more in (("index", 9, 0), ("middle", 2, 4), ("ring", -6, 7), ("pinky", -14, 10)):
            a = 0
            for k, by in ((1, 8), (2, 28), (3, 24)):
                a += by + more * (k == 1)
                i = tn[f"{f}_0{k}_{x}"]
                turn = Ro.from_rotvec(np.cross(ahead, out) * np.radians(a))
                fan = Ro.from_rotvec(np.cross(ahead, side / np.linalg.norm(side)) * np.radians(wide))
                want[i] = (H * fan * turn * R0[i], None)


def staff(want, tn, par, R0, P0, hold):
    """sets the right arm so that its fist stands a staff upright beside the body, turning only as the chest turns about"""
    up, low, fist = (tn[k + "_r"] for k in ("upperarm", "lowerarm", "hand"))
    chest = tn["spine_04"]
    ahead = (want[chest][0] * R0[chest].inv()).apply([0, 0, 1])
    turn = Ro.from_rotvec(np.arctan2(ahead[:, 0], ahead[:, 2])[:, X] * np.array([0, 1.0, 0]))
    a = onto(P0[low][0] - P0[up][0], hold["upper"])
    b = onto(a.apply(P0[fist][0] - P0[low][0]), hold["fore"]) * a
    f = np.array(hold["fore"], float) * [1, 0, 1]
    f /= np.linalg.norm(f)
    u = np.cross([0, 1, 0], f)
    c = Ro.from_matrix(np.stack([f, u, np.cross(f, u)], 1) @ hand("r", P0, tn).T)
    was = want[fist][0]
    for i, q in ((up, a), (low, b), (fist, c)):
        want[i] = (turn * q * R0[i], want[i][1])
    for i in list(want):
        if i != fist and fist in ancestors(par, i):
            want[i] = (want[fist][0] * was.inv() * want[i][0], want[i][1])


def ancestors(par, i):
    while i in par:
        i = par[i]
        yield i


def carry(j, b, clip, open_=0.0, close=0.0, name=None, hold=None, claws=False, hunched=False, stoop=0.0):
    """times, {node:(path,values)} of a clip on j's skeleton, the file's first one unless it is named; open_ turns the upper arms
    out from the body, in degrees. A named clip keeps its own way over the ground and its feet's own rise; the other stands. With
    `hold` the right arm carries a staff upright: the ways its upper arm and forearm point. With `claws` the hands are empty.
    With `hunched` the clip's own body is bent at rest, on its toes or in the air: the back is bent and the feet are pointed as that
    one's are; `stoop` bends the back over as many degrees further, the head looking ahead all the same."""
    sj, sb = open_glb(clip)
    a = next(q for q in sj["animations"] if name in (None, q["name"]))
    T = read(sj, sb, a["samplers"][0]["input"]).ravel().astype(float)
    if name:
        end = max(read(sj, sb, s["input"]).max() for s in a["samplers"])
        T = np.linspace(0, end, round(float(end) * 30) + 1)
    T = np.arange(0, T.max() + 1e-4, 1 / 30) if len(T) < 3 else T
    sn, sR0, sP0, _ = world(sj, sb)
    _, sR, sP, _ = world(sj, sb, a, T)
    tn, tR0, tP0, par = world(j, b)
    mixamo = "mixamorig:Hips" in sn
    M = {t: (sn.get(t if not mixamo else s if s[:4] == "Wing" else "mixamorig:" + s), to) for t, (s, to) in joints().items()}
    # a hand with no fingers of its own is given them by `claws`, and only a flyer has wings
    M = {t: (k, to) for t, (k, to) in M.items() if k is not None and t in tn}
    if hunched:
        M |= {f"foot_{x}": (M[f"foot_{x}"][0], f"ball_{x}") for x in "lr"}
        line = lambda P, n, a, b: P[n[b]][0] - P[n[a]][0]
        back = onto(line(tP0, tn, "spine_01", "neck_01"), line(sP0, sn, "mixamorig:Spine", "mixamorig:Neck"))
        neck = onto(line(tP0, tn, "neck_01", "head"), line(sP0, sn, "mixamorig:Neck", "mixamorig:Head"))
        bent = {"pelvis": 0.5 * back.as_rotvec(), "spine_01": 0.7 * back.as_rotvec(), "neck_01": 0.75 * neck.as_rotvec()}
        bent |= dict.fromkeys(("spine_02", "spine_03", "spine_04"), back.as_rotvec())
        for t, k in (("spine_02", 0.35), ("spine_03", 0.7), ("spine_04", 1), ("neck_01", 1)):
            bent[t] = (Ro.from_euler("x", k * stoop, degrees=True) * Ro.from_rotvec(bent[t])).as_rotvec()
    want = {}
    for t, (k, to) in M.items():
        i = tn[t]
        D = sR[k] * sR0[k].inv()
        A = Ro.from_rotvec(bent[t]) if hunched and t in bent else Ro.identity()
        if to in M:
            u = tP0[tn[to]][0] - tP0[i][0]
            v = sP0[M[to][0]][0] - sP0[k][0]
            A = onto(u, v)
            if t[:5] == "hand_":
                A = palm(t[-1], tP0, tn, sP0, {n: q for n, (q, _) in M.items()})
            elif "_0" in t and t[:4] != "wing":
                H = want[tn["hand_" + t[-1]]][1]
                A = onto(H.apply(u), v) * H
        elif to:
            A = want[par[i]][1]  # a last finger joint is laid as the one before it
        W = D * A * tR0[i]
        if t[:8] == "upperarm" and open_:
            W = Ro.from_euler("z", (1 if t[-1] == "l" else -1) * open_, degrees=True) * W
        want[i] = (W, A)
    if hold:
        staff(want, tn, par, tR0, tP0, hold)
    if claws:
        clawed(want, tn, tR0, tP0)
    elif name:
        grip(want, tn, tR0, tP0)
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
    k = M["pelvis"][0]
    s = tP0[p][0, 1] / sP0[k][0, 1]
    mv = (sP[k] - sP0[k][0]) * s
    mv[:, [0, 2]] -= mv[:, [0, 2]].mean(0) if name is None else mv[0, [0, 2]]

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

    low = feet(mv)
    mv[:, 1] -= low if name is None else low.min()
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
        name or Path(clip).stem,
        "seconds",
        round(T[-1], 2),
        "joints",
        len(out),
        "loop gap deg",
        round(np.degrees(gap), 2),
    )
    return T, out
