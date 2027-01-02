import { drawArt, image } from './art.js';
import { glint } from './glint.js';
import type { InventoryItem } from './inventory.js';
import { stackCount } from './transfer.js';

/**
 * Daggerfall's stone-framed shell for `RustyWorlds.Presentation.PackPage` (Wave 4e, #13454).
 * State arrives as `hud.worldsPack` (with explicit `Lot.Key -> itemKey` map in `hud.worldsPackKeys`);
 * actions claim `worlds.pack` (`worlds.pack.v1`).
 *
 * Supports both:
 * - Embedded inside `Inventory & equipment` beside Daggerfall's layered Paper Doll (`embedded: true`),
 *   including two-pane Pack + Wagon transfers, and
 * - Standalone two-pane container / corpse / pile looting modal (`mountWorldsPack`).
 */
export interface WorldsPackPlaceFacts {
  readonly key: string;
  readonly text: string;
  readonly picture: string;
  readonly count: number;
  readonly about: string;
  readonly faded?: boolean;
}

export interface WorldsPackWornFacts {
  readonly id: string;
  readonly name: string;
  readonly column: number;
  readonly row: number;
  readonly holds: WorldsPackPlaceFacts | null;
}

export interface WorldsPackGearFacts {
  readonly places: readonly WorldsPackWornFacts[];
  readonly lines: readonly string[];
  readonly whyNot: readonly string[];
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
  readonly worn?: WorldsPackGearFacts | null;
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
  readonly worn?: string;
  readonly key?: string | null;
  readonly many?: number;
  readonly filter?: number;
  readonly dragged?: boolean;
  readonly half?: boolean;
  readonly verb?: string;
  readonly words?: string;
  readonly held?: boolean;
  readonly carries?: string | null;
  readonly revision?: number;
  readonly press?: number;
}

export const WORLDS_PACK_INTENT = 'worlds.pack';
export const WORLDS_PACK_CONTRACT = 'worlds.pack.v1';

const DRAGS_AFTER = 6;
const HELD_AFTER = 350;
const SECOND_WITHIN = 400;

/**
 * Shared monotonic press counter across BOTH embedded (Inventory/Wagon) and standalone (Loot)
 * Pack surfaces so switching between them never reuses a `press` number rejected by `PackPage`'s
 * duplicate-press suppression (`R13454-5`).
 */
let nextPackPress = 0;

export interface WorldsPackSurfaceOptions {
  readonly embedded?: boolean;
  readonly ask: (request: WorldsPackRequest) => void;
  readonly slotLabel?: (id: string) => string;
}

export interface WorldsPackSurface {
  readonly element: HTMLElement;
  readonly facts: () => WorldsPackFacts | null;
  readonly sides: () => WorldsPackSidesFacts | null;
  readonly hasOpenContainer: () => boolean;
  readonly dragging: () => boolean;
  /** Cancel an active carry/drag, returning true if something was released. */
  release(): boolean;
  update(value: unknown, items?: readonly InventoryItem[], keyMap?: Readonly<Record<string, string>> | null): void;
  refresh(): void;
  dispose(): void;
}

export interface WorldsPackShell {
  readonly dialog: HTMLDialogElement;
  readonly open: () => boolean;
  readonly back: () => void;
  update(value: unknown, items?: readonly InventoryItem[], suppressed?: boolean, keyMap?: Readonly<Record<string, string>> | null): void;
  refresh(): void;
  dispose(): void;
}

export function isWorldsPackFacts(value: unknown): value is WorldsPackFacts {
  if (typeof value !== 'object' || value === null) return false;
  const candidate = value as Record<string, unknown>;
  return typeof candidate.revision === 'number' && typeof candidate.onOwn === 'boolean'
    && typeof candidate.chosen === 'number' && Array.isArray(candidate.uses);
}

interface PackSpot {
  readonly own: boolean;
  readonly place: number;
  readonly worn?: string;
  readonly key: string | null;
}

interface PressedDrag {
  readonly pointer: number;
  readonly at: PackSpot;
  readonly x: number;
  readonly y: number;
  drags: boolean;
}

interface SideElements {
  readonly own: boolean;
  readonly section: HTMLElement;
  readonly title: HTMLElement;
  readonly holds: HTMLElement;
  readonly load: HTMLElement;
  readonly loadFill: HTMLElement;
  readonly sort: HTMLButtonElement;
  readonly grid: HTMLElement;
  readonly buttons: HTMLButtonElement[];
  readonly cellSigs: string[];
}

