import type * as THREE from 'three';
import { parseRstatmsh } from './rstatmsh';

interface ArtReplacements {
  surfaces: Record<string, string>;
  models: Record<string, { meshUrl: string; slots: Record<string, { textureUrl?: string; material?: string }> }>;
}

/** Studio serves the art pack as its `runtime` mount; the sidecar serves it and the import's media under its own mounts. */
const RUNTIME = '/media/runtime/';
const SIDECAR_ART_PACK = '/media/art-pack/';
const ART_PACK_MATERIAL = 'worldrpg/packs/daggerfall.art-replacements/';
const CLASSIC_SURFACE = /^material\/texture-(\d+)-(\d+)(?:\/|$)/;

let replacements: { ext: string; data: Promise<ArtReplacements> } | null = null;

function artReplacements(ext: string): Promise<ArtReplacements> {
  if (replacements?.ext !== ext) {
    const data = fetch(`${ext}/api/world-blocks/appearance`)
      .then(response => {
        if (!response.ok) throw new Error(`HTTP ${response.status} reading the art pack's replacements`);
        return response.json() as Promise<{ artReplacements: ArtReplacements }>;
      })
      .then(body => body.artReplacements);
    data.catch(() => (replacements = null));
    replacements = { ext, data };
  }
  return replacements.data;
}

/**
 * Studio's `<as-mesh-viewer>` loader for the art pack's `.rstatmsh` meshes. Each slot draws the texture the game draws with
 * refreshed art on: the payload's slot texture, else the art pack file or refreshed surface the slot names, else the classic
 * surface. A slot naming none of these (the travel map's coded materials) draws plain.
 */
export async function loadRstatmsh(url: string, { three }: { three: typeof THREE }): Promise<{ object: THREE.Object3D }> {
  const path = new URL(url, location.href).pathname;
  const runtime = path.indexOf(RUNTIME);
  if (runtime < 0) throw new Error(`${url} is not a file of the art pack`);
  const apiBase = path.slice(0, runtime);
  const ext = `${apiBase}/ext/dagger`;
  const packUrl = (relative: string) => `${apiBase}${RUNTIME}${relative}`;
  const meshPath = path.slice(runtime + RUNTIME.length);

  const [response, art] = await Promise.all([fetch(url), artReplacements(ext)]);
  if (!response.ok) throw new Error(`HTTP ${response.status} loading ${url}`);
  const parsed = parseRstatmsh(await response.arrayBuffer(), three);
  const model = Object.values(art.models).find(entry => entry.meshUrl === `${SIDECAR_ART_PACK}${meshPath}`);

  const textureOf = (slot: number, name: string): string | null => {
    const override = model?.slots[String(slot)];
    if (override?.textureUrl?.startsWith(SIDECAR_ART_PACK)) return packUrl(override.textureUrl.slice(SIDECAR_ART_PACK.length));
    const material = override?.material ?? name;
    if (material.startsWith(ART_PACK_MATERIAL)) return packUrl(material.slice(ART_PACK_MATERIAL.length));
    const surface = CLASSIC_SURFACE.exec(material);
    if (!surface) return null;
    const refreshed = art.surfaces[`${surface[1]}-${surface[2]}`];
    return refreshed?.startsWith(SIDECAR_ART_PACK)
      ? packUrl(refreshed.slice(SIDECAR_ART_PACK.length))
      : `${ext}/media/world-materials/texture-${surface[1]}-${surface[2]}.png`;
  };

  const loader = new three.TextureLoader();
  const materials = parsed.materialNames.map((name, group) => {
    const textureUrl = textureOf(parsed.materialSlots[group], name);
    if (!textureUrl) return new three.MeshStandardMaterial({ color: 0x7c8a96, roughness: 0.9, metalness: 0 });
    const texture = loader.load(textureUrl);
    texture.wrapS = texture.wrapT = three.RepeatWrapping;
    texture.flipY = false;
    texture.colorSpace = three.SRGBColorSpace;
    return new three.MeshStandardMaterial({ map: texture, roughness: 0.9, metalness: 0, alphaTest: 0.25 });
  });
  const fallback = new three.MeshStandardMaterial({ color: 0x7c8a96, roughness: 0.9, metalness: 0 });
  return { object: new three.Mesh(parsed.geometry, materials.length > 1 ? materials : (materials[0] ?? fallback)) };
}
