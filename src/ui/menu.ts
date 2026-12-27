import { drawArt, image } from './art.js';
import { mountCharacter, isCharacterProjection } from './character.js';
import type { ConfirmQuestion } from './confirm.js';
import { button, type Send } from './host.js';
import { mountInventory } from './inventory.js';
import { isHelpPages, isTutorial, mountHelp } from './help.js';
import { mountJournal } from './journal.js';
import { mountLodging, isLodgingProjection } from './lodging.js';
import { mountLoot, type LootProjection } from './loot.js';
import { mountMap, isMapProjection } from './maps.js';
import { diagnosticRows, formatRestHours, isQuit, isRestProjection, isSaveSlots, type DaggerHud, type QuitProjection, type SaveSlotEntry, type SaveSlotProjection, type SpellbookProjection } from './projection.js';
import { mountProperty } from './property.js';
import { createStepper } from './stepper.js';
import { redraw } from './redraw.js';
import { newSlotRow, slotRow } from './slots.js';
import type { NavigationSurface } from './navigation.js';
import { mountOptionsMenu, type OptionsMenu } from '@rusty-engine/options-menu';
import type { RustyApplicationInterfaceInputObservation, RustyApplicationUiContext } from '@rusty-engine/product-ui';
import type { PlayerOptionsHost } from './player-options.js';
import { renderSpells, spellAction } from './spells.js';
import { isTransportProjection, mountTransport } from './transport.js';
import { mountScrollbar } from './scrollbar.js';

type Panel = 'spells' | 'magic-items' | 'diagnostics' | 'inventory' | 'character' | 'map' | 'transport' | 'rest' | 'journal' | 'loot' | 'save-slots' | 'settings' | 'help';

/** The panels the shoulder buttons step through, in the home list's order. */
const STEPPED_PANELS = ['inventory', 'character', 'spells', 'magic-items', 'map', 'transport', 'rest', 'journal'] as const;

/**
 * The game menu: a home list of actions and the panels it opens (inventory, character, spells,
 * magic items, map, travel, rest, journal, loot, saves, settings), plus the diagnostic panels kept
 * at its end. An open menu holds the world, so the product is told whenever it opens or closes.
 */
export interface GameMenu {
  readonly dialog: HTMLDialogElement;
  /** Character creation, which the title screen borrows while it is open. */
  readonly creation: HTMLElement;
  open(): void;
  close(): void;
  /** Back: step out of a panel, or close the menu from its home. */
  dismiss(): void;
  /**
   * Escape or Back: a held item is released first. Then Escape closes the menu from any panel and
   * Back steps out one panel.
   */
  back(source: 'escape' | 'controller'): void;
  runAction(action: string | undefined): void;
  /** The controller's X: a context menu on the focused control, where the panel offers one. */
  contextMenu(): void;
  stepPanel(direction: -1 | 1): void;
  /** The triggers or Page Up and Down: turn the shown panel's pages (the journal) or zoom (the map). */
  page(direction: -1 | 1): void;
  /** What turning a page does in the shown panel, or null. */
  pageHint(): string | null;
  /** A panel's hotkey, which runs before navigation takes the key. */
  captureKey(event: KeyboardEvent): void;
  /** A key coming up: the panel hotkey that closes the menu closes it here. */
  releaseKey(event: KeyboardEvent): void;
  /** A panel's hotkey or pad shortcut: show it, or close the menu when it is already shown. */
  togglePanel(action: string): void;
  update(value: DaggerHud, dead: boolean, spellbook: SpellbookProjection | null, textDiagnostics: readonly string[]): void;
  refreshArt(): void;
  dispose(): void;
}

export interface MenuHost {
  readonly send: Send;
  readonly ask: (question: ConfirmQuestion) => void;
  /** The menu opened or closed; `focus` asks for gameplay focus back. */
  readonly sync: (focus?: boolean) => void;
  readonly isDead: () => boolean;
  /** Registers a surface a panel opens over the menu, such as a context menu. */
  readonly register: (surface: NavigationSurface) => () => void;
  /** Opens the developer tools, which dock beside play rather than inside the menu. */
  readonly openDeveloper: () => void;
  readonly context: RustyApplicationUiContext;
  readonly options: PlayerOptionsHost;
  /** Opens the world map, a screen of its own over the world. */
  readonly openWorldMap: () => void;
}

