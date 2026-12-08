import { useEffect, useRef, useState } from 'preact/hooks';

// Asset Studio's zero-server viewers. The server copies the installed Studio's bundles to /vendor/asset-studio/ when it
// starts (`studio export-embed`); they are generated, never committed.
const VENDOR = '/vendor/asset-studio/';
type Bundle = 'mesh-viewer' | 'media-viewer' | 'splat-viewer';

interface MeshModule {
  registerMeshLoader(extension: string, loader: (url: string, context: { three: typeof import('three') }) => Promise<{ object: unknown }>): void;
}

const loaded = new Map<Bundle, Promise<unknown>>();

function loadBundle(bundle: Bundle): Promise<unknown> {
  let promise = loaded.get(bundle);
  if (!promise) {
    const style = document.createElement('link');
    style.rel = 'stylesheet';
    style.href = `${VENDOR}${bundle}.css`;
    document.head.append(style);
    const url = `${VENDOR}${bundle}.bundle.mjs`;
    promise = import(/* @vite-ignore */ url).then(module => {
      if (bundle === 'mesh-viewer') (module as MeshModule).registerMeshLoader('.rstatmsh', loadRstatmsh);
      return module;
    });
    promise.catch(() => loaded.delete(bundle));
    loaded.set(bundle, promise);
  }
  return promise;
}

// A remodel's slot textures by its mesh URL, set by the viewer that opens it.
const slotTextures = new Map<string, Record<string, string>>();

async function loadRstatmsh(url: string, { three }: { three: typeof import('three') }) {
  const [{ parseRstatmsh }, buffer] = await Promise.all([
    import('../viewer/rstatmsh'),
    fetch(url).then(response => {
      if (!response.ok) throw new Error(`HTTP ${response.status} loading ${url}`);
      return response.arrayBuffer();
    }),
  ]);
  const parsed = parseRstatmsh(buffer, three);
  const textures = slotTextures.get(new URL(url, location.href).pathname) ?? {};
  const loader = new three.TextureLoader();
  const materials = parsed.materialSlots.map(slot => {
    const texture = textures[String(slot)];
    if (!texture) return new three.MeshStandardMaterial({ color: 0x9a9184 });
    const map = loader.load(texture);
    map.colorSpace = three.SRGBColorSpace;
    map.wrapS = map.wrapT = three.RepeatWrapping;
    return new three.MeshStandardMaterial({ map });
  });
  return { object: new three.Mesh(parsed.geometry, materials.length === 1 ? materials[0] : materials) };
}

/** Mounts one Asset Studio element with the given attributes once its bundle has loaded. */
function StudioElement({ bundle, tag, attributes }: { bundle: Bundle; tag: string; attributes: Record<string, string> }) {
  const host = useRef<HTMLDivElement>(null);
  const [error, setError] = useState<string | null>(null);
  const key = JSON.stringify(attributes);

  useEffect(() => {
    let current = true;
    setError(null);
    loadBundle(bundle).then(
      () => {
        if (!current || !host.current) return;
        const element = document.createElement(tag);
        for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, value);
        host.current.replaceChildren(element);
      },
      () => current && setError('The Asset Studio viewers are unavailable: the CMS copies them from `studio export-embed` when it starts.'),
    );
    return () => {
      current = false;
      host.current?.replaceChildren();
    };
  }, [bundle, tag, key]);

  return error ? <p class="muted">{error}</p> : <div class="studio-viewer" ref={host} />;
}

export interface MeshSource {
  url: string;
  slots?: Record<string, string>;
}

export function MeshViewer({ mesh }: { mesh: MeshSource }) {
  if (mesh.slots) slotTextures.set(mesh.url, mesh.slots);
  return <StudioElement bundle="mesh-viewer" tag="as-mesh-viewer" attributes={{ src: mesh.url }} />;
}

export function ImageCompare({ src, compare, label, compareLabel, mode }: {
  src: string;
  compare: string;
  label: string;
  compareLabel: string;
  mode: 'side-by-side' | 'swipe';
}) {
  return (
    <StudioElement
      bundle="media-viewer"
      tag="as-image-compare"
      attributes={{ src, 'compare-src': compare, label, 'compare-label': compareLabel, mode, pixelated: 'true' }}
    />
  );
}

export function SplatViewer({ manifest, title }: { manifest: string; title: string }) {
  return <StudioElement bundle="splat-viewer" tag="as-splat-viewer" attributes={{ manifest, title }} />;
}
