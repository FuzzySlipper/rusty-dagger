import { drawArt, heldDemandedRevision, heldRevision, image, type ArtTint } from './art.js';
import { glint, type Glints } from './glint.js';
import type { PaperDoll, PaperDollLayer } from './character.js';
import { redraw } from './redraw.js';
import { createStepper, type Stepper } from './stepper.js';
import { inventoryTransferRow, mountTransfer } from './transfer.js';
import type { WagonProjection } from './projection.js';
import { buildItemTooltip, createWorldsPackSurface, type WorldsPackRequest } from './worlds-pack.js';

export interface InventoryProjection {
  readonly revision: string;
  /** How many places the pack grid has; the rules lay items out in them. */
  readonly gridCapacity?: number;
  readonly items: readonly InventoryItem[];
  readonly slots: readonly EquipmentSlot[];
  readonly message: string;
  readonly equipmentChange: EquipmentChange | null;
  readonly encumbrance?: Encumbrance | null;
  readonly currency?: CurrencyTotals | null;
  readonly bank?: BankProjection | null;
  /** The pack's tabs, in the order the ruleset gives them. */
  readonly categories?: readonly InventoryCategory[];
  /** The item glints in the art drawn, or null without them. */
  readonly glints?: Glints | null;
}

export interface InventoryCategory { readonly id: string; readonly label: string }

export interface Encumbrance {
  readonly currentClassicUnits: number;
  readonly maximumClassicUnits: number;
  readonly canMove: boolean;
  readonly currentKilograms?: number;
  readonly maximumKilograms?: number;
}

export interface CurrencyTotals {
  readonly gold: string;
  readonly lettersOfCredit: string;
  readonly accountGold: string;
}

export interface BankAccount {
  readonly region: number;
  readonly regionName: string;
  readonly gold: string;
}

/** One bank operation as the ruleset offers it now, with its amount bounds and why it is closed. */
export interface BankAction {
  readonly action: BankActionName;
  readonly label: string;
  readonly available: boolean;
  readonly takesAmount: boolean;
  readonly minimum: number;
  readonly maximum: number;
  readonly refusal: string | null;
}

export type BankActionName = 'currency-deposit-gold' | 'currency-withdraw-gold' | 'currency-deposit-letters' | 'currency-withdraw-letter'
  | 'bank-transfer' | 'bank-loan-issue' | 'bank-loan-repay-account' | 'bank-loan-repay-carried';

/** An owned property's storage while the player is inside it, as the ruleset publishes it. */
export interface PropertyStorage {
  readonly key: string;
  readonly revision: string;
  readonly items: readonly InventoryItem[];
  readonly storeRefusals: readonly { readonly item: string; readonly reason: string }[];
}

export interface BankProjection {
  readonly actions?: readonly BankAction[];
  readonly currentRegion: number;
  readonly currentRegionName: string;
  readonly currentBalance: string;
  readonly accounts: readonly BankAccount[];
  readonly maximumNewLoan: string;
  readonly loan: { readonly principal: string; readonly remaining: string; readonly dueMinute: number;
    readonly daysRemaining: number; readonly defaulted: boolean } | null;
}

/** A completed ruleset-owned equipment change. Delay fields remain available to a later readiness owner. */
export interface EquipmentChange {
  readonly cue: 'equip' | 'unequip' | 'transfer';
  readonly rightHandDelayMilliseconds: number;
  readonly leftHandDelayMilliseconds: number;
}

export interface InventoryItem {
  readonly key: string;
  readonly definition: string;
  readonly label: string;
  readonly quantity: string;
  readonly weight: number;
  readonly weightKilograms?: number;
  readonly value: number;
  readonly details: string;
  /** The details are the item's information text, whose name, figures, condition, worth and weight are this row's fields too. */
  readonly detailsStateFacts?: boolean;
  /** What the information text says that no field does (a book's author, a gem's soul), shown in its place. */
  readonly notes?: readonly string[];
  readonly icon: string | null;
  /** The dye or metal a refreshed icon is drawn in, or null. */
  readonly iconTint?: ArtTint | null;
  readonly condition: ItemCondition | null;
  readonly identified: boolean;
  /** Enchanted: the magic glint shimmers over it. */
  readonly enchanted?: boolean;
  /** Whether a torch, lantern or candle burns, or null for an item that gives no light. Its condition is its fuel. */
  readonly lit?: boolean | null;
  readonly gridSlot: number | null;
  readonly equippedSlots: readonly string[];
  readonly compatibleSlots: readonly string[];
  /** Whether the ruleset has a use for this carried item. */
  readonly canUse?: boolean;
  readonly canUseMagic?: boolean;
  /** Whether some equipment slot would take this carried item now. */
  readonly canEquip?: boolean;
  /** The ruleset's reason this item cannot be equipped, when it cannot. */
  readonly equipRefusal?: string | null;
  /** The pack tab the item belongs to. */
  readonly category?: string;
  /** Whether the row is a stack, so part of it can be dropped or taken. */
  readonly stackable?: boolean;
  /** The ruleset's reason this item cannot be dropped, when it cannot. */
  readonly dropRefusal?: string | null;
  /** Its fighting figures (damage, armour), each with a score where higher is better. */
  readonly stats?: readonly ItemStat[];
  /** The worn item it would be compared with, when one is worn where it goes. */
  readonly comparison?: { readonly item: string; readonly label: string; readonly slot: string; readonly stats: readonly ItemStat[] } | null;
}