function createSide(own: boolean, ask: (request: WorldsPackRequest) => void): SideElements {
  const section = document.createElement('section');
  section.className = own ? 'dagger-worlds-side is-own' : 'dagger-worlds-side is-open';
  section.dataset.packSide = own ? 'own' : 'open';

  const header = document.createElement('header');
  header.className = 'dagger-worlds-side-head';
  const title = document.createElement('h3');
  title.className = 'dagger-worlds-side-title';
  const meta = document.createElement('div');
  meta.className = 'dagger-worlds-side-meta';
  const holds = document.createElement('span');
  holds.className = 'dagger-worlds-holds';
  const load = document.createElement('span');
  load.className = 'dagger-worlds-load';
  load.setAttribute('role', 'progressbar');
  load.hidden = true;
  const loadFill = document.createElement('span');
  loadFill.className = 'dagger-worlds-load-fill';
  load.append(loadFill);
  const sort = document.createElement('button');
  sort.type = 'button';
  sort.className = 'dagger-worlds-sort';
  sort.textContent = 'Sort pack';
  sort.addEventListener('click', () => {
    ask({ act: 'sort', own });
  });
  meta.append(holds, load, sort);
  header.append(title, meta);

  const grid = document.createElement('div');
  grid.className = 'dagger-worlds-pack-grid';
  grid.setAttribute('role', 'grid');
  section.append(header, grid);
  return { own, section, title, holds, load, loadFill, sort, grid, buttons: [], cellSigs: [] };
}

/**
 * Creates a live interactive `PackPage` surface. Shared by both the embedded Pack inside
 * `Inventory & equipment` (single-pane pack or two-pane Wagon) and the standalone Loot modal
 * (`mountWorldsPack`). Keeps DOM controls stable across unchanged snapshots and captures
 * pointer drags on the persistent root element (`R13454-2`).
 */
