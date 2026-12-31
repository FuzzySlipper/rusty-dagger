#!/usr/bin/env node
// thin-base: a hybrid body's base mesh (`extras.splatBaseMesh`) at a triangle budget, its splats, rig and material as they are.
//
//   node authoring/tools/people/thin-base.mjs IN.glb OUT.glb --triangles N [--error METRES]
//
// The mesh only backs the splats, but the game poses every vertex of it each frame for every figure shown, seen or not,
// so a scaffold kept whole (190,000 triangles) costs a town full of animals several milliseconds. Vertices standing at one
// place are joined first (a scaffold split at its seams will not simplify across them), their normals and colours
// averaged; then meshoptimizer collapses edges, holding colour and normal, down to N triangles or until the
// surface would move more than METRES (3 mm unless given). Every vertex kept stands where the mesh had one, with its weights.
// meshoptimizer is asset-studio's (MESHOPTIMIZER names another copy's meshopt_simplifier.js).
import fs from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

const [input, output, ...rest] = process.argv.slice(2);
const option = (name, fallback) => {
  const at = rest.indexOf(name);
  return at < 0 ? fallback : Number(rest[at + 1]);
};
const triangles = option('--triangles', NaN), error = option('--error', 0.003);
if (!input || !output || !(triangles > 0) || !(error > 0)) {
  console.error('usage: thin-base.mjs IN.glb OUT.glb --triangles N [--error METRES]');
  process.exit(2);
}
const simplifierPath = process.env.MESHOPTIMIZER
  ?? path.join(process.env.HOME, 'dev/asset-studio/node_modules/.pnpm/meshoptimizer@1.1.1/node_modules/meshoptimizer/meshopt_simplifier.js');
const { MeshoptSimplifier } = await import(pathToFileURL(simplifierPath));
await MeshoptSimplifier.ready;

const glb = fs.readFileSync(input);
if (glb.toString('latin1', 0, 4) !== 'glTF') throw new Error(`${input} is not a GLB`);
const jsonLength = glb.readUInt32LE(12);
const doc = JSON.parse(glb.toString('utf8', 20, 20 + jsonLength));
const bin = glb.subarray(28 + jsonLength);

const WIDTH = { SCALAR: 1, VEC2: 2, VEC3: 3, VEC4: 4, MAT4: 16 };
const BYTES = { 5120: 1, 5121: 1, 5122: 2, 5123: 2, 5125: 4, 5126: 4 };
/** An accessor's elements as tightly packed bytes. */
const packed = index => {
  const a = doc.accessors[index], view = doc.bufferViews[a.bufferView], size = WIDTH[a.type] * BYTES[a.componentType];
  const start = (view.byteOffset ?? 0) + (a.byteOffset ?? 0), stride = view.byteStride ?? size, out = Buffer.alloc(size * a.count);
  for (let i = 0; i < a.count; i++) bin.copy(out, i * size, start + i * stride, start + i * stride + size);
  return { bytes: out, size, accessor: a };
};
const floats = ({ bytes, accessor }) => {
  if (accessor.componentType !== 5126) throw new Error('positions, normals and colours are read as floats');
  return new Float32Array(bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.length));
};

const bases = doc.meshes.flatMap(mesh => mesh.primitives).filter(primitive => primitive.extras?.splatBaseMesh === true);
if (bases.length !== 1) throw new Error(`${input} has ${bases.length} base meshes; this thins one`);
const [base] = bases;
const streams = Object.fromEntries(Object.entries(base.attributes).map(([name, index]) => [name, packed(index)]));
const positions = floats(streams.POSITION), normals = floats(streams.NORMAL);
const colours = streams.COLOR_0 ? floats(streams.COLOR_0) : null, colourWidth = colours ? WIDTH[streams.COLOR_0.accessor.type] : 0;
const indexStream = packed(base.indices);
const indices = Uint32Array.from({ length: indexStream.accessor.count }, (_, i) => indexStream.accessor.componentType === 5125
  ? indexStream.bytes.readUInt32LE(i * 4) : indexStream.bytes.readUInt16LE(i * 2));
const count = positions.length / 3;

// Join what stands at one place (to 0.01 mm).
const joined = new Map(), first = new Uint32Array(count), sums = new Float32Array(count * 3), shares = new Uint32Array(count),
  tints = new Float32Array(count * colourWidth);