export interface ItemStat { readonly label: string; readonly text: string; readonly score: number }

export interface ItemCondition {
  readonly current: number;
  readonly maximum: number;
  readonly percentage: number;
  readonly broken: boolean;
  /** Broken or badly worn, as the ruleset marks it. */
  readonly low?: boolean;
}

export interface EquipmentSlot {
  readonly id: string;
  readonly label: string;
  readonly itemKey: string | null;
  /** Where the screen lays the slot out: armour, clothing, weapons or accessories. */
  readonly group?: string;
}

export type InventoryAction = {
  readonly action: 'inventory-use';
  readonly revision: string;
  readonly item: string;
} | {
  readonly action: 'wagon-put' | 'wagon-take';
  readonly revision: string;
  readonly item: string;
  readonly amount?: number;
} | {
  readonly action: 'property-put' | 'property-take';
  readonly key: string;
  readonly item: string;
  readonly revision: string;
  readonly amount: number;
} | {
  readonly action: 'currency-deposit-gold' | 'currency-withdraw-gold' | 'currency-withdraw-letter';
  readonly amount: number;
} | {
  readonly action: 'wagon-open' | 'wagon-close';
} | {
  readonly action: 'currency-deposit-letters';
} | {
  readonly action: 'bank-transfer';
  readonly amount: number;
  readonly destination: number;
} | {
  readonly action: 'bank-loan-issue' | 'bank-loan-repay-account' | 'bank-loan-repay-carried';
  readonly amount: number;
};

const ALL_TAB = 'all';
const BANK_TAB = 'bank';
const STORAGE_TAB = 'storage';
const WAGON_TAB = 'wagon';
const LEFT_GROUPS = new Set(['armour']);
const RIGHT_GROUPS = new Set(['clothing', 'weapons']);

/**
 * Inventory & equipment panel (Wave 4e, #13454): mounts Daggerfall's layered Paper Doll beside
 * the shared Rusty Worlds Pack surface (`worlds-pack.ts`), plus cleanly decoupled Storage, Wagon,
 * and Regional Bank tabs. Pack grid slots, drag/arrange, filtering, sorting, and item actions
 * (Equip, Unequip, Use, Info, Drop) flow directly through `worlds.pack` (`PackPage`).
 */