export function createWorldsPackSurface(options: WorldsPackSurfaceOptions): WorldsPackSurface {
  const { embedded = false, ask } = options;
  const resolveSlotLabel = options.slotLabel ?? ((id: string) => id);

  const root = document.createElement('div');
  root.className = embedded ? 'dagger-worlds-pack-surface is-embedded' : 'dagger-worlds-pack-surface is-standalone';

  const filters = document.createElement('div');
  filters.className = 'dagger-worlds-filters';
  filters.setAttribute('role', 'tablist');
  filters.setAttribute('aria-label', 'Pack filters');
  filters.hidden = true;

  const sidesRow = document.createElement('div');
  sidesRow.className = 'dagger-worlds-pack-sides';
  const openSide = createSide(false, ask);
  openSide.section.hidden = true;
  const ownSide = createSide(true, ask);
  sidesRow.append(openSide.section, ownSide.section);

  const toolbar = document.createElement('div');
  toolbar.className = 'dagger-worlds-pack-toolbar';
  const amount = document.createElement('div');
  amount.className = 'dagger-worlds-amount';
  amount.hidden = true;
  const fewerBtn = document.createElement('button');
  fewerBtn.type = 'button';
  fewerBtn.className = 'dagger-worlds-pack-step';
  fewerBtn.setAttribute('aria-label', 'Fewer');
  fewerBtn.textContent = '−';
  const manyLabel = document.createElement('span');
  manyLabel.className = 'dagger-worlds-pack-many';
  const moreBtn = document.createElement('button');
  moreBtn.type = 'button';
  moreBtn.className = 'dagger-worlds-pack-step';
  moreBtn.setAttribute('aria-label', 'More');
  moreBtn.textContent = '+';
  amount.append(fewerBtn, manyLabel, moreBtn);

  const uses = document.createElement('div');
  uses.className = 'dagger-worlds-acts';
  toolbar.append(amount, uses);

  const said = document.createElement('p');
  said.className = 'dagger-worlds-said';
  said.setAttribute('role', 'status');
  said.setAttribute('aria-live', 'polite');

  const keys = document.createElement('p');
  keys.className = 'dagger-worlds-keys';

  const ghost = document.createElement('div');
  ghost.className = 'dagger-worlds-in-hand';
  ghost.hidden = true;
  const tip = document.createElement('div');
  tip.className = 'dagger-inventory-tip';
  tip.setAttribute('role', 'tooltip');
  tip.hidden = true;

  root.append(filters, sidesRow, toolbar, said, keys, ghost, tip);

  let currentFacts: WorldsPackFacts | null = null;
  let keptSides: WorldsPackSidesFacts | null = null;
  let keptRevision = -1;
  let itemMap = new Map<string, InventoryItem>();
  let lotKeyMap: Readonly<Record<string, string>> = {};
  let itemsSig = '';
  let keyMapSig = '';
  let lastRenderedSig = '';
  let pressed: PressedDrag | null = null;
  let clicked: { readonly at: PackSpot; readonly when: number } | null = null;
  let heldUse: { readonly index: number; readonly verb: string; readonly since: number } | null = null;
  let shownTipFor: HTMLElement | null = null;
  const useButtons: HTMLButtonElement[] = [];
  const filterButtons: HTMLButtonElement[] = [];

  fewerBtn.addEventListener('click', () => { if (currentFacts) ask({ act: 'more', many: -1 }); });
  moreBtn.addEventListener('click', () => { if (currentFacts) ask({ act: 'more', many: 1 }); });

  const resolveRich = (lotKey: string | null | undefined): InventoryItem | undefined => {
    if (!lotKey) return undefined;
    const mapped = lotKeyMap[lotKey];
    if (mapped !== undefined) {
      const hit = itemMap.get(mapped);
      if (hit !== undefined) return hit;
    }
    return itemMap.get(lotKey);
  };

  const spotFromElement = (target: EventTarget | null): PackSpot | null => {
    const el = target instanceof Element
      ? target.closest<HTMLElement>('[data-pack-place], [data-inventory-equipment]')
      : null;
    if (!el) return null;
    if (el.dataset.inventoryEquipment !== undefined) {
      // Occupied Paper Doll slots carry the exact Worlds Pack `worn.holds.key` (`Lot.Key`) in `data-pack-key`.
      const packKey = el.dataset.packKey !== undefined
        ? (el.dataset.packKey || null)
        : (el.dataset.inventoryItem ?? null);
      return { own: true, place: -1, worn: el.dataset.inventoryEquipment, key: packKey };
    }
    const own = el.dataset.packSide !== 'open';
    const place = Number(el.dataset.packPlace);
    return Number.isInteger(place) && place >= 0 ? { own, place, key: el.dataset.packKey || null } : null;
  };

  const hideTip = (): void => { shownTipFor = null; tip.hidden = true; };
  const showTip = (el: HTMLElement): void => {
    const item = resolveRich(el.dataset.packKey) ?? (el.dataset.inventoryItem ? itemMap.get(el.dataset.inventoryItem) : undefined);
    if (!item || pressed?.drags) return;
    shownTipFor = el;
    tip.replaceChildren(...buildItemTooltip(item, resolveSlotLabel));
    tip.hidden = false;
    const rect = el.getBoundingClientRect();
    const width = tip.offsetWidth;
    const height = tip.offsetHeight;
    const right = rect.right + 8;
    const left = right + width > window.innerWidth - 4 ? Math.max(4, rect.left - 8 - width) : right;
    tip.style.left = `${left}px`;
    tip.style.top = `${Math.max(4, Math.min(rect.top, window.innerHeight - height - 4))}px`;
  };

  const releaseDrag = (): PressedDrag | null => {
    const was = pressed;
    pressed = null;
    ghost.hidden = true;
    if (was && root.hasPointerCapture?.(was.pointer)) root.releasePointerCapture(was.pointer);
    return was;
  };

  const cancelDrag = (): void => {
    if (!releaseDrag()?.drags) return;
    ask({ act: 'let-go' });
  };

  const runUse = (index: number, held: boolean): void => {
    if (!currentFacts || !keptSides) return;
    const use = currentFacts.uses[index];
    if (!use) return;
    const worn = keptSides.worn?.places[currentFacts.chosenWorn ?? -1];
    if (worn) {
      ask({
        act: 'use', own: true, place: -1, worn: worn.id, key: worn.holds?.key ?? null,
        verb: use.verb, words: use.words, held, carries: currentFacts.carried?.key ?? null, press: ++nextPackPress,
      });
      return;
    }
    const side = currentFacts.onOwn ? keptSides.own : keptSides.open;
    const place = side?.places[currentFacts.chosen] ?? null;
    ask({
      act: 'use', own: currentFacts.onOwn, place: currentFacts.chosen, key: place?.key ?? null,
      verb: use.verb, words: use.words, held, carries: currentFacts.carried?.key ?? null, press: ++nextPackPress,
    });
  };

  const onPointerDown = (event: PointerEvent): void => {
    if (pressed || (event.button !== 0 && event.button !== 2)) return;
    const at = spotFromElement(event.target);
    if (!at) return;
    hideTip();
    if (event.button === 2) {
      event.preventDefault();
      if (currentFacts?.carried) ask({ act: 'let-go' });
      else if (at.key !== null) ask({ act: 'pick', ...at, half: true });
      return;
    }
    pressed = { pointer: event.pointerId, at, x: event.clientX, y: event.clientY, drags: false };
    // Capture on the persistent `root` container rather than a transient grid button so intervening
    // HUD updates never detach pointer capture mid-drag (`R13454-2`).
    root.setPointerCapture?.(event.pointerId);
  };

  const onPointerMove = (event: PointerEvent): void => {
    if (!pressed || event.pointerId !== pressed.pointer) return;
    if ((event.buttons & 1) === 0) { cancelDrag(); return; }
    if (!pressed.drags) {
      if (Math.hypot(event.clientX - pressed.x, event.clientY - pressed.y) < DRAGS_AFTER
        || pressed.at.key === null || currentFacts?.carried) return;
      pressed.drags = true;
      ask({ act: 'pick', ...pressed.at });
    }
    ghost.hidden = false;
    ghost.style.left = `${event.clientX + 12}px`;
    ghost.style.top = `${event.clientY + 12}px`;
    const item = resolveRich(pressed.at.key);
    ghost.textContent = item?.label ?? currentFacts?.carried?.words ?? '';
  };

  const onPointerUp = (event: PointerEvent): void => {
    if (!pressed || event.pointerId !== pressed.pointer || event.button !== 0) return;
    const { at, drags } = releaseDrag()!;
    const before = clicked;
    clicked = null;
    if (!drags) {
      const again = before !== null && before.at.own === at.own && before.at.place === at.place
        && before.at.worn === at.worn && before.at.key === at.key && event.timeStamp - before.when <= SECOND_WITHIN;
      if (currentFacts?.carried) {
        ask({ act: 'put', ...at, carries: currentFacts.carried.key });
      } else if (again && at.key !== null && currentFacts && currentFacts.onOwn === at.own
        && (at.worn !== undefined ? keptSides?.worn?.places[currentFacts.chosenWorn ?? -1]?.id === at.worn : currentFacts.chosen === at.place)) {
        runUse(currentFacts.doing, false);
      } else {
        clicked = { at, when: event.timeStamp };
        ask({ act: 'choose', ...at });
      }
      return;
    }
    const targetEl = document.elementFromPoint?.(event.clientX, event.clientY) ?? event.target;
    const to = spotFromElement(targetEl);
    ask(to ? { act: 'put', ...to, carries: at.key, dragged: true } : { act: 'let-go' });
  };

  const onContextMenu = (event: Event): void => {
    if (spotFromElement(event.target)) event.preventDefault();
  };
  const onTipOver = (event: Event): void => {
    const el = event.target instanceof Element ? event.target.closest<HTMLElement>('[data-pack-key]') : null;
    if (el && el !== shownTipFor) showTip(el);
  };
  const onTipOut = (event: Event): void => {
    const el = event.target instanceof Element ? event.target.closest<HTMLElement>('[data-pack-key]') : null;
    const next = (event as PointerEvent | FocusEvent).relatedTarget as Node | null;
    if (el && el === shownTipFor && !el.contains(next)) hideTip();
  };

  root.addEventListener('pointerdown', onPointerDown);
  root.addEventListener('pointermove', onPointerMove);
  root.addEventListener('pointerup', onPointerUp);
  root.addEventListener('pointercancel', cancelDrag);
  root.addEventListener('contextmenu', onContextMenu);
  root.addEventListener('pointerover', onTipOver);
  root.addEventListener('pointerout', onTipOut);
  root.addEventListener('focusin', onTipOver);
  root.addEventListener('focusout', onTipOut);

  const ensureSlotButton = (target: SideElements, index: number): HTMLButtonElement => {
    let slot = target.buttons[index];
    if (slot) return slot;
    slot = document.createElement('button');
    slot.type = 'button';
    slot.className = 'dagger-slot dagger-worlds-place';
    slot.draggable = false;
    slot.dataset.packSide = target.own ? 'own' : 'open';
    slot.dataset.packPlace = String(index);
    slot.addEventListener('click', event => {
      // Keyboard Enter / Space (detail === 0) or synthetic click in tests: route directly through worlds.pack.
      if (event.detail !== 0 && pressed !== null) return;
      if (!currentFacts) return;
      const spot: PackSpot = { own: target.own, place: index, key: slot.dataset.packKey || null };
      ask(currentFacts.carried
        ? { act: 'put', ...spot, carries: currentFacts.carried.key }
        : { act: 'choose', ...spot });
    });
    target.buttons[index] = slot;
    target.cellSigs[index] = '';
    target.grid.append(slot);
    return slot;
  };

  const renderSide = (target: SideElements, side: WorldsPackSideFacts | null, facts: WorldsPackFacts): boolean => {
    let lostFocus = false;
    const active = document.activeElement;
    target.section.hidden = side === null;
    if (!side) {
      if (active !== null && target.section.contains(active)) lostFocus = true;
      return lostFocus;
    }
    target.title.textContent = side.title;
    target.holds.textContent = side.holds;
    target.load.hidden = !side.load;
    if (side.load) {
      const pct = side.load.most > 0 ? Math.min(100, Math.max(0, (side.load.has / side.load.most) * 100)) : side.load.has > 0 ? 100 : 0;
      target.loadFill.style.width = `${pct}%`;
      target.load.classList.toggle('is-over', side.load.has > side.load.most);
      target.load.setAttribute('aria-valuemin', '0');
      target.load.setAttribute('aria-valuemax', String(side.load.most));
      target.load.setAttribute('aria-valuenow', String(Math.min(side.load.has, side.load.most)));
    }
    target.sort.hidden = !side.hasPlaces;
    target.sort.textContent = side.sort || 'Sort pack';
    target.grid.style.gridTemplateColumns = `repeat(${Math.max(1, side.columns)}, minmax(0, 1fr))`;

    // Trim extra slot buttons only if the place count shrank; update remaining buttons in place.
    while (target.buttons.length > side.places.length) {
      const removed = target.buttons.pop()!;
      target.cellSigs.pop();
      if (active === removed) lostFocus = true;
      removed.remove();
    }
    for (let index = 0; index < side.places.length; index++) {
      const place = side.places[index];
      const slot = ensureSlotButton(target, index);
      const isChosen = facts.onOwn === target.own && (facts.chosenWorn ?? -1) < 0 && facts.chosen === index;
      const isCarried = facts.carried !== null && facts.carried.own === target.own && facts.carried.key === place?.key;
      const whyNot = side.whyNot[index] ?? '';
      slot.classList.toggle('is-chosen', isChosen);
      slot.classList.toggle('is-carried', isCarried);
      slot.classList.toggle('is-faded', place?.faded === true);
      slot.classList.toggle('is-empty', place === null);
      slot.classList.toggle('is-drop-invalid', whyNot !== '');
      if (place) slot.dataset.packKey = place.key;
      else delete slot.dataset.packKey;
      slot.setAttribute('aria-selected', String(isChosen));

      const rich = place ? resolveRich(place.key) : undefined;
      const cellSig = cellContentSignature(place, rich);
      if (cellSig !== target.cellSigs[index]) {
        target.cellSigs[index] = cellSig;
        renderPackCellContent(slot, place, rich, target.own ? `Pack slot ${index + 1}` : `Container slot ${index + 1}`);
      }
    }
    return lostFocus;
  };

  const renderFilters = (facts: WorldsPackFacts): boolean => {
    let lostFocus = false;
    const active = document.activeElement;
    const names = facts.filters ?? [];
    const show = !embedded && names.length > 0;
    filters.hidden = !show;
    if (!show) {
      if (active !== null && filters.contains(active)) lostFocus = true;
      return lostFocus;
    }
    const labels = ['All', ...names];
    const activeFilter = facts.filter ?? -1;
    while (filterButtons.length > labels.length) {
      const removed = filterButtons.pop()!;
      if (active === removed) lostFocus = true;
      removed.remove();
    }
    for (let i = 0; i < labels.length; i++) {
      let btn = filterButtons[i];
      if (!btn) {
        btn = document.createElement('button');
        btn.type = 'button';
        btn.setAttribute('role', 'tab');
        const filterIdx = i - 1;
        btn.addEventListener('click', () => ask({ act: 'filter', filter: filterIdx }));
        filterButtons[i] = btn;
        filters.append(btn);
      }
      btn.setAttribute('aria-selected', String(activeFilter === i - 1));
      if (btn.textContent !== labels[i]) btn.textContent = labels[i];
    }
    return lostFocus;
  };

  const renderUses = (facts: WorldsPackFacts): boolean => {
    let lostFocus = false;
    const active = document.activeElement;
    while (useButtons.length > facts.uses.length) {
      const removed = useButtons.pop()!;
      if (active === removed) lostFocus = true;
      removed.remove();
    }
    for (let idx = 0; idx < facts.uses.length; idx++) {
      const use = facts.uses[idx];
      let btn = useButtons[idx];
      if (!btn) {
        btn = document.createElement('button');
        btn.type = 'button';
        btn.dataset.packUseIndex = String(idx);
        btn.addEventListener('pointerdown', () => {
          const i = Number(btn.dataset.packUseIndex);
          heldUse = { index: i, verb: btn.dataset.packVerb ?? '', since: performance.now() };
        });
        btn.addEventListener('click', () => {
          const i = Number(btn.dataset.packUseIndex);
          const was = heldUse?.index === i && heldUse.verb === (btn.dataset.packVerb ?? '') ? heldUse : null;
          heldUse = null;
          const held = was !== null && performance.now() - was.since >= HELD_AFTER;
          runUse(i, held);
        });
        useButtons[idx] = btn;
        uses.append(btn);
      }
      btn.classList.add('dagger-worlds-use');
      btn.classList.toggle('is-doing', idx === facts.doing);
      btn.classList.toggle('is-minded', use.minded);
      btn.dataset.packVerb = use.verb;
      btn.disabled = use.whyNot !== '';
      const label = use.whyNot ? `${use.words}: ${use.whyNot}` : use.words;
      if (btn.textContent !== label) btn.textContent = label;
    }
    return lostFocus;
  };

  const renderAll = (force = false): void => {
    const facts = currentFacts;
    if (!facts) return;
    const sig = renderSignature(facts, keptRevision, keptSides, itemsSig, keyMapSig);
    if (!force && sig === lastRenderedSig) return;
    lastRenderedSig = sig;

    let lostFocus = false;
    lostFocus = renderSide(openSide, keptSides?.open ?? null, facts) || lostFocus;
    lostFocus = renderSide(ownSide, keptSides?.own ?? null, facts) || lostFocus;
    sidesRow.classList.toggle('has-open', keptSides?.open != null);
    lostFocus = renderFilters(facts) || lostFocus;

    const activeSide = facts.onOwn ? keptSides?.own : keptSides?.open;
    const chosenPlace = activeSide?.places[facts.chosen] ?? null;
    amount.hidden = facts.many < 1 || (facts.carried === null && (chosenPlace?.count ?? 0) <= 1);
    const nextMany = facts.carried ? `${facts.many} ${facts.carried.words}` : String(facts.many);
    if (manyLabel.textContent !== nextMany) manyLabel.textContent = nextMany;

    lostFocus = renderUses(facts) || lostFocus;

    if (said.textContent !== facts.said) said.textContent = facts.said;
    if (keys.textContent !== facts.keys) keys.textContent = facts.keys;

    if (lostFocus) {
      const targetSide = facts.onOwn ? ownSide : (keptSides?.open ? openSide : ownSide);
      const focusTarget = targetSide.buttons[facts.chosen] ?? targetSide.buttons[0] ?? useButtons.find(b => !b.disabled);
      focusTarget?.focus();
    }

    if (shownTipFor !== null) {
      const tipKey = shownTipFor.dataset.packKey;
      hideTip();
      if (tipKey && resolveRich(tipKey) !== undefined) {
        const nextCell = root.querySelector<HTMLElement>(`[data-pack-key="${tipKey.replace(/"/g, '\\"')}"]`);
        if (nextCell) showTip(nextCell);
      }
    }
  };

  return {
    element: root,
    facts: () => currentFacts,
    sides: () => keptSides,
    hasOpenContainer: () => keptSides?.open != null,
    dragging: () => pressed?.drags === true,
    release() {
      if (pressed?.drags) { cancelDrag(); return true; }
      if (currentFacts?.carried) { ask({ act: 'let-go' }); return true; }
      return false;
    },
    update(value, items, keyMap) {
      if (items !== undefined) {
        const nextItemsSig = items.map(item =>
          `${item.key}|${item.label}|${item.quantity}|${item.icon ?? ''}|${item.iconTint ? JSON.stringify(item.iconTint) : ''}|${item.enchanted ? 1 : 0}|${item.identified ? 1 : 0}|${item.lit ?? ''}|${item.condition?.current ?? ''}/${item.condition?.maximum ?? ''}:${item.condition?.broken ? 1 : 0}`,
        ).join(';');
        if (nextItemsSig !== itemsSig) {
          itemsSig = nextItemsSig;
          itemMap = new Map(items.map(item => [item.key, item]));
        }
      }
      if (keyMap !== undefined) {
        const nextKeyMap = keyMap ?? {};
        const nextKeyMapSig = JSON.stringify(nextKeyMap);
        if (nextKeyMapSig !== keyMapSig) {
          keyMapSig = nextKeyMapSig;
          lotKeyMap = nextKeyMap;
        }
      }
      if (!isWorldsPackFacts(value)) {
        currentFacts = null;
        keptSides = null;
        keptRevision = -1;
        lastRenderedSig = '';
        releaseDrag();
        hideTip();
        return;
      }
      currentFacts = value;
      if (value.sides !== null) {
        keptSides = value.sides;
        keptRevision = value.revision;
        ask({ act: 'have', revision: value.revision });
      } else if (keptRevision !== value.revision) {
        ask({ act: 'want' });
      }
      renderAll(false);
    },
    refresh() {
      // Art revision changed: invalidate cell signatures so images redraw without detaching buttons.
      openSide.cellSigs.fill('');
      ownSide.cellSigs.fill('');
      if (currentFacts) renderAll(true);
    },
    dispose() {
      releaseDrag();
      hideTip();
      root.removeEventListener('pointerdown', onPointerDown);
      root.removeEventListener('pointermove', onPointerMove);
      root.removeEventListener('pointerup', onPointerUp);
      root.removeEventListener('pointercancel', cancelDrag);
      root.removeEventListener('contextmenu', onContextMenu);
      root.removeEventListener('pointerover', onTipOver);
      root.removeEventListener('pointerout', onTipOut);
      root.removeEventListener('focusin', onTipOver);
      root.removeEventListener('focusout', onTipOut);
      root.remove();
    },
  };
}