export function mountMenu(shell: HTMLElement, host: MenuHost): GameMenu {
  const { send, ask } = host;
  const menu = shell.querySelector<HTMLDialogElement>('dialog.dagger-menu')!;
  const menuTitle = shell.querySelector<HTMLElement>('#dagger-menu-title')!;
  const home = shell.querySelector<HTMLElement>('.dagger-menu-home')!;
  const panel = shell.querySelector<HTMLElement>('.dagger-menu-panel')!;
  // A long panel shows where it is on a bar of its own: the window draws no scrollbar.
  const scrollbar = mountScrollbar(menu);
  const diagnostics = shell.querySelector<HTMLElement>('.dagger-composition')!;
  const composition = shell.querySelector<HTMLDListElement>('.dagger-composition dl')!;
  // Unresolved text symbols are developer diagnostics: they are listed in the composition
  // diagnostics panel, never in the conversation, quest message or summoning text the player reads.
  const textDiagnostics = shell.querySelector<HTMLElement>('.dagger-text-diagnostics')!;

  const inventoryRoot = shell.querySelector<HTMLElement>('.dagger-inventory-root')!;
  const inventoryView = mountInventory(inventoryRoot, send, host.register);
  const mapRoot = shell.querySelector<HTMLElement>('.dagger-map-root')!;
  const mapView = mountMap(mapRoot, send, () => openTravelMap());
  let mapReported = false;
  const reportMap = (open: boolean): void => {
    if (mapReported === open) return;
    mapReported = open;
    send({ action: 'map-open', open });
  };
  const transportRoot = shell.querySelector<HTMLElement>('.dagger-transport-root')!;
  const transportView = mountTransport(transportRoot, send);
  const propertyRoot = document.createElement('section');
  propertyRoot.className = 'dagger-property-root';
  inventoryRoot.append(propertyRoot);
  const propertyView = mountProperty(propertyRoot, send, ask);
  // Travel is the expedition map, a screen of its own over the world: this panel opens it.
  const travelStrip = document.createElement('section');
  travelStrip.className = 'dagger-travel-open';
  travelStrip.setAttribute('aria-label', 'Travel');
  const travelHeading = document.createElement('h3');
  travelHeading.textContent = 'Travel';
  const travelNote = document.createElement('p');
  travelNote.textContent = 'Set out across the Iliac Bay on the travel map: time passes as your party goes. The world map shows the whole bay, to find and pin places.';
  const travelOpen = button('Open the travel map');
  travelOpen.dataset.action = 'travel-map';
  const worldOpen = button('Open the world map');
  worldOpen.dataset.action = 'world-map';
  travelStrip.append(travelHeading, travelNote, travelOpen, worldOpen);
  transportRoot.prepend(travelStrip);
  const openTravelMap = (): void => {
    send({ action: 'expedition-open' });
    closeMenu();
  };
  const restRoot = shell.querySelector<HTMLElement>('.dagger-rest-root')!;
  const lodgingView = mountLodging(restRoot, send);
  const restStatus = shell.querySelector<HTMLElement>('.dagger-rest-status')!;
  // Each duration is a stepper bounded by what its mode accepts, as the ruleset publishes it.
  const restHours = createStepper('Rest hours');
  const loiterHours = createStepper('Loiter hours');
  restHours.input.classList.add('dagger-rest-hours');
  loiterHours.input.classList.add('dagger-loiter-hours');
  restHours.limit(1, 1, 1);
  loiterHours.limit(1, 1, 1);
  shell.querySelector('[data-rest-amount="rest"]')!.append(restHours.element);
  shell.querySelector('[data-rest-amount="loiter"]')!.append(loiterHours.element);
  const submitRest = (mode: string): void => {
    if (mode === 'until-healed') { send({ action: 'rest', mode }); return; }
    send({ action: 'rest', mode, hours: (mode === 'loiter' ? loiterHours : restHours).value() });
  };
  const magicItemsRoot = document.createElement('section'); magicItemsRoot.className = 'dagger-magic-items'; magicItemsRoot.hidden = true;
  const optionsRoot = shell.querySelector<HTMLElement>('.dagger-options-root')!;
  optionsRoot.before(magicItemsRoot);
  // Settings is the Engine's options menu, there while its panel is shown. It walks its own controls, on what this
  // page's navigation hands it, and its way out is the game menu's home list.
  let optionsMenu: OptionsMenu | null = null;
  const optionsInput = new Set<(observation: RustyApplicationInterfaceInputObservation) => void>();
  const openOptions = (): void => {
    if (optionsMenu !== null) return;
    const { context } = host;
    optionsMenu = mountOptionsMenu(optionsRoot, {
      context: { ...context, ui: context.ui, ...(context.input ? { input: { ...context.input,
        subscribe: listener => { optionsInput.add(listener); return () => { optionsInput.delete(listener); }; } } } : {}) },
      options: host.options.page,
      title: '',
      // The Engine's renderer diagnostics, which are no choice of a player's.
      hide: ['clusteredLighting', 'gpuCulling', 'occlusionCulling'],
      // Each leaves Settings first, so what it opens or asks lies over the menu alone.
      buttons: [
        { label: 'Save game', press: () => runAction('save-game') },
        { label: 'Load game', press: () => runAction('load-game') },
        ...(quit === null ? [] : [{ label: 'Quit game', press: () => { showHome(); askQuit(); } }]),
      ],
      onClose: showHome,
    });
  };
  const closeOptions = (): void => { optionsMenu?.dispose(); optionsMenu = null; };
  const unregisterOptions = host.register({ name: 'options', root: optionsRoot, layer: 91,
    isOpen: () => menu.open && optionsMenu !== null,
    controller: observation => { for (const listener of [...optionsInput]) listener(observation); } });
  const characterRoot = shell.querySelector<HTMLElement>('.dagger-character-root')!;
  const characterView = mountCharacter(characterRoot, send);
  const notebookRoot = shell.querySelector<HTMLElement>('.dagger-notebook-root')!;
  const journalView = mountJournal(notebookRoot, send, ask);
  const helpRoot = shell.querySelector<HTMLElement>('.dagger-help-root')!;
  // The tutorial starts from Help and plays over the world, so the menu closes for it.
  const helpView = mountHelp(helpRoot, host.options.keys, () => { send({ action: 'tutorial-start' }); closeMenu(); });
  const spellsRoot = shell.querySelector<HTMLElement>('.dagger-spells-root')!;
  const lootRoot = shell.querySelector<HTMLElement>('.dagger-loot-root')!;
  const lootTakeAll = shell.querySelector<HTMLButtonElement>('.dagger-loot-take-all')!;
  const lootView = mountLoot(lootRoot, lootTakeAll, send);
  let currentLoot: LootProjection | null = null;
  let lastLootContainer: string | null = null;
  // Loot opened from play (aiming at a container) closes back to play, not to the game menu.
  let lootFromPlay = false;
  const closeLoot = (): void => { if (currentLoot) send({ action: 'loot-close', container: currentLoot.container }); };
  const saveSlotsRoot = shell.querySelector<HTMLElement>('.dagger-save-slots')!;
  const saveSlotsDiagnostic = shell.querySelector<HTMLElement>('.dagger-save-slots-diagnostic')!;
  const saveSlotsLabel = shell.querySelector<HTMLInputElement>('.dagger-save-slots-label')!;
  const saveSlotsList = shell.querySelector<HTMLOListElement>('.dagger-save-slots-list')!;
  // The chosen slot; in save mode null is a new slot.
  let selectedSlot: string | null = null;
  const saveSlotSave = shell.querySelector<HTMLButtonElement>('[data-action="save-slot"]')!;
  const saveSlotLoad = shell.querySelector<HTMLButtonElement>('[data-action="load-slot"]')!;
  const saveSlotDelete = shell.querySelector<HTMLButtonElement>('[data-action="delete-slot"]')!;
  let saveSlots: SaveSlotProjection = { entries: [], diagnostic: null };
  let saveSlotMode: 'save' | 'load' = 'save';
  // A load asked for from the menu: a successful one replaces the session, which starts in play, so
  // the menu that asked closes rather than stay open over a world that is running again.
  let loadRequested = false;
  let inventorySuppressed = false;
  let lastPanelRevision: string | null = null;
  let activePanel: Panel | null = null;
  // The panel hotkey pressed to close the menu, which closes it as the key comes up.
  let closingKey: string | null = null;
  let lastMap: unknown = null;

  // Each panel remembers the control that last held focus, so reopening it (from home or by the
  // shoulder buttons) puts the player back where they were rather than on its Back button.
  const panelFocus = new Map<Panel, HTMLElement>();
  panel.addEventListener('focusin', event => {
    // The panel's own Back and Exit buttons leave the panel; they are never where its content focus was.
    const leaving = event.target instanceof HTMLElement && event.target.parentElement === panel
      && (event.target.dataset.action === 'back' || event.target.dataset.action === 'loot-exit');
    if (activePanel !== null && event.target instanceof HTMLElement && !leaving) panelFocus.set(activePanel, event.target);
  });
  const restorePanelFocus = (action: Panel): boolean => {
    const remembered = panelFocus.get(action);
    if (!remembered?.isConnected || !panel.contains(remembered) || remembered.closest('[hidden]')
      || (remembered as HTMLButtonElement).disabled) return false;
    remembered.focus();
    return document.activeElement === remembered;
  };
  const showHome = (): void => {
    inventoryView.closeActions();
    reportMap(false);
    closeOptions();
    const previous = activePanel;
    if (previous === 'loot') closeLoot();
    activePanel = null;
    menu.classList.remove('has-inventory', 'has-character', 'has-spells', 'has-map', 'has-transport', 'has-rest', 'has-journal', 'has-loot', 'has-settings', 'has-debug');
    menu.dataset.size = 'narrow';
    home.hidden = false;
    panel.hidden = true;
    scrollbar.update();
    menuTitle.textContent = 'Game menu';
    const returnAction = previous === 'save-slots' ? (saveSlotMode === 'save' ? 'save-game' : 'load-game') : previous ?? 'resume';
    home.querySelector<HTMLButtonElement>(`[data-action="${returnAction}"]`)?.focus();
  };
  const reportMenu = (open: boolean): void => send({ action: 'menu', open });
  /** Show a panel, or close the menu when that panel is already the one shown. */
  const togglePanel = (action: string): void => {
    const shown = HOTKEY_PANELS[action] ?? action;
    if (menu.open && activePanel === shown) closeMenu();
    else runAction(action);
  };
  const closeMenu = (): void => {
    inventoryView.closeActions();
    reportMap(false);
    closeOptions();
    if (activePanel === 'loot') closeLoot();
    activePanel = null;
    loadRequested = false;
    menu.close();
    host.sync(true);
    reportMenu(false);
  };
  const openMenu = (): void => {
    loadRequested = false;
    menu.showModal();
    host.sync();
    showHome();
    reportMenu(true);
  };
  // Quick load asks over the game menu, so the question holds the world and takes the interface's input
  // like any menu screen; the key in play opens the menu to ask, and declining returns to play.
  const askQuickLoad = (): void => {
    const openedToAsk = !menu.open;
    if (openedToAsk) openMenu();
    home.querySelector<HTMLButtonElement>('[data-action="quick-load"]')?.focus();
    ask({ message: 'Load your quick save? Progress since then is lost.', accept: 'Load',
      onAccept: () => { send({ action: 'load-game' }); loadRequested = true; },
      onCancel: () => { if (openedToAsk && menu.open) closeMenu(); } });
  };
  // Quit ends the game as closing the window does. A game changed since it was last saved asks first, over the menu.
  // One that saves first and could not leaves the game open, so it asks then.
  let quit: QuitProjection | null = null;
  let quitSaves = false;
  const useTarget = home.querySelector<HTMLElement>('[data-action="loot"]')!;
  const quitGroup = home.querySelector<HTMLElement>('[aria-label="Quit"]')!;
  const askQuit = (): void => {
    if (quit === null) return;
    quitSaves = !quit.unsaved;
    if (quitSaves) { send({ action: 'quit-game' }); return; }
    ask({ message: 'Quit without saving? Everything since your last save is lost.', accept: 'Quit',
      onAccept: () => send({ action: 'quit-game' }) });
  };
  const dismiss = (): void => {
    if (host.isDead()) return;
    if (activePanel !== null) showHome();
    else if (menu.open) closeMenu();
    else openMenu();
  };
  const showPanel = (action: Panel): void => {
    if (action === 'inventory' && inventorySuppressed) return;
    if (!menu.open) openMenu();
    inventoryView.closeActions();
    if (activePanel === 'loot' && action !== 'loot') closeLoot();
    reportMap(action === 'map');
    activePanel = action;
    home.hidden = true;
    panel.hidden = false;
    diagnostics.hidden = action !== 'diagnostics';
    inventoryRoot.hidden = action !== 'inventory';
    magicItemsRoot.hidden = action !== 'magic-items';
    characterRoot.hidden = action !== 'character';
    spellsRoot.hidden = action !== 'spells';
    mapRoot.hidden = action !== 'map';
    transportRoot.hidden = action !== 'transport';
    restRoot.hidden = action !== 'rest';
    notebookRoot.hidden = action !== 'journal';
    helpRoot.hidden = action !== 'help';
    lootRoot.hidden = action !== 'loot';
    saveSlotsRoot.hidden = action !== 'save-slots';
    optionsRoot.hidden = action !== 'settings';
    // The options menu has a Close of its own.
    panel.querySelector<HTMLButtonElement>(':scope > [data-action="back"]')!.hidden = action === 'settings';
    if (action === 'settings') openOptions();
    else closeOptions();
    scrollbar.update();
    lootTakeAll.hidden = action !== 'loot';
    shell.querySelector<HTMLButtonElement>('[data-action="loot-exit"]')!.hidden = action !== 'loot';
    for (const name of ['inventory', 'character', 'spells', 'map', 'transport', 'rest', 'journal', 'loot', 'settings'] as const)
      menu.classList.toggle(`has-${name}`, action === name);
    menu.dataset.size = WIDE_PANELS.has(action) ? 'wide' : 'narrow';
    menuTitle.textContent = PANEL_TITLES[action] ?? (saveSlotMode === 'save' ? 'Save game' : 'Load game');
    // The options menu puts focus on its first option itself, once it has read them.
    if (action === 'settings') { host.sync(); return; }
    if (restorePanelFocus(action)) return;
    // An item screen opens on its content: the first thing to take, or the first item in the pack.
    const content: HTMLElement | null = action === 'loot'
      ? lootRoot.querySelector<HTMLButtonElement>('[data-transfer-move]:not(:disabled)') ?? (lootTakeAll.disabled ? null : lootTakeAll)
      : action === 'inventory' ? inventoryRoot.querySelector<HTMLButtonElement>('.dagger-inventory-grid [data-inventory-item], .dagger-inventory-grid button')
      // Travel opens on the map: the chosen place on it, else the map itself.
      : action === 'transport' ? transportRoot.querySelector<HTMLElement>('.dagger-atlas-place[aria-pressed="true"], .dagger-atlas')
      // Rest opens on its first action that can be taken, with its hours just above it.
      : action === 'rest' ? restRoot.querySelector<HTMLButtonElement>('[data-rest-mode]:not(:disabled)')
      // The journal opens on the first entry of the page it shows, or on that page's tab when it is empty.
      : action === 'journal' ? notebookRoot.querySelector<HTMLElement>('[role="tabpanel"]:not([hidden]) li[tabindex]')
        ?? notebookRoot.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]')
      // Help opens on the tab it last showed.
      : action === 'help' ? helpRoot.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]') : null;
    if (content !== null) { content.focus(); return; }
    if (action === 'character') {
      menuTitle.focus({ preventScroll: true });
      menu.scrollTop = 0;
    } else panel.querySelector<HTMLButtonElement>(':scope > [data-action="back"]')!.focus();
  };
  // The saves the game made by itself can be loaded, never saved over.
  const offered = (): readonly SaveSlotEntry[] => saveSlotMode === 'save' ? saveSlots.entries.filter(entry => entry.automatic !== true) : saveSlots.entries;
  const redrawSaveSlots = (): void => {
    if (selectedSlot !== null && !offered().some(entry => entry.key === selectedSlot)) selectedSlot = null;
    if (saveSlotMode === 'load' && selectedSlot === null) selectedSlot = saveSlots.entries[0]?.key ?? null;
    redraw(saveSlotsList, JSON.stringify([saveSlots.entries, saveSlotMode, selectedSlot]), () => {
      const rows = offered().map(entry => slotRow(entry, entry.key === selectedSlot));
      // Saving can always start a new slot.
      if (saveSlotMode === 'save') rows.unshift(newSlotRow(selectedSlot === null));
      saveSlotsList.replaceChildren(...rows);
    });
    const selectedEntry = saveSlots.entries.find(entry => entry.key === selectedSlot);
    if (selectedEntry && !saveSlotsLabel.value) saveSlotsLabel.value = selectedEntry.label;
    saveSlotsDiagnostic.textContent = saveSlots.diagnostic ?? (offered().length === 0
      ? (saveSlotMode === 'save' ? 'No saved games yet. Name your first one.' : 'No saved games yet.')
      : saveSlotMode === 'save' ? 'Choose a slot to overwrite, or a new slot.' : 'Choose a saved game.');
    saveSlotSave.hidden = saveSlotMode !== 'save';
    saveSlotLoad.hidden = saveSlotMode !== 'load';
    saveSlotDelete.hidden = saveSlotMode !== 'load';
    saveSlotsLabel.closest('label')!.hidden = saveSlotMode !== 'save';
    saveSlotSave.textContent = selectedEntry ? 'Overwrite' : 'Save';
    saveSlotLoad.disabled = selectedEntry === undefined;
    saveSlotDelete.disabled = selectedEntry === undefined;
  };
  // A new save starts with a suggested name, so a controller, which cannot type, can save at once.
  const suggestedName = (): string => `Saved game ${saveSlots.entries.filter(entry => entry.automatic !== true).length + 1}`;
  const showSaveSlots = (mode: 'save' | 'load'): void => {
    saveSlotMode = mode;
    selectedSlot = null;
    if (mode === 'save') saveSlotsLabel.value = suggestedName();
    redrawSaveSlots();
    showPanel('save-slots');
    send({ action: 'save-slots' });
  };
  // One place decides what a menu action means, whether the DOM heard it from a click, a key, or the
  // product answering a button on a pad the DOM cannot see.
  const runAction = (action: string | undefined): void => {
    if (action === 'resume' || action === 'loot-exit') closeMenu();
    else if (action === 'back') showHome();
    else if (action === 'menu') dismiss();
    else if (action === 'loot') send({ action: 'loot' });
    else if (action === 'save-game') showSaveSlots('save');
    // Quick save and quick load are the product's own actions over the Host's quick-save slot; a
    // successful quick load replaces the session, so the menu that asked closes the way a slot load does.
    else if (action === 'quick-save') send({ action: 'save-game' });
    else if (action === 'quick-load') askQuickLoad();
    else if (action === 'load-game') showSaveSlots('load');
    else if (action === 'quit-game') askQuit();
    // The notebook key and an opened book ask for the journal on their own page.
    else if (action === 'notebook' || action === 'book') { showPanel('journal'); journalView.select(action === 'book' ? 'book' : 'notes'); }
    else if (action === 'magic-items' || action === 'spells' || action === 'settings' || action === 'diagnostics' || action === 'inventory' || action === 'character' || action === 'map' || action === 'transport' || action === 'rest' || action === 'journal' || action === 'help') showPanel(action);
    else if (action === 'debug') { closeMenu(); host.openDeveloper(); }
    else if (action === 'travel-map') openTravelMap();
    else if (action === 'world-map') { closeMenu(); host.openWorldMap(); }
  };
  const onClick = (event: MouseEvent): void => {
    const control = (event.target as HTMLElement).closest<HTMLButtonElement>('button');
    if (control?.disabled) return;
    const action = control?.dataset.action;
    if (control && spellAction(control, send, ask, closeMenu)) return;
    if (action === 'rest' && control?.dataset.restMode) { submitRest(control.dataset.restMode); return; }
    if (control?.dataset.saveSlot !== undefined) {
      selectedSlot = control.dataset.saveSlot || null;
      const chosen = saveSlots.entries.find(entry => entry.key === selectedSlot);
      if (saveSlotMode === 'save') saveSlotsLabel.value = chosen?.label ?? suggestedName();
      redrawSaveSlots();
      return;
    }
    if (action === 'save-slot') {
      const key = selectedSlot ?? undefined;
      const label = saveSlotsLabel.value.trim();
      if (!label) {
        saveSlotsDiagnostic.textContent = 'Name the save slot before saving.';
        saveSlotsLabel.focus();
        return;
      }
      const replaced = saveSlots.entries.find(entry => entry.key === key);
      if (replaced) ask({ message: `Overwrite "${replaced.label}" with the game as it is now?`, accept: 'Overwrite',
        onAccept: () => send({ action: 'save-slot', key, label, confirm: true }) });
      else send({ action: 'save-slot', label, confirm: false });
      return;
    }
    const chosen = saveSlots.entries.find(entry => entry.key === selectedSlot);
    if (action === 'load-slot' && chosen) {
      ask({ message: `Load "${chosen.label}"? Progress since your last save is lost.`, accept: 'Load',
        onAccept: () => { send({ action: 'load-slot', key: chosen.key }); loadRequested = true; } });
      return;
    }
    if (action === 'delete-slot' && chosen) {
      ask({ message: `Delete "${chosen.label}"? It cannot be recovered.`, accept: 'Delete',
        onAccept: () => send({ action: 'delete-slot', key: chosen.key, confirm: true }) });
      return;
    }
    runAction(action);
  };
  const onCancel = (event: Event): void => event.preventDefault();
  menu.addEventListener('cancel', onCancel);
  menu.addEventListener('click', onClick);

  return {
    dialog: menu,
    creation: characterView.creationElement,
    open: openMenu,
    close: closeMenu,
    dismiss,
    back(source) {
      if (activePanel === 'inventory' && inventoryView.release()) return;
      if (source === 'escape' || (activePanel === 'loot' && lootFromPlay)) closeMenu(); else dismiss();
    },
    runAction,
    contextMenu() { if (activePanel === 'inventory') inventoryView.openActions(); },
    stepPanel(direction) {
      const index = STEPPED_PANELS.indexOf(activePanel as typeof STEPPED_PANELS[number]);
      const from = index < 0 ? (direction > 0 ? -1 : 0) : index;
      runAction(STEPPED_PANELS[(from + direction + STEPPED_PANELS.length) % STEPPED_PANELS.length]!);
    },
    page(direction) {
      if (activePanel === 'journal') journalView.page(direction);
      else if (activePanel === 'help') helpView.page(direction);
      else if (activePanel === 'map') mapView.zoom(direction);
    },
    pageHint() {
      return activePanel === 'journal' ? journalView.pageHint()
        : activePanel === 'help' ? helpView.pageHint()
        : activePanel === 'map' && isMapProjection(lastMap) ? 'Zoom'
        : null;
    },
    captureKey(event) {
      // While the menu is open the page holds the keyboard, so the panel hotkeys reach the game here: the
      // bound key shows its panel, and closes the menu when that panel is already shown (which re-locks).
      // In Settings any key may be one the player is giving to an action.
      if (!menu.open || activePanel === 'settings' || event.repeat || event.ctrlKey || event.altKey || event.metaKey || host.isDead()) return;
      const target = event.target instanceof Element ? event.target : null;
      if (target?.closest('input:not([type="number"]):not([type="range"]):not([type="checkbox"]),textarea,select,[contenteditable="true"]')) return;
      const action = host.options.keys.pressed(event).map(({ id }) => HOTKEY_ACTIONS[id]).find(id => id !== undefined);
      if (action === undefined) return;
      event.preventDefault();
      event.stopImmediatePropagation();
      // A hotkey that closes the menu does so as it comes up: the page takes the whole press, so play never
      // receives a release without its press, which would cost the key's next press.
      if (activePanel === (HOTKEY_PANELS[action] ?? action)) closingKey = event.code;
      else togglePanel(action);
    },
    releaseKey(event) {
      if (event.code !== closingKey) return;
      closingKey = null;
      event.preventDefault();
      if (menu.open) closeMenu();
    },
    togglePanel,
    update(value, dead, spellbook, diagnosticText) {
      quit = isQuit(value.quit) ? value.quit : null;
      quitGroup.hidden = quit === null;
      if (quitSaves && quit?.unsaved === true) askQuit();
      renderSpells(spellsRoot, spellbook, host.options.keys, send);
      const useKey = host.options.keys.label('interact', value.inputDevice ?? 'keyboard');
      useTarget.textContent = useKey === null ? 'Use aimed target' : `Use aimed target · ${useKey}`;
      inventorySuppressed = value.character?.identity?.racialOverride?.suppressInventory === true;
      for (const control of shell.querySelectorAll<HTMLButtonElement>('[data-action="inventory"]')) control.disabled = inventorySuppressed;
      if (inventorySuppressed && activePanel === 'inventory') showHome();
      if (value.inventory) inventoryView.update(value.inventory);
      inventoryView.updatePaperDoll(value.character && isCharacterProjection(value.character) ? value.character.paperDoll ?? null : null);
      propertyView.update(value.property ?? null);
      inventoryView.updateStorage(value.property?.storage ?? null);
      inventoryView.updateWagon(isTransportProjection(value.transport) ? value.transport.wagon : null);
      transportView.update(isTransportProjection(value.transport) ? value.transport : null);
      lastMap = value.map;
      mapView.update(isMapProjection(value.map) ? value.map : null, value.mapAbsence);
      if (value.character && isCharacterProjection(value.character)) characterView.update(value.character);
      journalView.update(value.quests?.journal, value.notebook, value.socialJournal ?? undefined);
      lodgingView.update(isLodgingProjection(value.lodging) ? value.lodging : null);
      if (value.rest && isRestProjection(value.rest)) {
        restHours.limit(1, value.rest.maximumRestHours, 1);
        loiterHours.limit(1, value.rest.maximumLoiterHours, 1);
        restStatus.textContent = value.rest.message
          ?? (value.rest.hasResult ? `Rested for ${formatRestHours(value.rest.elapsedSeconds)}.` : 'Choose a rest action.');
      }
      // A pad button reaches the product, not this DOM, so the panel it asked for arrives here as the
      // menu action that opens it. Each revision is performed once; the request itself stays published.
      const panelRequest = value.panelRequest ?? null;
      if (!dead && panelRequest !== null && panelRequest.revision !== lastPanelRevision) {
        lastPanelRevision = panelRequest.revision;
        runAction(panelRequest.panel);
      }
      currentLoot = value.loot ?? null;
      lootView.update(currentLoot, value.inventory ?? null);
      if (currentLoot && currentLoot.container !== lastLootContainer) {
        lastLootContainer = currentLoot.container;
        lootFromPlay = !menu.open;
        showPanel('loot');
      } else if (!currentLoot) {
        // A closed container is forgotten, so the next opening shows even when its name repeats (a loaded
        // game counts its openings afresh).
        lastLootContainer = null;
        if (activePanel === 'loot') { if (lootFromPlay) closeMenu(); else showHome(); }
      }
      // Death outranks every other mode: the menu closes under the death screen.
      if (dead && menu.open) closeMenu();
      // The open menu holds the world, so the product reports modal until a requested load replaces the
      // session; a failed load leaves the old session, still modal, and the menu shows why.
      if (loadRequested && menu.open && value.mode === 'playing') closeMenu();
      redraw(textDiagnostics, JSON.stringify(diagnosticText), () => textDiagnostics.replaceChildren(...diagnosticText.map(detail => {
        const item = document.createElement('li'); item.textContent = detail; return item;
      })));
      const magic = value.inventory?.items.filter(item => item.canUseMagic) ?? [];
      const inventoryRevision = value.inventory?.revision;
      // Each usable magic item or potion as one row: its icon, name, remaining charges (its condition)
      // and description. Choosing a row uses it and closes the menu, as the classic list does.
      redraw(magicItemsRoot, JSON.stringify([inventoryRevision, magic, magic.map(item => image(item.icon) !== null)]), () => {
        const list = document.createElement('ul'); list.className = 'dagger-magic-item-list';
        for (const item of magic) {
          const entry = document.createElement('li');
          const control = document.createElement('button'); control.type = 'button'; control.className = 'dagger-magic-item';
          control.dataset.magicItem = item.key; control.setAttribute('aria-label', `Use ${item.label}`);
          const picture = document.createElement('span'); picture.className = 'dagger-slot dagger-magic-item-icon';
          const source = image(item.icon);
          if (source !== null) { const icon = document.createElement('img'); icon.alt = ''; icon.draggable = false; drawArt(icon, item.icon, item.iconTint ?? null); picture.append(icon); }
          const text = document.createElement('span'); text.className = 'dagger-magic-item-text';
          const name = document.createElement('strong'); name.textContent = item.label;
          const charges = document.createElement('span'); charges.className = 'dagger-magic-item-charges';
          charges.textContent = item.condition === null || item.condition.maximum <= 1 ? (item.stackable ? `× ${item.quantity}` : '')
            : item.condition.broken ? 'No charges left' : `Charges ${item.condition.current} / ${item.condition.maximum}`;
          // The description's first line repeats the name, so the row shows what follows it.
          const description = document.createElement('span'); description.className = 'dagger-magic-item-details';
          description.textContent = item.details.split('\n').slice(1).filter(line => line.trim() !== '').join(' · ');
          text.append(name, charges, description);
          control.append(picture, text);
          control.addEventListener('click', () => {
            send({ action: 'inventory-use', revision: inventoryRevision, item: item.key });
            closeMenu();
          });
          entry.append(control); list.append(entry);
        }
        if (magic.length === 0) { const empty = document.createElement('p'); empty.textContent = 'No usable magic items or potions.'; magicItemsRoot.replaceChildren(empty); }
        else magicItemsRoot.replaceChildren(list);
      });
      helpView.update(isHelpPages(value.help) ? value.help : [], value.inputDevice ?? 'keyboard',
        isTutorial(value.tutorial) ? value.tutorial : null);
      if (isSaveSlots(value.saveSlots)) { saveSlots = value.saveSlots; redrawSaveSlots(); }
      redraw(composition, JSON.stringify(value.composition), () => composition.replaceChildren(...diagnosticRows(value.composition)));
      if (menu.open) scrollbar.update();
    },
    refreshArt() {
      // The panels memo their own state revision, so art that arrived after the state it draws has to
      // ask them to paint again rather than re-send a projection they would ignore.
      inventoryView.refresh();
      characterView.refresh();
      lootView.refresh();
    },
    dispose() {
      reportMap(false);
      scrollbar.dispose();
      closeOptions();
      unregisterOptions();
      inventoryView.dispose();
      transportView.dispose();
      mapView.dispose();
      lodgingView.dispose();
      characterView.dispose();
      journalView.dispose();
      lootView.dispose();
      menu.removeEventListener('cancel', onCancel);
      menu.removeEventListener('click', onClick);
      saveSlotsList.replaceChildren();
      if (menu.open) menu.close();
    },
  };
}

