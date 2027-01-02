/**
 * Daggerfall's stone-framed shell for `RustyWorlds.Presentation.PackPage`.
 * State arrives as `hud.worldsPack`; actions claim `worlds.pack` (`worlds.pack.v1`).
 */
export interface WorldsPackPlaceFacts {
  readonly key: string;
  readonly text: string;
  readonly picture: string;
  readonly count: number;
  readonly about: string;
  readonly faded?: boolean;
}

export interface WorldsPackSideFacts {
  readonly title: string;
  readonly holds: string;
  readonly load?: { readonly has: number; readonly most: number } | null;
  readonly columns: number;
  readonly hasPlaces: boolean;
  readonly sort: string;
  readonly places: readonly (WorldsPackPlaceFacts | null)[];
  readonly marks: readonly string[];
  readonly whyNot: readonly string[];
}

export interface WorldsPackSidesFacts {
  readonly open: WorldsPackSideFacts | null;
  readonly own: WorldsPackSideFacts;
}

export interface WorldsPackFacts {
  readonly revision: number;
  readonly sides: WorldsPackSidesFacts | null;
  readonly onOwn: boolean;
  readonly chosen: number;
  readonly chosenWorn?: number;
  readonly many: number;
  readonly carried: { readonly own: boolean; readonly key: string; readonly words: string } | null;
  readonly uses: readonly { readonly verb: string; readonly words: string; readonly whyNot: string; readonly minded: boolean }[];
  readonly doing: number;
  readonly filters?: readonly string[];
  readonly filter?: number;
  readonly said: string;
  readonly keys: string;
}

export interface WorldsPackRequest {
  readonly act: 'choose' | 'pick' | 'put' | 'use' | 'more' | 'let-go' | 'filter' | 'sort' | 'back' | 'close' | 'open' | 'have' | 'want';
  readonly own?: boolean;
  readonly place?: number;
  readonly key?: string | null;
  readonly many?: number;
  readonly filter?: number;
  readonly verb?: string;
  readonly words?: string;
  readonly held?: boolean;
  readonly carries?: string | null;
  readonly revision?: number;
  readonly press?: number;
}

export const WORLDS_PACK_INTENT = 'worlds.pack';
export const WORLDS_PACK_CONTRACT = 'worlds.pack.v1';

export interface WorldsPackShell {
  readonly dialog: HTMLDialogElement;
  readonly open: () => boolean;
  readonly back: () => void;
  update(value: unknown): void;
  dispose(): void;
}

export function isWorldsPackFacts(value: unknown): value is WorldsPackFacts {
  if (typeof value !== 'object' || value === null) return false;
  const candidate = value as Record<string, unknown>;
  return typeof candidate.revision === 'number' && typeof candidate.onOwn === 'boolean'
    && typeof candidate.chosen === 'number' && Array.isArray(candidate.uses);
}