function renderSignature(
  facts: WorldsPackFacts,
  keptRevision: number,
  keptSides: WorldsPackSidesFacts | null,
  itemsSig: string,
  keyMapSig: string,
): string {
  return JSON.stringify([
    keptRevision,
    keptSides !== null ? {
      open: keptSides.open?.title ?? null,
      openHolds: keptSides.open?.holds ?? null,
      openLoad: keptSides.open?.load ?? null,
      openPlaces: keptSides.open?.places.length ?? 0,
      openWhyNot: keptSides.open?.whyNot ?? null,
      ownHolds: keptSides.own.holds,
      ownLoad: keptSides.own.load ?? null,
      ownPlaces: keptSides.own.places.length,
      ownWhyNot: keptSides.own.whyNot,
    } : null,
    facts.onOwn,
    facts.chosen,
    facts.chosenWorn ?? -1,
    facts.many,
    facts.carried,
    facts.uses,
    facts.doing,
    facts.filters ?? null,
    facts.filter ?? -1,
    facts.said,
    facts.keys,
    itemsSig,
    keyMapSig,
  ]);
}

function normalizePictureId(picture: string | null | undefined): string | null {
  if (!picture) return null;
  return picture.startsWith('product-content/') ? picture.slice('product-content/'.length) : picture;
}