/** The player's actions that open a panel, and the menu action each runs. */
const HOTKEY_ACTIONS: Readonly<Record<string, string>> = {
  inventory: 'inventory', character: 'character', spell: 'spells', rest: 'rest', map: 'map', transport: 'transport',
  logbook: 'journal', notebook: 'notebook', 'travel-map': 'travel-map', 'use-magic-item': 'magic-items',
};
/** The panels drawn at the wide size; the rest, and the home list, are narrow (`skin.css`, panel sizes). */
const WIDE_PANELS: ReadonlySet<Panel> = new Set(['inventory', 'character', 'spells', 'map', 'transport', 'journal', 'loot', 'settings', 'help', 'diagnostics']);

/** Menu actions that show another panel than their own name. */
const HOTKEY_PANELS: Readonly<Record<string, string>> = { notebook: 'journal', book: 'journal' };

const PANEL_TITLES: Partial<Record<Panel, string>> = {
  'magic-items': 'Use magic item', spells: 'Known spells', settings: 'Settings', diagnostics: 'Composition diagnostics',
  inventory: 'Inventory & equipment', character: 'Character', map: 'Map', transport: 'Travel & transport', rest: 'Rest & loiter',
  journal: 'Journal & notes', loot: 'Loot', help: 'Help',
};

