import { useEffect, useState } from 'preact/hooks';
import { serverUrl, studioAssetIds } from '../api';
import { pageUrl, studioAssetUrl } from '../router';
import { ASSET_LABELS, isCharacterRow } from '../types';
import { useApp } from '../state';
import { ImageCompare } from '../components/StudioViewers';
import { Breadcrumb, Empty, FactList, PageHeading, SpritePreview } from '../components/ui';

const VIEW_LABELS: Record<string, string> = {
  classic: 'Classic source',
  sprite: 'Sprite',
  front: 'Mesh front',
  side: 'Mesh side',
  rear: 'Mesh rear',
};

export function AssetDetailPage({ id }: { id: string }) {
  const { catalog, categoryOf } = useApp();
  if (!catalog) return null;

  const category = categoryOf(id);
  const row = category ? catalog[category].find(item => item.id === id) : undefined;
  if (!row || isCharacterRow(row)) {
    return (
      <>
        <PageHeading title="Unable to open this view" />
        <Empty>Asset record not found.</Empty>
      </>
    );
  }

  const views = Object.entries(row.views ?? (row.preview ? { classic: row.preview } : {}));

  return (
    <>
      <Breadcrumb href={pageUrl(row.category)} label={ASSET_LABELS[row.category]} />
      <PageHeading
        title={row.name}
        intro={`${row.id}${row.kind ? ` · ${row.kind}` : ''}`}
        action={
          row.views ? (
            <a class="button" href={serverUrl('/media/flora/')} target="_blank" rel="noopener">
              Original flora review
            </a>
          ) : undefined
        }
      />
      <FactList facts={row.facts} />
      {row.art ? <RefreshedArt paths={row.art} /> : null}
      {row.views?.sprite && row.views.front ? (
        <article class="panel">
          <h2>Sprite against mesh</h2>
          <ImageCompare src={row.views.sprite} compare={row.views.front} label="Sprite" compareLabel="Mesh front" mode="side-by-side" />
        </article>
      ) : null}
      {views.length ? (
        <div class="asset-views">
          {views.map(([angle, url]) => (
            <article key={angle} class="panel depiction">
              <h2>{VIEW_LABELS[angle] ?? angle}</h2>
              <SpritePreview url={url} alt={angle} pixel={angle === 'classic'} />
              <a class="source-link" href={url}>
                Open image
              </a>
            </article>
          ))}
        </div>
      ) : null}
    </>
  );
}

/** The art pack files a record draws, each opening as Studio's asset: its viewers, ratings and the classic compare. */
function RefreshedArt({ paths }: { paths: string[] }) {
  const [ids, setIds] = useState<Map<string, string> | null>(null);
  const [error, setError] = useState('');

  useEffect(() => {
    studioAssetIds()
      .then(setIds)
      .catch(err => setError(err instanceof Error ? err.message : String(err)));
  }, []);

  return (
    <article class="panel">
      <h2>Refreshed art</h2>
      {error ? <p class="muted">{error}</p> : null}
      <ul>
        {paths.map(path => {
          const id = ids?.get(path);
          return (
            <li key={path}>
              {id ? <a href={studioAssetUrl(id)}>{id}</a> : <code>{path}</code>}
              {ids && !id ? <small class="muted"> not in Studio's catalog</small> : null}
            </li>
          );
        })}
      </ul>
    </article>
  );
}
