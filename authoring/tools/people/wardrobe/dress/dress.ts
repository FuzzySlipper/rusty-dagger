// dress.ts ID BOOK OUT draft|full: one person of the wardrobe book, on a body from the project's Body Library, to
// OUT/pigment.glb: a MetaHuman body in settled, cut and coloured clothes. Its light is painted on afterwards (finish/light.py).
import { baker } from "@study/game-bake";
import { blank as face0, pads, keys } from "@study/model";
import { AnimationMixer, Color, Group } from "three";
import { GLTFLoader } from "three/examples/jsm/loaders/GLTFLoader.js";
import { figureScene, paintFigure, readFigure, readPaintSettings } from "@src/paint/index";
import { applyNedoDrape, refineGarment, settleNedoDrape, nedoSource } from "@src/nedo";
import { settleCloth, openClothDevice } from "@src/cloth/index";
import { solveCloth, type ClothProblem } from "@src/cloth/solver";
import { encodePng } from "@src/skin/png";
import { createHash } from "node:crypto";
import { tmpdir } from "node:os";
import { existsSync, mkdirSync, readFileSync as read, rmSync, writeFileSync as write } from "node:fs";
import { gunzipSync, gzipSync } from "node:zlib";
import { paintEyes } from "./trims";
import { PIECES, hang, unseen } from "./pieces";
import { tops } from "./hood";
import { cleanSkin, cut, ground, isLow, isTop } from "./cut";
import { pattern } from "./prints";
import { looseSheet } from "@src/cloth/tailor";
import { race } from "./race";
import { bared } from "./harness";
import { neutral } from "@study/sequences";
const s = process.env.ASSET_STUDIO!,
  g = globalThis as any;
g.ImageData = class {
  constructor(data: any, width: number, height: number) {
    Object.assign(this, { data, width, height });
  }
};
g.OffscreenCanvas = class {
  constructor(width: number, height: number) {
    Object.assign(this, { width, height });
  }
  getContext() {
    return this;
  }
  putImageData(i: any) {
    (this as any).image = i;
  }
  async convertToBlob() {
    const i = (this as any).image;
    return new Blob([encodePng({ ...i, channels: 4, data: new Uint8Array(i.data.buffer) })], { type: "image/png" });
  }
};
const [id, bookFile, dir, stage] = process.argv.slice(2),
  book = JSON.parse(read(bookFile, "utf8")),
  man = book.people[id],
  seed = man?.seed ?? Number(id),
  full = stage === "full";
if (!man) throw Error("no " + id);
mkdirSync(dir, { recursive: true });
const dye = (c?: string) =>
  c &&
  (c[0] === "#"
    ? c
    : (book.dyes[c] ??
      (() => {
        throw Error("no dye " + c);
      })()));
const F = JSON.parse(read(process.env.WARDROBE_BODIES!, "utf8")).custom.find((b: any) => b.key === man.body),
  d = man.dye ?? {};
if (!F) throw Error("no body " + man.body + " in the project's Body Library");
const params: any = Object.assign(
  {},
  { "outfit.top": "tunic" },
  ...man.wear.map((k: string) => book.wear[k]),
  man.set,
  man.hair,
  { "style.skinTone": man.skin, "style.eyeColor": man.iris, "style.facialHair": "none" },
);
for (const [k, c] of Object.entries({
  top: "topColor",
  bottom: "bottomColor",
  shoe: "shoeColor",
  accent: "accentColor",
  cloak: "cloakColor",
}))
  if (d[k]) params["outfit." + c] = dye(d[k]);
const garments: any = {};
for (const [k, l] of Object.entries(man.trims ?? {}) as any)
  garments[k] = {
    trims: l.map((t: any) => ({
      ...t,
      ...(t.color ? { color: dye(t.color) } : {}),
      ...(t.second ? { second: dye(t.second) } : {}),
    })),
  };
const design: any = {
  schema: "parahuman/1",
  params,
  quality: "medium",
  clothQuality: "medium",
  solve: { ...book.solve, ...man.solve },
  paint: {
    ...book.paint,
    seed,
    dials: { ...book.paint.dials, ...man.dials },
    garments,
  },
};
const build = { frame: F.frame, name: F.name, key: F.key, recipe: F.recipe };
const identity = JSON.stringify({
  format: "studio-character/1",
  first: man.face,
  second: man.face,
  recipe: { ...face0, ...man.features },
  automatic: keys(pads),
  bodies: [build, build],
  texturing: true,
});
g.reshape = (points: any, _b: any, head: any, animate: any) => {
  if (man.race) points = race(points, head, man.race);
  return man.look ? animate(points, { ...neutral, ...man.look }).points : points;
};
console.time("all");
const castle = baker(s, s + "/workspace/metahuman-faces"),
  pair = castle.recipe(identity),
  clips = read(
    process.env.WARDROBE_CLIPS + (params["outfit.bottom"] === "long-skirt" ? "/clips-skirt.glb" : "/clips.glb"),
  );