function cellContentSignature(place: WorldsPackPlaceFacts | null, rich: InventoryItem | undefined): string {
  if (place === null) return 'empty';
  const picture = rich?.icon ?? normalizePictureId(place.picture);
  const hasImg = picture !== null && image(picture) !== null;
  return JSON.stringify([
    place.key,
    place.text,
    place.picture,
    place.count,
    place.about,
    rich?.label ?? null,
    rich?.quantity ?? null,
    rich?.stackable ?? null,
    rich?.icon ?? null,
    rich?.iconTint ?? null,
    rich?.enchanted ?? null,
    rich?.identified ?? null,
    rich?.lit ?? null,
    rich?.condition ?? null,
    hasImg,
  ]);
}

/**
 * Standalone stone-framed dialog for `PackPage` — opens automatically for two-pane container /
 * corpse / treasure looting (`sides.open !== null`) or whenever `hud.worldsPack` is open outside
 * the Game Menu's Inventory panel.
 */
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
  const closeButton = document.createElement('button');
  closeButton.type = 'button';
  closeButton.dataset.packClose = 'true';
  closeButton.textContent = 'Close';
  head.append(title, closeButton);

  const surface = createWorldsPackSurface({ embedded: false, ask });
  dialog.append(head, surface.element);
  host.append(dialog);

  closeButton.addEventListener('click', () => { if (surface.facts()) ask({ act: 'close' }); });
  dialog.addEventListener('cancel', event => { event.preventDefault(); if (surface.facts()) ask({ act: 'back' }); });

  return {
    dialog,
    open: () => dialog.open,
    back: () => { if (surface.facts()) ask({ act: 'back' }); },
    update(value, items, suppressed = false, keyMap = null) {
      if (suppressed || !isWorldsPackFacts(value)) {
        surface.update(null, items, keyMap);
        if (dialog.open) dialog.close();
        return;
      }
      surface.update(value, items, keyMap);
      const sides = surface.sides();
      title.textContent = sides?.open ? sides.open.title : (sides?.own.title ?? 'Pack');
      closeButton.textContent = sides?.open ? 'Exit loot' : 'Close';
      dialog.classList.toggle('has-open', sides?.open != null);
      if (!dialog.open) dialog.showModal();
    },
    refresh() { surface.refresh(); },
    dispose() {
      surface.dispose();
      dialog.remove();
    },
  };
}