export function mountWorldsPack(host: HTMLElement, ask: (request: WorldsPackRequest) => void): WorldsPackShell {
  const dialog = document.createElement('dialog');
  dialog.className = 'dagger-worlds-pack dagger-frame';
  dialog.setAttribute('aria-labelledby', 'dagger-worlds-pack-title');

  const head = document.createElement('header');
  head.className = 'dagger-worlds-head';
  const title = document.createElement('h2');
  title.id = 'dagger-worlds-pack-title';
  title.className = 'dagger-frame-title';
  title.textContent = 'Pack';
  const holds = document.createElement('span');
  holds.className = 'dagger-worlds-holds';
  const sortButton = document.createElement('button');
  sortButton.type = 'button';
  sortButton.textContent = 'Sort';
  const closeButton = document.createElement('button');
  closeButton.type = 'button';
  closeButton.textContent = 'Close';
  head.append(title, holds, sortButton, closeButton);

  const filters = document.createElement('div');
  filters.className = 'dagger-worlds-filters';
  filters.setAttribute('role', 'tablist');

  const grid = document.createElement('div');
  grid.className = 'dagger-worlds-pack-grid dagger-panel';
  grid.setAttribute('role', 'listbox');

  const uses = document.createElement('div');
  uses.className = 'dagger-worlds-acts';

  const said = document.createElement('p');
  said.className = 'dagger-worlds-said';
  said.setAttribute('role', 'status');
  const keys = document.createElement('p');
  keys.className = 'dagger-worlds-keys';

  dialog.append(head, filters, grid, uses, said, keys);
  host.append(dialog);

  let facts: WorldsPackFacts | null = null;
  let keptSides: WorldsPackSidesFacts | null = null;
  let keptRevision = -1;
  let presses = 1;

  sortButton.addEventListener('click', () => { if (facts) ask({ act: 'sort', own: true }); });
  closeButton.addEventListener('click', () => { if (facts) ask({ act: 'close' }); });
  dialog.addEventListener('cancel', event => { event.preventDefault(); if (facts) ask({ act: 'back' }); });

  return {
    dialog,
    open: () => dialog.open,
    back: () => { if (facts) ask({ act: 'back' }); },
    update(value) {
      if (!isWorldsPackFacts(value)) {
        facts = null;
        keptSides = null;
        keptRevision = -1;
        if (dialog.open) dialog.close();
        return;
      }
      facts = value;
      if (value.sides !== null) {
        keptSides = value.sides;
        keptRevision = value.revision;
        ask({ act: 'have', revision: value.revision });
      } else if (keptRevision !== value.revision) {
        ask({ act: 'want' });
      }
      const own = keptSides?.own ?? null;
      if (own) {
        title.textContent = own.title;
        holds.textContent = own.holds;
        sortButton.hidden = !own.hasPlaces;
        sortButton.textContent = own.sort || 'Sort';
        grid.style.gridTemplateColumns = `repeat(${Math.max(1, own.columns)}, minmax(0, 1fr))`;
        grid.replaceChildren();
        own.places.forEach((place, index) => {
          const slot = document.createElement('button');
          slot.type = 'button';
          slot.className = 'dagger-slot dagger-worlds-place';
          if (value.onOwn && value.chosen === index) slot.classList.add('is-chosen');
          if (place?.faded) slot.classList.add('is-faded');
          if (place === null) slot.classList.add('is-empty');
          slot.dataset.packPlace = String(index);
          slot.textContent = place
            ? `${place.text}${place.count > 1 ? ` ×${place.count}` : ''}${place.about ? ` (${place.about})` : ''}`
            : '';
          slot.addEventListener('click', () => {
            if (!facts) return;
            ask(facts.carried
              ? { act: 'put', own: true, place: index, key: place?.key ?? null, carries: facts.carried.key }
              : { act: 'choose', own: true, place: index, key: place?.key ?? null });
          });
          grid.append(slot);
        });
      }

      const names = value.filters ?? [];
      filters.hidden = names.length === 0;
      if (names.length > 0) {
        filters.replaceChildren();
        const activeFilter = value.filter ?? -1;
        const allBtn = document.createElement('button');
        allBtn.type = 'button';
        allBtn.setAttribute('role', 'tab');
        allBtn.setAttribute('aria-selected', String(activeFilter === -1));
        allBtn.textContent = 'All';
        allBtn.addEventListener('click', () => ask({ act: 'filter', filter: -1 }));
        filters.append(allBtn);
        names.forEach((name, idx) => {
          const btn = document.createElement('button');
          btn.type = 'button';
          btn.setAttribute('role', 'tab');
          btn.setAttribute('aria-selected', String(activeFilter === idx));
          btn.textContent = name;
          btn.addEventListener('click', () => ask({ act: 'filter', filter: idx }));
          filters.append(btn);
        });
      }

      uses.replaceChildren();
      value.uses.forEach(use => {
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.disabled = use.whyNot !== '';
        btn.textContent = use.whyNot ? `${use.words}: ${use.whyNot}` : use.words;
        btn.addEventListener('click', () => {
          if (!facts || !own) return;
          const place = own.places[facts.chosen] ?? null;
          ask({
            act: 'use', own: facts.onOwn, place: facts.chosen, key: place?.key ?? null,
            verb: use.verb, words: use.words, held: false, carries: facts.carried?.key ?? null, press: ++presses,
          });
        });
        uses.append(btn);
      });

      said.textContent = value.said;
      keys.textContent = value.keys;
      if (!dialog.open) dialog.showModal();
    },
    dispose() {
      dialog.remove();
    },
  };
}