const pose = (await new GLTFLoader().parseAsync(Uint8Array.from(clips).buffer, "")).animations.find(
  c => c.name === "Standing-Idle",
)!;
/** Cloth falls for one person at a time on a machine: solvers that share a graphics card starve one another. */
async function turn() {
  const file = tmpdir() + "/wardrobe-cloth.lock";
  for (;;)
    try {
      write(file, String(process.pid), { flag: "wx" });
      return () => rmSync(file, { force: true });
    } catch {
      try {
        process.kill(Number(read(file, "utf8")) || process.pid, 0);
      } catch {
        rmSync(file, { force: true }); // its owner is gone
      }
      await new Promise(go => setTimeout(go, 300));
    }
}
async function withCloth<T>(work: (device: any, name: string) => Promise<T>) {
  const done = await turn();
  const { create, globals } = await import(s + "/packages/parahuman/node_modules/webgpu/index.js");
  Object.assign(g, globals);
  g.gpuKept = create([]);
  const { device, name } = (await openClothDevice(g.gpuKept))!;
  (device as any).onuncapturederror = (e: any) => console.error(e.error.message);
  try {
    return await work(device, name);
  } finally {
    device.destroy();
    done();
  }
}
const run = (scene: any, options: any) =>
  withCloth((device, name) => {
    console.log(name, scene.parts.map((p: any) => p.name + " " + p.vertCount).join(", "));
    return settleCloth(scene, options, { device, deviceName: name });
  });