function renderPackCellContent(
  slot: HTMLButtonElement,
  place: WorldsPackPlaceFacts | null,
  rich: InventoryItem | undefined,
  placeLabel: string,
): void {
  slot.replaceChildren();
  slot.classList.toggle('is-broken', rich?.condition?.broken === true);
  slot.classList.toggle('is-unidentified', rich !== undefined && !rich.identified);
  slot.classList.toggle('has-glint', rich?.enchanted === true);
  slot.classList.toggle('is-lit', rich?.lit === true);
  if (place === null) {
    slot.setAttribute('aria-label', `${placeLabel}, empty`);
    const mark = document.createElement('span');
    mark.className = 'dagger-inventory-empty-mark';
    mark.setAttribute('aria-hidden', 'true');
    slot.append(mark);
    return;
  }
  const label = rich?.label ?? place.text;
  const qty = place.count > 1 ? String(place.count) : rich && (rich.stackable || rich.quantity !== '1') ? rich.quantity : '';
  slot.setAttribute('aria-label', `${placeLabel}, ${label}${qty ? `, ${qty}` : ''}${rich?.lit === true ? ', lit' : ''}`);
  const media = rich?.icon ?? normalizePictureId(place.picture);
  if (media !== null && image(media) !== null) {
    const icon = document.createElement('img');
    icon.alt = '';
    icon.draggable = false;
    drawArt(icon, media, rich?.iconTint ?? null);
    slot.append(icon);
    if (rich?.enchanted) slot.append(glint('magic'));
  } else {
    const fallback = document.createElement('span');
    fallback.className = 'dagger-inventory-fallback-label';
    fallback.textContent = place.about && !rich ? `${label} (${place.about})` : label;
    slot.append(fallback);
  }
  if (qty) {
    const badge = document.createElement('span');
    badge.className = 'dagger-inventory-quantity';
    badge.textContent = qty;
    slot.append(badge);
  }
  if (rich?.condition !== null && rich?.condition !== undefined && rich.condition.maximum > 1 && rich.condition.percentage < 100) {
    const bar = document.createElement('span');
    bar.className = 'dagger-inventory-condition-bar';
    const fill = document.createElement('span');
    fill.style.width = `${Math.max(0, Math.min(100, rich.condition.percentage))}%`;
    bar.append(fill);
    slot.append(bar);
  }
}

