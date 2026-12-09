import { useEffect, useState } from 'preact/hooks';
import { apiRequest, isAbortError } from './api';
import { assetUrl, pipelineUrl, subjectUrl } from './router';
import { ImageCompare } from './components/StudioViewers';
import { ASSET_LABELS, type AssetCategory, type CharacterDetail } from './types';

/** The asset Studio's detail view shows (`ctx.asset`). */
export interface StudioAsset {
  id: string;
  kind: string;
  path: string;
}

interface ArtRecord {
  id: string;
  name: string;
  category: AssetCategory;
  /** The classic picture a record shows, and this file as the CMS serves it; set for records other than characters. */
  classic?: string | null;
  file?: string;
}

const isCharacter = (record: ArtRecord) => record.category === 'people' || record.category === 'creatures';

/** The Daggerfall records a file of the art pack depicts, with a character's pipelines, concept art and game use. */
export function Inspector({ asset }: { asset: StudioAsset }) {
  const [records, setRecords] = useState<ArtRecord[] | null>(null);
  const [error, setError] = useState('');

  useEffect(() => {
    const controller = new AbortController();
    apiRequest<{ records: ArtRecord[] }>(`/api/art-records?path=${encodeURIComponent(asset.path)}`, { signal: controller.signal })
      .then(body => setRecords(body.records))
      .catch(err => !isAbortError(err) && setError(err instanceof Error ? err.message : String(err)));
    return () => controller.abort();
  }, [asset.path]);

  if (error) return <p class="muted">{error}</p>;
  if (!records) return <p class="muted">Looking up Daggerfall records…</p>;
  if (!records.length) return <p class="muted">No Daggerfall record draws this file.</p>;
  return (
    <>
      {records.map(record =>
        isCharacter(record) ? (
          <CharacterFacts key={record.id} record={record} />
        ) : (
          <div key={record.id}>
            <p>
              <a href={assetUrl(record.id)}>{record.name}</a> <small>{record.id} · {ASSET_LABELS[record.category]}</small>
            </p>
            {asset.kind === 'image' && record.classic && record.file ? (
              <ImageCompare src={record.classic} compare={record.file} label="Classic" compareLabel="Refreshed" mode="swipe" />
            ) : null}
          </div>
        ),
      )}
    </>
  );
}

function CharacterFacts({ record }: { record: ArtRecord }) {
  const [detail, setDetail] = useState<CharacterDetail | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    apiRequest<CharacterDetail>(`/api/characters/${encodeURIComponent(record.id)}`, { signal: controller.signal })
      .then(setDetail)
      .catch(() => undefined);
    return () => controller.abort();
  }, [record.id]);

  const pack = detail?.peoplePack;
  return (
    <div>
      <p>
        <a href={subjectUrl(record.id)}>{record.name}</a> <small>{record.id} · {ASSET_LABELS[record.category]}</small>
      </p>
      {detail ? (
        <ul class="muted">
          <li>
            Pipelines:{' '}
            {detail.pipelineIds.length
              ? detail.pipelineIds.map((id, index) => (
                  <span key={id}>
                    {index ? ', ' : ''}
                    <a href={pipelineUrl(id)}>{id}</a>
                  </span>
                ))
              : 'none'}
          </li>
          {detail.conceptStage ? (
            <li>
              Concept art: {detail.conceptStage.count} candidates
              {detail.conceptStage.approved ? `, ${detail.conceptStage.approved.name} approved` : ''}
            </li>
          ) : null}
          {pack ? (
            <li>
              Game use: {pack.cast.length} cast, {pack.spawners.length} spawner pools, {pack.slotCount} block slots
            </li>
          ) : null}
        </ul>
      ) : null}
    </div>
  );
}