const fallen: Record<string, number[]> = {};
/** Lets a laid-on piece fall. How it came to lie is kept beside the build, and read again while the problem is the same. */
async function settle(problem: ClothProblem) {
  const file = dir + "/fallen.json.gz",
    kept = existsSync(file) ? JSON.parse(gunzipSync(read(file)) + "") : {},
    hash = createHash("sha256");
  hash.update(JSON.stringify(problem, (_, v) => (ArrayBuffer.isView(v) ? Array.from(v as any) : v)));
  const key = hash.digest("hex");
  fallen[key] = kept[key];
  if (!fallen[key]) {
    const { points, seconds } = await withCloth(device => solveCloth(problem, { device }));
    console.log("a piece of", points.length / 3, "points fell in", seconds.toFixed(1), "s");
    fallen[key] = Array.from(points, x => +x.toFixed(5));
    write(file, gzipSync(JSON.stringify(fallen)));
  }
  return fallen[key];
}
g.tailor = async (skin: any, fit: any, out: any, maps: Map<any, Uint8Array>) => {
  const { bundle, meshes } = fit,
    P = fit.params,
    root = new Group();
  root.add(bundle.skeleton.rootBone, bundle.surfaces.body);
  const figure = { ...bundle, root, meshes, params: P, quality: out.quality, clothQuality: out.clothQuality },
    mixer = new AnimationMixer(root);
  mixer.clipAction(pose).play();
  mixer.setTime(0.15);
  root.updateMatrixWorld(true);
  const settings = JSON.stringify([identity, out.solve, nedoSource(figure)]),
    file = dir + "/settled.json.gz";
  let saved = existsSync(file) ? JSON.parse(gunzipSync(read(file)) + "") : null;
  if (saved?.settings !== settings) {
    console.time("settle");
    saved = { drape: await settleNedoDrape(figure, run, out.solve), settings };
    console.timeEnd("settle");
    write(file, gzipSync(JSON.stringify(saved)));
  } else console.log("kept the saved drape");
  const i = saved.drape.report;
  console.log(
    id,
    i.fabric,
    "steps",
    i.steps,
    "verts",
    i.clothVerts,
    "layer pokes",
    i.layerPenetrationsAfter,
    "worst mm",
    i.layerMaxPenMmAfter,
    "body mm",
    i.bodyMaxDepthMm,
  );
  const flat: any = {};
  for (const k of Object.keys(saved.drape.positions))
    if (/skirt|tunic/.test(k))
      flat[k] = refineGarment(looseSheet((meshes as any)[k].geometry), saved.drape.subdivisions?.[k] ?? 0);
  if (!applyNedoDrape(figure, saved.drape)) throw Error("Drape did not attach");
  mixer.stopAllAction();
  bundle.skeleton.pose?.();
  root.updateMatrixWorld(true);
  for (const k of Object.keys(meshes))
    if (/eyebrow/.test(k)) {
      meshes[k].visible = false;
      delete meshes[k];
    }
  paintEyes(skin, man.iris, "#8d8378");
  console.log("parts", Object.keys(meshes).join(" "));
  const ctx: any = {
    design,
    bundle,
    meshes,
    params: P,
    skin,
    fit,
    flat,
    seed,
    settle,
    bare: man.bare,
  };
  cut(ctx, {
    ...book.cut,
    half: man.pieces?.belt?.half ?? man.pieces?.sash?.half ?? (man.pieces?.sash ? 0.034 : 0.021),
    ...man.cut,
  });
  if (man.bare) bared(ctx);
  const own: any = {};
  const worn = man.pieces ?? {};
  for (const k of Object.keys(worn)) if (!PIECES[k]) throw Error("no piece " + k);
  for (const k of Object.keys(PIECES).filter(k => worn[k])) {
    const o = worn[k];
    const had = new Set(Object.keys(meshes)),
      color = dye(o.color ?? "brown");
    await PIECES[k](ctx, { ...book.pieces?.[k], ...o, color });
    for (const n of Object.keys(meshes))
      if (!had.has(n) && k !== "laces" && !/^garment\.(collar\.|hose)/.test(n))
        own[n] = /plate\.(orb|crest|binding|boss|spikes|nails|bracers)|strap\.(ball|cops|hilt|cord|sockets)/.test(n) ? "#" + (meshes as any)[n].material.color.getHexString() : color;
  }
  {
    const [wide, share] = man.hang ?? (params["outfit.bottom"] === "long-skirt" ? [0.27, 0.8] : [0.21, 0.84]);
    hang(ctx, wide, share);
    if (man.bare) for (const m of tops(ctx)) delete ctx.meshes[m.name];
    // the dead lose clothes and skin later (finish/remains.py), and what was under either shows
    if (!man.remains?.bones) unseen(ctx);
  }
  for (const m of new Set(Object.values(meshes)) as Set<any>)
    if (m.name !== "hair.main" && m.name !== "hair.scalp")
      for (const k of ["map", "normalMap", "roughnessMap", "bumpMap"])
        if (m.material && !m.userData.own) m.material[k] = null;
  const srgb = (c: string) => (q => [q.r, q.g, q.b])(new Color(dye(c)).getRGB({ r: 0, g: 0, b: 0 } as any, "srgb"));
  const printed = (m: any) => {
    const kind = /hose/.test(m.name)
      ? "hose"
      : isTop(m.name)
        ? "top"
        : isLow(m.name)
          ? "bottom"
          : m.name.split(".").pop();
    const layers = man.prints?.[kind];
    return layers && pattern(ctx, m, layers, srgb);
  };
  const scene = figureScene(figure, {
      art: (m: any) =>
        /^garment\.(shirt|tunic|top|robe|[a-z-]*skirt|hose|collar\.[a-z]+)$/.test(m.name)
          ? ground(
              ctx,
              m,
              (q => [q.r, q.g, q.b])(m.material.color.getRGB({ r: 0, g: 0, b: 0 } as any, "srgb")),
              full ? 1024 : 512,
              printed(m),
            )
          : null,
    }),
    c = new Color(man.skin).getRGB({ r: 0, g: 0, b: 0 } as any, "srgb");
  scene.surfaces.find((t: any) => t.kind === "skin")!.color = [c.r, c.g, c.b] as any;
  for (const t of scene.surfaces) console.log(" ", t.id, t.kind, (t as any).slot ?? "", t.positions.length / 3);
  console.time("paint");
  const image = await paintFigure((await readFigure(scene, { sliceMs: 2500 }))!, readPaintSettings(out.paint), {
    skinSize: full ? 2048 : 1024,
    wearSize: full ? 1024 : 512,
    sliceMs: 2000,
  });
  console.timeEnd("paint");
  for (const { id: n, size, rgba } of image!.surfaces) {
    if (own[n]) {
      const px = rgba as any,
        sum = [0, 0, 0];
      let k = 0;
      for (let i = 0; i < px.length; i += 28) {
        for (let c = 0; c < 3; c++) sum[c] += px[i + c];
        k++;
      }
      const want = new Color(own[n]).getRGB({ r: 0, g: 0, b: 0 } as any, "srgb"),
        q = [want.r, want.g, want.b];
      for (let c = 0; c < 3; c++) {
        const m = (255 * q[c] * 0.82) / (sum[c] / k);
        for (let i = c; i < px.length; i += 4) px[i] = Math.min(255, px[i] * m);
      }
    }
    if (n === "body.skin") cleanSkin(ctx, skin, size, rgba, [255 * c.r, 255 * c.g, 255 * c.b], scene.frame);
    const bytes = encodePng({ width: size, height: size, data: rgba as any, channels: 4 });
    if (n === "body.skin") {
      skin.material.roughness = 0.8;
      maps.set(skin.material, bytes);
      continue;
    }
    const mesh = meshes[n],
      mat = mesh.material.clone();
    mat.name = n;
    mat.color.set(0xffffff);
    mat.roughness = /plate/.test(n) ? 0.45 : /boot|belt|strap/.test(n) ? 0.7 : 0.92;
    mat.vertexColors = false;
    mesh.material = mat;
    if (meshes[n + ".lining"]) meshes[n + ".lining"].material = mat;
    maps.set(mat, bytes);
  }
  bundle.liveRig.skeleton.dispose();
};
const result = await castle.bake(pair, "mpfb-123" as any, { clips } as any, undefined, design);
write(dir + "/pigment.glb", result);
console.timeEnd("all");
process.exit(0);