/** Shared Daggerfall item tooltip builder used by both Worlds Pack cells and Paper Doll equipment slots. */
export function buildItemTooltip(item: InventoryItem, slotLabel: (id: string) => string): HTMLElement[] {
  const parts: HTMLElement[] = [];
  const name = document.createElement('strong');
  name.textContent = item.label;
  parts.push(name);
  if (!item.identified) parts.push(tipLine('dagger-inventory-tip-warning', 'Unidentified'));
  const details = item.detailsStateFacts === true ? (item.notes ?? []).join('\n') : item.details;
  if (details) parts.push(tipLine('dagger-inventory-tip-details', details));
  const facts = document.createElement('dl');
  const fact = (term: string, value: string): void => {
    const dt = document.createElement('dt'); dt.textContent = term;
    const dd = document.createElement('dd'); dd.textContent = value;
    facts.append(dt, dd);
  };
  if (item.stackable) fact('Quantity', item.quantity);
  for (const stat of item.stats ?? []) fact(stat.label, stat.text);
  const count = stackCount(item);
  fact('Weight', item.weightKilograms === undefined ? formatNum(item.weight * count) : `${formatNum(item.weightKilograms * count)} kg`);
  fact('Value', `${formatNum(item.value * count)} gold`);
  if (item.lit === true) fact('Light', 'Lit');
  if (item.equippedSlots.length > 0) fact('Worn', item.equippedSlots.map(slotLabel).join(', '));
  parts.push(facts);
  if (item.condition !== null && item.condition.maximum > 1) {
    const condition = document.createElement('div');
    condition.className = 'dagger-inventory-tip-condition';
    const bar = document.createElement('span');
    bar.className = 'dagger-inventory-condition-bar';
    const fill = document.createElement('span');
    fill.style.width = `${Math.max(0, Math.min(100, item.condition.percentage))}%`;
    bar.append(fill);
    const text = document.createElement('span');
    text.textContent = item.lit != null
      ? item.condition.broken ? 'Nothing left to burn' : `Fuel ${item.condition.current} / ${item.condition.maximum}`
      : item.condition.broken ? 'Broken' : `Condition ${item.condition.current} / ${item.condition.maximum}`;
    condition.classList.toggle('is-broken', item.condition.broken);
    condition.classList.toggle('is-low', item.condition.low === true);
    condition.append(bar, text);
    parts.push(condition);
  }
  if (item.comparison) {
    const comparison = document.createElement('div');
    comparison.className = 'dagger-inventory-tip-comparison';
    const heading = document.createElement('p');
    heading.textContent = `Worn (${item.comparison.slot}): ${item.comparison.label}`;
    comparison.append(heading);
    for (const worn of item.comparison.stats) {
      const mine = item.stats?.find(stat => stat.label === worn.label);
      const row = document.createElement('p');
      const difference = mine === undefined ? 0 : Math.sign(mine.score - worn.score);
      row.className = difference > 0 ? 'is-better' : difference < 0 ? 'is-worse' : 'is-same';
      row.textContent = `${worn.label} ${worn.text}${mine === undefined ? '' : difference > 0 ? ' · this is better' : difference < 0 ? ' · this is worse' : ' · the same'}`;
      comparison.append(row);
    }
    parts.push(comparison);
  }
  if (item.equippedSlots.length === 0 && item.compatibleSlots.length > 0 && item.canEquip !== true && item.equipRefusal)
    parts.push(tipLine('dagger-inventory-tip-warning', item.equipRefusal));
  return parts;
}

function tipLine(className: string, text: string): HTMLElement {
  const element = document.createElement('p');
  element.className = className;
  element.textContent = text;
  return element;
}

function formatNum(value: number): string {
  return Number.isFinite(value) ? new Intl.NumberFormat(undefined, { maximumFractionDigits: 2 }).format(value) : '—';
}