export function mountInventory(
  root: HTMLElement,
  claim: (action: InventoryAction) => void,
  askPack: (request: WorldsPackRequest) => void,
): {
  update(value: InventoryProjection): void;
  updateWorldsPack(value: unknown, keyMap?: Readonly<Record<string, string>> | null): void;
  updatePaperDoll(doll: PaperDoll | null | undefined): void;
  updateStorage(value: PropertyStorage | null): void;
  updateWagon(value: WagonProjection | null): void;
  resetTab(): void;
  refresh(): void;
  release(): boolean;
  dispose(): void;
} {
  const shell = document.createElement('section');
  shell.className = 'dagger-inventory';
  shell.setAttribute('aria-label', 'Inventory and equipment');

  const heading = document.createElement('h2');
  heading.className = 'dagger-inventory-title dagger-frame-title';
  heading.textContent = 'Inventory & equipment';
  const status = document.createElement('p');
  status.className = 'dagger-inventory-status';
  status.setAttribute('role', 'status');
  status.setAttribute('aria-live', 'polite');
  status.textContent = 'Awaiting inventory projection…';

  const body = document.createElement('div');
  body.className = 'dagger-inventory-body';

  // Equipment: armour down one side of the doll, clothing and hands down the other, paired accessories beneath.
  const equipmentSection = document.createElement('section');
  equipmentSection.className = 'dagger-inventory-equipment-section dagger-panel';
  equipmentSection.setAttribute('aria-label', 'Equipment');
  const paperDoll = document.createElement('div');
  paperDoll.className = 'dagger-inventory-paperdoll';
  const leftColumn = slotColumn('Armour');
  const rightColumn = slotColumn('Clothing and hands');
  const doll = document.createElement('div');
  doll.className = 'dagger-inventory-doll';
  doll.setAttribute('aria-hidden', 'true');
  const dollBackground = document.createElement('div');
  dollBackground.className = 'dagger-inventory-doll-background';
  const dollLayers = document.createElement('div');
  dollLayers.className = 'dagger-inventory-doll-layers';
  doll.append(dollBackground, dollLayers);
  paperDoll.append(leftColumn, doll, rightColumn);
  const accessories = document.createElement('div');
  accessories.className = 'dagger-inventory-accessories';
  accessories.setAttribute('aria-label', 'Accessories');
  equipmentSection.append(paperDoll, accessories);

  // The pack side: unified tabs + purse, then the embedded Worlds Pack surface (or Bank / Storage / Wagon tabs).
  const packSection = document.createElement('section');
  packSection.className = 'dagger-inventory-pack-section';
  const packHeader = document.createElement('div');
  packHeader.className = 'dagger-inventory-pack-header';
  const tabs = document.createElement('div');
  tabs.className = 'dagger-inventory-tabs';
  tabs.setAttribute('role', 'tablist');
  tabs.setAttribute('aria-label', 'Pack categories');
  const purse = document.createElement('div');
  purse.className = 'dagger-inventory-purse';
  const gold = document.createElement('span');
  gold.className = 'dagger-inventory-gold';
  const load = document.createElement('div');
  load.className = 'dagger-inventory-load';
  const loadText = document.createElement('span');
  const loadMeter = document.createElement('span');
  loadMeter.className = 'dagger-inventory-load-meter';
  const loadFill = document.createElement('span');
  loadMeter.append(loadFill);
  load.append(loadText, loadMeter);
  purse.append(gold, load);
  packHeader.append(tabs, purse);

  let current: InventoryProjection | null = null;
  const slotLabel = (id: string): string => current?.slots.find(slot => slot.id === id)?.label ?? id;
  const itemFor = (key: string | undefined): InventoryItem | undefined =>
    key === undefined ? undefined : current?.items.find(item => item.key === key);

  const packPane = document.createElement('div');
  packPane.className = 'dagger-inventory-pack';
  const worldsPack = createWorldsPackSurface({ embedded: true, ask: askPack, slotLabel });
  packPane.append(worldsPack.element);

  const bankControls = createBankControls(claim);
  bankControls.element.hidden = true;
  const storagePane = document.createElement('div');
  storagePane.className = 'dagger-inventory-storage';
  storagePane.hidden = true;
  packSection.append(packHeader, packPane, bankControls.element, storagePane);

  let storage: PropertyStorage | null = null;
  const storageTransfer = mountTransfer(storagePane, {
    command(side, key, _command, amount) {
      if (storage === null) return;
      claim({ action: side === 'source' ? 'property-take' : 'property-put', key: storage.key, item: key, revision: storage.revision, amount });
    },
  });
  const renderStorage = (): void => {
    if (storage === null || current === null) { storageTransfer.update(null); return; }
    const refusals = new Map(storage.storeRefusals.map(refusal => [refusal.item, refusal.reason]));
    storageTransfer.update({
      source: { title: 'Stored here', empty: 'Nothing is stored here.', rows: storage.items.map(item => inventoryTransferRow(item, 'Take')) },
      pack: { title: 'Your pack', empty: 'Your pack is empty.',
        rows: current.items.map(item => inventoryTransferRow(item, 'Store', refusals.get(item.key) ?? null)) },
      encumbrance: current.encumbrance ?? null,
    });
  };

  let wagon: WagonProjection | null = null;
  let lastPackValue: unknown = null;
  let lastPackKeyMap: Readonly<Record<string, string>> | null = null;
  const packItemsWithWagon = (): InventoryItem[] => {
    const items: InventoryItem[] = [...(current?.items ?? [])];
    for (const row of wagon?.items ?? []) {
      items.push({
        key: row.key,
        definition: row.definition,
        label: row.label,
        quantity: String(row.quantity),
        weight: row.weight ?? 0,
        weightKilograms: row.weightKilograms,
        value: row.value ?? 0,
        details: row.details ?? '',
        detailsStateFacts: row.detailsStateFacts,
        notes: row.notes,
        icon: row.icon ?? null,
        iconTint: row.iconTint ?? null,
        condition: row.condition ?? null,
        identified: row.identified ?? true,
        enchanted: row.enchanted ?? false,
        lit: row.lit ?? null,
        gridSlot: null,
        equippedSlots: [],
        compatibleSlots: [],
        stackable: row.stackable ?? false,
        stats: row.stats,
      });
    }
    return items;
  };

  const tip = document.createElement('div');
  tip.className = 'dagger-inventory-tip';
  tip.setAttribute('role', 'tooltip');
  tip.hidden = true;

  body.append(equipmentSection, packSection);
  shell.append(heading, body, status, tip);
  root.append(shell);

  const equipmentButtons = new Map<string, HTMLButtonElement>();
  let slotLayout = '';
  let lastRevision: string | null = null;
  let lastMessage: string | null = null;
  let tab = ALL_TAB;
  let disposed = false;

  const layoutSlots = (slots: readonly EquipmentSlot[]): void => {
    const signature = JSON.stringify(slots.map(slot => [slot.id, slot.group ?? '']));
    if (signature === slotLayout) return;
    slotLayout = signature;
    for (const button of equipmentButtons.values()) button.remove();
    equipmentButtons.clear();
    leftColumn.replaceChildren();
    rightColumn.replaceChildren();
    accessories.replaceChildren();
    let previousRightGroup: string | null = null;
    for (const slot of slots) {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'dagger-inventory-equipment-slot dagger-slot';
      button.dataset.inventoryEquipment = slot.id;
      button.dataset.slotGroup = slot.group ?? 'accessories';
      equipmentButtons.set(slot.id, button);
      const group = slot.group ?? 'accessories';
      if (LEFT_GROUPS.has(group)) leftColumn.append(button);
      else if (RIGHT_GROUPS.has(group)) {
        if (previousRightGroup !== null && previousRightGroup !== group) button.classList.add('starts-group');
        previousRightGroup = group;
        rightColumn.append(button);
      } else accessories.append(button);
    }
  };

  const renderPurse = (value: InventoryProjection): void => {
    const currency = value.currency ?? null;
    gold.hidden = currency === null;
    gold.textContent = currency === null ? '' : `${currency.gold} gold`;
    if (currency !== null) gold.dataset.tooltip = `Gold ${currency.gold} · Letters of credit ${currency.lettersOfCredit} · In accounts ${currency.accountGold}`;
    const weight = value.encumbrance ?? null;
    load.hidden = weight === null;
    if (weight === null) return;
    const now = weight.currentKilograms ?? weight.currentClassicUnits;
    const most = weight.maximumKilograms ?? weight.maximumClassicUnits;
    const unit = weight.currentKilograms === undefined ? '' : ' kg';
    loadText.textContent = `Load ${formatNumber(now)} / ${formatNumber(most)}${unit}`;
    load.classList.toggle('is-over', !weight.canMove);
    load.dataset.tooltip = weight.canMove ? 'What you carry against what you can carry.' : 'Over capacity: you cannot move until you carry less.';
    loadFill.style.width = `${Math.min(100, most > 0 ? (now / most) * 100 : 0)}%`;
  };

  const renderTabs = (value: InventoryProjection): void => {
    const entries: readonly InventoryCategory[] = [{ id: ALL_TAB, label: 'All' }, ...(value.categories ?? []),
      ...(storage !== null ? [{ id: STORAGE_TAB, label: 'Storage' }] : []),
      ...(wagon?.accessible ? [{ id: WAGON_TAB, label: 'Wagon' }] : []),
      ...(value.bank ? [{ id: BANK_TAB, label: 'Bank' }] : [])];
    const wasWagon = tab === WAGON_TAB;
    if (!entries.some(entry => entry.id === tab)) {
      tab = ALL_TAB;
      if (wasWagon) claim({ action: 'wagon-close' });
    }
    redraw(tabs, JSON.stringify([entries, tab]), () => {
      tabs.classList.toggle('is-crowded', entries.length > 5);
      tabs.replaceChildren(...entries.map(entry => {
        const button = document.createElement('button');
        button.type = 'button';
        button.setAttribute('role', 'tab');
        button.dataset.inventoryTab = entry.id;
        if (entry.id !== STORAGE_TAB && entry.id !== WAGON_TAB) button.dataset.icon = `category-${entry.id}`;
        button.setAttribute('aria-selected', String(entry.id === tab));
        button.textContent = entry.label;
        return button;
      }));
    });
  };

  const applyTab = (): void => {
    const banking = tab === BANK_TAB;
    // Wagon uses the two-pane embedded PackPage surface inside `packPane` (`R13454-1`).
    packPane.hidden = banking || tab === STORAGE_TAB;
    bankControls.element.hidden = !banking;
    storagePane.hidden = tab !== STORAGE_TAB;
  };

  const selectTab = (id: string): void => {
    if (id === tab) return;
    const wasWagon = tab === WAGON_TAB;
    tab = id;
    if (current !== null) renderTabs(current);
    applyTab();
    if (id === WAGON_TAB) {
      claim({ action: 'wagon-open' });
      return;
    }
    if (wasWagon) claim({ action: 'wagon-close' });
    if (id === ALL_TAB) {
      askPack({ act: 'filter', filter: -1 });
    } else if (id !== BANK_TAB && id !== STORAGE_TAB) {
      const idx = (current?.categories ?? []).findIndex(cat => cat.id === id);
      if (idx >= 0) askPack({ act: 'filter', filter: idx });
    }
  };

  const syncEquipmentWorn = (): void => {
    if (current === null) return;
    const packFacts = worldsPack.facts();
    const wornSides = worldsPack.sides()?.worn ?? null;
    for (const slot of current.slots) {
      const button = equipmentButtons.get(slot.id);
      if (!button) continue;
      const wornIdx = wornSides?.places.findIndex(p => p.id === slot.id) ?? -1;
      const wornPlace = wornIdx >= 0 ? wornSides!.places[wornIdx] : null;
      // Publish the exact Worlds Pack `Lot.Key` (`worn.holds.key`) for `worlds.pack` requests (`R13454-4`).
      if (wornPlace !== null) button.dataset.packKey = wornPlace.holds?.key ?? '';
      else delete button.dataset.packKey;
      button.classList.toggle('is-chosen', wornIdx >= 0 && packFacts?.chosenWorn === wornIdx);
      const whyNot = wornIdx >= 0 ? (wornSides?.whyNot[wornIdx] ?? '') : '';
      button.classList.toggle('is-drop-invalid', whyNot !== '');
    }
  };

  const render = (value: InventoryProjection): void => {
    current = value;
    lastRevision = value.revision;
    lastMessage = value.message;
    status.textContent = equipmentStatus(value);
    renderPurse(value);
    renderTabs(value);
    bankControls.render(value.bank ?? null);
    renderStorage();
    const byKey = new Map(value.items.map(item => [item.key, item]));
    layoutSlots(value.slots);
    for (const slot of value.slots) {
      const button = equipmentButtons.get(slot.id)!;
      const item = slot.itemKey === null ? undefined : byKey.get(slot.itemKey);
      renderEquipmentSlot(button, item, slot.label);
      if (slot.itemKey === null) button.dataset.tooltip = `${slot.label}: empty`;
      else delete button.dataset.tooltip;
    }
    syncEquipmentWorn();
    applyTab();
    if (shownTipFor !== null) {
      const under = shownTipFor;
      hideTip();
      if (under.isConnected && itemFor(under.dataset.inventoryItem) !== undefined) showTip(under);
    }
  };

  // Equipment slot click routes straight to Worlds Pack (`worn` places) using exact `worn.holds.key` (`R13454-4`).
  const onClick = (event: MouseEvent): void => {
    const tabBtn = event.target instanceof Element ? event.target.closest<HTMLButtonElement>('[data-inventory-tab]') : null;
    if (tabBtn && !tabBtn.disabled) { selectTab(tabBtn.dataset.inventoryTab!); return; }

    const slotBtn = event.target instanceof Element ? event.target.closest<HTMLButtonElement>('[data-inventory-equipment]') : null;
    if (!slotBtn) return;
    const slotId = slotBtn.dataset.inventoryEquipment!;
    const packKey = slotBtn.dataset.packKey !== undefined
      ? (slotBtn.dataset.packKey || null)
      : (slotBtn.dataset.inventoryItem ?? null);
    // Selecting a worn item while on Bank or Storage brings the Pack action bar back into view.
    if (tab === BANK_TAB || tab === STORAGE_TAB) selectTab(ALL_TAB);
    const facts = worldsPack.facts();
    if (facts?.carried) {
      askPack({ act: 'put', own: true, place: -1, worn: slotId, key: packKey, carries: facts.carried.key });
    } else {
      askPack({ act: 'choose', own: true, place: -1, worn: slotId, key: packKey });
    }
  };

  // Tooltips on Paper Doll equipment slots.
  let shownTipFor: HTMLElement | null = null;
  const showTip = (element: HTMLElement): void => {
    const item = itemFor(element.dataset.inventoryItem);
    if (item === undefined || worldsPack.dragging()) return;
    shownTipFor = element;
    tip.replaceChildren(...buildItemTooltip(item, slotLabel));
    tip.hidden = false;
    const rect = element.getBoundingClientRect();
    const width = tip.offsetWidth;
    const height = tip.offsetHeight;
    const right = rect.right + 8;
    const left = right + width > window.innerWidth - 4 ? Math.max(4, rect.left - 8 - width) : right;
    tip.style.left = `${left}px`;
    tip.style.top = `${Math.max(4, Math.min(rect.top, window.innerHeight - height - 4))}px`;
  };
  const hideTip = (): void => { shownTipFor = null; tip.hidden = true; };
  const equipTipOwner = (event: Event): HTMLElement | null =>
    event.target instanceof Element ? event.target.closest<HTMLElement>('[data-inventory-equipment][data-inventory-item]') : null;
  const onTipOver = (event: Event): void => { const owner = equipTipOwner(event); if (owner !== null && owner !== shownTipFor) showTip(owner); };
  const onTipOut = (event: Event): void => {
    const owner = equipTipOwner(event);
    const next = (event as PointerEvent | FocusEvent).relatedTarget as Node | null;
    if (owner !== null && owner === shownTipFor && !owner.contains(next)) hideTip();
  };

  shell.addEventListener('click', onClick);
  shell.addEventListener('pointerover', onTipOver);
  shell.addEventListener('pointerout', onTipOut);
  shell.addEventListener('focusin', onTipOver);
  shell.addEventListener('focusout', onTipOut);

  const dollPixels = (value: number): string => `calc(${value} * var(--doll-pixel))`;
  const placeLayer = (layer: PaperDollLayer): HTMLElement[] => {
    const art = document.createElement('img');
    art.alt = '';
    art.draggable = false;
    art.dataset.dollLayer = layer.kind;
    art.dataset.mediaId = layer.mediaId;
    if (layer.slot !== null) art.dataset.slot = layer.slot;
    if (layer.smooth) art.dataset.smooth = 'true';
    drawArt(art, layer.mediaId, layer.tint);
    art.style.left = dollPixels(layer.x);
    art.style.top = dollPixels(layer.y);
    art.style.width = dollPixels(layer.width);
    art.style.height = dollPixels(layer.height);
    if (layer.clipTop !== null && layer.clipBottom !== null) {
      art.style.clipPath = `inset(${dollPixels(layer.clipTop)} 0 ${dollPixels(layer.height - layer.clipBottom)} 0)`;
      art.dataset.clip = `${layer.clipTop}-${layer.clipBottom}`;
    }
    return [art];
  };
  const drawDoll = (value: PaperDoll | null): void => {
    dollBackground.replaceChildren();
    dollLayers.replaceChildren();
    doll.classList.toggle('has-background', value !== null);
    if (value === null) return;
    doll.style.width = dollPixels(value.width);
    doll.style.height = dollPixels(value.height);
    dollBackground.append(...placeLayer(value.background));
    let drawn: HTMLElement = dollLayers;
    for (const layer of value.layers) {
      const mask = layer.mask === null ? null : image(layer.mask);
      if (layer.mask !== null) {
        const masked = document.createElement('div');
        masked.className = 'dagger-inventory-doll-masked';
        masked.dataset.mask = layer.mask;
        masked.append(...drawn.childNodes);
        if (mask === null) masked.dataset.artMissing = 'true';
        else {
          const style = masked.style;
          const rect = layer.maskRect ?? layer;
          const images = `url("${mask}"), linear-gradient(#000, #000)`;
          const position = `${dollPixels(rect.x)} ${dollPixels(rect.y)}, 0 0`;
          const size = `${dollPixels(rect.width)} ${dollPixels(rect.height)}, 100% 100%`;
          style.setProperty('mask-image', images);
          style.setProperty('mask-position', position);
          style.setProperty('mask-size', size);
          style.setProperty('mask-repeat', 'no-repeat');
          style.setProperty('mask-composite', 'exclude');
          style.setProperty('-webkit-mask-image', images);
          style.setProperty('-webkit-mask-position', position);
          style.setProperty('-webkit-mask-size', size);
          style.setProperty('-webkit-mask-repeat', 'no-repeat');
          style.setProperty('-webkit-mask-composite', 'xor');
        }
        drawn.append(masked);
      }
      drawn.append(...placeLayer(layer));
    }
    doll.title = value.unplaced.length === 0 ? '' : `Not drawn: ${value.unplaced.join(', ')}`;
  };

  return {
    update(value: InventoryProjection): void {
      if (disposed) return;
      if (value.revision === lastRevision) {
        if (value.message !== lastMessage) {
          lastMessage = value.message;
          status.textContent = value.message;
        }
        return;
      }
      render(value);
    },
    updateWorldsPack(value: unknown, keyMap?: Readonly<Record<string, string>> | null): void {
      if (disposed) return;
      lastPackValue = value;
      lastPackKeyMap = keyMap ?? null;
      worldsPack.update(value, packItemsWithWagon(), keyMap);
      syncEquipmentWorn();
    },
    updatePaperDoll(value): void {
      if (disposed) return;
      redraw(doll, `${JSON.stringify(value ?? null)}|${heldRevision()}|${heldDemandedRevision()}`, () => drawDoll(value ?? null));
    },
    resetTab(): void {
      if (disposed || tab === ALL_TAB) return;
      tab = ALL_TAB;
      if (current !== null) renderTabs(current);
      applyTab();
    },
    refresh(): void {
      if (disposed || current === null) return;
      render(current);
      worldsPack.refresh();
      storageTransfer.refresh();
    },
    updateStorage(value: PropertyStorage | null): void {
      if (disposed) return;
      storage = value;
      if (current === null) return;
      renderTabs(current);
      applyTab();
      renderStorage();
    },
    updateWagon(value: WagonProjection | null): void {
      if (disposed) return;
      wagon = value;
      if (current === null) return;
      renderTabs(current);
      applyTab();
      if (lastPackValue !== null) worldsPack.update(lastPackValue, packItemsWithWagon(), lastPackKeyMap);
    },
    release(): boolean {
      return worldsPack.release();
    },
    dispose(): void {
      if (disposed) return;
      disposed = true;
      worldsPack.dispose();
      storageTransfer.dispose();
      shell.removeEventListener('click', onClick);
      shell.removeEventListener('pointerover', onTipOver);
      shell.removeEventListener('pointerout', onTipOut);
      shell.removeEventListener('focusin', onTipOver);
      shell.removeEventListener('focusout', onTipOut);
      shell.remove();
    },
  };
}