for (let v = 0; v < count; v++) {
  let key = '';
  for (let k = 0; k < 3; k++) key += `${Math.round(positions[v * 3 + k] * 1e5)},`;
  if (!joined.has(key)) joined.set(key, v);
  first[v] = joined.get(key);
  for (let k = 0; k < 3; k++) sums[first[v] * 3 + k] += normals[v * 3 + k];
  for (let k = 0; k < colourWidth; k++) tints[first[v] * colourWidth + k] += colours[v * colourWidth + k];
  shares[first[v]]++;
}
for (const v of joined.values()) {
  for (let k = v * colourWidth; k < (v + 1) * colourWidth; k++) streams.COLOR_0.bytes.writeFloatLE(colours[k] = tints[k] / shares[v], k * 4);
  const length = Math.hypot(sums[v * 3], sums[v * 3 + 1], sums[v * 3 + 2]);
  // Where joined sides face opposite ways the vertex keeps its own normal.
  if (length > 1e-3) for (let k = 0; k < 3; k++) streams.NORMAL.bytes.writeFloatLE(normals[v * 3 + k] = sums[v * 3 + k] / length, (v * 3 + k) * 4);
}
const welded = [];
for (let t = 0; t < indices.length; t += 3) {
  const [a, b, c] = [first[indices[t]], first[indices[t + 1]], first[indices[t + 2]]];
  if (a !== b && b !== c && a !== c) welded.push(a, b, c);
}

const held = 3 + Math.min(3, colourWidth), attributes = new Float32Array(count * held);
for (let v = 0; v < count; v++) {
  attributes.set(normals.subarray(v * 3, v * 3 + 3), v * held);
  for (let k = 3; k < held; k++) attributes[v * held + k] = colours[v * colourWidth + k - 3];
}
// Sparse: a vertex joined away still stands in the arrays, and would be taken for a seam.
const [thin, moved] = MeshoptSimplifier.simplifyWithAttributes(Uint32Array.from(welded), positions, 3, attributes, held,
  [0.003, 0.003, 0.003, 0.02, 0.02, 0.02].slice(0, held), null, Math.floor(triangles) * 3, error, ['Sparse', 'ErrorAbsolute']);

// Only the vertices still drawn, in the order the triangles use them.
const kept = [], place = new Map();
const drawn = Uint32Array.from(thin, v => place.get(v) ?? (place.set(v, kept.length), kept.push(v) - 1));
const replaced = new Map([[base.indices, { bytes: Buffer.from(drawn.buffer), count: drawn.length }]]);
for (const [name, index] of Object.entries(base.attributes)) {
  const { bytes, size } = streams[name], out = Buffer.alloc(kept.length * size);
  kept.forEach((v, at) => bytes.copy(out, at * size, v * size, v * size + size));
  replaced.set(index, { bytes: out, count: kept.length });
}

// The file again: the base mesh's accessors on views of their own, everything else byte for byte.
const parts = [], views = [];
let length = 0;
const add = (bytes, view) => {
  const gap = -length & 3;
  parts.push(Buffer.alloc(gap), bytes);
  views.push({ ...view, buffer: 0, byteOffset: length + gap, byteLength: bytes.length });
  length += gap + bytes.length;
  return views.length - 1;
};
const carried = new Map();
const carry = index => {
  if (!carried.has(index)) {
    const { byteOffset = 0, byteLength, ...view } = doc.bufferViews[index];
    carried.set(index, add(bin.subarray(byteOffset, byteOffset + byteLength), view));
  }
  return carried.get(index);
};
doc.accessors = doc.accessors.map((accessor, index) => {
  const fresh = replaced.get(index);
  if (!fresh) return accessor.bufferView === undefined ? accessor : { ...accessor, bufferView: carry(accessor.bufferView) };
  const { byteOffset, ...own } = accessor;
  if (index === base.indices) own.componentType = 5125;
  if (index === base.attributes.POSITION) {
    const at = kept.flatMap(v => [[...positions.subarray(v * 3, v * 3 + 3)]]);
    own.min = [0, 1, 2].map(k => at.reduce((least, p) => Math.min(least, p[k]), Infinity));
    own.max = [0, 1, 2].map(k => at.reduce((most, p) => Math.max(most, p[k]), -Infinity));
  }
  return { ...own, bufferView: add(fresh.bytes, {}), count: fresh.count };
});
for (const image of doc.images ?? []) if (image.bufferView !== undefined) image.bufferView = carry(image.bufferView);
doc.bufferViews = views;
doc.buffers = [{ byteLength: length }];
const hybrid = doc.asset.extras?.hybrid;
if (hybrid) Object.assign(hybrid, { base_vertices: kept.length, base_triangles: drawn.length / 3 });

const pad = (bytes, fill) => Buffer.concat([bytes, Buffer.alloc(-bytes.length & 3, fill)]);
const chunk = (kind, bytes) => {
  const head = Buffer.alloc(8);
  head.writeUInt32LE(bytes.length, 0);
  head.write(kind, 4, 'latin1');
  return Buffer.concat([head, bytes]);
};
const body = Buffer.concat([chunk('JSON', pad(Buffer.from(JSON.stringify(doc)), ' ')), chunk('BIN\0', pad(Buffer.concat(parts), 0))]);
const head = Buffer.alloc(12);
head.write('glTF', 0, 'latin1');
head.writeUInt32LE(2, 4);
head.writeUInt32LE(12 + body.length, 8);
fs.writeFileSync(output, Buffer.concat([head, body]));
console.log(`${path.basename(output)}: ${indices.length / 3} triangles, ${count} vertices -> ${drawn.length / 3}, ${kept.length}; the surface moved at most ${(moved * 1000).toFixed(2)} mm`);
