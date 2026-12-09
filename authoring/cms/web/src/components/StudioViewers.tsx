import { useEffect, useRef } from 'preact/hooks';

/** Mounts one of Studio's viewer elements, which the Studio page defines globally (`<as-mesh-viewer>`, …). */
function StudioElement({ tag, attributes }: { tag: string; attributes: Record<string, string> }) {
  const host = useRef<HTMLDivElement>(null);
  const key = JSON.stringify(attributes);

  useEffect(() => {
    const element = document.createElement(tag);
    for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, value);
    host.current?.replaceChildren(element);
    return () => host.current?.replaceChildren();
  }, [tag, key]);

  return <div class="studio-viewer" ref={host} />;
}

export interface MeshSource {
  url: string;
  slots?: Record<string, string>;
}

export function MeshViewer({ mesh }: { mesh: MeshSource }) {
  return <StudioElement tag="as-mesh-viewer" attributes={{ src: mesh.url }} />;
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
      tag="as-image-compare"
      attributes={{ src, 'compare-src': compare, label, 'compare-label': compareLabel, mode, pixelated: 'true' }}
    />
  );
}

export function SplatViewer({ manifest, title }: { manifest: string; title: string }) {
  return <StudioElement tag="as-splat-viewer" attributes={{ manifest, title }} />;
}
