#!/usr/bin/env node
// retarget-to-xbot: a clip from Asset Studio's motion library (any skeleton its motion package maps: Mesh2Motion, UAL,
// Viggle) onto the Mixamo X Bot, written as a one-clip GLB on `mixamorig:` joints like the PINOC/Mixamo exports
// splat-enemies.py packs (rusty-dagger #11505: King Lysandus's levitating idle and drift).
//
// It retargets as Studio's Motion editor imports a pack clip (retargetClipBetweenSkeletons at 30 fps, both rests
// captured), exports the X Bot with the one clip, and puts back the colon three.js's loader drops from Mixamo names.
// Studio's motion package is TypeScript, so bundle this against its source with Studio's esbuild, then run the bundle:
//
//   S=~/dev/asset-studio; NODE_PATH=$S/packages/motion/node_modules $S/node_modules/.bin/esbuild \
//     authoring/tools/people/retarget-to-xbot.mjs --bundle --platform=node --format=esm --log-level=warning \
//     --alias:@asset-studio/motion=$S/packages/motion/src/index.ts --outfile=/tmp/retarget-to-xbot.mjs
//   node /tmp/retarget-to-xbot.mjs SOURCE.glb CLIP-NAME OUT.glb [--xbot XBOT.glb]
import fs from 'node:fs';
import path from 'node:path';
import * as THREE from 'three';
import { exportRiggedGlb, loadGlbAsset, retargetClipBetweenSkeletons, RetargetUtils, Utility } from '@asset-studio/motion';

const args = process.argv.slice(2);
const option = (name, fallback) => {
  const at = args.indexOf(name);
  return at < 0 ? fallback : args.splice(at, 2)[1];
};
const xbot = option('--xbot', path.join(process.env.HOME, 'dev/asset-studio/packages/motion-data/packs/mixamo/walking.glb'));
const [source, clipName, out] = args;
if (!out) {
  console.error('usage: retarget-to-xbot.mjs SOURCE.glb CLIP-NAME OUT.glb [--xbot XBOT.glb]');
  process.exit(2);
}

const load = async (file) => {
  const bytes = fs.readFileSync(file);
  return loadGlbAsset(bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength));
};
const skeleton = (loaded) => loaded.skeletons[0] ?? new THREE.Skeleton(Utility.bone_list_from_hierarchy(loaded.scene));

const [from, to] = await Promise.all([load(source), load(xbot)]);
const fromSkeleton = skeleton(from);
const toSkeleton = skeleton(to);
const clip = from.animations[0];
if (!clip) throw new Error(`${source} carries no clip`);
const result = retargetClipBetweenSkeletons(clip, from.scene, fromSkeleton, to.scene, toSkeleton, {
  fps: 30,
  clipName,
  sourceRestTransforms: RetargetUtils.capture_bone_rest_transforms(fromSkeleton),
  targetRestTransforms: RetargetUtils.capture_bone_rest_transforms(toSkeleton),
});
const glb = Buffer.from(await exportRiggedGlb(to.skinnedMeshes, [result.clip], {}));

// The loader drops the colon from Mixamo's joint names (mixamorigHips); the game's bodies name them mixamorig:Hips.
const length = glb.readUInt32LE(12);
const gltf = JSON.parse(glb.subarray(20, 20 + length).toString('utf8'));
for (const node of gltf.nodes) if (node.name?.startsWith('mixamorig') && !node.name.startsWith('mixamorig:')) node.name = `mixamorig:${node.name.slice(9)}`;
// A clip pack takes the export's one skin: X Bot's two meshes share the skeleton, so the second goes, with its skin.
for (const node of gltf.nodes) if (node.skin > 0) { delete node.skin; delete node.mesh; }
gltf.skins = gltf.skins.slice(0, 1);
let json = Buffer.from(JSON.stringify(gltf), 'utf8');
json = Buffer.concat([json, Buffer.alloc((4 - (json.length % 4)) % 4, 0x20)]);
const rest = glb.subarray(20 + length);
const header = Buffer.alloc(20);
header.writeUInt32LE(0x46546c67, 0);
header.writeUInt32LE(2, 4);
header.writeUInt32LE(20 + json.length + rest.length, 8);
header.writeUInt32LE(json.length, 12);
header.writeUInt32LE(0x4e4f534a, 16);
fs.mkdirSync(path.dirname(out), { recursive: true });
fs.writeFileSync(out, Buffer.concat([header, json, rest]));
console.log(`${out}: ${result.clip.name}, ${result.mappingType} (${result.boneMapping.size} joints${result.usedSwingTwist ? ', swing-twist' : ''}), ` +
  `${result.clip.duration.toFixed(2)} s`);
