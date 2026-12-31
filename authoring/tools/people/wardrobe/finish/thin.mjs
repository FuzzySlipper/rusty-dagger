// thin.mjs STUDIO: simplify each {p, i, a, target, error} read from stdin with meshoptimizer, keeping its own vertices.
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";

const studio = createRequire(process.argv[2] + "/packages/parahuman/package.json");
const { MeshoptSimplifier: M } = await import(studio.resolve("meshoptimizer/simplifier"));
await M.ready;
const as = (Type, text) => {
  const b = Buffer.from(text, "base64");
  return new Type(b.buffer.slice(b.byteOffset, b.byteOffset + b.byteLength));
};
const out = JSON.parse(readFileSync(0, "utf8")).map(({ p, i, a, target, error }) => {
  const [r] = M.simplifyWithAttributes(
    as(Uint32Array, i),
    as(Float32Array, p),
    3,
    as(Float32Array, a),
    5,
    [0.3, 0.3, 0.3, 0.5, 0.5],
    null,
    Math.max(3, Math.floor(target) * 3),
    error,
  );
  return { i: Buffer.from(r.buffer, r.byteOffset, r.byteLength).toString("base64") };
});
process.stdout.write(JSON.stringify(out));
