import { useMemo, useState } from 'preact/hooks';
import type { CharacterSummary } from '../types';
import { useApp } from '../state';
import { matchRecords } from '../pages/AssetListingPage';
import { Modal } from './Modal';
import { Chip, Empty, SpritePreview } from './ui';

/** Chooses a People record (npc-###) from the People page's own list, shown by its concept art and classic sprite. */
export function PeoplePickerModal({
  open,
  title,
  current,
  onSelect,
  onClose,
}: {
  open: boolean;
  title: string;
  current?: string | null;
  onSelect: (person: CharacterSummary) => void;
  onClose: () => void;
}) {
  const { catalog } = useApp();
  const [query, setQuery] = useState('');
  const [onlyConcept, setOnlyConcept] = useState(false);
  const people = catalog?.people ?? [];

  const filtered = useMemo(
    () => matchRecords(people, query).filter(row => !onlyConcept || row.curation?.hasApprovedConcept),
    [people, query, onlyConcept],
  );

  return (
    <Modal open={open} title={title} subtitle="Every People record, as the People page lists them" onClose={onClose}>
      <div class="picker-body">
        <div class="filters">
          <label>
            Search name or id
            <input
              type="search"
              value={query}
              placeholder="e.g. baltham, npc-042, guard"
              onInput={event => setQuery((event.currentTarget as HTMLInputElement).value)}
            />
          </label>
          <label class="mark-filter">
            <input
              type="checkbox"
              checked={onlyConcept}
              onChange={event => setOnlyConcept((event.currentTarget as HTMLInputElement).checked)}
            />{' '}
            Has approved concept
          </label>
          <output>{filtered.length} people</output>
        </div>

        {!catalog ? <p>Loading people…</p> : null}
        {catalog && !filtered.length ? <Empty>No matching people.</Empty> : null}
        {filtered.length ? (
          <div class="picker-grid people-picker-grid">
            {filtered.map(row => (
              <button
                key={row.id}
                type="button"
                data-npc-id={row.id}
                class={`picker-card people-picker-card${row.id === current ? ' selected' : ''}`}
                onClick={() => {
                  onSelect(row);
                  onClose();
                }}
              >
                <div class="people-picker-art">
                  <SpritePreview url={row.conceptPreview} alt={`${row.name} concept`} className="people-picker-concept" />
                  <SpritePreview url={row.classic} alt={`${row.name} sprite`} pixel className="picker-thumb" />
                </div>
                <div class="picker-info">
                  <code>{row.id}</code>
                  <strong>{row.name}</strong>
                  <small class="muted">{row.kind}</small>
                  <div class="tile-badges">
                    {row.curation?.hasApprovedConcept ? <Chip state="approved" label="Concept" /> : null}
                    {row.curation?.castCount ? <Chip state="approved" label={`Cast (${row.curation.castCount})`} /> : null}
                  </div>
                </div>
              </button>
            ))}
          </div>
        ) : null}
      </div>
    </Modal>
  );
}
