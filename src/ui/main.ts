import type { RustyApplicationUiContext } from '@rusty-engine/product-ui';
import { adopt, adoptDemanded, adoptScreens, heldDemandedRevision, heldRevision } from './art.js';
import { mountChoices } from './choices.js';
import { mountConfirm } from './confirm.js';
import { mountDeath } from './death.js';
import { DEVELOPER_KEY, mountDeveloperTools } from './developer.js';
import { mountServices } from './services.js';
import { mountDungeonText } from './dungeon-text.js';
import { mountNoticeBoard } from './notice-board.js';
import { mountEntry } from './entry.js';
import { isGlints, useGlints } from './glint.js';
import { sender } from './host.js';
import { mountHud } from './hud.js';
import { EDIT_TEXT_EVENT, mountLetterPicker } from './letter-picker.js';
import { mountInputClaims } from './input-claims.js';
import { mountInteraction } from './interaction.js';
import { mountLoading } from './loading.js';
import { mountWorldsJournal, WORLDS_JOURNAL_CONTRACT, WORLDS_JOURNAL_INTENT } from './worlds-journal.js';
import { mountWorldsTalk, WORLDS_TALK_CONTRACT, WORLDS_TALK_INTENT } from './worlds-talk.js';
import { mountWorldsPack, WORLDS_PACK_CONTRACT, WORLDS_PACK_INTENT } from './worlds-pack.js';
import { mountMenu } from './menu.js';
import { mountNavigation } from './navigation.js';
import { mountPlayerOptions } from './player-options.js';
import { mountRangeInput } from './range.js';
import { mountSelectList } from './select-list.js';
import { applySkin } from './skin.js';
import { isHud, isSaveSlots, type SaveSlotProjection } from './projection.js';
import { renderQuestMessages } from './quests.js';
import { mountRadial } from './radial.js';
import { mountTutorial } from './tutorial.js';
import { mountShell } from './shell.js';
import { isSpellbookProjection } from './spells.js';
import { mountTooltips } from './tooltip.js';
import { isExpeditionProjection, mountExpedition } from './expedition.js';
import { isWorldMapProjection, mountWorldMap } from './world-map.js';

export { isHud } from './projection.js';
export { isSummoningProjection, renderSummoning } from './crafting.js';

/** Snapshots between repeated requests for art this DOM has not received. */
const ART_REQUEST_INTERVAL = 120;
/** Controller shortcuts the open menu adds to the shared navigation: Start, Select, Y and X. */
const MENU_SHORTCUTS = Object.freeze({ menu: 'button-9', inventory: 'button-8', character: 'button-3', contextMenu: 'button-2' });
/** The pad's Y, which opens the command radial in play and closes it again. */
const RADIAL_BUTTON = 'button-3';

/**
 * Mounts the product UI and routes each published snapshot to the surface that draws it. Every
 * surface lives in its own module; this file only composes them with the two shared owners: the
 * interaction lifecycle (interface or gameplay, pointer lock) and keyboard and controller
 * navigation (wiki/rusty-dagger/game-ui, "Input").
 */
