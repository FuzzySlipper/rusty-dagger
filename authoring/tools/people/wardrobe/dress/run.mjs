// run.mjs ID BOOK OUT draft|full: bundle dress.ts against the Asset Studio checkout in ASSET_STUDIO and run it.
// It is imported, never made the entry script: the Studio's garment packer, bundled with it, starts itself when it is one
// and would rewrite the Studio's shared packs.
import { readFileSync as read } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const studio = process.env.ASSET_STUDIO,
  pkg = studio + "/packages/parahuman",
  out = join(process.argv[4], "dress.mjs");
const { build } = await import(studio + "/node_modules/esbuild/lib/main.js");

// Places where the Studio's character export has no hook of its own: the fitted outfit is handed to `tailor` before it
// is finished, and the head to `reshape` before the outfit is fitted. A changed Studio fails here, by name.
const HOOKS = {
  outfit: [
    ["textures: false, seed: 1", "textures: true, seed: 1"],
    ["clothQuality: 'low'", "clothQuality: outfit.clothQuality ?? 'low'"],
    ["bundle.liveRig.skeleton.dispose();", ""],
    // which skin the clothes hide is decided in pieces.ts, once they are cut
    ["  coveredSkin(skin, fit, cloth);", "  skin.geometry.setIndex(fit.meshes['body.skin'].geometry.index!.clone());"],
    ["return { morph, fitted, params, meshes, map:", "return { bundle, morph, fitted, params, meshes, map:"],
  ],
  "game-bake": [
    [
      "const { points } = evaluate(reg, face, r);",
      "let { points } = evaluate(reg, face, r); points = globalThis.reshape(points, body, meshes[0], animate);",
    ],
    [
      "finishOutfit(dataRoot, skin, fit, outfit, garmentMaps, triangles);",
      "await globalThis.tailor(skin, fit, outfit, garmentMaps); finishOutfit(dataRoot, skin, fit, outfit, garmentMaps, triangles);",
    ],
  ],
};
await build({
  bundle: true,
  format: "esm",
  platform: "node",
  logLevel: "error",
  entryPoints: [fileURLToPath(new URL("dress.ts", import.meta.url))],
  outfile: out,
  nodePaths: [pkg + "/node_modules", studio + "/node_modules"],
  alias: { "@src": pkg + "/src", "@study": pkg + "/studies/metahuman-faces" },
  plugins: [
    {
      name: "studio",
      setup(b) {
        b.onLoad({ filter: /studies\/metahuman-faces\/(outfit|game-bake)\.ts$/ }, ({ path }) => {
          let text = read(path, "utf8");
          for (const [from, to] of HOOKS[path.match(/([a-z-]+)\.ts$/)[1]]) {
            if (!text.includes(from)) throw Error(`${path} no longer has: ${from}`);
            text = text.replace(from, to);
          }
          return { loader: "ts", contents: text, resolveDir: dirname(path) };
        });
        b.onResolve({ filter: /^nedo-web-sim$/ }, () => ({
          path: pkg + "/node_modules/nedo-web-sim/dist/index.js",
          external: true,
        }));
      },
    },
  ],
});
await import(pathToFileURL(out).href);