function slotColumn(label: string): HTMLElement {
  const column = document.createElement('div');
  column.className = 'dagger-inventory-slot-column';
  column.setAttribute('aria-label', label);
  return column;
}

function equipmentStatus(value: InventoryProjection): string {
  const change = value.equipmentChange ?? null;
  return change === null ? value.message : `${value.message} ${change.cue === 'equip' ? 'Equipped.'
    : change.cue === 'unequip' ? 'Unequipped.'
      : 'Equipment transferred.'}`;
}

function createBankControls(claim: (action: InventoryAction) => void): { readonly element: HTMLElement; render(value: BankProjection | null): void } {
  const section = document.createElement('section');
  section.className = 'dagger-bank dagger-panel';
  section.setAttribute('aria-label', 'Regional bank');
  const heading = document.createElement('h3');
  heading.textContent = 'Regional bank';
  const active = document.createElement('p');
  active.className = 'dagger-bank-active';
  const loan = document.createElement('p');
  loan.className = 'dagger-bank-loan';
  const operations = document.createElement('div');
  operations.className = 'dagger-bank-operations';
  const balances = document.createElement('ul');
  balances.className = 'dagger-bank-balances';
  balances.setAttribute('aria-label', 'Regional account balances');
  section.append(heading, active, loan, operations, balances);
  const amounts = new Map<string, Stepper>();
  let destination: HTMLSelectElement | null = null;
  let shown: BankProjection | null = null;

  operations.addEventListener('click', event => {
    const button = event.target instanceof Element ? event.target.closest<HTMLButtonElement>('[data-bank-action]') : null;
    const offered = shown?.actions?.find(action => action.action === button?.dataset.bankAction);
    if (button === null || button.disabled || offered === undefined || !offered.available) return;
    const amount = amounts.get(offered.action)?.value() ?? 0;
    if (offered.action === 'currency-deposit-letters') claim({ action: offered.action });
    else if (offered.action === 'bank-transfer') {
      if (destination !== null && destination.value !== '') claim({ action: offered.action, amount, destination: Number(destination.value) });
    } else claim({ action: offered.action, amount });
  });

  return {
    element: section,
    render(value): void {
      shown = value;
      if (value === null) {
        active.textContent = '';
        loan.textContent = '';
        balances.replaceChildren();
        operations.replaceChildren();
        amounts.clear();
        destination = null;
        return;
      }
      active.textContent = `${value.currentRegionName}: ${value.currentBalance} gold`;
      loan.textContent = value.loan === null
        ? `No outstanding loan. Maximum new loan ${value.maximumNewLoan} gold.`
        : value.loan.defaulted
          ? `Defaulted loan: ${value.loan.remaining} gold remains.`
          : `Loan of ${value.loan.principal} gold: ${value.loan.remaining} gold remains; ${value.loan.daysRemaining} days until due.`;
      const accounts = value.accounts.filter(account => account.region !== value.currentRegion);
      redraw(operations, JSON.stringify([value.actions ?? [], accounts.map(account => [account.region, account.regionName])]), () => {
        const priorDestination = destination?.value ?? null;
        amounts.clear();
        destination = null;
        operations.replaceChildren(...(value.actions ?? []).map(offered => {
          const row = document.createElement('div');
          row.className = 'dagger-bank-operation';
          row.dataset.bankOperation = offered.action;
          const label = document.createElement('span');
          label.className = 'dagger-bank-operation-label';
          label.textContent = offered.label;
          row.append(label);
          if (offered.action === 'bank-transfer') {
            const select = document.createElement('select');
            select.setAttribute('aria-label', 'Transfer destination region');
            select.append(...accounts.map(account => new Option(account.regionName, String(account.region))));
            if (priorDestination !== null && accounts.some(account => String(account.region) === priorDestination)) select.value = priorDestination;
            select.disabled = !offered.available;
            destination = select;
            row.append(select);
          }
          if (offered.takesAmount) {
            const stepper = createStepper(`${offered.label}: amount`);
            stepper.limit(offered.minimum, Math.max(offered.minimum, offered.maximum), offered.minimum);
            stepper.input.disabled = !offered.available;
            amounts.set(offered.action, stepper);
            row.append(stepper.element);
          }
          const button = document.createElement('button');
          button.type = 'button';
          button.dataset.bankAction = offered.action;
          button.textContent = offered.takesAmount ? 'Confirm' : 'Deposit';
          button.setAttribute('aria-label', offered.label);
          button.disabled = !offered.available;
          row.append(button);
          if (offered.refusal) {
            const reason = document.createElement('p');
            reason.className = 'dagger-bank-refusal';
            reason.textContent = offered.refusal;
            row.append(reason);
          }
          return row;
        }));
      });
      balances.replaceChildren(...value.accounts.filter(account => account.gold !== '0' || account.region === value.currentRegion).map((account) => {
        const row = document.createElement('li');
        row.textContent = `${account.regionName}: ${account.gold} gold`;
        if (account.region === value.currentRegion) row.className = 'is-current';
        return row;
      }));
    },
  };
}