export function mountProductUi(root: HTMLElement, context: RustyApplicationUiContext): { dispose(): void } {
  const { shell, dispose: disposeShell } = mountShell(root);
  const send = sender(context);
  const confirmPrompt = mountConfirm(shell);
  const ask = confirmPrompt.ask;
  // Every select opens the game's own list, not the window's popup.
  const selectList = mountSelectList(shell, () => navigation.refresh());
  // Every range slider takes a press, a drag and the arrows, which the window's Servo leaves out.
  const rangeInput = mountRangeInput(document);
  const tooltips = mountTooltips(shell);

  let dead = false;
  let questAnswerRequired = false;
  let saveSlots: SaveSlotProjection = { entries: [], diagnostic: null };
  // Deciding the mode and the focus scope together keeps them from disagreeing about which surface is up.
  const sync = (focus = false): void => { interaction.sync(focus); navigation.refresh(); };

  // The player's options: the interface's size from the start, and the names of keys for every prompt.
  const options = mountPlayerOptions(context);
  const { keys } = options;

  // A playing cinematic takes any key or press first, so the HUD listens before navigation does.
  const hud = mountHud(shell, send, keys);
  const loading = mountLoading(shell, () =>
    context.intents?.claim('worlds.loading', { kind: 'product-payload', contract: 'worlds.loading.v1', data: { act: 'go-on' } }));
  const worldsJournal = mountWorldsJournal(shell, data =>
    context.intents?.claim(WORLDS_JOURNAL_INTENT, { kind: 'product-payload', contract: WORLDS_JOURNAL_CONTRACT, data }));
  const worldsTalk = mountWorldsTalk(shell, data =>
    context.intents?.claim(WORLDS_TALK_INTENT, { kind: 'product-payload', contract: WORLDS_TALK_CONTRACT, data }), send);
  const askPack = (data: import('./worlds-pack.js').WorldsPackRequest): void => {
    context.intents?.claim(WORLDS_PACK_INTENT, { kind: 'product-payload', contract: WORLDS_PACK_CONTRACT, data });
  };
  const worldsPack = mountWorldsPack(shell, askPack);
  // These run before navigation, which would otherwise take the key. The developer
  // key opens the developer tools from play, outside every game surface; a text field keeps the character.
  const onKeyDown = (event: KeyboardEvent): void => {
    // While the product loads, no key reaches a surface under the screen or opens anything over it.
    if (loading.open()) {
      event.preventDefault();
      event.stopImmediatePropagation();
      return;
    }
    if (event.code === DEVELOPER_KEY && !event.repeat && !menu.dialog.open
      && !(event.target instanceof Element && event.target.matches('input, textarea, [contenteditable="true"]'))) {
      event.preventDefault();
      event.stopPropagation();
      void developer.toggle();
      return;
    }
    if (radial.key(event)) { event.preventDefault(); event.stopImmediatePropagation(); return; }
    menu.captureKey(event);
  };
  // Keys coming up: the radial's key closes it or, after a hold, accepts the command it points at; a menu hotkey closes the menu.
  const onKeyUp = (event: KeyboardEvent): void => { if (radial.key(event)) event.preventDefault(); else menu.releaseKey(event); };
  document.addEventListener('keydown', onKeyDown, true);
  document.addEventListener('keyup', onKeyUp, true);
  // Escape with no surface open is Escape in play: it opens the menu, except where there is none.
  const navigation = mountNavigation(shell, context, {
    onPlayEscape: () => { if (!dead && !entry.isTitle()) menu.open(); },
    // While a cinematic plays the shell draws it above the page; any pad press skips it, as any key does.
    captureButton: button => {
      // While the product loads, no pad press reaches a surface under the screen (the menu's shortcuts included).
      if (loading.open()) return true;
      if (hud.cinematicPlaying()) { hud.skipCinematic(); return true; }
      // The radial's own button closes it again.
      if (radial.isOpen() && button === RADIAL_BUTTON) { radial.close(); return true; }
      return false;
    },
    editText: field => picker.edit(field),
    onButton: button => {
      if (!menu.dialog.open || confirmPrompt.open()) return;
      if (button === MENU_SHORTCUTS.menu) menu.dismiss();
      else if (button === MENU_SHORTCUTS.inventory) menu.togglePanel('inventory');
      else if (button === MENU_SHORTCUTS.character) menu.togglePanel('character');
      else if (button === MENU_SHORTCUTS.contextMenu) menu.contextMenu();
    },
  });
  // How a pad types: the letter picker edits any text field, asked by navigation or by a field's ✎ button.
  const picker = mountLetterPicker(shell, surface => navigation.register(surface));
  const onEditText = (event: Event): void => {
    const detail = (event as CustomEvent<{ field: HTMLInputElement | HTMLTextAreaElement; label: string }>).detail;
    picker.edit(detail.field, detail.label);
  };
  shell.addEventListener(EDIT_TEXT_EVENT, onEditText);
  const quests = shell.querySelector<HTMLElement>('section.dagger-quests')!;
  // A conversation is modal, so whatever it opens over is inert. Quest messages that need an answer while one is
  // open (an offer for work, the reply after it) open as their own dialog above it, as the donor's message box
  // stacks over the talk window; answered, the conversation goes on beneath.
  const questsOverTalk = shell.querySelector<HTMLDialogElement>('dialog.dagger-quests')!;
  questsOverTalk.addEventListener('cancel', event => event.preventDefault());
  const choices = mountChoices(shell, quests, send);
  const death = mountDeath(shell, send);
  const dungeonText = mountDungeonText(shell, send);
  const noticeBoard = mountNoticeBoard(shell, send);
  // Diagnostic UI, mounted beside the game's shell so the game's skin and modal surfaces never shape it.
  const developer = mountDeveloperTools(root, context, { onChange: () => sync(true) });
  const menu = mountMenu(shell, { send, ask, sync, isDead: () => dead, register: surface => navigation.register(surface), context, options,
    openDeveloper: () => { if (!developer.isOpen()) void developer.toggle(); }, openWorldMap: () => worldMap.open(), askPack });
  const radial = mountRadial(shell, { send, keys, runMenuAction: action => menu.runAction(action), sync });
  let radialRevision: string | null = null;
  const tutorial = mountTutorial(shell, send, keys);
  const entry = mountEntry(shell, send, menu.creation, () => { if (menu.dialog.open) menu.dialog.close(); });
  const dialogue = mountServices(shell, send, ask);
  // The travel map's view is where the ruleset's map camera draws; the world map comes after it, so it stacks over it.
  const expedition = mountExpedition(shell, send, () => menu.open(), (name, element) => context.viewport.anchor(name, element), () => worldMap.open());
  const worldMap = mountWorldMap(shell, send);

  // A pointer lock the world held, lost in play, is the player asking for the menu: the browser and
  // the desktop shell spend Escape on releasing the lock, so this is what Escape does in play.
  const interaction = mountInteraction(context, { onLockLostInPlay: () => { if (!menu.dialog.open && !dead && !entry.isTitle()) menu.open(); } });
  interaction.needsCursor(() => loading.open() || worldsJournal.open() || worldsTalk.open() || worldsPack.open()
    || menu.dialog.open || radial.isOpen() || tutorial.isOpen() || dialogue.window.open || dialogue.summoningOffer.open
    || expedition.isOpen() || worldMap.isOpen() || developer.isOpen());
  // While the developer's input readout is on, a world act pressed while a surface holds the cursor is told to it.
  let projectedMode = '';
  const inputClaims = mountInputClaims(send, keys, () => interaction.mode() !== 'interface' ? null
    : loading.open() ? 'loading screen' : worldsJournal.open() ? 'journal' : worldsTalk.open() ? 'talk' : worldsPack.open() ? 'pack'
    : developer.isOpen() ? 'developer tools' : menu.dialog.open ? 'menu' : radial.isOpen() ? 'radial'
    : tutorial.isOpen() ? 'tutorial' : dialogue.window.open ? 'conversation' : dialogue.summoningOffer.open ? 'summoning offer'
    : !noticeBoard.root.hidden ? 'notice board'
    : worldMap.isOpen() ? 'world map' : expedition.isOpen() ? 'travel map'
    : projectedMode === 'playing' ? 'prompt' : `${projectedMode} screen`);
  // The surfaces that take the cursor, topmost first. Escape and Back go to the topmost: from any menu
  // panel Escape closes the whole menu while Back steps out one panel. A question the product needs
  // answered (a summoning offer, a court, a quest prompt, the death and title screens) has no back, so
  // neither press acts on it or on what it was asked over; a spell choice takes its Cancel.
  const surfaces = [
    // The loading screen sits above everything and has no back: the product closes it when the work is done.
    navigation.register({ name: 'loading', root: loading.dialog, layer: 110, isOpen: loading.open, initialFocus: loading.initialFocus }),
    navigation.register({ name: 'worlds-journal', root: worldsJournal.dialog, layer: 88, isOpen: worldsJournal.open, back: worldsJournal.back }),
    navigation.register({ name: 'worlds-talk', root: worldsTalk.dialog, layer: 87, isOpen: worldsTalk.open, back: worldsTalk.back }),
    navigation.register({ name: 'worlds-pack', root: worldsPack.dialog, layer: 86, isOpen: worldsPack.open, back: worldsPack.back }),
    navigation.register({ name: 'select-list', root: selectList.dialog, layer: 105, isOpen: selectList.isOpen, back: selectList.close }),
    navigation.register({ name: 'confirm', root: confirmPrompt.dialog, layer: 100, isOpen: confirmPrompt.open, back: confirmPrompt.cancel }),
    navigation.register({ name: 'radial', root: radial.root, layer: 95, isOpen: radial.isOpen, back: radial.close }),
    // A tutorial page holds the world over play; Back reads on.
    navigation.register({ name: 'tutorial', root: tutorial.root, layer: 85, isOpen: tutorial.isOpen, back: tutorial.readOn }),
    navigation.register({ name: 'menu', root: menu.dialog, layer: 90, isOpen: () => menu.dialog.open,
      back: menu.back, panel: menu.stepPanel, page: menu.page, pageHint: menu.pageHint }),
    navigation.register({ name: 'summoning-offer', root: dialogue.summoningOffer, layer: 80, isOpen: () => dialogue.summoningOffer.open }),
    navigation.register({ name: 'legal', root: choices.legal, layer: 70, isOpen: () => !choices.legal.hidden }),
    navigation.register({ name: 'quests', root: quests, layer: 60, isOpen: () => questAnswerRequired && !dead && !questsOverTalk.open }),
    navigation.register({ name: 'quests-over-talk', root: questsOverTalk, layer: 60, isOpen: () => questsOverTalk.open }),
    // The world map holds the world, over the travel map it may be opened from; Back closes it.
    navigation.register({ name: 'world-map', root: worldMap.root, layer: 56, isOpen: worldMap.isOpen, back: worldMap.back,
      page: worldMap.page, pageHint: worldMap.pageHint, initialFocus: worldMap.initialFocus }),
    // A waiting encounter's panel holds the cursor over the travel map until it is entered; Back opens the menu.
    navigation.register({ name: 'expedition-encounter', root: expedition.encounter.root, layer: 55.5, isOpen: expedition.encounter.isOpen,
      back: expedition.back, initialFocus: expedition.encounter.initialFocus }),
    // The travel map holds the world; a quest's question or the menu comes up over it, Back leaves it when it can.
    navigation.register({ name: 'expedition', root: expedition.root, layer: 55, isOpen: expedition.isOpen, back: expedition.back,
      page: expedition.page, pageHint: expedition.pageHint, initialFocus: expedition.initialFocus }),
    navigation.register({ name: 'dialogue', root: dialogue.window, layer: 50, isOpen: () => dialogue.window.open,
      back: dialogue.back, panel: dialogue.panel, initialFocus: dialogue.initialFocus }),
    ...choices.cancellable.map(service => navigation.register({ name: service.getAttribute('aria-label')!, root: service, layer: 45,
      isOpen: () => !service.hidden, back: () => service.querySelector<HTMLButtonElement>('[data-escape]:not(:disabled)')?.click() })),
    navigation.register({ name: 'notice-board', root: noticeBoard.root, layer: 42, isOpen: () => !noticeBoard.root.hidden, back: noticeBoard.close,
      initialFocus: noticeBoard.initialFocus }),
    navigation.register({ name: 'dungeon-text', root: dungeonText.root, layer: 40, isOpen: () => !dungeonText.root.hidden, back: dungeonText.close,
      initialFocus: dungeonText.initialFocus }),
    navigation.register({ name: 'death', root: death.root, layer: 20, isOpen: () => !death.root.hidden,
      initialFocus: () => death.root.querySelector<HTMLElement>('.dagger-death-actions button:not(:disabled)') }),
    navigation.register({ name: 'title', root: entry.root, layer: 10, isOpen: () => !entry.root.hidden, panel: entry.stepPanel }),
  ];

  // The published art arrives inside a snapshot: bytes the session read from admitted content, keyed
  // by the pack's media identity. The DOM holds the last block it saw and asks the product for the
  // revision it is missing, which is what a reload needs and what a republished artifact produces.
  let optionsRead = false;
  let artRevision = heldRevision();
  let artCooldown = 0;
  let requestedArtRevision = '';
  let demandedCooldown = 0;
  let requestedDemandedRevision = '';
  const redrawArt = (): void => {
    // The kit becomes the skin's custom properties once per art block; every primitive draws from them.
    applySkin();
    choices.refreshArt();
    death.refreshArt();
    entry.refreshArt();
    menu.refreshArt();
    worldsPack.refresh();
    worldMap.refreshArt();
  };

  const unsubscribe = context.projection?.subscribe((projection) => {
    if (projection?.contract !== 'dagger.ui.snapshot.v1' || !isHud(projection.value)) return;
    const value = projection.value;
    const wasLoading = loading.open();
    loading.update(value.loading ?? null);
    worldsJournal.update(value.worldsJournal ?? null);
    worldsTalk.update(value.worldsTalk ?? null, value.activation?.dialogue ?? null);
    const packItems = [...(value.inventory?.items ?? []), ...(value.loot?.items ?? [])];
    // Embedded Pack (including two-pane Wagon inside Inventory) stays inside the menu unless corpse/ground loot is open.
    const embedPackInMenu = menu.isInventoryOpen() && value.loot == null;
    worldsPack.update(value.worldsPack ?? null, packItems, dead || embedPackInMenu, value.worldsPackKeys ?? null);
    // A session declares its options as it is made: they are read with its first snapshot, and again after a load.
    if (!loading.open() && (wasLoading || !optionsRead)) { optionsRead = true; options.refresh(); }
    if (wasLoading && !loading.open()) {
      artCooldown = 0;
      demandedCooldown = 0;
    }
    adoptScreens(value.screens);
    const adopted = value.uiArt ? adopt(value.uiArt) : '';
    if (adopted.length > 0 && adopted !== artRevision) {
      artRevision = adopted;
      redrawArt();
    }
    // The Host drops input updates while a loading screen runs (WorldRpgProduct.Update), so do not
    // spend an art-request cooldown while loading is up; once loading clears, ask immediately if the
    // new session's art has not arrived yet.
    if (!loading.open() && value.uiArtRevision && value.uiArtRevision !== artRevision) {
      if (requestedArtRevision !== value.uiArtRevision) {
        requestedArtRevision = value.uiArtRevision;
        artCooldown = 0;
      }
      // Ask again on a slow retry rather than once, because the answer travels the same transport
      // this request does: one snapshot that carried art would have cleared the cooldown instead.
      if (artCooldown === 0) {
        artCooldown = ART_REQUEST_INTERVAL;
        send({ action: 'art-request', revision: value.uiArtRevision });
      } else {
        artCooldown--;
      }
    } else {
      artCooldown = 0;
      requestedArtRevision = '';
    }

    // The demanded block is adopted on top of the held art, so it only counts once that art is current.
    if (value.uiArtDemanded && artRevision === value.uiArtRevision) {
      const before = heldDemandedRevision();
      if (adoptDemanded(value.uiArtDemanded) !== before) menu.refreshArt();
    }
    if (!loading.open() && value.uiArtDemandedRevision && artRevision === value.uiArtRevision && value.uiArtDemandedRevision !== heldDemandedRevision()) {
      if (requestedDemandedRevision !== value.uiArtDemandedRevision) {
        requestedDemandedRevision = value.uiArtDemandedRevision;
        demandedCooldown = 0;
      }
      if (demandedCooldown === 0) {
        demandedCooldown = ART_REQUEST_INTERVAL;
        send({ action: 'art-request', revision: value.uiArtDemandedRevision });
      } else {
        demandedCooldown--;
      }
    } else {
      demandedCooldown = 0;
      requestedDemandedRevision = '';
    }

    // Death outranks every other mode, so the screen the mode owns replaces the HUD rather than
    // joining it; its semantic choices and effects arrive in the same projection as the image.
    dead = value.mode === 'dead';
    projectedMode = value.mode ?? '';
    inputClaims.update(value);
    if (isSaveSlots(value.saveSlots)) saveSlots = value.saveSlots;
    const spellbook = isSpellbookProjection(value.spells) ? value.spells : null;
    choices.update(value);
    dungeonText.update(value);
    noticeBoard.update(value);
    const questMessages = value.quests ? [value.quests.offer, ...value.quests.deliveries,
      ...[...value.quests.journal.active, ...value.quests.journal.finished].flatMap(group => group.entries), value.quests.pending] : [];
    menu.update(value, dead, spellbook, [
      ...(value.activation?.dialogue?.diagnostics ?? []),
      ...questMessages.flatMap(message => message?.diagnostics ?? []),
      ...(value.spells?.summoning?.diagnostics ?? []),
    ]);
    death.update(dead, value.death, saveSlots);
    entry.update(value);
    hud.update(value);
    radial.update(value);
    tutorial.update(value);
    // The radial's key or the pad's Y reach the product in play, which asks for the radial as it asks for a panel.
    const request = value.panelRequest ?? null;
    if (request?.panel === 'radial' && request.revision !== radialRevision) {
      radialRevision = request.revision;
      if (!dead && !entry.isTitle() && !menu.dialog.open) radial.open();
    }
    useGlints(isGlints(value.inventory?.glints) ? value.inventory.glints : null);
    dialogue.update(value, dead || worldsTalk.open(), spellbook);
    expedition.update(!dead && isExpeditionProjection(value.expedition) ? value.expedition : null);
    worldMap.update(!dead && isWorldMapProjection(value.worldMap) ? value.worldMap : null);
    // While Worlds Talk is open, pending quest offers are answered directly through Worlds Talk topics.
    const questProjection = worldsTalk.open() && value.quests ? { ...value.quests, offer: null } : value.quests;
    questAnswerRequired = Boolean(questProjection?.offer || questProjection?.pending
      || questProjection?.deliveries.some(message => message.delivery === 'popup' || message.delivery === 'letter'));
    const overTalk = questAnswerRequired && !dead && dialogue.window.open;
    renderQuestMessages(overTalk ? questsOverTalk : quests, questProjection, send);
    renderQuestMessages(overTalk ? quests : questsOverTalk, undefined, send);
    if (overTalk && !questsOverTalk.open) questsOverTalk.showModal();
    else if (!overTalk && questsOverTalk.open) questsOverTalk.close();

    // The Engine owns pointer lock; the product tells it whether any current surface needs a cursor.
    interaction.setProjectionNeedsCursor(value.mode === 'title' || value.mode === 'dead' || value.mode === 'paused' || value.mode === 'modal'
      || hud.cinematicPlaying() || questAnswerRequired
      || Boolean(value.dungeonText || value.noticeBoard || value.legal || value.createItem || value.identify || value.teleport || value.dispel));
    // A question outlives nothing it was asked over: death, or the menu or dialogue closing, answers no.
    if (dead) confirmPrompt.cancel(); else confirmPrompt.dropIfOwnerClosed();
    // Play resumes where loading ends: the world takes focus (and the pointer) back without a click.
    sync(wasLoading && !loading.open());
  }) ?? (() => {});

  return { dispose: () => {
    selectList.dispose();
    rangeInput.dispose();
    tooltips.dispose();
    options.dispose();
    for (const unregister of surfaces) unregister();
    navigation.dispose();
    interaction.dispose();
    unsubscribe();
    hud.dispose();
    worldsJournal.dispose();
    worldsTalk.dispose();
    worldsPack.dispose();
    expedition.dispose();
    worldMap.dispose();
    menu.dispose();
    radial.dispose();
    tutorial.dispose();
    developer.dispose();
    inputClaims.dispose();
    document.removeEventListener('keydown', onKeyDown, true);
    document.removeEventListener('keyup', onKeyUp, true);
    disposeShell();
  } };
}