function renderEquipmentSlot(button: HTMLButtonElement, item: InventoryItem | undefined, placeLabel: string): void {
  button.replaceChildren();
  delete button.dataset.inventoryItem;
  delete button.dataset.category;
  button.draggable = false;
  button.classList.toggle('is-broken', item?.condition?.broken === true);
  button.classList.toggle('is-unidentified', item !== undefined && !item.identified);
  button.classList.toggle('has-glint', item?.enchanted === true);
  button.classList.toggle('is-lit', item?.lit === true);
  if (item === undefined) {
    button.setAttribute('aria-label', `${placeLabel}, empty`);
    const mark = document.createElement('span');
    mark.className = 'dagger-inventory-empty-mark';
    mark.setAttribute('aria-hidden', 'true');
    button.append(mark);
    return;
  }
  button.dataset.inventoryItem = item.key;
  if (item.category) button.dataset.category = item.category;
  button.setAttribute('aria-label', `${placeLabel}, ${item.label}${item.stackable ? `, ${item.quantity}` : ''}${item.lit === true ? ', lit' : ''}`);
  if (image(item.icon) !== null) {
    const icon = document.createElement('img');
    icon.alt = '';
    icon.draggable = false;
    drawArt(icon, item.icon, item.iconTint ?? null);
    button.append(icon);
    if (item.enchanted) button.append(glint('magic'));
  } else {
    const fallback = document.createElement('span');
    fallback.className = 'dagger-inventory-fallback-label';
    fallback.textContent = item.label;
    button.append(fallback);
  }
  if (item.condition !== null && item.condition.maximum > 1 && item.condition.percentage < 100) {
    const bar = document.createElement('span');
    bar.className = 'dagger-inventory-condition-bar';
    const fill = document.createElement('span');
    fill.style.width = `${Math.max(0, Math.min(100, item.condition.percentage))}%`;
    bar.append(fill);
    button.append(bar);
  }
}

function formatNumber(value: number): string {
  return Number.isFinite(value) ? new Intl.NumberFormat(undefined, { maximumFractionDigits: 2 }).format(value) : '—';
}
