import assert from 'node:assert/strict';
import { after, test } from 'node:test';
import { mkdtemp, readFile, readdir, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import ts from 'typescript';
import { JSDOM } from 'jsdom';

// Execute the real UI modules in a DOM. The unrelated Engine debug panel is the
// only replaced module; no HUD rendering or action logic is duplicated here.
const output = await mkdtemp(join(tmpdir(), 'dagger-ui-tests-'));
await writeFile(join(output, 'package.json'), '{"type":"module"}');
for (const file of await readdir(new URL('../../src/ui/', import.meta.url))) {
  if (!file.endsWith('.ts') || file.endsWith('.d.ts')) continue;
  const source = await readFile(new URL(`../../src/ui/${file}`, import.meta.url), 'utf8');
  const compiled = ts.transpileModule(source, {
    compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ES2022 },
  }).outputText.replaceAll("'@rusty-engine/live-debug'", "'./debug-stub.js'")
    .replaceAll("'@rusty-engine/video-options'", "'./video-stub.js'");
  await writeFile(join(output, file.replace(/\.ts$/, '.js')), compiled);
}
// The Engine's live-debug package stands in as a scripted host: a transport whose catalog answers only when a test
// says live-debug is on, recording every command, and a developer shell that records its options and open state.
await writeFile(join(output, 'debug-stub.js'), `
export const developer = { liveDebug: false, commands: [], answers: {}, shells: [], catalog: [] };
export function createLiveDebugHttpTransport() {
  return {
    // As the Engine's HTTP transport answers: a host without live-debug resolves an unavailable catalog.
    async catalog() { return developer.liveDebug ? { available: true, commands: developer.catalog } : { available: false, commands: [] }; },
    async execute(command) {
      developer.commands.push(command);
      const answer = Object.entries(developer.answers).find(([prefix]) => command.startsWith(prefix));
      return { succeeded: true, message: answer ? answer[1] : 'ok' };
    },
  };
}
export function mountDeveloperShell(host, options) {
  const shell = { options, isOpen: false, opens: 0,
    async open() { shell.isOpen = true; shell.opens++; },
    close() { if (!shell.isOpen) return; shell.isOpen = false; options.onClose?.(); },
    async toggle() { if (shell.isOpen) shell.close(); else await shell.open(); },
    dispose() { shell.close(); } };
  developer.shells.push(shell);
  return shell;
}
`);
// The Engine's video options panel stands in as a recorder of where it mounts, what it hides, and its refreshes.
await writeFile(join(output, 'video-stub.js'), `
export const video = { mounts: [] };
export async function mountVideoOptions(host, options) {
  const panel = { host, options, refreshes: 0, disposed: false,
    async refresh() { panel.refreshes++; }, setProductOptions() {}, dispose() { panel.disposed = true; } };
  video.mounts.push(panel);
  return panel;
}
`);
const { mountProductUi } = await import(pathToFileURL(join(output, 'main.js')));
const art = await import(pathToFileURL(join(output, 'art.js')));
const skin = await import(pathToFileURL(join(output, 'skin.js')));
const { reflow } = await import(pathToFileURL(join(output, 'reflow.js')));
const uiScale = await import(pathToFileURL(join(output, 'scale.js')));
const { developer } = await import(pathToFileURL(join(output, 'debug-stub.js')));
const { video } = await import(pathToFileURL(join(output, 'video-stub.js')));
const developerTools = await import(pathToFileURL(join(output, 'developer.js')));

/** A PNG data URL whose header states `width` x `height`: enough for the skin, which reads only the header. */
function pngHeader(width, height) {
  const bytes = Buffer.alloc(33);
  Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]).copy(bytes, 0);
  bytes.writeUInt32BE(13, 8); bytes.write('IHDR', 12, 'latin1');
  bytes.writeUInt32BE(width, 16); bytes.writeUInt32BE(height, 20);
  return `data:image/png;base64,${bytes.toString('base64')}`;
}
after(() => rm(output, { recursive: true, force: true }));

/** A person who offers only talk, as the ruleset publishes one: the conversation opens straight on Talk. */
const TALK = Object.freeze({ services: [{ id: 'talk', label: 'Talk' }], opensOn: 'talk' });
/** A person who offers talk and the given services: contact opens on the chooser. */
const offering = (...services) => ({ services: [{ id: 'talk', label: 'Talk' }, ...services.map(([id, label]) => ({ id, label }))], opensOn: 'services' });

function fixture() {
  const dom = new JSDOM('<!doctype html><div id="root"></div>', { url: 'http://localhost/' });
  for (const key of ['window', 'document', 'Element', 'HTMLElement', 'HTMLDialogElement', 'HTMLSelectElement', 'HTMLInputElement', 'Event', 'KeyboardEvent', 'MouseEvent', 'Option', 'MutationObserver']) {
    globalThis[key] = dom.window[key];
  }
  // JSDOM lays nothing out, so art sized to its box has no box to observe.
  globalThis.ResizeObserver = class { observe() {} disconnect() {} };
  dom.window.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  dom.window.HTMLDialogElement.prototype.close = function () { this.open = false; };
  // The desktop window cancels these at once, so game UI never asks through them.
  for (const name of ['alert', 'confirm', 'prompt']) dom.window[name] = () => { throw new Error(`window.${name} is not game UI`); };
  const root = document.getElementById('root');
  const actions = [];const modes=[];const focuses=[];const scales=[];const anchors=new Map();
  let uiScale = 1;
  let receive;
  let observe = null;
  const mounted = mountProductUi(root, {
    // A controller with no device: the test speaks the Engine's interface observations directly.
    input: { subscribe(observer) { observe = observer; return () => { observe = null; }; } },
    ui: { setInteractionMode(mode) {modes.push(mode);}, interactionMode: () => modes.at(-1), focusGameplay() {focuses.push(modes.at(-1));},
      scale: () => uiScale, setScale(value) { uiScale = value; scales.push(value); } },
    projection: { subscribe(callback) { receive = callback; return () => {}; } },
    intents: { claim(_intent, value) { actions.push(value.data); } },
    viewport: { anchor(name, element) { anchors.set(name, element); return () => { if (anchors.get(name) === element) anchors.delete(name); }; } },
  });
  // Answer the drawn confirmation, which must be the one open question.
  const answer = (accept) => {
    const dialog = root.querySelector('.dagger-confirm');
    assert.equal(dialog?.open, true, 'A drawn confirmation is open.');
    dialog.querySelector(accept ? '.dagger-confirm-accept' : '.dagger-confirm-cancel').click();
    assert.equal(dialog.open, false);
  };
  // Open one of a person's services from the chooser, as a click on it does, and check it is the page shown.
  const openService = (id) => {
    const back = root.querySelector('.dagger-dialogue-back');
    if (!back.hidden) back.click();
    root.querySelector(`.dagger-dialogue-service-list [data-service="${id}"]`).click();
    assert.equal(root.querySelector(`.dagger-dialogue-page[data-page="${id}"]`).hidden, false, `The ${id} page is shown.`);
  };
  return {
    root, actions, modes, focuses, scales, anchors, answer, openService,
    pad(button) {
      observe?.({ context: 'interface', fact: { kind: 'controller-button', button, edge: 'pressed' } });
      observe?.({ context: 'interface', fact: { kind: 'controller-button', button, edge: 'released' } });
    },
    stick(axis, value) { observe?.({ context: 'interface', fact: { kind: 'controller-axis', axis, value } }); },
    /** Escape: in play it opens the game menu, and from the menu it closes it. */
    pressEscape() { document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', key: 'Escape', bubbles: true, cancelable: true })); },
    publish(value = {}) {
      receive({ contract: 'dagger.ui.snapshot.v1', value: {
        resources: [], lastOutcome: '', messages: [], mode: 'playing',
        composition: { bundle: 'test', ruleset: 'test', contentPacks: [], tuning: 'test' },
        ...value,
      } });
    },
    receive(value) { receive({ contract: 'dagger.ui.snapshot.v1', value }); },
    /** A snapshot in play carrying the host's loading screen: a state shows it, null clears it. */
    loading(state) { this.publish({ mode: 'playing', loading: state }); },
    dispose() { mounted.dispose(); dom.window.close(); },
  };
}

test('death projection renders semantic choices, selected save slots, and suppresses the menu', () => {
  const f = fixture();
  try {
    const death = (selected = null) => ({
      active: true, screen: 'screen.death', revision: '4', message: 'You have died.', controlsSuppressed: true,
      cameraEffect: 'fall', fadeEffect: 'to-black', audioCue: 'player-death', fade: 1, selected,
      choices: [
        { action: 'death-new-game', id: 'new-game', label: 'New game', available: selected === null },
        { action: 'death-load-game', id: 'load-game', label: 'Load game', available: selected === null },
        { action: 'death-quit', id: 'quit-to-title', label: 'Quit to title', available: selected === null },
      ],
    });
    f.publish({ mode: 'dead', death: death(), saveSlots: {
      entries: [{ key: 'slot-1', label: 'Before the dungeon', savedAtUtc: '2026-09-23T00:00:00Z', ruleset: 'test' }], diagnostic: null,
    } });
    const root = f.root.querySelector('.dagger-death');
    assert.equal(root.hidden, false);
    assert.equal(f.root.querySelector('.dagger-radial').open, false);
    // The ruleset's message is the screen's one heading; it is not repeated beneath itself.
    assert.equal(f.root.querySelector('#dagger-death-title').textContent, 'You have died.');
    assert.equal([...root.querySelectorAll('*')].filter(node => node.children.length === 0 && node.textContent === 'You have died.').length, 1);
    // The saved games are listed as the menu lists them; Load waits until one is chosen.
    const slots = [...f.root.querySelectorAll('.dagger-death-load-slots [data-save-slot]')];
    assert.deepEqual(slots.map(slot => slot.dataset.saveSlot), ['slot-1']);
    assert.match(slots[0].textContent, /Before the dungeon/);
    assert.equal(f.root.querySelector('.dagger-death-load-button').disabled, true);
    slots[0].click();
    assert.equal(f.root.querySelector('.dagger-death-load-slots [data-save-slot="slot-1"]').getAttribute('aria-pressed'), 'true');
    f.root.querySelector('.dagger-death-load-button').click();
    assert.deepEqual(f.actions.at(-1), { action: 'death-load-game', key: 'slot-1' });

    f.publish({ mode: 'dead', death: death('load-game') });
    assert.equal(f.root.querySelector('.dagger-death-new').disabled, true);
    assert.equal(f.root.querySelector('.dagger-death-quit').disabled, true);
    f.publish({ mode: 'playing', death: { ...death(), active: false, controlsSuppressed: false, cameraEffect: 'none', fadeEffect: 'none', audioCue: 'none' } });
    assert.equal(root.hidden, true);
  } finally { f.dispose(); }
});

test('death fades the world to black at the projection\'s pace, then shows its screen; Escape opens no menu meanwhile and New game leaves it', () => {
  const f = fixture();
  try {
    const death = fade => ({
      active: true, screen: 'screen.death', revision: '1', message: 'You have died.', controlsSuppressed: true,
      cameraEffect: 'fall', fadeEffect: 'to-black', audioCue: 'player-death', fade, selected: null,
      choices: [{ action: 'death-new-game', id: 'new-game', label: 'New game', available: fade >= 1 }],
    });
    const layer = f.root.querySelector('.dagger-death-fade');
    const root = f.root.querySelector('.dagger-death');
    const menu = f.root.querySelector('.dagger-menu');
    f.publish({ mode: 'playing' });
    f.publish({ mode: 'dead', death: death(0) });
    assert.equal(layer.hidden, false, 'The fade starts over the world as death begins.');
    assert.equal(Number(layer.style.opacity), 0);
    assert.equal(root.hidden, true, 'The death screen waits for the fade.');
    f.pressEscape();
    assert.equal(menu.open, false, 'Escape opens no game menu over a death.');
    f.publish({ mode: 'dead', death: death(.5) });
    assert.equal(Number(layer.style.opacity), .5);
    assert.equal(root.hidden, true);
    f.publish({ mode: 'dead', death: death(1) });
    assert.equal(layer.hidden, true);
    assert.equal(root.hidden, false, 'Once black, the death screen shows.');
    assert.equal(document.activeElement, f.root.querySelector('.dagger-death-new'));
    f.pressEscape();
    assert.equal(menu.open, false);
    f.root.querySelector('.dagger-death-new').click();
    assert.deepEqual(f.actions.at(-1), { action: 'death-new-game' });
    // The new game's session publishes play with no death: neither the fade nor the screen stays, and Escape opens the menu again.
    f.publish({ mode: 'playing', death: { ...death(0), active: false, controlsSuppressed: false, cameraEffect: 'none', fadeEffect: 'none', audioCue: 'none', choices: [] } });
    assert.equal(layer.hidden, true);
    assert.equal(root.hidden, true);
    f.pressEscape();
    assert.equal(menu.open, true);
  } finally { f.dispose(); }
});

test('the conversation tone offers the tones the ruleset publishes and sends the one chosen', () => {
  const f = fixture();
  try {
    const dialogue = { ...TALK, revision: 'dialogue-9', targetLabel: 'A merchant', greeting: 'Well met.', tone: 'normal',
      tones: [{ id: 'polite', label: 'Polite' }, { id: 'normal', label: 'Normal' }, { id: 'blunt', label: 'Blunt' }],
      question: null, reply: null, topics: [], diagnostics: [] };
    f.publish({ mode: 'modal', activation: { message: '', applied: true, dialogue } });
    const tone = f.root.querySelector('.dagger-dialogue-tone');
    assert.deepEqual([...tone.options].map(option => [option.value, option.textContent]), [['polite', 'Polite'], ['normal', 'Normal'], ['blunt', 'Blunt']]);
    assert.equal(tone.value, 'normal');
    tone.value = 'blunt'; tone.dispatchEvent(new window.Event('change', { bubbles: true }));
    assert.deepEqual(f.actions.at(-1), { action: 'dialogue-tone', revision: 'dialogue-9', tone: 'blunt' });
  } finally { f.dispose(); }
});

test('death closes retained dialogue and exposes a real fade consumer', () => {
  const f = fixture();
  try {
    const dialogue = {
      ...TALK, revision: 'dialogue-4', targetLabel: 'A guard', greeting: 'Halt.', tone: 'normal',
      question: 'Who goes there?', reply: null, topics: [{ id: 'name', label: 'Ask name' }], diagnostics: [],
    };
    f.publish({ mode: 'playing', activation: { message: '', applied: true, dialogue } });
    const dialogueWindow = f.root.querySelector('.dagger-dialogue');
    assert.equal(dialogueWindow.open, true);
    const actionsBeforeDeath = f.actions.length;

    f.publish({ mode: 'dead', activation: { message: '', applied: true, dialogue }, death: {
      active: true, screen: 'screen.death', revision: '5', message: 'You have died.', controlsSuppressed: true,
      cameraEffect: 'fall', fadeEffect: 'to-black', audioCue: 'player-death', fade: 1, selected: null,
      choices: [{ action: 'death-new-game', id: 'new-game', label: 'New game', available: true }],
    } });

    assert.equal(dialogueWindow.open, false);
    assert.equal(f.root.querySelector('.dagger-death-fade').getAttribute('aria-hidden'), 'true');
    assert.equal(f.root.querySelector('.dagger-death').dataset.fadeEffect, 'to-black');
    f.root.querySelector('.dagger-dialogue-close').click();
    assert.equal(f.actions.length, actionsBeforeDeath, 'A retained dialogue close cannot cross the death gate.');
  } finally { f.dispose(); }
});

test('loot offers only its panel Exit, which closes the projected container', () => {
  const f = fixture();
  try {
    assert.equal(f.root.querySelector('.dagger-focus-close'), null, 'no unstyled duplicate close control is drawn over the HUD');
    const loot = (container) => ({ container, revision: 'r1', title: 'Corpse', empty: false, message: '', items: [] });
    f.publish({ mode: 'modal', loot: loot('first') });
    f.publish({ mode: 'modal', loot: loot('second') });
    const exit = f.root.querySelector('[data-action="loot-exit"]');
    assert.equal(exit.hidden, false);
    const before = f.actions.length;
    exit.click();
    assert.deepEqual(f.actions.slice(before).filter(action => action.action === 'loot-close'), [{ action: 'loot-close', container: 'second' }]);
  } finally { f.dispose(); }
});

test('loot from play closes back to play, and a container whose name repeats after a load opens again', () => {
  const f = fixture();
  try {
    const loot = container => ({ container, revision: 'r1', title: 'Dropped items — loot', empty: false, message: '', items: [] });
    const dialog = f.root.querySelector('.dagger-menu');
    f.publish({ mode: 'modal', loot: loot('ground:1:1') });
    assert.equal(dialog.open, true);
    assert.equal(f.root.querySelector('.dagger-loot-root').hidden, false);
    // Taking the last item ends the container: the player returns to play, not to the game menu.
    f.publish({ mode: 'playing', loot: null });
    assert.equal(dialog.open, false);
    // A loaded game counts its openings afresh, so the first opening repeats the name shown before the load.
    f.publish({ mode: 'modal', loot: loot('ground:1:1') });
    assert.equal(dialog.open, true, 'The repeated container opens its panel.');
    // Back from loot opened in play returns to play.
    f.pad('button-1');
    assert.equal(dialog.open, false);
  } finally { f.dispose(); }
});

test('quest message text keeps its line breaks but not the spaces classic text used to centre a line', async () => {
  const css = await readFile(new URL('../../src/ui/styles.css', import.meta.url), 'utf8');
  const rule = /\.dagger-quest-message p \{([^}]*)\}/.exec(css)?.[1];
  assert.ok(rule, 'the quest message paragraph rule was not found');
  assert.match(rule, /white-space:\s*pre-line/);
});

test('the title screen clips rather than scrolls, so focus inside it never moves the painting', async () => {
  const css = await readFile(new URL('../../src/ui/styles.css', import.meta.url), 'utf8');
  const rule = /\.dagger-entry \{\s*(overflow[^}]*)\}/.exec(css)?.[1];
  assert.ok(rule, 'the entry screen overflow rule was not found');
  assert.match(rule, /overflow:\s*clip/);
});

test('the death screen stacks above quest messages and the legal screen', async () => {
  const css = await readFile(new URL('../../src/ui/styles.css', import.meta.url), 'utf8');
  const layer = selector => Number(new RegExp(`${selector.replace(/[.()[\]:]/g, '\\$&')} \\{[^}]*z-index:\\s*(\\d+)`).exec(css)?.[1]);
  const death = layer('.dagger-death');
  assert.ok(death > layer('.dagger-quests:not(:empty)'), 'quest messages cover the death screen');
  assert.ok(death > layer('.dagger-legal:not([hidden])'), 'the legal screen covers the death screen');
});

test('the message feed keeps its newest line in view and reads a message taller than itself through from its first line', () => {
  const f = fixture();
  const frames = [];
  globalThis.requestAnimationFrame = callback => { frames.push(callback); return frames.length; };
  globalThis.cancelAnimationFrame = () => {};
  try {
    const feed = f.root.querySelector('.dagger-outcome');
    // JSDOM lays nothing out, so the feed's box and its lines' places are stated here.
    const box = (element, values) => { for (const [key, value] of Object.entries(values)) Object.defineProperty(element, key, { configurable: true, value }); };
    box(feed, { clientHeight: 120, scrollHeight: 150 });
    f.publish({ messages: ['Door unlocked.', 'Your skill improved.'] });
    assert.deepEqual([...feed.children].map(line => line.textContent), ['Door unlocked.', 'Your skill improved.']);
    assert.equal(feed.scrollTop, 150, 'A newest line that fits shows at once, older lines sliding off the top.');
    assert.equal(frames.length, 0);
    // A long message: the feed starts at its first line, holds there, then scrolls to its last line.
    box(feed, { clientHeight: 120, scrollHeight: 420 });
    const original = HTMLElement.prototype;
    Object.defineProperty(original, 'offsetHeight', { configurable: true, get() { return this.textContent.length > 100 ? 360 : 24; } });
    Object.defineProperty(original, 'offsetTop', { configurable: true, get() { return this.textContent.length > 100 ? 60 : 0; } });
    f.publish({ messages: ['Short.', 'A long message. '.repeat(10)] });
    assert.equal(feed.scrollTop, 60, 'It starts at the long message\'s first line.');
    const start = performance.now();
    frames.at(-1)(start + 600);
    assert.equal(feed.scrollTop, 60, 'It holds there a moment before it moves.');
    frames.at(-1)(start + 100000);
    assert.equal(feed.scrollTop, 300, 'It ends with the message\'s last line in view.');
    delete original.offsetHeight; delete original.offsetTop;
  } finally {
    f.dispose();
    delete globalThis.requestAnimationFrame; delete globalThis.cancelAnimationFrame;
  }
});

test('status rows preserve owner-published order and disappear when removed', () => {
  const f = fixture();
  try {
    f.publish({ slots: [
      { owner: 'quest', id: 'later', label: 'Quest', detail: 'Return', order: 99 },
      { owner: 'effect', id: 'early', label: 'Effect', detail: 'Shield', order: 1 },
      { owner: 'quest', id: 'next', label: 'Quest', detail: 'Speak', order: 0 },
    ] });
    assert.deepEqual([...f.root.querySelector('.dagger-status').children].map(x => x.textContent),
      ['Quest: Return', 'Effect: Shield', 'Quest: Speak']);
    f.publish({ slots: [] });
    assert.equal(f.root.querySelector('.dagger-status').children.length, 0);
  } finally { f.dispose(); }
});

test('transport projection exposes land selection and admitted ship boarding', () => {
  const f = fixture();
  try {
    f.publish({ transport: {
      mode: 'foot', onShip: false, canRun: true, summary: 'Overland journeys take the ordinary time on foot. You can run.', travelModifier: 256, oceanMinutesPerMapPixel: 255,
      options: [
        { id: 'foot', mode: 'foot', available: true, selected: true, label: 'Foot', message: 'Walk.', travelModifier: 256 },
        { id: 'horse', mode: 'horse', available: true, selected: false, label: 'Horse', message: 'Ride.', travelModifier: 128 },
        { id: 'cart', mode: 'cart', available: false, selected: false, label: 'Cart', message: 'No cart.', travelModifier: 192 },
        { id: 'ship', mode: 'ship', available: true, selected: false, label: 'Ship', message: 'Board.', travelModifier: 256 },
      ],
      wagon: { exists: false, accessible: false, id: null, usedKilograms: 0, capacityKilograms: 750, storeRevision: null, message: 'Unavailable.', items: [], refusedDefinitions: [] },
    } });
    f.root.querySelector('[data-action="transport"]').click();
    const horse = f.root.querySelector('[data-transport-mode="horse"]');
    horse.click();
    assert.deepEqual(f.actions.at(-1), { action: 'transport-select', mode: 'horse' });
    assert.equal(f.root.querySelector('[data-transport-mode="foot"]').getAttribute('aria-pressed'), 'true', 'The way you travel now is marked.');
    assert.equal(f.root.querySelector('[data-transport-mode="cart"]').disabled, true);
    const ship = f.root.querySelector('[data-transport-mode="ship"]');
    assert.equal(ship.disabled, false);
    ship.click();
    assert.equal(f.actions.at(-1)?.action, 'transport-board-ship');
  } finally { f.dispose(); }
});

test('rest panel sends semantic durations bounded by the ruleset and shows the elapsed outcome', () => {
  const f = fixture();
  try {
    const rest = { hasResult: false, revision: '0', mode: null, requestedSeconds: 0, elapsedSeconds: 0, recoveryHours: 0, healthRecovered: 0,
      fatigueRecovered: 0, spellPointsRecovered: 0, interruption: 'None', message: null, maximumRestHours: 99, maximumLoiterHours: 3 };
    f.publish({ rest });
    f.root.querySelector('[data-action="rest"]:not([data-rest-mode])').click();
    const panel = f.root.querySelector('.dagger-rest-root');
    assert.equal(panel.hidden, false);
    assert.equal(document.activeElement, panel.querySelector('[data-rest-mode="timed"]'), 'Rest opens on its first action, not on Back.');
    const hours = panel.querySelector('.dagger-rest-hours');
    assert.equal(hours.max, '99');
    hours.value = '2'; hours.dispatchEvent(new window.Event('change', { bubbles: true }));
    panel.querySelector('[data-rest-mode="timed"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'rest', mode: 'timed', hours: 2 });
    // Loiter has its own stepper, bounded by the ruleset's maximum: 12 hours is brought back to 3.
    const loiter = panel.querySelector('.dagger-loiter-hours');
    assert.equal(loiter.max, '3');
    loiter.value = '12'; loiter.dispatchEvent(new window.Event('change', { bubbles: true }));
    assert.equal(loiter.value, '3');
    assert.equal(panel.querySelector('[data-rest-amount="loiter"] [data-stepper="up"]').disabled, true, 'The stepper stops at the bound.');
    panel.querySelector('[data-rest-mode="loiter"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'rest', mode: 'loiter', hours: 3 });
    // A later projection keeps the player's choice while it still fits.
    f.publish({ rest: { ...rest, revision: '0b' } });
    assert.equal(hours.value, '2');
    panel.querySelector('[data-rest-mode="until-healed"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'rest', mode: 'until-healed' });
    f.publish({ rest: { ...rest, hasResult: true, revision: '1', mode: 'Timed', requestedSeconds: 7200,
      elapsedSeconds: 3600, recoveryHours: 1, healthRecovered: 3, fatigueRecovered: 8, spellPointsRecovered: 2, interruption: 'Encounter',
      message: 'Your rest was interrupted by an encounter.' } });
    assert.equal(panel.querySelector('.dagger-rest-status').textContent,
      'Your rest was interrupted by an encounter.');
  } finally { f.dispose(); }
});

test('the wagon, while the cart is near, is a tab of the inventory that stores and takes against the pack\'s revision', () => {
  const f = fixture();
  try {
    f.publish({
      inventory: { gridCapacity: 80,
        revision: '21:2:0', message: 'Inventory ready.', equipmentChange: null,
        items: [{ key: 'stack:pack.gold', definition: 'gold-piece', label: 'Gold piece', quantity: '4', stackable: true, weight: 0, value: 1, details: 'Coins', icon: null, condition: null, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [] }],
        slots: [],
      },
      transport: {
        mode: 'cart', onShip: false, canRun: true, summary: 'Overland journeys take the ordinary time on foot. You can run.', travelModifier: 192, oceanMinutesPerMapPixel: 255,
        options: [{ id: 'cart', mode: 'cart', available: true, selected: true, label: 'Cart', message: 'Cart.', travelModifier: 192 }],
        wagon: {
          exists: true, accessible: true, id: 7, usedKilograms: 0.03, capacityKilograms: 750, storeRevision: '8', message: 'Available.',
          items: [{ key: 'stack:daggerfall.wagon.7.gold', definition: 'gold-piece', label: 'Gold piece', quantity: '2' }],
          refusedDefinitions: [],
        },
      },
    });
    f.root.querySelector('[data-action="inventory"]').click();
    f.root.querySelector('[data-inventory-tab="wagon"]').click();
    const wagon = f.root.querySelector('.dagger-inventory-wagon');
    assert.equal(wagon.hidden, false);
    // The wagon's tab keeps no room for an icon it lacks, and a row of more than five tabs drops the icons to fit.
    assert.equal(f.root.querySelector('[data-inventory-tab="wagon"]').dataset.icon, undefined);
    const tabs = f.root.querySelector('.dagger-inventory-tabs');
    assert.equal(tabs.classList.contains('is-crowded'), tabs.querySelectorAll('[role="tab"]').length > 5);
    // A row that takes an amount sets it beneath the name, so a narrow pane keeps the name readable.
    assert.ok(wagon.querySelector('[data-transfer-side="pack"] .dagger-transfer-row.has-amount'));
    assert.match(wagon.querySelector('[data-transfer-side="source"]').textContent, /Wagon · 0\.03 \/ 750 kg/);
    wagon.querySelector('[data-transfer-side="pack"] [data-transfer-key="stack:pack.gold"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'wagon-put', revision: '21:2:0', item: 'stack:pack.gold', amount: 4 });
    wagon.querySelector('[data-transfer-side="source"] [data-transfer-key="stack:daggerfall.wagon.7.gold"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'wagon-take', revision: '21:2:0', item: 'stack:daggerfall.wagon.7.gold', amount: 2 });
    // The travel screen names the wagon's load and sends you to the inventory for its contents.
    f.root.querySelector('[data-action="back"]').click();
    f.root.querySelector('[data-action="transport"]').click();
    assert.match(f.root.querySelector('.dagger-transport-wagon').textContent, /store and take in your inventory/);
  } finally { f.dispose(); }
});

test('an item tooltip states each fact once: information text gives way to the row\'s fields and its notes', () => {
  const f = fixture();
  try {
    f.publish({ inventory: { gridCapacity: 80,
      revision: '1', message: '', equipmentChange: null, slots: [],
      items: [{ key: 'unique:8', definition: 'book', label: 'The Real Barenziah', quantity: '1', weight: 1, weightKilograms: 0.25, value: 50,
        details: 'The Real Barenziah by Anonymous\nWorth: 50 gold\nWeight: 0.25 kilograms', detailsStateFacts: true, notes: ['By Anonymous'], icon: null,
        condition: { current: 75, maximum: 75, percentage: 100, broken: false }, identified: true,
        gridSlot: 0, equippedSlots: [], compatibleSlots: [] }],
    } });
    f.root.querySelector('[data-inventory-item="unique:8"]').dispatchEvent(new window.Event('focusin', { bubbles: true }));
    const tip = f.root.querySelector('.dagger-inventory-tip');
    assert.equal(tip.querySelector('.dagger-inventory-tip-details').textContent, 'By Anonymous');
    assert.equal(tip.textContent.match(/Barenziah/g).length, 1, 'The name heads the tooltip once.');
    assert.equal(tip.textContent.match(/50 gold/g).length, 1, 'Worth is stated once.');
    assert.equal(tip.textContent.match(/0\.25/g).length, 1, 'Weight is stated once.');
  } finally { f.dispose(); }
});

test('an enchanted item\'s tooltip states its condition and damage once and adds its enchantment', () => {
  const f = fixture();
  try {
    f.publish({ inventory: { gridCapacity: 80,
      revision: '1', message: '', equipmentChange: null, slots: [],
      items: [{ key: 'unique:9', definition: 'longsword', label: 'Iron Longsword', quantity: '1', weight: 2, weightKilograms: 2, value: 450,
        details: 'Condition: 60/80 (75%); Damage 2–16; Iron; Long Blade; Enchantment: Cast when used: Silence', detailsStateFacts: true,
        notes: ['Enchantment: Cast when used: Silence'], stats: [{ label: 'Damage', text: '2–16', value: 9 }], icon: null,
        condition: { current: 60, maximum: 80, percentage: 75, broken: false }, identified: true, enchanted: true,
        gridSlot: 0, equippedSlots: [], compatibleSlots: [] }],
    } });
    f.root.querySelector('[data-inventory-item="unique:9"]').dispatchEvent(new window.Event('focusin', { bubbles: true }));
    const tip = f.root.querySelector('.dagger-inventory-tip');
    assert.equal(tip.querySelector('.dagger-inventory-tip-details').textContent, 'Enchantment: Cast when used: Silence');
    assert.equal(tip.textContent.match(/Condition/g).length, 1, 'Condition is stated once.');
    assert.equal(tip.textContent.match(/2–16/g).length, 1, 'Damage is stated once.');
  } finally { f.dispose(); }
});

test('a drawn tooltip goes away when the slot it named is filled', async () => {
  const f = fixture();
  try {
    const empty = { revision: '1', message: '', equipmentChange: null, items: [], slots: [{ id: 'right-hand', label: 'Right hand', itemKey: null, group: 'weapons' }] };
    f.publish({ inventory: empty });
    f.root.querySelector('[data-action="inventory"]').click();
    const slot = f.root.querySelector('[data-inventory-equipment="right-hand"]');
    slot.dispatchEvent(new window.Event('pointerover', { bubbles: true }));
    const tip = [...document.querySelectorAll('.dagger-tooltip')].find(element => !element.hidden);
    assert.equal(tip?.textContent, 'Right hand: empty');
    f.publish({ inventory: { ...empty, revision: '2', slots: [{ id: 'right-hand', label: 'Right hand', itemKey: 'unique:1', group: 'weapons' }],
      items: [{ key: 'unique:1', definition: 'sword', label: 'Sword', quantity: '1', weight: 1, value: 1, details: '', icon: null, condition: null,
        identified: true, gridSlot: null, equippedSlots: ['right-hand'], compatibleSlots: ['right-hand'] }] } });
    await new Promise(resolve => setTimeout(resolve, 0));
    assert.equal(tip.hidden, true, 'The filled slot no longer has a tooltip of its own, so the drawn one hides.');
  } finally { f.dispose(); }
});

test('a tooltip shown for a focused control goes when the screen holding the control closes', async () => {
  const f = fixture();
  try {
    const host = document.createElement('div');
    const control = document.createElement('button');
    control.dataset.tooltip = 'Begin a new game now with these choices and a background completed automatically';
    host.append(control); f.root.querySelector('.dagger-hud').append(host);
    control.focus();
    const tip = [...document.querySelectorAll('.dagger-tooltip')].find(element => !element.hidden);
    assert.equal(tip?.textContent, control.dataset.tooltip);
    // The screen closes from the control's own action: its panel is hidden and focus never leaves the control.
    host.hidden = true;
    await new Promise(resolve => setTimeout(resolve, 0));
    assert.equal(tip.hidden, true, 'A control that is no longer on screen takes its tooltip with it.');
  } finally { f.dispose(); }
});

test('an item tooltip shows published labels and values without internal template identities', () => {
  const f = fixture();
  try {
    f.publish({ inventory: { gridCapacity: 80,
      revision: '1', message: '', equipmentChange: null, slots: [],
      items: [{ key: 'unique:7', definition: 'template-116-steel', label: 'Steel Broadsword', quantity: '1', weight: 12, weightKilograms: 3, value: 25,
        details: 'A steel blade.', icon: null, condition: { current: 30, maximum: 60, percentage: 50, broken: false }, identified: false,
        gridSlot: 0, equippedSlots: [], compatibleSlots: ['right-hand'], canEquip: false, equipRefusal: 'Your class cannot use long blade weapons.',
        stats: [{ label: 'Damage', text: '2–16', score: 9 }],
        comparison: { item: 'unique:3', label: 'Iron Dagger', slot: 'Right hand', stats: [{ label: 'Damage', text: '1–6', score: 3.5 }] } }],
    } });
    const item = f.root.querySelector('[data-inventory-item="unique:7"]');
    item.dispatchEvent(new window.Event('focusin', { bubbles: true }));
    const tip = f.root.querySelector('.dagger-inventory-tip');
    assert.equal(tip.hidden, false, 'Focus shows the tooltip, as hovering does.');
    assert.match(tip.textContent, /Steel Broadsword/);
    assert.match(tip.textContent, /Unidentified/);
    assert.match(tip.textContent, /Weight3 kg/);
    assert.match(tip.textContent, /Value25 gold/);
    assert.match(tip.textContent, /Condition 30 \/ 60/);
    assert.match(tip.textContent, /Damage2–16/);
    assert.match(tip.textContent, /Worn \(Right hand\): Iron Dagger/);
    assert.equal(tip.querySelector('.dagger-inventory-tip-comparison .is-better').textContent, 'Damage 1–6 · this is better');
    assert.match(tip.textContent, /Your class cannot use long blade weapons\./);
    assert.doesNotMatch(tip.textContent, /template-|unique:7/);
    assert.equal(f.root.querySelector('.dagger-inventory-details'), null, 'There is no details panel; the tooltip is the item view.');
    // A new projection redraws a shown tooltip from the new row, and hides it when the item has gone.
    f.publish({ inventory: { gridCapacity: 80, revision: '2', message: '', equipmentChange: null, slots: [],
      items: [{ key: 'unique:7', definition: 'template-116-steel', label: 'Steel Broadsword', quantity: '1', weight: 12, weightKilograms: 3, value: 40,
        details: 'A steel blade.', icon: null, condition: null, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [] }] } });
    assert.equal(tip.hidden, false);
    assert.match(tip.textContent, /Value40 gold/);
    f.publish({ inventory: { gridCapacity: 80, revision: '3', message: '', equipmentChange: null, slots: [], items: [] } });
    assert.equal(tip.hidden, true);
  } finally { f.dispose(); }
});

test('inventory renders the ruleset-owned completed equip cue without claiming a readiness gate', () => {
  const f = fixture();
  try {
    f.publish({ inventory: { gridCapacity: 80,
      revision: '4:1', message: 'Inventory updated.', items: [], slots: [],
      equipmentChange: { cue: 'equip', rightHandDelayMilliseconds: 5700, leftHandDelayMilliseconds: 4500 },
    } });
    assert.equal(f.root.querySelector('.dagger-inventory-status')?.textContent,
      'Inventory updated. Equipped.');
  } finally { f.dispose(); }
});

test('the quick-load key in play asks over the game menu, which holds the world, and declining returns to play', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'playing' });
    const menu = f.root.querySelector('.dagger-menu');
    const confirm = f.root.querySelector('.dagger-confirm');
    f.publish({ mode: 'playing', panelRequest: { panel: 'quick-load', revision: '1' } });
    // The question opens the menu, which reports itself open: the product holds the world and the
    // interface takes input, as for any menu screen.
    assert.equal(menu.open, true);
    assert.deepEqual(f.actions.filter(action => action.action === 'menu').at(-1), { action: 'menu', open: true });
    assert.equal(confirm.open, true);
    assert.match(confirm.textContent, /Load your quick save\? Progress since then is lost\./);
    // The controller's Back declines: nothing loads, and play resumes.
    f.pad('button-1');
    assert.equal(confirm.open, false);
    assert.equal(menu.open, false);
    assert.deepEqual(f.actions.filter(action => action.action === 'menu').at(-1), { action: 'menu', open: false });
    assert.equal(f.actions.some(action => action.action === 'load-game'), false);
    // Accepting loads; the menu closes once the loaded game is playing.
    f.publish({ mode: 'playing', panelRequest: { panel: 'quick-load', revision: '2' } });
    f.publish({ mode: 'modal', panelRequest: { panel: 'quick-load', revision: '2' } });
    f.answer(true);
    assert.deepEqual(f.actions.at(-1), { action: 'load-game' });
    assert.equal(menu.open, true);
    f.publish({ mode: 'playing', lastOutcome: 'Game loaded.' });
    assert.equal(menu.open, false);
  } finally { f.dispose(); }
});

// The ruleset closes the bank on this report, so every way out of its page has to end in one.
for (const [way, leave] of Object.entries({
  'Escape': f => f.pressEscape(),
  'the inventory key': () => {
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'KeyI', key: 'i', bubbles: true, cancelable: true }));
    document.dispatchEvent(new KeyboardEvent('keyup', { code: 'KeyI', key: 'i', bubbles: true, cancelable: true }));
  },
  "the controller's Back, twice": f => { f.pad('button-1'); f.pad('button-1'); },
  'Back to menu and Return to game': f => {
    f.root.querySelector('.dagger-menu [data-action="back"]').click();
    f.root.querySelector('.dagger-menu [data-action="resume"]').click();
  },
  'another panel and Escape': (f, bank) => { f.publish({ ...bank, panelRequest: { panel: 'character', revision: '2' } }); f.pressEscape(); },
})) test(`leaving the bank's page by ${way} reports the menu closed`, () => {
  const f = fixture();
  try {
    const bank = {
      mode: 'modal',
      controls: { diagnostic: '', bindings: [{ id: 'inventory', category: 'interface', label: 'Inventory', keys: ['KeyI'], fixed: false, buttons: [8] }] },
      inventory: { gridCapacity: 80, revision: '11:1', message: '', equipmentChange: null, slots: [], items: [], categories: [],
        bank: { currentRegion: 17, currentRegionName: 'Daggerfall', currentBalance: '500', maximumNewLoan: '1000', loan: null, accounts: [], actions: [] } },
    };
    f.publish({ ...bank, panelRequest: { panel: 'inventory', revision: '1' } });
    f.root.querySelector('[data-inventory-tab="bank"]').click();
    assert.equal(f.root.querySelector('.dagger-bank').hidden, false);
    leave(f, bank);
    assert.equal(f.root.querySelector('.dagger-menu').open, false);
    assert.deepEqual(f.actions.filter(action => action.action === 'menu'), [{ action: 'menu', open: true }, { action: 'menu', open: false }]);
  } finally { f.dispose(); }
});

test('quick save and quick load send the product actions over the Host quick-save slot', () => {
  const f = fixture();
  try {
    f.publish({});
    f.pressEscape();
    f.root.querySelector('[data-action="quick-save"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'save-game' });
    // Quick load discards progress, so it asks first; No loads nothing.
    const count = f.actions.length;
    f.root.querySelector('[data-action="quick-load"]').click();
    assert.match(f.root.querySelector('.dagger-confirm').textContent, /Load your quick save\? Progress since then is lost\./);
    f.answer(false);
    assert.equal(f.actions.length, count);
    f.root.querySelector('[data-action="quick-load"]').click();
    f.answer(true);
    assert.deepEqual(f.actions.at(-1), { action: 'load-game' });
    const menu = f.root.querySelector('.dagger-menu');
    assert.equal(menu.open, true);
    f.publish({ mode: 'playing' });
    assert.equal(menu.open, false);
  } finally { f.dispose(); }
});

test('the action bar offers what the ruleset allows for the item it opened on, and says why not', () => {
  const f = fixture();
  try {
    const row = (key, overrides) => ({ key, definition: key, label: key, quantity: '1', weight: 1, value: 1, details: '', icon: null,
      condition: null, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [], ...overrides });
    f.publish({ inventory: { gridCapacity: 80,
      revision: '5:1', message: '', equipmentChange: null,
      slots: [{ id: 'right-hand', label: 'Right hand', itemKey: null }, { id: 'head', label: 'Head', itemKey: null }],
      items: [
        row('unique:1', { gridSlot: 0, compatibleSlots: ['right-hand'], canUse: false, canEquip: false, equipRefusal: 'Your class cannot use long blade weapons.',
          dropRefusal: 'You cannot drop a quest item.' }),
        row('stack:potion', { gridSlot: 1, canUse: true, canEquip: false, stackable: true, quantity: '5', equipRefusal: 'This item cannot be equipped.' }),
      ],
    } });
    const bar = f.root.querySelector('.dagger-inventory-actions-bar');
    const command = name => bar.querySelector(`[data-inventory-action="${name}"]`);
    // Enter (a click no pointer made) opens the bar above the pack.
    assert.equal(bar.hidden, true);
    f.root.querySelector('[data-inventory-item="unique:1"]').click();
    assert.equal(bar.hidden, false);
    assert.equal(command('use').disabled, true);
    assert.equal(command('equip').disabled, true);
    assert.equal(command('drop').disabled, true);
    assert.equal(bar.querySelector('.dagger-inventory-actions-note').textContent,
      'Your class cannot use long blade weapons. You cannot drop a quest item.');
    command('cancel').click();
    assert.equal(bar.hidden, true);
    f.root.querySelector('[data-inventory-item="stack:potion"]').click();
    assert.equal(command('use').disabled, false);
    // A stack drops a chosen part of itself, bounded by what the stack holds.
    const quantity = bar.querySelector('.dagger-stepper input');
    assert.equal(bar.querySelector('.dagger-stepper').hidden, false);
    assert.equal(quantity.max, '5');
    assert.equal(quantity.value, '5');
    bar.querySelector('[data-stepper="up"]').click();
    assert.equal(quantity.value, '5', 'The stepper stops at the published bound.');
    bar.querySelector('[data-stepper="down"]').click();
    bar.querySelector('[data-stepper="down"]').click();
    command('drop').click();
    assert.deepEqual(f.actions.at(-1), { action: 'inventory-drop', revision: '5:1', item: 'stack:potion', amount: 3 });
    f.root.querySelector('[data-inventory-item="stack:potion"]').click();
    command('use').click();
    assert.deepEqual(f.actions.at(-1), { action: 'inventory-use', revision: '5:1', item: 'stack:potion' });
    assert.equal(bar.hidden, true, 'A command closes the bar.');
  } finally { f.dispose(); }
});

test('inventory items drag with the pointer under capture, never a native drag session, and every cancel sends nothing', () => {
  const f = fixture();
  try {
    const row = (key, overrides) => ({ key, definition: key, label: key, quantity: '1', weight: 1, value: 1, details: '', icon: null,
      condition: null, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [], ...overrides });
    f.publish({ inventory: { gridCapacity: 80,
      revision: '6:1', message: '', equipmentChange: null,
      slots: [{ id: 'right-hand', label: 'Right hand', itemKey: null }, { id: 'head', label: 'Head', itemKey: null }],
      items: [row('unique:1', { gridSlot: 0, compatibleSlots: ['right-hand'], label: 'Steel sword' })],
    } });
    f.root.querySelector('[data-action="inventory"]').click();
    // A native drag hangs a host that renders the page off screen, so nothing in the panel offers one.
    assert.ok([...f.root.querySelectorAll('.dagger-inventory [draggable]')].every(element => element.draggable === false));
    const item = f.root.querySelector('[data-inventory-item="unique:1"]');
    const hand = f.root.querySelector('[data-inventory-equipment="right-hand"]');
    const head = f.root.querySelector('[data-inventory-equipment="head"]');
    let under = hand;
    document.elementFromPoint = () => under;
    // Under pointer capture every event of the press goes to the item that was pressed.
    const pointer = (type, x, y) => item.dispatchEvent(new window.MouseEvent(type, { bubbles: true, cancelable: true, button: 0, clientX: x, clientY: y }));
    const count = f.actions.length;

    // A press that travels no further than the threshold is not a drag.
    pointer('pointerdown', 10, 10);
    pointer('pointermove', 14, 13);
    assert.equal(f.root.querySelector('.dagger-drag-ghost'), null);
    pointer('pointerup', 14, 13);

    // Escape mid-drag releases the item and leaves the menu open.
    pointer('pointerdown', 10, 10);
    pointer('pointermove', 40, 40);
    const ghost = f.root.querySelector('.dagger-menu .dagger-drag-ghost');
    assert.ok(ghost, 'The ghost draws inside the open menu, above everything outside it.');
    assert.equal(ghost.textContent, 'Steel sword', 'An item with no picture drags its name.');
    assert.equal(hand.classList.contains('is-drop-target'), true);
    assert.equal(hand.classList.contains('is-drop-valid'), true);
    assert.equal(head.classList.contains('is-drop-invalid'), true, 'Published eligibility marks the slots that do not take it.');
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(f.root.querySelector('.dagger-menu').open, true);
    pointer('pointerup', 40, 40);
    assert.equal(f.actions.length, count, 'An Escaped drag moves nothing.');
    assert.equal(hand.classList.contains('is-drop-target'), false);

    // Losing capture or window focus cancels too.
    pointer('pointerdown', 10, 10);
    pointer('pointermove', 40, 40);
    item.dispatchEvent(new window.Event('lostpointercapture'));
    pointer('pointerup', 40, 40);
    pointer('pointerdown', 10, 10);
    pointer('pointermove', 40, 40);
    window.dispatchEvent(new window.Event('blur'));
    pointer('pointerup', 40, 40);
    assert.equal(f.actions.length, count);

    // A drop on a slot that does not take the item sends nothing and says why.
    under = head;
    pointer('pointerdown', 10, 10);
    pointer('pointermove', 40, 40);
    pointer('pointerup', 40, 40);
    assert.equal(f.actions.length, count);
    assert.match(f.root.querySelector('.dagger-inventory-status').textContent, /Head does not take Steel sword/);

    // A drop on a slot that takes it sends exactly one move, and the release is not also a click.
    under = hand;
    pointer('pointerdown', 10, 10);
    pointer('pointermove', 40, 40);
    pointer('pointerup', 40, 40);
    item.click();
    assert.equal(f.actions.length, count + 1);
    assert.deepEqual(f.actions.at(-1), { action: 'inventory-move', revision: '6:1', item: 'unique:1', targetEquipment: 'right-hand' });
  } finally { delete document.elementFromPoint; f.dispose(); }
});

test('without a pointer an item is picked up and placed: Move holds it, accept on a slot places it, Back releases it', () => {
  const f = fixture();
  try {
    const row = (key, overrides) => ({ key, definition: key, label: key, quantity: '1', weight: 1, value: 1, details: '', icon: null,
      condition: null, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [], ...overrides });
    f.publish({ inventory: { gridCapacity: 80,
      revision: '7:1', message: '', equipmentChange: null,
      slots: [{ id: 'right-hand', label: 'Right hand', itemKey: null }, { id: 'head', label: 'Head', itemKey: null }],
      items: [row('unique:1', { gridSlot: 0, compatibleSlots: ['right-hand'] })],
    } });
    f.root.querySelector('[data-action="inventory"]').click();
    const item = f.root.querySelector('[data-inventory-item="unique:1"]');
    const hand = f.root.querySelector('[data-inventory-equipment="right-hand"]');
    const head = f.root.querySelector('[data-inventory-equipment="head"]');
    const empty = f.root.querySelector('[data-inventory-grid="4"]');
    const bar = f.root.querySelector('.dagger-inventory-actions-bar');
    const count = f.actions.length;
    const pickUp = () => {
      item.focus();
      f.pad('button-0');
      assert.equal(bar.hidden, false, 'Accept on an item opens its actions.');
      assert.equal(document.activeElement.closest('.dagger-inventory-actions-bar'), bar, 'Focus moves into the bar.');
      bar.querySelector('[data-inventory-action="move"]').click();
      assert.equal(bar.hidden, true);
    };
    pickUp();
    assert.equal(f.root.querySelector('.dagger-inventory').classList.contains('is-holding'), true);
    assert.match(f.root.querySelector('.dagger-inventory-status').textContent, /Holding unique:1: choose a slot to place it, or go back to release it/);
    assert.equal(hand.classList.contains('is-drop-valid'), true);
    // Back releases the held item before it would step out of the panel.
    f.pad('button-1');
    assert.equal(f.root.querySelector('.dagger-inventory').classList.contains('is-holding'), false);
    assert.equal(f.root.querySelector('.dagger-inventory-root').hidden, false);
    pickUp();
    head.focus();
    f.pad('button-0');
    assert.equal(f.actions.length, count, 'A slot that does not take the item receives nothing.');
    empty.focus();
    f.pad('button-0');
    assert.deepEqual(f.actions.at(-1), { action: 'inventory-move', revision: '7:1', item: 'unique:1', targetGrid: 4 });
    // Back on the open bar closes it, and only it.
    item.focus();
    f.pad('button-0');
    f.pad('button-1');
    assert.equal(bar.hidden, true);
    assert.equal(f.root.querySelector('.dagger-inventory-root').hidden, false);
    // A mouse click (one a pointer pressed) still picks up for pick and place.
    item.dispatchEvent(new window.MouseEvent('pointerdown', { bubbles: true, button: 0 }));
    item.dispatchEvent(new window.MouseEvent('pointerup', { bubbles: true, button: 0 }));
    item.click();
    assert.equal(bar.hidden, true);
    hand.click();
    assert.deepEqual(f.actions.at(-1), { action: 'inventory-move', revision: '7:1', item: 'unique:1', targetEquipment: 'right-hand' });
  } finally { f.dispose(); }
});

test('a double-click, a right-click and the controller X open the same action bar over the pack', () => {
  const f = fixture();
  try {
    const row = (key, overrides) => ({ key, definition: key, label: key, quantity: '1', weight: 1, value: 1, details: '', icon: null,
      condition: null, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [], ...overrides });
    f.publish({ inventory: { gridCapacity: 80,
      revision: '8:1', message: '', equipmentChange: null,
      slots: [{ id: 'right-hand', label: 'Right hand', itemKey: 'unique:2', group: 'weapons' }, { id: 'left-hand', label: 'Left hand', itemKey: null, group: 'weapons' }],
      items: [
        row('unique:1', { gridSlot: 0, compatibleSlots: ['right-hand', 'left-hand'], canEquip: true }),
        row('unique:2', { gridSlot: null, equippedSlots: ['right-hand'], compatibleSlots: ['right-hand'] }),
        row('stack:potion', { gridSlot: 1, canUse: true }),
      ],
    } });
    f.root.querySelector('[data-action="inventory"]').click();
    const bar = f.root.querySelector('.dagger-inventory-actions-bar');
    const visible = () => [...bar.querySelectorAll('button[data-inventory-action]')].filter(button => !button.hidden).map(button => button.textContent);
    const sword = f.root.querySelector('.dagger-inventory-grid [data-inventory-item="unique:1"]');
    // The bar sits directly above the pack grid.
    assert.equal(f.root.querySelector('.dagger-inventory-actions').nextElementSibling, f.root.querySelector('.dagger-inventory-pack'));
    // Right-click opens it; the window shows no native menu.
    const opened = new window.MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: 30, clientY: 40 });
    sword.dispatchEvent(opened);
    assert.equal(opened.defaultPrevented, true);
    assert.equal(bar.hidden, false);
    assert.deepEqual(visible(), ['Equip', 'Use', 'Move', 'Drop', 'Cancel']);
    assert.equal(document.activeElement, bar.querySelector('[data-inventory-action="equip"]'), 'Focus moves into the bar.');
    // Escape closes it and leaves the menu open, with focus back on the item.
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(bar.hidden, true);
    assert.equal(f.root.querySelector('.dagger-menu').open, true);
    assert.equal(document.activeElement, sword);
    // The controller's X opens it on the focused item; Equip prefers the free compatible slot.
    f.pad('button-2');
    assert.equal(bar.hidden, false);
    bar.querySelector('[data-inventory-action="equip"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'inventory-move', revision: '8:1', item: 'unique:1', targetEquipment: 'left-hand' });
    // A double-click opens it too: Use on the potion, Unequip on the worn sword to a free pack slot.
    f.root.querySelector('[data-inventory-item="stack:potion"]').dispatchEvent(new window.MouseEvent('dblclick', { bubbles: true }));
    bar.querySelector('[data-inventory-action="use"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'inventory-use', revision: '8:1', item: 'stack:potion' });
    f.root.querySelector('.dagger-inventory-equipment-section [data-inventory-item="unique:2"]').dispatchEvent(new window.MouseEvent('dblclick', { bubbles: true }));
    assert.deepEqual(visible(), ['Unequip', 'Use', 'Move', 'Drop', 'Cancel']);
    bar.querySelector('[data-inventory-action="unequip"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'inventory-move', revision: '8:1', item: 'unique:2', targetGrid: 2 });
    // Cancel sends nothing.
    const count = f.actions.length;
    sword.dispatchEvent(new window.MouseEvent('dblclick', { bubbles: true }));
    bar.querySelector('[data-inventory-action="cancel"]').click();
    assert.equal(f.actions.length, count);
    assert.equal(bar.hidden, true);
  } finally { f.dispose(); }
});

test('equipment lays out by published group around the doll, the pack filters by tab and sorts through the ruleset', () => {
  const f = fixture();
  try {
    const row = (key, overrides) => ({ key, definition: key, label: key, quantity: '1', weight: 1, value: 1, details: '', icon: null,
      condition: null, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [], ...overrides });
    art.adopt({ revision: 'doll', images: [{ id: 'character.background.breton', image: 'data:image/png;base64,AA==' }] });
    f.publish({
      inventory: { gridCapacity: 80,
        revision: '10:1', message: '', equipmentChange: null,
        categories: [{ id: 'weapons-armor', label: 'Weapons & armour' }, { id: 'ingredients', label: 'Ingredients' }],
        slots: [
          { id: 'head', label: 'Helm', itemKey: null, group: 'armour' },
          { id: 'cloak1', label: 'Cloak', itemKey: null, group: 'clothing' },
          { id: 'right-hand', label: 'Right hand', itemKey: null, group: 'weapons' },
          { id: 'ring0', label: 'Ring', itemKey: null, group: 'accessories' },
        ],
        items: [row('unique:1', { gridSlot: 0, category: 'weapons-armor' }), row('stack:herb', { gridSlot: 1, category: 'ingredients', stackable: true, quantity: '3' })],
        encumbrance: { currentClassicUnits: 4000, maximumClassicUnits: 20000, canMove: true, currentKilograms: 10, maximumKilograms: 50 },
        currency: { gold: '120', lettersOfCredit: '0', accountGold: '0' },
        bank: null,
      },
      character: { name: 'Aubk-i', attributes: [], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [],
        identity: { race: 'breton', raceLabel: 'Breton', donorRaceId: 1, portrait: '', gender: 'male', faceIndex: 0, career: 'Mage', media: [],
          selectedMedia: [{ layer: 'background', mediaId: 'character.background.breton' }] },
        paperDoll: { width: 110, height: 184, unplaced: [], layers: [],
          background: { kind: 'background', mediaId: 'character.background.breton', x: -8, y: -7, width: 125, height: 198, clipTop: null, clipBottom: null, mask: null, maskRect: null, smooth: false, tint: null, slot: null } } },
    });
    const slot = id => f.root.querySelector(`[data-inventory-equipment="${id}"]`);
    const columns = f.root.querySelectorAll('.dagger-inventory-slot-column');
    assert.equal(slot('head').parentElement, columns[0], 'Armour runs down one side of the doll.');
    assert.equal(slot('cloak1').parentElement, columns[1], 'Clothing and the hands run down the other.');
    assert.equal(slot('right-hand').classList.contains('starts-group'), true, 'The hands sit apart from the clothing.');
    assert.equal(slot('ring0').parentElement, f.root.querySelector('.dagger-inventory-accessories'));
    assert.equal(slot('head').dataset.tooltip, 'Helm: empty');
    const doll = f.root.querySelector('.dagger-inventory-doll-background img');
    assert.equal(doll.src, 'data:image/png;base64,AA==');
    assert.match(f.root.querySelector('.dagger-inventory-load').textContent, /Load 10 \/ 50 kg/);
    assert.equal(f.root.querySelector('.dagger-inventory-gold').textContent, '120 gold');
    assert.deepEqual([...f.root.querySelectorAll('[data-inventory-tab]')].map(tab => tab.textContent), ['All', 'Weapons & armour', 'Ingredients'],
      'No bank tab without a bank.');
    f.root.querySelector('[data-inventory-tab="ingredients"]').click();
    assert.equal(f.root.querySelector('[data-inventory-item="unique:1"]').classList.contains('is-filtered-out'), true);
    assert.equal(f.root.querySelector('[data-inventory-item="stack:herb"]').classList.contains('is-filtered-out'), false);
    assert.equal(f.root.querySelector('[data-inventory-item="stack:herb"] .dagger-inventory-quantity').textContent, '3');
    f.root.querySelector('[data-inventory-tab="all"]').click();
    assert.equal(f.root.querySelector('[data-inventory-item="unique:1"]').classList.contains('is-filtered-out'), false);
    f.root.querySelector('.dagger-inventory-sort').click();
    assert.deepEqual(f.actions.at(-1), { action: 'inventory-sort' });
  } finally { art.adopt({ revision: '', images: [] }); f.dispose(); }
});

test('the paper doll draws the ruleset\'s placed layers in order, clips the censor halves, masks beneath a helm, and takes worn art on demand', () => {
  const f = fixture();
  try {
    const layer = (kind, mediaId, x, y, width, height, extra = {}) => ({ kind, mediaId, x, y, width, height, clipTop: null, clipBottom: null, mask: null, maskRect: null, smooth: false, tint: null, slot: null, ...extra });
    const png = 'data:image/png;base64,AA==';
    const character = (layers) => ({ name: 'Aubk-i', attributes: [], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [],
      paperDoll: { width: 110, height: 184, unplaced: [], background: layer('background', 'bg', -8, -7, 125, 198), layers } });
    const bare = [
      layer('body', 'body.nude', 22, 33, 69, 145),
      layer('body', 'body.clothed', 22, 33, 69, 145, { clipTop: 0, clipBottom: 40 }),
      layer('body', 'body.clothed', 22, 33, 69, 145, { clipTop: 40, clipBottom: 145 }),
      layer('head', 'head', 46, 9, 20, 27),
    ];
    f.publish({ uiArtRevision: 'r1', uiArt: { revision: 'r1', images: [{ id: 'bg', image: png }, { id: 'head', image: png }] }, uiArtDemandedRevision: 'r1.0', inventory: { gridCapacity: 80, revision: '1', message: '', slots: [], items: [], categories: [] }, character: character(bare) });
    const box = () => f.root.querySelector('.dagger-inventory-doll');
    const background = box().querySelector('.dagger-inventory-doll-background img');
    assert.equal(background.style.left, 'calc(-8 * var(--doll-pixel))', 'The background crop is the projection\'s, not a CSS fit.');
    assert.equal(background.style.width, 'calc(125 * var(--doll-pixel))');
    assert.equal(box().style.width, 'calc(110 * var(--doll-pixel))');
    const drawn = () => [...box().querySelectorAll('.dagger-inventory-doll-layers img')].map(img => `${img.dataset.mediaId}${img.dataset.clip ? '@' + img.dataset.clip : ''}`);
    assert.deepEqual(drawn(), ['body.nude', 'body.clothed@0-40', 'body.clothed@40-145', 'head']);
    assert.equal(box().querySelector('[data-media-id="body.nude"]').dataset.artMissing, 'true', 'Art not yet delivered is held hidden.');
    assert.equal(box().querySelector('[data-clip="0-40"]').style.clipPath, 'inset(calc(0 * var(--doll-pixel)) 0 calc(105 * var(--doll-pixel)) 0)');
    assert.deepEqual(f.actions.at(-1), { action: 'art-request', revision: 'r1.0' }, 'A demanded block the DOM lacks is asked for by its revision.');

    // Equipping a helm and a sword: the doll changes, the helm's mask clears what was drawn beneath it, and
    // the worn art arrives as a demanded block on top of the held art.
    const helm = layer('item', 'paper-doll.251.27', 30, 4, 49, 37, { mask: 'paper-doll.251.27.mask', slot: 'head' });
    const sword = layer('item', 'paper-doll.234.12.iron', 33, 88, 47, 43, { slot: 'left-hand' });
    f.publish({ uiArtRevision: 'r1', uiArtDemandedRevision: 'r1.5', inventory: { gridCapacity: 80, revision: '2', message: '', slots: [], items: [], categories: [] },
      uiArtDemanded: { revision: 'r1.5', images: ['body.nude', 'body.clothed', helm.mediaId, helm.mask, sword.mediaId].map(id => ({ id, image: png })) },
      character: character([...bare, helm, sword]) });
    assert.deepEqual(drawn(), ['body.nude', 'body.clothed@0-40', 'body.clothed@40-145', 'head', 'paper-doll.251.27', 'paper-doll.234.12.iron']);
    const masked = box().querySelector('.dagger-inventory-doll-masked');
    assert.equal(masked.dataset.mask, 'paper-doll.251.27.mask');
    assert.deepEqual([...masked.querySelectorAll('img')].map(img => img.dataset.mediaId), ['body.nude', 'body.clothed', 'body.clothed', 'head'],
      'The mask covers every layer drawn before the helm and nothing after it.');
    assert.equal(masked.nextElementSibling.dataset.mediaId, 'paper-doll.251.27');
    assert.equal(box().querySelector('[data-media-id="paper-doll.234.12.iron"]').src, png);
    assert.equal(box().querySelector('[data-art-missing]'), null, 'Every demanded image is now held.');

    // Refreshed art is drawn smoothed at its own rect, in fractional doll units, its clip in the same doll rows;
    // a refreshed helm's classic mask stays where the classic helm was.
    const webp = 'data:image/webp;base64,AA==';
    const refreshedBody = layer('body', 'refreshed.body.clothed', 20.5, 30.25, 70, 150, { clipTop: 0, clipBottom: 42.75, smooth: true });
    const refreshedShirt = layer('item', 'refreshed.paper-doll.241.50', 25, 40, 60, 50,
      { smooth: true, slot: 'chest-clothes', tint: { color: '#6aaaff', brightness: 1.276, mask: 'refreshed.paper-doll.241.50.dye' } });
    const refreshedHelm = layer('item', 'refreshed.paper-doll.251.27', 28.5, 1.5, 54, 41, { mask: 'paper-doll.251.27.mask', maskRect: { x: 30, y: 4, width: 49, height: 37 }, smooth: true, slot: 'head' });
    f.publish({ uiArtRevision: 'r1', uiArtDemandedRevision: 'r1.7', inventory: { gridCapacity: 80, revision: '3', message: '', slots: [], items: [], categories: [] },
      uiArtDemanded: { revision: 'r1.7', images: [...['body.nude', 'body.clothed', helm.mediaId, helm.mask, sword.mediaId].map(id => ({ id, image: png })),
        ...[refreshedBody.mediaId, refreshedHelm.mediaId, refreshedShirt.mediaId, refreshedShirt.tint.mask].map(id => ({ id, image: webp }))] },
      character: character([bare[0], refreshedBody, bare[3], refreshedShirt, refreshedHelm]) });
    const body = box().querySelector('[data-media-id="refreshed.body.clothed"]');
    assert.equal(body.dataset.smooth, 'true', 'Refreshed art is drawn smoothed.');
    assert.equal(box().querySelector('[data-media-id="body.nude"]').dataset.smooth, undefined, 'Classic art keeps its pixels square.');
    assert.equal(body.style.left, 'calc(20.5 * var(--doll-pixel))');
    assert.equal(body.style.width, 'calc(70 * var(--doll-pixel))');
    assert.equal(body.style.clipPath, 'inset(calc(0 * var(--doll-pixel)) 0 calc(107.25 * var(--doll-pixel)) 0)');
    assert.equal(body.src, webp);
    // Refreshed clothing is drawn in its dye, held hidden until the tinted image is made rather than shown neutral.
    const shirt = box().querySelector('[data-media-id="refreshed.paper-doll.241.50"]');
    assert.equal(shirt.dataset.dye, '#6aaaff');
    assert.equal(shirt.dataset.artMissing, 'true');
    assert.equal(shirt.getAttribute('src'), null);
    assert.equal(shirt.style.left, 'calc(25 * var(--doll-pixel))');
    const refreshedMask = box().querySelector('.dagger-inventory-doll-masked').style;
    assert.equal(refreshedMask.getPropertyValue('mask-position'), 'calc(30 * var(--doll-pixel)) calc(4 * var(--doll-pixel)), 0 0', 'The mask is drawn at the classic helm\'s rect.');
    assert.equal(refreshedMask.getPropertyValue('mask-size'), 'calc(49 * var(--doll-pixel)) calc(37 * var(--doll-pixel)), 100% 100%');

    // A transformed lycanthrope's doll is its background alone.
    f.publish({ uiArtRevision: 'r1', uiArtDemandedRevision: 'r1.7', inventory: { gridCapacity: 80, revision: '4', message: '', slots: [], items: [], categories: [] }, character: character([]) });
    assert.deepEqual(drawn(), []);
  } finally { art.adopt({ revision: '', images: [] }); f.dispose(); }
});

test('a tinted image that finishes after its picture was redrawn leaves the newer drawing standing', async () => {
  const f = fixture();
  // JSDOM decodes no images: the test holds every image the tint waits for and finishes them when it says so.
  const decoding = [];
  const make = document.createElement.bind(document);
  document.createElement = (name, ...rest) => { const element = make(name, ...rest); if (name === 'img') decoding.push(element); return element; };
  window.HTMLCanvasElement.prototype.getContext = () => null;
  const finish = async () => { for (const image of decoding.splice(0)) image.onload?.(); for (let turn = 0; turn < 4; turn++) await new Promise(resolve => setTimeout(resolve, 0)); };
  try {
    const metal = 'data:image/webp;base64,AQ==', book = 'data:image/webp;base64,Ag==';
    art.adopt({ revision: 'stale-tint', images: [{ id: 'metal', image: metal, smooth: true }, { id: 'metal.mask', image: 'data:image/webp;base64,Aw==' }, { id: 'book', image: book, smooth: true }] });
    const tint = color => ({ color, brightness: 1, mask: 'metal.mask' });
    const picture = () => { const element = make('img'); return element; };

    // Undisturbed, the tint finishes on the picture it was asked for (with no canvas, as the neutral image).
    const alone = picture();
    art.drawArt(alone, 'metal', tint('#111111'));
    assert.equal(alone.dataset.artMissing, 'true');
    await finish();
    assert.equal(alone.src, metal);
    assert.equal(alone.dataset.artMissing, undefined);

    // Redrawn with another item before the tint finished, the picture keeps the newer item.
    const reused = picture();
    art.drawArt(reused, 'metal', tint('#222222'));
    art.drawArt(reused, 'book');
    await finish();
    assert.equal(reused.src, book, 'The earlier tint does not overwrite the item now shown.');

    // Redrawn with an image that is not published, it stays empty rather than showing the earlier item.
    const emptied = picture();
    art.drawArt(emptied, 'metal', tint('#333333'));
    art.drawArt(emptied, 'unpublished');
    await finish();
    assert.equal(emptied.getAttribute('src'), null);
    assert.equal(emptied.dataset.artMissing, 'true');
  } finally { art.adopt({ revision: '', images: [] }); f.dispose(); }
});

test('the bank is its own tab, and each operation keeps to the amounts and eligibility the ruleset publishes', () => {
  const f = fixture();
  try {
    const action = (name, label, overrides) => ({ action: name, label, available: true, takesAmount: true, minimum: 1, maximum: 500, refusal: null, ...overrides });
    f.publish({ inventory: { gridCapacity: 80,
      revision: '11:1', message: '', equipmentChange: null, slots: [], items: [], categories: [],
      bank: { currentRegion: 17, currentRegionName: 'Daggerfall', currentBalance: '500', maximumNewLoan: '1000', loan: null,
        accounts: [{ region: 17, regionName: 'Daggerfall', gold: '500' }, { region: 20, regionName: 'Glenpoint', gold: '0' }],
        actions: [
          action('currency-deposit-gold', 'Deposit gold', { available: false, minimum: 0, maximum: 0, refusal: 'You carry no gold to deposit.' }),
          action('currency-withdraw-gold', 'Withdraw gold'),
          action('currency-deposit-letters', 'Deposit all letters of credit', { takesAmount: false, minimum: 0, maximum: 0 }),
          action('bank-transfer', 'Transfer to another region'),
        ] },
    } });
    const bankTab = f.root.querySelector('[data-inventory-tab="bank"]');
    assert.ok(bankTab);
    const bank = f.root.querySelector('.dagger-bank');
    assert.equal(bank.hidden, true);
    bankTab.click();
    assert.equal(bank.hidden, false);
    assert.equal(f.root.querySelector('.dagger-inventory-pack').hidden, true);
    assert.match(bank.textContent, /Daggerfall: 500 gold/);
    const row = name => bank.querySelector(`[data-bank-operation="${name}"]`);
    // A closed operation says why, and its own amount and button are disabled.
    assert.equal(row('currency-deposit-gold').querySelector('[data-bank-action]').disabled, true);
    assert.equal(row('currency-deposit-gold').querySelector('.dagger-bank-refusal').textContent, 'You carry no gold to deposit.');
    // Each operation has its own amount, bounded by the published limits.
    const withdraw = row('currency-withdraw-gold').querySelector('.dagger-stepper input');
    assert.equal(withdraw.max, '500');
    withdraw.value = '900';
    withdraw.dispatchEvent(new window.Event('change', { bubbles: true }));
    assert.equal(withdraw.value, '500', 'An amount past the published bound is brought back to it.');
    row('currency-withdraw-gold').querySelector('[data-bank-action]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'currency-withdraw-gold', amount: 500 });
    const transfer = row('bank-transfer').querySelector('.dagger-stepper input');
    transfer.value = '50';
    transfer.dispatchEvent(new window.Event('change', { bubbles: true }));
    assert.deepEqual([...row('bank-transfer').querySelectorAll('option')].map(option => option.textContent), ['Glenpoint']);
    row('bank-transfer').querySelector('[data-bank-action]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'bank-transfer', amount: 50, destination: 20 });
    assert.equal(row('currency-deposit-letters').querySelector('.dagger-stepper'), null, 'An operation without an amount has no stepper.');
    row('currency-deposit-letters').querySelector('[data-bank-action]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'currency-deposit-letters' });
    // Leaving the bank takes its tab away and shows the pack again.
    f.publish({ inventory: { gridCapacity: 80, revision: '11:2', message: '', equipmentChange: null, slots: [], items: [], categories: [], bank: null } });
    assert.equal(f.root.querySelector('[data-inventory-tab="bank"]'), null);
    assert.equal(f.root.querySelector('.dagger-inventory-pack').hidden, false);
  } finally { f.dispose(); }
});

test('Escape toggles the menu from any panel, and a pointer lock lost in play opens it', () => {
  const f = fixture();
  try {
    f.publish({});
    const menu = f.root.querySelector('.dagger-menu');
    const escape = () => document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    escape();
    assert.equal(menu.open, true);
    f.root.querySelector('[data-action="inventory"]').click();
    escape();
    assert.equal(menu.open, false, 'Escape closes the menu from inside a panel.');
    // Under pointer lock the browser spends Escape on releasing the lock; the release opens the menu.
    let locked = f.root;
    Object.defineProperty(document, 'pointerLockElement', { configurable: true, get: () => locked });
    document.dispatchEvent(new window.Event('pointerlockchange'));
    locked = null;
    document.dispatchEvent(new window.Event('pointerlockchange'));
    assert.equal(menu.open, true);
  } finally { delete document.pointerLockElement; f.dispose(); }
});

test('a conversation opening under pointer lock does not open the menu when the host releases the lock inside showModal', () => {
  const f = fixture();
  const showModal = window.HTMLDialogElement.prototype.showModal;
  try {
    f.publish({});
    let locked = f.root;
    Object.defineProperty(document, 'pointerLockElement', { configurable: true, get: () => locked });
    document.dispatchEvent(new window.Event('pointerlockchange'));
    // The window's host releases the lock when a modal takes focus from the world, before the page has re-decided its mode.
    window.HTMLDialogElement.prototype.showModal = function () {
      this.open = true;
      if (locked) { locked = null; document.dispatchEvent(new window.Event('pointerlockchange')); }
    };
    f.publish({ activation: { message: '', applied: true, dialogue: { ...TALK, revision: 'talk-1', targetLabel: 'A townsperson',
      greeting: 'Hello.', tone: 'normal', question: null, reply: null, topics: [{ id: 'news', label: 'Any news?' }], diagnostics: [] } } });
    assert.equal(f.root.querySelector('.dagger-dialogue').open, true);
    assert.equal(f.root.querySelector('.dagger-menu').open, false, 'The lock went to the conversation, not to a request for the menu.');
  } finally { window.HTMLDialogElement.prototype.showModal = showModal; delete document.pointerLockElement; f.dispose(); }
});

test('the loading screen draws its title, phase and bar, measured or moving, and closes when the work is done', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'playing' });
    const screen = f.root.querySelector('.dagger-loading');
    const bar = screen.querySelector('[role="progressbar"]');
    assert.equal(screen.open, false);

    // A journey of two measured phases: the screen opens on the first at an empty bar.
    f.loading({ title: 'Travelling to Daggerfall', label: 'Reading Daggerfall', step: 0, steps: 2, fraction: 0 });
    assert.equal(screen.open, true);
    assert.equal(screen.querySelector('#dagger-loading-title').textContent, 'Travelling to Daggerfall');
    assert.equal(screen.querySelector('.dagger-loading-label').textContent, 'Reading Daggerfall');
    assert.equal(bar.classList.contains('is-indeterminate'), false);
    assert.equal(bar.getAttribute('aria-valuenow'), '0');
    assert.equal(bar.querySelector('.dagger-loading-fill').style.width, '0%');
    // The bar advances with the phases.
    f.loading({ title: 'Travelling to Daggerfall', label: 'Travelling to Daggerfall', step: 1, steps: 2, fraction: 0.5 });
    assert.equal(screen.querySelector('.dagger-loading-label').textContent, 'Travelling to Daggerfall');
    assert.equal(bar.getAttribute('aria-valuenow'), '50');
    assert.equal(bar.getAttribute('aria-valuetext'), 'Travelling to Daggerfall, step 2 of 2');
    assert.equal(bar.querySelector('.dagger-loading-fill').style.width, '50%');

    // Work that measures nothing shows a moving bar with its phase, never a made-up percentage.
    f.loading({ title: 'Entering the Temple of Kynareth', label: 'Entering the Temple of Kynareth', step: 0, steps: 1, fraction: null });
    assert.equal(bar.classList.contains('is-indeterminate'), true);
    assert.equal(bar.hasAttribute('aria-valuenow'), false);
    assert.equal(bar.getAttribute('aria-valuetext'), 'Entering the Temple of Kynareth');
    assert.equal(bar.querySelector('.dagger-loading-fill').style.width, '');

    f.loading(null);
    assert.equal(screen.open, false);
  } finally { f.dispose(); }
});

test('the loading screen takes focus and holds every key and pad press until the work is done, then play takes its input back', async () => {
  const f = fixture();
  const key = code => document.dispatchEvent(new KeyboardEvent('keydown', { code, key: code, bubbles: true, cancelable: true }));
  try {
    developer.liveDebug = true; developer.shells.length = 0;
    f.publish({ mode: 'playing' });
    assert.equal(f.modes.at(-1), 'gameplay');
    f.loading({ title: 'Entering Privateer\'s Hold', label: 'Reading Privateer\'s Hold', step: 0, steps: 2, fraction: 0 });
    const screen = f.root.querySelector('.dagger-loading');
    assert.equal(f.modes.at(-1), 'interface', 'The screen holds the cursor, so play takes no input under it.');
    assert.equal(document.activeElement, screen, 'Focus rests on the screen, which has no controls.');

    // Nothing under the screen or over it answers: not the menu, not the developer tools, not the pad.
    const sent = f.actions.length;
    for (const code of ['Escape', 'Backquote', 'Enter', 'KeyI']) key(code);
    for (const button of ['button-0', 'button-1', 'button-9', 'button-8']) f.pad(button);
    await new Promise(resolve => setTimeout(resolve, 0));
    assert.equal(f.root.querySelector('.dagger-menu').open, false);
    assert.equal(developer.shells.length, 0);
    assert.equal(f.actions.length, sent, 'No action reaches the product while it loads.');
    assert.equal(screen.open, true);
    assert.equal(document.activeElement, screen);
    // Escape cannot dismiss the work.
    const cancel = new window.Event('cancel', { cancelable: true });
    screen.dispatchEvent(cancel);
    assert.equal(cancel.defaultPrevented, true);

    // The work ends: play takes focus (and the pointer) back without a click.
    const focusesBefore = f.focuses.length;
    f.loading(null);
    assert.equal(screen.open, false);
    assert.equal(f.modes.at(-1), 'gameplay');
    assert.ok(f.focuses.length > focusesBefore, 'Gameplay focus is taken back at once.');
  } finally { developer.liveDebug = false; f.dispose(); }
});

test('a loading screen over an open menu holds the menu shortcuts of the pad and the keys, so the menu is as it was when loading ends', () => {
  const f = fixture();
  const key = code => document.dispatchEvent(new KeyboardEvent('keydown', { code, key: code, bubbles: true, cancelable: true }));
  try {
    // A load or a journey starts from the menu: it is open when the screen goes up.
    f.publish({ mode: 'playing' });
    key('Escape');
    const menu = f.root.querySelector('.dagger-menu');
    assert.equal(menu.open, true);
    f.loading({ title: 'Loading the saved game', label: 'Restoring the saved world', step: 0, steps: 2, fraction: 0 });
    const screen = f.root.querySelector('.dagger-loading');
    const panel = menu.className;
    const sent = f.actions.length;

    // Start closes the menu, Select and Y open its panels, X its context menu, A and B act in it: none reaches it.
    for (const button of ['button-9', 'button-8', 'button-3', 'button-2', 'button-0', 'button-1', 'button-4', 'button-5', 'button-13']) f.pad(button);
    for (const code of ['Escape', 'KeyI', 'Tab', 'ArrowDown']) key(code);
    assert.equal(screen.open, true);
    assert.equal(menu.open, true, 'The menu under the screen stays open.');
    assert.equal(menu.className, panel, 'It shows the same panel.');
    assert.equal(f.actions.length, sent, 'No action reaches the product while it loads.');
    assert.equal(document.activeElement, screen);

    f.loading(null);
    assert.equal(screen.open, false);
    assert.equal(menu.open, true);
  } finally { f.dispose(); }
});

test('the developer key opens the developer tools only when the host serves live-debug, and closing them gives play its input back', async () => {
  const f = fixture();
  const key = () => document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Backquote', bubbles: true, cancelable: true }));
  const settle = () => new Promise(resolve => setTimeout(resolve, 0));
  try {
    f.publish({ mode: 'playing' });
    developer.liveDebug = false; developer.shells.length = 0;
    key(); await settle();
    assert.equal(developer.shells.length, 0, 'Without live-debug no shell is mounted.');
    assert.equal(f.modes.at(-1), 'gameplay', 'Gameplay keeps its input.');
    const note = f.root.querySelector('.dagger-developer-note');
    assert.equal(note.hidden, false);
    assert.match(note.textContent, /--live-debug/);
    assert.equal(f.root.querySelector('.dagger-developer').contains(f.root.querySelector('.dagger-hud')), false, 'The tools live outside the game shell.');

    developer.liveDebug = true;
    key(); await settle();
    const shell = developer.shells.at(-1);
    assert.equal(shell.isOpen, true);
    assert.equal(note.hidden, true);
    assert.deepEqual(shell.options.panels.map(panel => panel.kind), ['product', 'tunables', 'console', 'product', 'product', 'product', 'product', 'view', 'scene', 'metrics']);
    assert.equal(shell.options.panels[0].title, 'Dagger');
    assert.equal(shell.options.panels[1].title, 'Workbench');
    assert.equal(shell.options.panels[3].title, 'Commands');
    assert.equal(shell.options.panels[4].title, 'Social');
    assert.equal(shell.options.panels[5].title, 'Board');
    assert.equal(shell.options.panels[6].title, 'Moves');
    // The view pane opens on the player and keeps its own valid framings.
    assert.equal(shell.options.panels[7].options.subject, 'target player');
    assert.equal(shell.options.panels[7].options.framings, undefined);
    assert.equal(f.modes.at(-1), 'interface', 'The open tools hold the cursor, so play stops taking input.');

    // Closing (the key again, or the shell's own Close) gives gameplay its input back at once, and the workbench's
    // motion viewer gives the hands back what they wield.
    const focusesBefore = f.focuses.length;
    developer.commands.length = 0;
    key(); await settle();
    assert.equal(shell.isOpen, false);
    assert.deepEqual(developer.commands, ['held.motion.off']);
    assert.equal(f.modes.at(-1), 'gameplay');
    assert.ok(f.focuses.length > focusesBefore, 'Gameplay focus is taken back without a click.');

    // The menu's Developer tools entry closes the menu and opens the tools beside play.
    const menu = f.root.querySelector('.dagger-menu');
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(menu.open, true);
    f.root.querySelector('[data-action="debug"]').click(); await settle();
    assert.equal(menu.open, false);
    assert.equal(developer.shells.at(-1).isOpen, true);
    developer.shells.at(-1).close();
    assert.equal(f.modes.at(-1), 'gameplay');

    // Whatever left the Engine's view in interface without this page asking, leaving the Escape menu puts play
    // back in gameplay and takes the lock again.
    f.modes.push('interface');
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(menu.open, true);
    const focusesBeforeLeaving = f.focuses.length;
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(menu.open, false);
    assert.equal(f.modes.at(-1), 'gameplay');
    assert.equal(f.focuses.at(-1), 'gameplay');
    assert.ok(f.focuses.length > focusesBeforeLeaving, 'Leaving the menu takes gameplay focus, and with it the lock.');
  } finally { developer.liveDebug = false; f.dispose(); }
});

test('the Commands panel lists every catalogue command with its parameters and description, narrowed as you type', async () => {
  const dom = new JSDOM('<!doctype html><div id="root"></div>');
  for (const key of ['window', 'document', 'Element', 'HTMLElement', 'HTMLInputElement', 'KeyboardEvent', 'Event']) globalThis[key] = dom.window[key];
  const settle = () => new Promise(resolve => setTimeout(resolve, 0));
  developer.liveDebug = true; developer.shells.length = 0; developer.commands.length = 0;
  developer.catalog = [
    { name: 'world.goto', description: 'Developer: walk the player to a target.', parameters: [{ name: 'target', type: 'string' }] },
    { name: 'actor.inspect', description: 'Developer: one actor as JSON.', parameters: [{ name: 'actor', type: 'string' }] },
    { name: 'engine.time.mode', description: 'Hold or run the Engine clock.', parameters: [{ name: 'mode', type: 'string' }] },
  ];
  const tools = developerTools.mountDeveloperTools(document.getElementById('root'), { viewport: {} }, { onChange() {} });
  try {
    await tools.toggle();
    const element = document.createElement('div');
    developer.shells.at(-1).options.panels.find(panel => panel.title === 'Commands').mount(element);
    await settle();
    const shown = () => [...element.querySelectorAll('dt')].filter(term => !term.hidden).map(term => term.textContent);
    assert.deepEqual(shown(), ['actor.inspect actor:string', 'engine.time.mode mode:string', 'world.goto target:string']);
    assert.equal(element.querySelector('dd').textContent, 'Developer: one actor as JSON.');
    assert.equal(element.querySelector('output').textContent, '3 of 3 commands');

    const filter = element.querySelector('input');
    filter.value = 'developer  JSON';
    filter.dispatchEvent(new Event('input'));
    assert.deepEqual(shown(), ['actor.inspect actor:string']);
    assert.equal(element.querySelector('dt').nextElementSibling.hidden, false, 'A shown command keeps its description.');
    assert.equal(element.querySelector('output').textContent, '1 of 3 commands');
    filter.value = 'world.';
    filter.dispatchEvent(new Event('input'));
    assert.deepEqual(shown(), ['world.goto target:string']);
    assert.deepEqual(developer.commands, [], 'Reading the help runs nothing.');
  } finally { tools.dispose(); developer.catalog = []; developer.liveDebug = false; }
});

test('the Dagger developer panel pauses and steps held time, flies the observer camera and turns overlay sets on through debug commands', async () => {
  const dom = new JSDOM('<!doctype html><div id="root"></div>');
  for (const key of ['window', 'document', 'Element', 'HTMLElement', 'HTMLInputElement', 'KeyboardEvent', 'Event']) globalThis[key] = dom.window[key];
  const settle = () => new Promise(resolve => setTimeout(resolve, 0));
  developer.liveDebug = true; developer.commands.length = 0; developer.shells.length = 0;
  developer.answers = {
    'world.overlays': JSON.stringify({ sets: [{ name: 'people', on: false }, { name: 'player', on: true }] }),
    'playtest.observe': JSON.stringify({ player: { viewpoint: { x: 1, y: 2, z: 3 }, yawDegrees: 0, pitchDegrees: 0 } }),
    'engine.inspect.overlay': JSON.stringify({ on: true, collision: { radius: 8 }, sets: [] }),
    'hud.readout': JSON.stringify({ on: true }),
    'engine.inspect.collision': JSON.stringify({ lines: 177, omitted: 0, colliders: [
      { kind: 'static-mesh', content: 'worldrpg/imports/world-blocks/rmb/resial05-rmb/exterior.rspatial', instance: 1, lines: 177 },
      { kind: 'character', lines: 12 }] }),
  };
  const root = document.getElementById('root');
  const tools = developerTools.mountDeveloperTools(root, { viewport: { anchor: () => () => {} } }, { onChange() {} });
  try {
    await tools.toggle();
    const element = document.createElement('div');
    root.append(element);
    const panel = developer.shells.at(-1).options.panels[0].mount(element);
    await settle();
    const button = label => [...element.querySelectorAll('button')].find(control => control.textContent.startsWith(label));

    button('Pause').click(); button('Step 0.1 s').click(); button('Resume').click(); await settle();
    assert.deepEqual(developer.commands.filter(command => command.startsWith('engine.time')),
      ['engine.time.mode manual', 'engine.time.advance 100', 'engine.time.mode realtime']);

    // The ruleset's sets are listed with their state, beside the Engine's own; a box builds and shows a set.
    assert.deepEqual([...element.querySelectorAll('[data-overlay]')].map(box => [box.dataset.overlay, box.checked]),
      [['people', false], ['player', true], ['probe', false], ['inspect.targets', false]]);
    const people = element.querySelector('[data-overlay="people"]');
    people.checked = true; people.dispatchEvent(new window.Event('change')); await settle();
    assert.deepEqual(developer.commands.slice(-2), ['world.overlay-on people', 'engine.inspect.overlay show set people']);
    people.checked = false; people.dispatchEvent(new window.Event('change')); await settle();
    assert.deepEqual(developer.commands.slice(-2), ['world.overlay-off people', 'engine.inspect.overlay hide set people']);
    const targets = element.querySelector('[data-overlay="inspect.targets"]');
    targets.checked = true; targets.dispatchEvent(new window.Event('change')); await settle();
    assert.deepEqual(developer.commands.slice(-2), ['inspect.targets', 'engine.inspect.overlay show set inspect.targets']);

    // The input readout opens as the ruleset keeps it now, and turns off and on through its commands.
    const readout = element.querySelector('[data-readout]');
    assert.equal(readout.checked, true);
    readout.checked = false; readout.dispatchEvent(new window.Event('change')); await settle();
    assert.equal(developer.commands.at(-1), 'hud.readout-off');
    readout.checked = true; readout.dispatchEvent(new window.Event('change')); await settle();
    assert.equal(developer.commands.at(-1), 'hud.readout-on');

    // Collision opens as the Engine draws it now (8 m), turns off and on at a chosen radius, and lists what it drew.
    const collision = element.querySelector('[data-collision]');
    const radius = element.querySelector('input[aria-label="Collision radius in metres"]');
    assert.equal(collision.checked, true);
    assert.equal(radius.value, '8');
    collision.checked = false; collision.dispatchEvent(new window.Event('change')); await settle();
    assert.equal(developer.commands.at(-1), 'engine.inspect.overlay hide collision');
    radius.value = '20'; collision.checked = true; collision.dispatchEvent(new window.Event('change')); await settle();
    assert.equal(developer.commands.at(-1), 'engine.inspect.overlay show collision 20');
    radius.value = '30'; radius.dispatchEvent(new window.Event('change')); await settle();
    assert.equal(developer.commands.at(-1), 'engine.inspect.overlay show collision 30');
    button('List colliders here').click(); await settle();
    assert.equal(developer.commands.at(-1), 'engine.inspect.collision 30');
    assert.match(element.querySelector('.dagger-developer-status').textContent, /2 colliders, 177 lines:\nstatic-mesh worldrpg\/imports\/world-blocks\/rmb\/resial05-rmb\/exterior\.rspatial.*\ncharacter instance \?/s);

    // The free camera starts at the player's eye and flies by key; the player never moves.
    button('Free camera').click(); await settle(); await settle();
    assert.equal(developer.commands.at(-1), 'engine.renderer.camera 1 2 3 0 0');
    element.dispatchEvent(new KeyboardEvent('keydown', { code: 'KeyW', bubbles: true, cancelable: true })); await settle();
    assert.equal(developer.commands.at(-1), 'engine.renderer.camera 1 2 2.5 0 0');
    element.dispatchEvent(new KeyboardEvent('keydown', { code: 'KeyR', bubbles: true, cancelable: true })); await settle();
    assert.equal(developer.commands.at(-1), 'engine.renderer.camera 1 2.5 2.5 0 0');
    assert.equal(developer.commands.some(command => command.startsWith('world.') && !command.startsWith('world.overlay')), false);
    // Closing the panel hands the camera back to the player.
    panel.dispose(); await settle();
    assert.equal(developer.commands.at(-1), 'engine.renderer.camera none');
  } finally { tools.dispose(); developer.liveDebug = false; developer.answers = {}; }
});

test('the Social developer panel renders runtime households, Great Houses, wavefronts, player law, and selected actor breakdown', async () => {
  const dom = new JSDOM('<!doctype html><div id="root"></div>');
  for (const key of ['window', 'document', 'Element', 'HTMLElement', 'HTMLInputElement', 'HTMLSelectElement', 'KeyboardEvent', 'Event']) globalThis[key] = dom.window[key];
  const settle = () => new Promise(resolve => setTimeout(resolve, 0));
  developer.liveDebug = true; developer.commands.length = 0; developer.shells.length = 0;
  developer.answers = {
    'social.site': JSON.stringify({
      day: 4, worldSocialSeed: 42,
      site: { region: 17, regionName: 'Daggerfall', index: 0, name: 'Daggerfall' },
      loadedPeople: [
        { durableId: 501, name: 'Maren Holt', role: 'shop', familyId: 'fam:local:r17:s0:x1y1b0', scope: 'local', reactionTotal: -20, inBloodFeud: true, vouchCount: 1, ledgerUntouched: false },
      ],
      households: [
        { familyId: 'fam:local:r17:s0:x1y1b0', label: 'Holt Household', scope: 'local', standingDelta: -20, inBloodFeud: true, loadedMembers: [{ durableId: 501, name: 'Maren Holt', role: 'shop' }] },
      ],
      localOffices: [
        { kind: 'WatchCaptain', title: 'Watch Captain of Daggerfall', displayName: 'Captain Vance', familyId: null, isVacant: false, isOverridden: false },
      ],
    }),
    'social.region': JSON.stringify({
      day: 4, region: 17, regionName: 'Daggerfall',
      ruler: { displayName: 'King Gothryd', title: 'King', familyId: 'fam:dynasty:daggerfall', hasLivingHolder: true },
      greatHouses: [
        { familyId: 'fam:house:r17:0', label: 'House Valen (Daggerfall)', arrivedStandingDelta: -20, inBloodFeud: true, heldOffices: [{ siteName: 'Daggerfall', title: 'Court Factor', displayName: 'Lady Seraphina', isVacant: false, isOverridden: false }] },
      ],
      boardSeats: [{ seatId: 'crown:daggerfall', seatName: 'Crown of Daggerfall', displayName: 'King Gothryd', isVacant: false, isOverridden: false }],
      officeOverrides: [],
    }),
    'social.player': JSON.stringify({
      day: 4, actorLedgerCount: 2, activeRegion: 17, activeRegionName: 'Daggerfall', activeRegionReputation: -15, wantedInActiveRegion: true, banishedInActiveRegion: false,
      regionalReputations: [{ region: 17, regionName: 'Daggerfall', reputation: -15, wanted: true, banished: false }],
      factionStandings: [{ factionId: 368, name: 'Knights of the Dragon', reputation: 12 }],
      affiliations: [{ faction: 'Knights of the Dragon', rank: 1, reputation: 12 }],
      law: {
        banishedRegions: [],
        pendingChargeCount: 1,
        pendingCharges: [{ operationId: 'op:1', crime: 'Murder', region: 17, regionName: 'Daggerfall', reported: true, gameMinute: 120 }],
        legalResponses: [{ id: 'case:1', region: 17, regionName: 'Daggerfall', phase: 'Court', chargeCount: 1, fine: 500, prisonDays: 10 }],
        incidentCount: 1,
        reportedIncidentCount: 1,
        recentIncidents: [{ crime: 'Murder', region: 17, reported: true, disposition: null, gameMinute: 120 }],
      },
      vouches: [{ targetDurableId: 501, targetName: 'Maren Holt', referrerName: 'Bram Holt', referrerFamilyId: 'fam:local:r17:s0:x1y1b0', kind: 'Trade', issuedDay: 3 }],
    }),
    'world.conditions': JSON.stringify({ gateScrutiny: 'elevated', watchChallenge: true, conditions: [{ tokenId: 'cond:1', kind: 'crime-crackdown', severity: 2 }] }),
    'world.word-spread': JSON.stringify({ minute: 120, wavefronts: [{ eventId: 'wf:1', kind: 'HouseholdStanding', delta: -20, familyId: 'fam:house:r17:0', intercepted: false, statusAtActiveSite: 'InstantBubble', remainingMinutes: 0 }] }),
    'world.dispatches': JSON.stringify({ dispatches: [{ dispatchId: 'd:1', seatId: 'crown:daggerfall', actionKind: 'border-posture', status: 'InTransit', destinationRegion: 23 }] }),
    'actor.inspect target': JSON.stringify({
      durableId: 501, kind: 'static-npc',
      social: {
        displayName: 'Maren Holt', familyId: 'fam:local:r17:s0:x1y1b0', householdLabel: 'Holt Household', scope: 'local',
        reaction: { factionId: 0, factionName: null, factionReputation: 0, personalReputation: 0, actorDisposition: -20, vouchBonus: 0, total: -20, householdStanding: -20, inBloodFeud: true },
        access: { prominence: 'Ordinary', allowed: false, requiredReach: 0, achievedReach: 0, skillSkip: 1, homeBonus: 0, hasDepositWaiver: false, denialReason: "Maren Holt's household holds a blood feud against you." },
        vouches: [{ referrerDurableId: 502, referrerName: 'Bram Holt', referrerFamilyId: 'fam:local:r17:s0:x1y1b0', kind: 'Trade', issuedDay: 3, trusted: true }],
        ledger: { untouched: false, met: true, lastFavourDay: null, familyIdCleared: false, personalDispositionDelta: 0, dirtySections: ['social'], witnessedCrimes: [] },
        localKin: [{ durableId: 502, name: 'Bram Holt' }],
      },
    }),
    'actor.inspect 501': JSON.stringify({
      durableId: 501, kind: 'static-npc',
      social: {
        displayName: 'Maren Holt', familyId: 'fam:local:r17:s0:x1y1b0', householdLabel: 'Holt Household', scope: 'local',
        reaction: { factionId: 0, factionName: null, factionReputation: 0, personalReputation: 0, actorDisposition: -20, vouchBonus: 0, total: -20, householdStanding: -20, inBloodFeud: true },
        access: { prominence: 'Ordinary', allowed: false, requiredReach: 0, achievedReach: 0, skillSkip: 1, homeBonus: 0, hasDepositWaiver: false, denialReason: "Maren Holt's household holds a blood feud against you." },
        vouches: [],
        ledger: { untouched: true, met: false, lastFavourDay: null, familyIdCleared: false, personalDispositionDelta: 0, dirtySections: [], witnessedCrimes: [] },
        localKin: [],
      },
    }),
  };
  const root = document.getElementById('root');
  const tools = developerTools.mountDeveloperTools(root, { viewport: { anchor: () => () => {} } }, { onChange() {} });
  try {
    await tools.toggle();
    const element = document.createElement('div');
    root.append(element);
    const panel = developer.shells.at(-1).options.panels.find(p => p.title === 'Social').mount(element);
    await settle(); await settle();

    assert.match(element.querySelector('.dagger-developer-status').textContent, /Daggerfall.*Day 4.*1 loaded.*Ledger 2/);
    assert.match(element.querySelector('[data-social-section="actor"] pre').textContent, /BLOOD FEUD/);
    assert.match(element.querySelector('[data-social-section="actor"] pre').textContent, /Bram Holt/);
    assert.match(element.querySelector('[data-social-section="site"] pre').textContent, /Holt Household.*-20.*BLOOD FEUD/);
    assert.match(element.querySelector('[data-social-section="region"] pre').textContent, /House Valen.*-20.*BLOOD FEUD/);
    assert.match(element.querySelector('[data-social-section="world"] pre').textContent, /fam:house:r17:0.*-20/);
    assert.match(element.querySelector('[data-social-section="player"] pre').textContent, /WANTED.*Knights of the Dragon/s);
    assert.match(element.querySelector('[data-social-section="player"] pre').textContent, /Pending Charges \(1\).*Murder in Daggerfall/s);
    assert.match(element.querySelector('[data-social-section="player"] pre').textContent, /Active Legal Responses \(1\).*Court.*fine=500/s);

    const select = element.querySelector('select[aria-label="Inspect actor"]');
    select.value = '501';
    select.dispatchEvent(new Event('change'));
    await settle();
    assert.equal(developer.commands.at(-1), 'actor.inspect 501');
    assert.match(element.querySelector('[data-social-section="actor"] pre').textContent, /untouched \(0 bytes\)/);
    panel.dispose();
  } finally { tools.dispose(); developer.liveDebug = false; developer.answers = {}; }
});

test('the Board developer panel draws the table at a glance, the seats, supply cuts, recent turns and the chosen seat', async () => {
  const dom = new JSDOM('<!doctype html><div id="root"></div>');
  for (const key of ['window', 'document', 'Element', 'HTMLElement', 'HTMLInputElement', 'HTMLSelectElement', 'KeyboardEvent', 'Event']) globalThis[key] = dom.window[key];
  const settle = () => new Promise(resolve => setTimeout(resolve, 0));
  developer.liveDebug = true; developer.commands.length = 0; developer.shells.length = 0;
  const seat = (id, name, extra = {}) => ({
    id, name, kind: 'Crown', holder: `${id}-holder`, playsAs: null, worldHolder: null, prestige: 10, coin: 3, favour: 2, force: 4,
    plan: null, reserves: null, contestedWeeks: 0, reservesCut: false, arbiter: false, piecesLeft: 5, grudges: 0, ...extra,
  });
  const clock = { turn: 9, day: 65, lastTurnDay: 63, nextTurnDay: 70, nextTurnDate: '7/3/405' };
  developer.answers = {
    'board.state': JSON.stringify({
      ...clock, leader: 'daggerfall',
      seats: [
        seat('daggerfall', 'Daggerfall', { prestige: 40, worldHolder: 'King Gothryd', plan: 'take betony' }),
        seat('sentinel', 'Sentinel', { holder: 'vacant:sentinel', playsAs: 'queen-akorithi' }),
        seat('wayrest', 'Wayrest', { reserves: 'wayrest', reservesCut: true }),
        seat('empire', 'The Empire', { kind: 'Power', arbiter: true }),
      ],
      relations: [{ a: 'daggerfall', b: 'wayrest', value: 2 }],
      wars: [{ id: 'war-1', a: 'daggerfall', b: 'sentinel', aim: 'Conquest', alliesOfA: [], alliesOfB: [], started: 5, wearinessOfA: 1, wearinessOfB: 2, firstLoss: null }],
      truces: [], feuds: [],
      agreements: [{ id: 'deal-1', proposer: 'wayrest', gives: 'Grain', partner: 'empire', asks: 'Coin', start: 3, end: 29 }],
      regions: [
        { id: 'betony', name: 'Betony', catalogRegion: 19, capital: false, allegiance: 'daggerfall', control: 2, prosperity: 3, order: 2, supply: 'Cut', cutWeeks: 3,
          influence: { daggerfall: 2, sentinel: 1 }, offices: { Factor: 'daggerfall' }, conditions: [{ kind: 'WarFront', detail: 'daggerfall,sentinel', magnitude: 2, source: null, end: 12 }], town: 'Betony Hamlet' },
        { id: 'wayrest', name: 'Wayrest', catalogRegion: 23, capital: true, allegiance: 'wayrest', control: 4, prosperity: 4, order: 3, supply: 'Relieved', cutWeeks: 0,
          influence: {}, offices: {}, conditions: [], town: 'Wayrest' },
      ],
      arbiters: [{ seat: 'empire', arbitration: -6, warsInForce: 1 }],
      pending: [{ id: '9-daggerfall', seat: 'daggerfall', card: 'march-on', targets: ['betony'], played: 9, arrives: 11, courier: { status: 'InTransit', expectedArrivalMinute: 100000 } }],
      queued: ['HolderChanged { Seat = sentinel, Holder = vacant:sentinel }'],
      arcs: [{ kind: 'War', key: 'war-1', subjects: ['daggerfall', 'sentinel'], started: 5, peaked: false, settles: null }],
    }),
    'board.turns': JSON.stringify({
      ...clock, kept: 1,
      turns: [{
        turn: 9, day: 63,
        nudges: [{ nudge: 'QuestOutcome mages-guild [betony] Influence 1', outcome: 'Applied', changes: ['betony influence:mages-guild: 0 -> 1'] }],
        upkeep: { changes: [] }, world: { card: 'storms', region: 'betony', actor: null, changes: [] }, arrivals: [],
        moves: [{ id: '9-daggerfall', seat: 'daggerfall', plan: 'take betony', card: 'march-on', targets: ['betony'], score: 12, visibility: 'Public', origin: 'daggerfall', arrives: 11,
          alternatives: ['garrison daggerfall (8)'], changes: ['daggerfall force: 4 -> 2'], courier: { status: 'InTransit', expectedArrivalMinute: 100000 } }],
        wars: { changes: [] }, chronicle: [{ kind: 'War', phase: 'Peak', subjects: ['daggerfall', 'sentinel'], headlineKey: 'politics.arc.war.peak' }],
      }],
    }),
    'board.seat daggerfall': JSON.stringify({
      ...clock, id: 'daggerfall', name: 'Daggerfall', kind: 'Crown', holder: 'king-gothryd', playsAs: null,
      world: { displayName: 'King Gothryd', castId: 'king-gothryd', vacant: false, officeFactionId: 201 },
      persona: { goals: { Take: 3 }, families: { Force: 1 }, risk: 2 }, agenda: ['take betony'], plan: { goal: 'take betony', since: 4, baseline: 1 },
      prestige: 40, coin: 3, favour: 2, force: 4, grants: [], reserves: null, contestedWeeks: 0, reservesCut: false, arbiter: false,
      grudges: [{ against: 'sentinel', until: 20 }], others: [{ seat: 'sentinel', relation: -3, helpedThem: 0, helpedUs: 0, grudgeHeld: true }],
      deck: { hand: ['garrison', 'march-on'], drawPile: 8, discard: 2 }, court: [], boons: [], piecesPlaced: 4, piecesLeft: 5, footholds: 7,
      regionsHeld: ['betony'], officesHeld: ['betony:factor'],
    }),
    'board.seat sentinel': JSON.stringify({
      ...clock, id: 'sentinel', name: 'Sentinel', kind: 'Crown', holder: 'vacant:sentinel', playsAs: 'queen-akorithi',
      world: { displayName: null, castId: null, vacant: true, officeFactionId: 204 },
      persona: { goals: {}, families: {}, risk: 0 }, agenda: [], plan: null, prestige: 10, coin: 3, favour: 2, force: 4, grants: [], reserves: null,
      contestedWeeks: 0, reservesCut: false, arbiter: false, grudges: [], others: [], deck: { hand: [], drawPile: 0, discard: 0 }, court: [], boons: [],
      piecesPlaced: 0, piecesLeft: 5, footholds: 0, regionsHeld: [], officesHeld: [],
    }),
  };
  const root = document.getElementById('root');
  const tools = developerTools.mountDeveloperTools(root, { viewport: { anchor: () => () => {} } }, { onChange() {} });
  try {
    await tools.toggle();
    const element = document.createElement('div');
    root.append(element);
    const panel = developer.shells.at(-1).options.panels.find(p => p.title === 'Board').mount(element);
    await settle(); await settle(); await settle();

    assert.match(element.querySelector('.dagger-developer-status').textContent, /Turn 9.*next turn day 70 \(7\/3\/405\).*leader Daggerfall.*1 wars.*1 trade/);
    // The grid: war between the two crowns, trade between Wayrest and the Empire, a relation sign otherwise; the leader starred.
    assert.equal(element.querySelector('td[data-pair="daggerfall|sentinel"]').dataset.state, 'war');
    assert.equal(element.querySelector('td[data-pair="sentinel|daggerfall"]').textContent, 'W');
    assert.equal(element.querySelector('td[data-pair="wayrest|empire"]').dataset.state, 'trade');
    assert.equal(element.querySelector('td[data-pair="daggerfall|wayrest"]').textContent, '+2');
    assert.ok(element.querySelector('th[data-seat="daggerfall"][data-leader]'));
    assert.match(element.querySelector('[data-board-supply]').textContent, /Cut off \(1\): Betony 3w.*Relieved by trade \(1\): Wayrest.*Reserves cut: Wayrest/s);
    assert.match(element.querySelector('[data-board-section="seats"] pre').textContent, /\* Daggerfall: prestige 40.*world: King Gothryd.*plan take betony/s);
    assert.match(element.querySelector('[data-board-section="seats"] pre').textContent, /vacant:sentinel \(regency, plays as queen-akorithi\)/);
    assert.match(element.querySelector('[data-board-section="diplomacy"] pre').textContent, /Daggerfall vs Sentinel for conquest.*Wayrest gives Grain to The Empire for Coin.*arbitration -6/s);
    assert.match(element.querySelector('[data-board-section="regions"] pre').textContent, /Betony \[r19 Betony Hamlet\]: daggerfall.*Cut 3w.*WarFront\(daggerfall,sentinel\) 2/s);
    assert.match(element.querySelector('[data-board-section="turns"] pre').textContent, /nudge QuestOutcome mages-guild.*daggerfall: march-on -> betony.*courier InTransit.*chronicle: War Peak/s);
    assert.match(element.querySelector('[data-board-section="pending"] pre').textContent, /9-daggerfall.*courier InTransit.*HolderChanged/s);
    assert.match(element.querySelector('[data-board-section="seat"] pre').textContent, /World holder: King Gothryd \[king-gothryd\].*Hand: garrison, march-on/s);

    const select = element.querySelector('select[aria-label="Inspect seat"]');
    select.value = 'sentinel';
    select.dispatchEvent(new Event('change'));
    await settle();
    assert.equal(developer.commands.at(-1), 'board.seat sentinel');
    assert.match(element.querySelector('[data-board-section="seat"] pre').textContent, /regency, plays as queen-akorithi.*World holder: VACANT/s);
    panel.dispose();
  } finally { tools.dispose(); developer.liveDebug = false; developer.answers = {}; }
});

test('the Moves developer panel logs every seat\'s moves newest turn first, with each outcome, and filters by seat', async () => {
  const dom = new JSDOM('<!doctype html><div id="root"></div>');
  for (const key of ['window', 'document', 'Element', 'HTMLElement', 'HTMLInputElement', 'HTMLSelectElement', 'KeyboardEvent', 'Event']) globalThis[key] = dom.window[key];
  const settle = () => new Promise(resolve => setTimeout(resolve, 0));
  developer.liveDebug = true; developer.commands.length = 0; developer.shells.length = 0;
  const named = (id, name) => ({ id, name });
  const fate = (state, extra = {}) => ({ state, turn: null, due: null, delays: [], deliveredEarly: null, courier: null, ...extra });
  const move = (id, seat, cardName, targets, visibility, moveFate, changes = []) =>
    ({ id, seat, card: cardName.toLowerCase().replaceAll(' ', '-'), cardName, targets, visibility, plan: null, origin: null, changes, fate: moveFate });
  developer.answers = {
    'board.moves': JSON.stringify({
      turn: 10, day: 72, lastTurnDay: 70, nextTurnDay: 77, nextTurnDate: '17/3/405', kept: 2,
      seats: [named('daggerfall', 'Daggerfall'), named('sentinel', 'Sentinel'), named('mages-guild', 'Mages Guild')],
      turns: [
        {
          turn: 10, day: 70, date: '10/3/405', world: { card: 'Storms', region: 'Betony', actor: null, changes: [] },
          nudges: [{ kind: 'MoveIntercepted', nudge: 'Courier seized: move 9-sentinel intercepted', move: '9-sentinel', seat: 'sentinel', outcome: 'Applied', changes: [] }],
          arrivals: [{ id: '8-daggerfall', seat: 'daggerfall', card: 'march-on', cardName: 'March On', targets: [named('betony', 'Betony')], visibility: 'Public', played: 8, outcome: 'Resolved', changes: ['betony control: 2 -> 3'] }],
          moves: [
            move('10-mages-guild', 'mages-guild', 'Charter Hall', [named('betony', 'Betony')], 'Public', fate('Landed', { turn: 10 }), ['betony influence:mages-guild: 0 -> 1']),
            move('10-daggerfall', 'daggerfall', 'Gather', [], 'Public', fate('Gathered', { turn: 10 })),
          ],
          arcs: [{ kind: 'War', phase: 'Peak', key: 'war-1', subjects: [named('daggerfall', 'Daggerfall'), named('sentinel', 'Sentinel')], started: 6 }],
        },
        {
          turn: 9, day: 63, date: '3/3/405', world: null, nudges: [], arrivals: [],
          moves: [
            move('9-sentinel', 'sentinel', 'Suborn the Watch', [named('betony', 'Betony')], 'Secret', fate('Intercepted', { turn: 10, due: 11 })),
            move('9-daggerfall', 'daggerfall', 'Envoy', [named('wayrest', 'Wayrest')], 'Public',
              fate('UnderWay', { turn: 13, due: 12, delays: [{ turn: 10, weeks: 1 }], courier: { status: 'InTransit', expectedArrivalMinute: 1 } })),
          ],
          arcs: [{ kind: 'Blockade', phase: 'Opened', key: 'blockade:betony:9', subjects: [named('betony', 'Betony')], started: 9 }],
        },
      ],
    }),
  };
  const root = document.getElementById('root');
  const tools = developerTools.mountDeveloperTools(root, { viewport: { anchor: () => () => {} } }, { onChange() {} });
  try {
    await tools.toggle();
    const element = document.createElement('div');
    root.append(element);
    const panel = developer.shells.at(-1).options.panels.find(p => p.title === 'Moves').mount(element);
    await settle(); await settle();

    assert.equal(developer.commands.at(-1), 'board.moves');
    assert.match(element.querySelector('.dagger-developer-status').textContent, /Turn 10 · next Sunday 17\/3\/405 \(day 77\) · 2 turns kept/);
    // Newest turn first, each headed by its date.
    assert.deepEqual([...element.querySelectorAll('.dagger-developer-moves-turn')].map(block => block.dataset.turn), ['10', '9']);
    assert.match(element.querySelector('[data-turn="10"] h3').textContent, /Turn 10 · 10\/3\/405 \(day 70\)/);
    assert.match(element.querySelector('[data-turn="10"] .dagger-developer-moves-world').textContent, /Storms in Betony/);
    // Within a turn: the world's nudges, the arrivals, the moves, then the chronicle.
    assert.deepEqual([...element.querySelectorAll('[data-turn="10"] .dagger-developer-moves-row')].map(row => row.dataset.row), ['nudge', 'arrival', 'move', 'move', 'arc']);
    const row = id => element.querySelector(`[data-move="${id}"]`);
    assert.match(element.querySelector('[data-turn="10"] [data-row="nudge"]').textContent, /Sentinel.*Courier seized: move 9-sentinel intercepted.*applied/s);
    assert.match(row('10-mages-guild').textContent, /Mages Guild.*Charter Hall → Betony.*public.*landed.*influence:mages-guild/s);
    assert.equal(row('10-daggerfall').dataset.fate, 'Gathered');
    assert.equal(row('9-sentinel').dataset.visibility, 'Secret');
    assert.match(row('9-sentinel').textContent, /secret.*intercepted turn 10/s);
    assert.match(row('9-daggerfall').textContent, /under way, due turn 13 · delayed 1w at turn 10 · courier InTransit/);
    assert.match(element.querySelector('[data-turn="10"] [data-row="arrival"]').textContent, /Daggerfall.*March On → Betony.*resolved, played turn 8/s);
    assert.match(element.querySelector('[data-turn="10"] [data-row="arc"]').textContent, /War Daggerfall \/ Sentinel.*peak, opened turn 6/s);
    assert.equal(element.querySelector('[data-turn="9"] [data-row="arc"]').dataset.phase, 'Opened');

    // Filtering by seat keeps that seat's rows (and the arcs and nudges that name it) without asking again.
    const asked = developer.commands.length;
    const select = element.querySelector('select[aria-label="Filter by seat"]');
    assert.deepEqual([...select.options].map(option => option.textContent), ['All seats', 'Daggerfall', 'Sentinel', 'Mages Guild']);
    select.value = 'sentinel';
    select.dispatchEvent(new Event('change'));
    assert.equal(developer.commands.length, asked);
    assert.deepEqual([...element.querySelectorAll('.dagger-developer-moves-row')].map(node => `${node.dataset.row}:${node.dataset.seat ?? ''}`),
      ['nudge:sentinel', 'arc:', 'move:sentinel']);
    assert.equal(element.querySelector('.dagger-developer-moves-world'), null);
    select.value = 'mages-guild';
    select.dispatchEvent(new Event('change'));
    assert.deepEqual([...element.querySelectorAll('.dagger-developer-moves-turn')].map(block => block.dataset.turn), ['10']);
    panel.dispose();
  } finally { tools.dispose(); developer.liveDebug = false; developer.answers = {}; }
});

test('Escape backs out of the innermost surface and opens the menu only from play', () => {
  const f = fixture();
  try {
    const menu = f.root.querySelector('.dagger-menu');
    const escape = () => document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    const empty = { deliveries: [], journal: { active: [], finished: [] }, pending: null };
    const dialogue = { ...TALK, revision: 'talk-3', targetLabel: 'A guard', greeting: 'Halt.', tone: 'normal', question: null, reply: null, topics: [], diagnostics: [] };

    // A conversation ends; the game menu does not open over it.
    f.publish({ activation: { message: '', applied: true, dialogue } });
    escape();
    assert.equal(menu.open, false);
    assert.deepEqual(f.actions.at(-1), { action: 'dialogue-close', revision: 'talk-3' });

    // A summoning offer keeps its provider's conversation open beneath it; Escape acts on neither.
    const summoning = { revision: 'talk-3', provider: 'Witch', quote: null, offerRevision: '7', prince: 'Azura', message: 'Bring the Ring.', diagnostics: [] };
    f.publish({ spells: { available: [], ready: null, result: '', summoning }, activation: { message: '', applied: true, dialogue } });
    const offer = f.root.querySelector('.dagger-daedric-offer');
    assert.equal(offer.open, true);
    const beforeOffer = f.actions.length;
    escape();
    assert.equal(f.actions.length, beforeOffer, 'Escape sends nothing while the offer needs an answer.');
    assert.equal(offer.open, true);
    assert.equal(f.root.querySelector('.dagger-dialogue').open, true);
    assert.equal(menu.open, false);
    f.publish({});

    // Surfaces that need an answer keep their own choices.
    const before = f.actions.length;
    const prompt = { instance: 'quest:1', message: 1010, delivery: 'prompt', text: 'Will you help?', signoff: null, diagnostics: [], promptId: 'prompt:1', options: [{ id: 3, label: 'Yes' }] };
    f.publish({ quests: { ...empty, deliveries: [prompt], pending: prompt } });
    escape();
    f.publish({ quests: empty, legal: { revision: 'case-1', phase: 'court', title: 'Court', message: 'Plead.', charges: ['Theft'], choices: [{ id: 'guilty', label: 'Guilty' }] } });
    escape();
    assert.equal(menu.open, false, 'Escape leaves a required answer alone.');
    assert.equal(f.actions.length, before);

    // A spell's choice with a Cancel takes Escape as Cancel.
    f.publish({ identify: { revision: 'id-1', cost: 5, options: [{ id: 'ring', label: 'Ring' }] } });
    escape();
    assert.deepEqual(f.actions.at(-1), { action: 'identify-cancel', revision: 'id-1' });
    f.publish({ teleport: { revision: 'tp-1', options: [] } });
    escape();
    assert.deepEqual(f.actions.at(-1), { action: 'teleport-select', revision: 'tp-1', key: 'cancel' });
    f.publish({ quests: empty, createItem: { revision: 'create-1', options: [{ id: 'sword', label: 'Sword' }] } });
    escape();
    assert.deepEqual(f.actions.at(-1), { action: 'create-item-cancel', revision: 'create-1' });
    f.publish({});

    // The title screen has no game menu to open.
    f.publish({ mode: 'title' });
    escape();
    assert.equal(menu.open, false);

    // In play, Escape still opens and closes the menu.
    f.publish({});
    escape();
    assert.equal(menu.open, true);
    escape();
    assert.equal(menu.open, false);
  } finally { f.dispose(); }
});

test('a drawn confirmation answers Escape and death with no, and returns focus to what asked', () => {
  const f = fixture();
  try {
    const spells = { available: [{ key: 'spell.023', name: 'Heal', cost: 15 }], ready: null, result: '', sale: null, information: null };
    f.publish({ spells });
    const menu = f.root.querySelector('.dagger-menu');
    const escape = () => document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    f.root.querySelector('[data-action="spells"]').click();
    const forget = f.root.querySelector('[data-action="spell-delete"]');
    forget.focus();
    forget.click();
    const confirm = f.root.querySelector('.dagger-confirm');
    assert.equal(confirm.open, true);
    assert.equal(confirm.querySelector('.dagger-confirm-accept').textContent, 'Forget');
    assert.equal(confirm.querySelector('p').textContent, 'Forget Heal?', 'The question names the spell.');
    assert.equal(document.activeElement, confirm.querySelector('.dagger-confirm-cancel'), 'Focus starts on Cancel.');
    escape();
    assert.equal(confirm.open, false);
    assert.equal(menu.open, true, 'Escape answered the question, not the menu.');
    assert.equal(document.activeElement, forget);
    assert.equal(f.actions.some(action => action.action === 'spell-delete'), false);

    forget.click();
    f.publish({ spells, mode: 'dead', death: null });
    assert.equal(confirm.open, false, 'Death answers an open question with no.');
    assert.equal(f.actions.some(action => action.action === 'spell-delete'), false);
  } finally { f.dispose(); }
});

test('the spell choices are centred dialogs, and game UI explains itself with drawn tooltips, never title', () => {
  const f = fixture();
  try {
    f.publish({ identify: { revision: 'id-1', cost: 5, options: [{ id: 'ring', label: 'Ring' }] } });
    const identify = f.root.querySelector('.dagger-identify');
    assert.equal(identify.classList.contains('dagger-spell-service'), true);
    assert.equal(identify.getAttribute('role'), 'dialog');
    assert.equal(identify.getAttribute('aria-label'), 'Identify');

    f.publish({ spells: { available: [{ key: 'spell.023', name: 'Heal', cost: 15 }], ready: null, result: '', sale: null, information: null } });
    f.root.querySelector('[data-action="spells"]').click();
    const info = f.root.querySelector('[data-action="spell-ready"]');
    info.dispatchEvent(new window.Event('focusin', { bubbles: true }));
    const tip = f.root.querySelector('.dagger-tooltip');
    assert.equal(tip.hidden, false);
    assert.equal(tip.textContent, 'Set Heal active');
    assert.equal(tip.parentElement, f.root.querySelector('.dagger-menu'), 'The tooltip draws inside the open modal.');
    info.dispatchEvent(new window.Event('focusout', { bubbles: true }));
    assert.equal(tip.hidden, true);
    assert.equal(f.root.querySelector('[title]'), null, 'No title attribute carries information.');
  } finally { f.dispose(); }
});

test('a controller reaches the dialogue: directions move focus, accept presses, Back ends the conversation', () => {
  const f = fixture();
  try {
    const dialogue = { ...TALK, revision: 'talk-5', targetLabel: 'A smith', greeting: 'Well met.', tone: 'normal', question: null, reply: null,
      topics: [{ id: 'news', label: 'News' }, { id: 'work', label: 'Work' }], diagnostics: [] };
    f.publish({ activation: { message: '', applied: true, dialogue } });
    const window_ = f.root.querySelector('.dagger-dialogue');
    assert.ok(window_.contains(document.activeElement), 'Focus moves into the conversation when it opens.');
    const topics = [...f.root.querySelectorAll('.dagger-dialogue-topics button')];
    topics[0].focus();
    f.pad('button-13');
    assert.equal(document.activeElement, topics[1]);
    f.pad('button-0');
    assert.deepEqual(f.actions.at(-1), { action: 'dialogue-topic', revision: 'talk-5', topic: 'work' });
    // Hints name the controller's buttons once it is in use, inside the surface that has the cursor.
    const hints = window_.querySelector('.dagger-input-hints');
    assert.equal(hints.dataset.device, 'controller');
    assert.match(hints.textContent, /A Select · B Back/);
    // A held stick moves once until it is released, and losing window focus releases it.
    f.stick('axis-1', -1);
    assert.equal(document.activeElement, topics[0]);
    f.stick('axis-1', -1);
    assert.equal(document.activeElement, topics[0]);
    window.dispatchEvent(new window.Event('blur'));
    f.stick('axis-1', -1);
    assert.notEqual(document.activeElement, topics[0], 'After blur the held direction counts as a new press.');
    f.pad('button-1');
    assert.deepEqual(f.actions.at(-1), { action: 'dialogue-close', revision: 'talk-5' });
  } finally { f.dispose(); }
});

test('a controller chooses a saved game and loads it from the death screen', () => {
  const f = fixture();
  try {
    const choices = ['death-new-game', 'death-load-game', 'death-quit'].map((action, index) => ({ action, id: String(index), label: action, available: true }));
    f.publish({ mode: 'dead', death: { active: true, screen: 'screen.death', revision: '1', message: 'Dead.', controlsSuppressed: true,
      cameraEffect: 'none', fadeEffect: 'none', audioCue: 'none', fade: 1, selected: null, choices },
      saveSlots: { entries: [{ key: 'slot-1', label: 'Before', savedAtUtc: '2026-09-23T00:00:00Z', ruleset: 'test' }], diagnostic: null } });
    const root = f.root.querySelector('.dagger-death');
    assert.ok(root.contains(document.activeElement), 'Focus moves into the death screen when it appears.');
    assert.doesNotMatch(root.querySelector('.dagger-input-hints').textContent, /Back/, 'A required answer offers no Back.');
    // Focus starts on the first of death's choices.
    assert.equal(document.activeElement, f.root.querySelector('.dagger-death-new'));
    f.root.querySelector('.dagger-death-load-slots [data-save-slot="slot-1"]').focus();
    f.pad('button-0');
    assert.equal(f.root.querySelector('.dagger-death-load-slots [data-save-slot="slot-1"]').getAttribute('aria-pressed'), 'true');
    f.pad('button-1');
    assert.equal(root.hidden, false, 'Back leaves a required answer alone.');
    f.root.querySelector('.dagger-death-load-button').focus();
    f.pad('button-0');
    assert.deepEqual(f.actions.at(-1), { action: 'death-load-game', key: 'slot-1' });
  } finally { f.dispose(); }
});

test('the menu steps panels on the shoulder buttons, and Back and Start step out one panel before closing it', () => {
  const f = fixture();
  try {
    f.publish({ rest: { hasResult: false, revision: '0', mode: null, requestedSeconds: 0, elapsedSeconds: 0, recoveryHours: 0, healthRecovered: 0, fatigueRecovered: 0, spellPointsRecovered: 0, interruption: 'None', message: null, maximumRestHours: 99, maximumLoiterHours: 3 } });
    const menu = f.root.querySelector('.dagger-menu');
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(menu.open, true);
    f.pad('button-5');
    assert.equal(f.root.querySelector('.dagger-inventory-root').hidden, false);
    f.pad('button-5');
    assert.equal(f.root.querySelector('.dagger-character-root').hidden, false);
    f.pad('button-4');
    assert.equal(f.root.querySelector('.dagger-inventory-root').hidden, false);
    f.pad('button-1');
    assert.equal(f.root.querySelector('.dagger-menu-home').hidden, false);
    assert.equal(document.activeElement, f.root.querySelector('.dagger-menu-home [data-action="inventory"]'), 'Focus returns to the panel it left.');
    // A focused amount steps with left and right.
    f.root.querySelector('[data-action="rest"]').click();
    const hours = f.root.querySelector('.dagger-rest-hours');
    hours.focus();
    f.pad('button-15');
    assert.equal(hours.value, '2');
    // Start steps out of a panel as Back does, then closes the menu from its home.
    f.pad('button-9');
    assert.equal(menu.open, true);
    f.pad('button-9');
    assert.equal(menu.open, false);
  } finally { f.dispose(); }
});

test('a quest prompt takes focus and the pad answers it; Back does not dismiss it', () => {
  const f = fixture();
  try {
    const prompt = { instance: 'quest:1', message: 1010, delivery: 'prompt', text: 'Will you help?', signoff: null, diagnostics: [], promptId: 'prompt:1', options: [{ id: 3, label: 'Yes' }, { id: 4, label: 'No' }] };
    f.publish({ quests: { deliveries: [prompt], journal: { active: [], finished: [] }, pending: prompt } });
    const yes = f.root.querySelector('.dagger-quest-prompt button');
    assert.equal(document.activeElement, yes);
    const before = f.actions.length;
    f.pad('button-1');
    assert.equal(f.actions.length, before);
    f.pad('button-0');
    assert.deepEqual(f.actions.at(-1), { action: 'quest-choice', questInstance: 'quest:1', questMessage: 1010, questPrompt: 'prompt:1', questChoice: 3 });
  } finally { f.dispose(); }
});

test('a quest offered in conversation opens above it and is answered at once; the conversation goes on', () => {
  const f = fixture();
  try {
    const dialogue = { ...TALK, revision: 'talk-9', targetLabel: 'Agryn Buckingston', greeting: 'Hello.', tone: 'normal', question: null,
      reply: 'There is work.', topics: [{ id: 'work', label: 'Work' }], diagnostics: [] };
    const activation = { message: '', applied: true, dialogue };
    const journal = { active: [], finished: [] };
    const talk = f.root.querySelector('.dagger-dialogue');
    const over = f.root.querySelector('dialog.dagger-quests');
    const inPlay = f.root.querySelector('section.dagger-quests');
    f.publish({ activation, quests: { escortFaces: [], deliveries: [], journal, pending: null } });
    assert.equal(talk.open, true);
    assert.equal(over.open, false, 'Nothing to answer opens nothing over the conversation.');

    // The offer opens after the conversation, so it stacks above its modal and is not left inert beneath it.
    const offer = { instance: 'quest:7', text: 'Bring back the symbol.', diagnostics: [] };
    f.publish({ activation, quests: { offer, escortFaces: [], deliveries: [], journal, pending: null } });
    assert.equal(over.open, true, 'The offer opens as its own dialog above the conversation.');
    assert.equal(inPlay.children.length, 0, 'The offer is not drawn under the conversation.');
    assert.equal(over.contains(document.activeElement), true, 'The offer takes focus.');
    const before = f.actions.length;
    f.pressEscape();
    assert.equal(f.actions.length, before, 'Escape neither declines the offer nor ends the conversation.');
    assert.equal(over.open, true);
    over.querySelector('.dagger-confirm-accept').click();
    assert.deepEqual(f.actions.at(-1), { action: 'quest-offer-answer', questInstance: 'quest:7', confirm: true });

    // The reply to an answer is read over the conversation too; dismissed, the conversation is where it was.
    const reply = { instance: 'quest:7', message: 1004, delivery: 'popup', heading: 'Message', text: 'Get it back within 38 days.', signoff: null,
      diagnostics: [], promptId: null, options: [], entryId: 'quest-message:7' };
    f.publish({ activation, quests: { escortFaces: [], deliveries: [reply], journal, pending: null } });
    assert.equal(over.open, true);
    over.querySelector('.dagger-quest-popup button').click();
    assert.deepEqual(f.actions.at(-1), { action: 'quest-dismiss', questInstance: 'quest:7', questDelivery: 'quest-message:7' });
    f.publish({ activation, quests: { escortFaces: [], deliveries: [], journal, pending: null } });
    assert.equal(over.open, false);
    assert.equal(over.children.length, 0);
    assert.equal(talk.open, true, 'The conversation goes on after the answer.');

    // With no conversation, an offer is drawn where play draws quest messages.
    f.publish({ quests: { offer, escortFaces: [], deliveries: [], journal, pending: null } });
    assert.equal(talk.open, false);
    assert.equal(over.open, false);
    assert.ok(inPlay.querySelector('.dagger-confirm-accept'));
  } finally { f.dispose(); }
});

test('a snapshot that arrives every update keeps the focused control, and a changed list keeps the player in place', () => {
  const f = fixture();
  try {
    const spell = (key, name) => ({ key, name, cost: 5 });
    const spells = available => ({ available, ready: null, result: '', sale: null, information: null });
    f.publish({ spells: spells([spell('spell.1', 'Heal'), spell('spell.2', 'Light')]) });
    f.root.querySelector('[data-action="spells"]').click();
    const info = f.root.querySelector('[data-action="spell-select"][data-spell="spell.2"]');
    info.focus();
    f.publish({ spells: spells([spell('spell.1', 'Heal'), spell('spell.2', 'Light')]) });
    assert.equal(document.activeElement, info, 'An unchanged snapshot leaves the control in place.');
    f.publish({ spells: spells([spell('spell.0', 'Cure'), spell('spell.1', 'Heal'), spell('spell.2', 'Light')]) });
    assert.equal(document.activeElement.dataset.spell, 'spell.2', 'A rebuilt list focuses the same spell again.');
    assert.equal(document.activeElement.dataset.action, 'spell-select');

    // The menu is modal; close it before talking, as play would.
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    const dialogue = topics => ({ ...TALK, revision: 'talk-1', targetLabel: 'A smith', greeting: 'Hello.', tone: 'normal', question: null, reply: null, topics, diagnostics: [] });
    f.publish({ activation: { message: '', applied: true, dialogue: dialogue([{ id: 'news', label: 'News' }, { id: 'work', label: 'Work' }]) } });
    const work = f.root.querySelector('.dagger-dialogue-topics [data-topic="work"]');
    work.focus();
    f.publish({ activation: { message: '', applied: true, dialogue: dialogue([{ id: 'news', label: 'News' }, { id: 'work', label: 'Work' }]) } });
    assert.equal(document.activeElement, work);
  } finally { f.dispose(); }
});

test('dismissing one of several stacked messages leaves focus in the ones that remain', () => {
  const f = fixture();
  try {
    const popup = { instance: 'quest:1', message: 10, delivery: 'popup', heading: 'Message', text: 'You wake.', signoff: null,
      diagnostics: [], promptId: null, options: [], entryId: 'quest-message:1' };
    const prompt = { instance: 'quest:2', message: 1010, delivery: 'prompt', text: 'Tutorial?', signoff: null, diagnostics: [], promptId: 'prompt:1', options: [{ id: 3, label: 'Yes' }, { id: 4, label: 'No' }] };
    const empty = { journal: { active: [], finished: [] } };
    f.publish({ quests: { ...empty, deliveries: [popup, prompt], pending: prompt } });
    f.root.querySelector('.dagger-quest-popup button').click();
    f.publish({ quests: { ...empty, deliveries: [prompt], pending: prompt } });
    assert.ok(f.root.querySelector('.dagger-quests').contains(document.activeElement), 'Focus returns to the remaining prompt.');
  } finally { f.dispose(); }
});

test('reopening a menu panel puts focus back on the control it last held', () => {
  const f = fixture();
  try {
    f.publish({ rest: { hasResult: false, revision: '0', mode: null, requestedSeconds: 0, elapsedSeconds: 0, recoveryHours: 0, healthRecovered: 0, fatigueRecovered: 0, spellPointsRecovered: 0, interruption: 'None', message: null, maximumRestHours: 99, maximumLoiterHours: 3 } });
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    f.root.querySelector('.dagger-menu-home [data-action="rest"]').click();
    const hours = f.root.querySelector('.dagger-rest-hours');
    hours.focus();
    f.pad('button-1');
    assert.equal(f.root.querySelector('.dagger-menu-home').hidden, false);
    f.root.querySelector('.dagger-menu-home [data-action="rest"]').click();
    assert.equal(document.activeElement, hours, 'Reopening Rest returns to the hours field.');
    // Switching away by the shoulder buttons and back does the same.
    f.pad('button-5');
    f.pad('button-4');
    assert.equal(document.activeElement, hours);
    // Leaving through the drawn Back button, focused and accepted, keeps the place too.
    const back = f.root.querySelector('.dagger-menu-panel > [data-action="back"]');
    back.focus();
    f.pad('button-0');
    assert.equal(f.root.querySelector('.dagger-menu-home').hidden, false);
    f.root.querySelector('.dagger-menu-home [data-action="rest"]').click();
    assert.equal(document.activeElement, hours, 'Back is never remembered as the panel position.');
  } finally { f.dispose(); }
});

test('transport controls keep focus through an unchanged snapshot, and a focus fallback never lands on a hidden control', () => {
  const f = fixture();
  try {
    const transport = { mode: 'foot', onShip: false, canRun: true, summary: 'On foot.', travelModifier: 256, oceanMinutesPerMapPixel: 255,
      options: [
        { id: 'foot', mode: 'foot', available: true, selected: true, label: 'Foot', message: 'Walk.', travelModifier: 256 },
        { id: 'horse', mode: 'horse', available: true, selected: false, label: 'Horse', message: 'Ride.', travelModifier: 128 },
      ],
      wagon: { exists: false, accessible: false, id: null, usedKilograms: 0, capacityKilograms: 750, storeRevision: null, message: 'Unavailable.', items: [], refusedDefinitions: [] } };
    f.publish({ transport });
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    f.root.querySelector('.dagger-menu-home [data-action="transport"]').click();
    const foot = f.root.querySelector('[data-transport-mode="foot"]');
    foot.focus();
    f.publish({ transport });
    assert.equal(document.activeElement, foot, 'An identical snapshot leaves the mode button in place.');
    f.pad('button-13');
    f.publish({ transport });
    f.pad('button-0');
    assert.deepEqual(f.actions.at(-1), { action: 'transport-select', mode: 'horse' }, 'A snapshot between direction and accept does not lose the place.');
    // A control removed under focus never sends focus to a hidden one.
    document.activeElement.remove();
    f.publish({ transport });
    assert.equal(document.activeElement.closest('[hidden]'), null);
  } finally { f.dispose(); }
});

test('book page controls send the notebook revision current when they are pressed', () => {
  const f = fixture();
  try {
    const book = { id: 59, title: 'A book', author: 'An author', page: 0, pageCount: 2, heading: '', text: 'First page.', initial: false };
    f.publish({ notebook: { revision: '9', book, notes: [] } });
    f.root.querySelector('[data-action="journal"]').click();
    const next = f.root.querySelector('[data-testid="book-reader-next"]');
    next.focus();
    f.publish({ notebook: { revision: '10', book, notes: [{ id: 'note:1', text: 'Added.' }] } });
    f.root.querySelector('[data-testid="book-reader-next"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'notebook-page', revision: '10', page: 1 });
    assert.equal(document.activeElement.dataset.testid, 'book-reader-next', 'A rebuild keeps focus on Next.');
  } finally { f.dispose(); }
});

test('actions opened on a worn item from the Bank or Storage tab bring the pack back, so the bar is never invisible', () => {
  const f = fixture();
  try {
    const sword = { key: 'unique:2', definition: 'sword', label: 'Sword', quantity: '1', weight: 1, value: 1, details: '', icon: null, condition: null,
      identified: true, gridSlot: null, equippedSlots: ['right-hand'], compatibleSlots: ['right-hand'] };
    const storage = { key: 'house/1', revision: '3', items: [], storeRefusals: [] };
    f.publish({ inventory: { gridCapacity: 80, revision: '12:1', message: '', equipmentChange: null, categories: [], items: [sword],
      slots: [{ id: 'right-hand', label: 'Right hand', itemKey: 'unique:2', group: 'weapons' }],
      bank: { currentRegion: 17, currentRegionName: 'Daggerfall', currentBalance: '0', maximumNewLoan: '0', loan: null, accounts: [], actions: [] } },
      property: { bankAvailable: true, offers: [], storage } });
    f.root.querySelector('[data-action="inventory"]').click();
    const bar = f.root.querySelector('.dagger-inventory-actions-bar');
    const worn = f.root.querySelector('.dagger-inventory-equipment-section [data-inventory-item="unique:2"]');
    for (const tab of ['bank', 'storage']) {
      f.root.querySelector(`[data-inventory-tab="${tab}"]`).click();
      assert.equal(f.root.querySelector('.dagger-inventory-pack').hidden, true);
      worn.focus();
      worn.click();
      assert.equal(f.root.querySelector('[data-inventory-tab="all"]').getAttribute('aria-selected'), 'true', `From ${tab}, the pack comes back.`);
      assert.equal(f.root.querySelector('.dagger-inventory-actions').hidden, false);
      assert.equal(bar.closest('[hidden]'), null, 'The bar that takes navigation is on screen.');
      assert.equal(document.activeElement.closest('.dagger-inventory-actions-bar'), bar);
      f.pad('button-1');
      assert.equal(bar.hidden, true);
    }
    // A bar left open while its row is hidden would hold navigation; switching tabs closes it instead.
    worn.click();
    f.root.querySelector('[data-inventory-tab="bank"]').click();
    assert.equal(bar.hidden, true);
  } finally { f.dispose(); }
});

test('an inventory action bar closes with its panel, so navigation belongs to what is visible', () => {
  const f = fixture();
  try {
    const row = (key, overrides) => ({ key, definition: key, label: key, quantity: '1', weight: 1, value: 1, details: '', icon: null,
      condition: null, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [], ...overrides });
    f.publish({ inventory: { gridCapacity: 80, revision: '9:1', message: '', equipmentChange: null, slots: [], items: [row('stack:potion', { canUse: true })] } });
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    f.root.querySelector('.dagger-menu-home [data-action="inventory"]').click();
    const bar = f.root.querySelector('.dagger-inventory-actions-bar');
    f.root.querySelector('[data-inventory-item="stack:potion"]').focus();
    f.pad('button-2');
    assert.equal(bar.hidden, false);
    f.pad('button-3');
    assert.equal(f.root.querySelector('.dagger-character-root').hidden, false);
    assert.equal(bar.hidden, true, 'Switching panel closes the action bar.');
    // Back now acts on the visible panel.
    f.pad('button-1');
    assert.equal(f.root.querySelector('.dagger-menu-home').hidden, false);
    // Closing the whole menu closes it too.
    f.root.querySelector('.dagger-menu-home [data-action="inventory"]').click();
    f.root.querySelector('[data-inventory-item="stack:potion"]').focus();
    f.pad('button-2');
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(f.root.querySelector('.dagger-menu').open, false);
    assert.equal(bar.hidden, true);
  } finally { f.dispose(); }
});

test('the pack shows which light burns, names its use and counts its condition as fuel', () => {
  const f = fixture();
  try {
    const row = (key, overrides) => ({ key, definition: key, label: key, quantity: '1', weight: 1, value: 1, details: '', icon: null,
      condition: { current: 40, maximum: 50, percentage: 80, broken: false }, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [],
      canUse: true, ...overrides });
    const spent = { current: 0, maximum: 100, percentage: 0, broken: true };
    f.publish({ inventory: { gridCapacity: 80, revision: '9:1', message: '', equipmentChange: null, slots: [], items: [
      row('torch', { lit: true }), row('candle', { lit: false, gridSlot: 1 }), row('lantern', { lit: false, gridSlot: 2, condition: spent }),
      row('potion', { lit: null, gridSlot: 3 })] } });
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    f.root.querySelector('.dagger-menu-home [data-action="inventory"]').click();
    const read = key => {
      const element = f.root.querySelector(`[data-inventory-item="${key}"]`);
      element.focus();
      const tip = f.root.querySelector('.dagger-inventory-tip').textContent;
      f.pad('button-2');
      const use = Array.from(f.root.querySelectorAll('.dagger-inventory-actions-bar button')).map(button => button.textContent);
      f.pad('button-1');
      return { lit: element.classList.contains('is-lit'), said: element.getAttribute('aria-label').endsWith(', lit'), tip, use };
    };
    const torch = read('torch');
    assert.deepEqual([torch.lit, torch.said, torch.use.includes('Put out')], [true, true, true]);
    assert.match(torch.tip, /Lit.*Fuel 40 \/ 50/);
    const candle = read('candle');
    assert.deepEqual([candle.lit, candle.said, candle.use.includes('Light')], [false, false, true]);
    assert.match(read('lantern').tip, /Nothing left to burn/);
    const potion = read('potion');
    assert.equal(potion.use.includes('Use'), true);
    assert.match(potion.tip, /Condition 40 \/ 50/);
  } finally { f.dispose(); }
});

test('a book page sets its heading apart and the page the words begin on opens with a drop cap', () => {
  const f = fixture();
  try {
    const book = { id: 0, title: 'The First Scroll of Baan Dar', author: 'Arkan', page: 0, pageCount: 9,
      heading: 'The First Scroll of Baan Dar', text: ' "What follows is a translation.', initial: true };
    f.publish({ notebook: { revision: '1', book, notes: [] } });
    const heading = f.root.querySelector('[data-testid="book-reader-heading"]');
    assert.equal(heading.hidden, false);
    assert.equal(heading.textContent, 'The First Scroll of Baan Dar');
    const page = f.root.querySelector('[data-testid="book-reader-page"]');
    assert.equal(page.querySelector('.dagger-book-initial').textContent, '"W', 'The initial is the first letter with the quotation mark before it.');
    assert.equal(page.textContent, '"What follows is a translation.', 'The page keeps every word; only its leading space goes.');
    f.publish({ notebook: { revision: '2', book: { ...book, page: 1, heading: '', text: 'Then the second page.', initial: false }, notes: [] } });
    assert.equal(f.root.querySelector('[data-testid="book-reader-heading"]').hidden, true);
    assert.equal(f.root.querySelector('.dagger-book-initial'), null);
    assert.equal(f.root.querySelector('[data-testid="book-reader-page"]').textContent, 'Then the second page.');
  } finally { f.dispose(); }
});

test('book reader and notebook render product state and send revision-guarded semantic actions', () => {
  const f = fixture();
  try {
    const notebook = { revision: '9', book: { id: 59, title: 'A retained book', author: 'An author', page: 0, pageCount: 2, heading: '', text: 'First page.', initial: false },
      notes: [{ id: 'note:1', text: 'Existing note.' }, { id: 'note:2', text: 'Another note.' }] };
    f.publish({ notebook });
    f.root.querySelector('[data-action="journal"]').click();
    assert.equal(f.root.querySelector('[data-testid="book-reader-title"]').textContent, 'A retained book');
    assert.equal(f.root.querySelector('[data-testid="book-reader-page"]').textContent, 'First page.');
    f.root.querySelector('[data-testid="book-reader-next"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'notebook-page', revision: '9', page: 1 });
    const add = f.root.querySelector('[aria-label="New notebook note"]');
    add.value = 'New note.';
    add.closest('form').dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    assert.deepEqual(f.actions.at(-1), { action: 'notebook-add', revision: '9', text: 'New note.' });
    const first = f.root.querySelector('[data-testid="notebook-note-note:1"]');
    first.querySelector('textarea').value = 'Edited note.';
    first.querySelector('button').click();
    assert.deepEqual(f.actions.at(-1), { action: 'notebook-edit', revision: '9', note: 'note:1', text: 'Edited note.' });
    first.querySelectorAll('button')[3].click();
    assert.deepEqual(f.actions.at(-1), { action: 'notebook-move', revision: '9', note: 'note:1', destination: 1 });
    // Removing a note loses its text, so it asks first; declining sends nothing.
    const sent = f.actions.length;
    first.querySelectorAll('button')[1].click();
    assert.match(f.root.querySelector('#dagger-confirm-message').textContent, /Remove note 1\?/);
    f.answer(false);
    assert.equal(f.actions.length, sent);
    first.querySelectorAll('button')[1].click();
    f.answer(true);
    assert.deepEqual(f.actions.at(-1), { action: 'notebook-remove', revision: '9', note: 'note:1' });
  } finally { f.dispose(); }
});

test('quest journal shows active quests grouped by title and deadline, and a finished-quests page', () => {
  const f = fixture();
  try {
    const entry = (instance, message, text) => ({ entryId: `quest-journal/${instance}/${message}`, instance, message, delivery: 'journal',
      heading: 'Journal', text, signoff: null, promptId: null, options: [], diagnostics: [] });
    const journal = {
      active: [
        { instance: 'timed', title: 'Timed errand', deadline: 'Due by Tirdas the 3rd of Hearthfire, 3E405 at 00:00 (2 days left)',
          entries: [entry('timed', 0, 'Bring the ring within 2 days.'), entry('timed', 1, 'The ring is in the crypt.')] },
        { instance: 'plain', title: 'Quest', deadline: null, entries: [entry('plain', 0, 'Speak to the smith.')] },
      ],
      finished: [{ instance: 'short', title: 'Short errand', succeeded: false, status: 'Ended on Fredas the 4th of Hearthfire, 3E405',
        entries: [entry('short', 0, 'The errand is done.')] }],
    };
    f.publish({ quests: { deliveries: [], journal, pending: null, escortFaces: [] } });
    f.root.querySelector('[data-action="journal"]').click();
    const page = f.root.querySelector('#dagger-journal-panel-active .dagger-quest-journal-page');
    const groups = [...page.querySelectorAll('.dagger-quest-journal-group')];
    assert.equal(document.activeElement, page.querySelector('li[tabindex]'), 'The journal opens on its first entry, not on Back.');
    // Each tab names its panel, and each panel the tab that shows it; the counts are the published lists'.
    const tab = id => f.root.querySelector(`[data-journal-page="${id}"]`);
    assert.equal(tab('active').getAttribute('aria-controls'), 'dagger-journal-panel-active');
    assert.equal(f.root.querySelector('#dagger-journal-panel-active').getAttribute('role'), 'tabpanel');
    assert.equal(f.root.querySelector('#dagger-journal-panel-active').getAttribute('aria-labelledby'), tab('active').id);
    assert.deepEqual(['active', 'finished'].map(id => tab(id).textContent), ['Quests (2)', 'Finished (1)']);
    // Every entry takes focus, so a long journal scrolls by keys and a pad.
    assert.ok([...page.querySelectorAll('li')].every(item => item.tabIndex === 0));
    assert.deepEqual(groups.map(group => group.querySelector('h3').textContent), ['Timed errand', 'Quest']);
    assert.equal(groups[0].querySelector('.dagger-quest-journal-deadline').textContent, journal.active[0].deadline);
    assert.equal(groups[1].querySelector('.dagger-quest-journal-deadline'), null);
    assert.deepEqual([...groups[0].querySelectorAll('li')].map(item => item.textContent),
      ['Bring the ring within 2 days.', 'The ring is in the crypt.']);
    // Journal entries belong to the journal panel, not the transient quest message stack.
    assert.equal(f.root.querySelector('.dagger-quests').textContent.includes('Speak to the smith.'), false);

    // The triggers step from quest to quest, and a snapshot that changes nothing keeps the place.
    page.querySelector('li').focus();
    f.pad('button-7');
    assert.equal(document.activeElement.textContent, 'Speak to the smith.');
    f.publish({ quests: { deliveries: [], journal, pending: null, escortFaces: [] } });
    assert.equal(document.activeElement.textContent, 'Speak to the smith.');
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'PageUp', bubbles: true, cancelable: true }));
    assert.equal(document.activeElement.textContent, 'Bring the ring within 2 days.');

    f.root.querySelector('[data-journal-page="finished"]').click();
    assert.equal(f.root.querySelector('[data-journal-page="finished"]').getAttribute('aria-selected'), 'true');
    assert.equal(f.root.querySelector('#dagger-journal-panel-active').hidden, true);
    const finishedPage = f.root.querySelector('#dagger-journal-panel-finished .dagger-quest-journal-page');
    const finished = finishedPage.querySelector('.dagger-quest-journal-group');
    assert.equal(finished.dataset.questInstance, 'short');
    assert.equal(finished.querySelector('h3').textContent, 'Short errand');
    assert.equal(finished.querySelector('.dagger-quest-journal-status').textContent, 'Ended on Fredas the 4th of Hearthfire, 3E405');
    assert.equal(finished.querySelector('li').textContent, 'The errand is done.');

    // The selected page survives a fresh projection; an empty page says so.
    f.publish({ quests: { deliveries: [], journal: { active: journal.active, finished: [] }, pending: null, escortFaces: [] } });
    assert.equal(finishedPage.querySelector('.dagger-quest-journal-empty').textContent, 'No finished quests.');
    // Tabs follow focus: reaching one with the arrows shows its page.
    tab('active').focus();
    assert.equal(tab('active').getAttribute('aria-selected'), 'true');
    assert.equal(f.root.querySelector('#dagger-journal-panel-finished').hidden, true);
  } finally { f.dispose(); }
});

test('the journal Relations tab renders feuds, settlement hints, vouches, and standings with focus-preserving redraw and section paging', () => {
  const f = fixture();
  try {
    const socialJournal = {
      households: [
        {
          name: 'House of Vale',
          tier: 'Local Household',
          standing: 'Blood Feud (-20)',
          status: 'Permanent blood feud (refuses direct talks) · In mourning (6 days remaining)',
          isFeud: true,
          settlementHint: 'Wergild: 5,000 gp (blood price). Seek a trusted ally, patron, or local authority to mediate a truce before paying wergild.',
        },
      ],
      vouches: [
        {
          targetName: 'Lord Gothryd',
          voucherName: 'Captain Vael',
          kind: 'Court Introduction',
          status: 'Active (120 days remaining)',
        },
      ],
      factions: [
        {
          name: 'Daggerfall (Region)',
          standing: 'Respected (+15)',
          detail: 'Current region',
        },
      ],
    };
    f.publish({ quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null, escortFaces: [] }, socialJournal });
    f.root.querySelector('[data-action="journal"]').click();

    const relTab = f.root.querySelector('[data-journal-page="relations"]');
    assert.equal(relTab.textContent, 'Relations (3)');
    assert.equal(relTab.getAttribute('aria-controls'), 'dagger-journal-panel-relations');
    relTab.click();
    assert.equal(relTab.getAttribute('aria-selected'), 'true');
    assert.equal(f.root.querySelector('#dagger-journal-panel-relations').hidden, false);

    const page = f.root.querySelector('#dagger-journal-panel-relations .dagger-social-journal-page');
    const sections = [...page.querySelectorAll('.dagger-social-journal-section')];
    assert.deepEqual(sections.map(s => s.dataset.socialSection), ['households', 'vouches', 'factions']);

    const feudEntry = sections[0].querySelector('li[data-feud="true"]');
    assert.ok(feudEntry);
    assert.equal(feudEntry.tabIndex, 0);
    assert.match(feudEntry.textContent, /House of Vale \(Local Household\) — Blood Feud \(-20\)/);
    assert.match(feudEntry.textContent, /In mourning \(6 days remaining\)/);
    assert.match(feudEntry.textContent, /5,000 gp/);

    const vouchEntry = sections[1].querySelector('li');
    assert.match(vouchEntry.textContent, /Lord Gothryd — Court Introduction/);
    assert.match(vouchEntry.textContent, /Vouched by Captain Vael · Active \(120 days remaining\)/);

    const factionEntry = sections[2].querySelector('li');
    assert.match(factionEntry.textContent, /Daggerfall \(Region\) — Respected \(\+15\)/);
    assert.match(factionEntry.textContent, /Current region/);

    // Focus survives identical HUD snapshot redraws, and PageDown/PageUp steps across sections.
    feudEntry.focus();
    f.publish({ quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null, escortFaces: [] }, socialJournal });
    assert.equal(document.activeElement, feudEntry);
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'PageDown', bubbles: true, cancelable: true }));
    assert.equal(document.activeElement, vouchEntry);
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'PageDown', bubbles: true, cancelable: true }));
    assert.equal(document.activeElement, factionEntry);
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'PageUp', bubbles: true, cancelable: true }));
    assert.equal(document.activeElement, vouchEntry);

    // Empty state renders cleanly when no notable relations exist.
    f.publish({ quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null, escortFaces: [] }, socialJournal: { households: [], vouches: [], factions: [] } });
    assert.equal(relTab.textContent, 'Relations (0)');
    assert.equal(page.querySelector('.dagger-quest-journal-empty').textContent, 'No notable household feuds, vouches, or standings yet.');
  } finally { f.dispose(); }
});

test('the notebook key and an opened book open the journal on their own page, and a book turns by the triggers', () => {
  const f = fixture();
  try {
    const book = { id: 59, title: 'A retained book', author: 'An author', page: 0, pageCount: 3, text: 'First page.' };
    f.publish({ notebook: { revision: '4', book: null, notes: [{ id: 'note:1', text: 'Mine.' }] }, panelRequest: { panel: 'notebook', revision: '1' } });
    assert.equal(f.root.querySelector('.dagger-menu').open, true);
    assert.equal(f.root.querySelector('[data-journal-page="notes"]').getAttribute('aria-selected'), 'true');
    assert.equal(f.root.querySelector('[data-journal-page="notes"]').textContent, 'Notes (1)');
    assert.equal(f.root.querySelector('#dagger-journal-panel-notes').hidden, false);
    f.publish({ notebook: { revision: '5', book, notes: [] }, panelRequest: { panel: 'book', revision: '2' } });
    assert.equal(f.root.querySelector('[data-journal-page="book"]').getAttribute('aria-selected'), 'true');
    assert.equal(f.root.querySelector('[data-testid="book-reader-title"]').textContent, 'A retained book');
    assert.match(f.root.querySelector('.dagger-input-hints').textContent, /Pages/);
    f.pad('button-7');
    assert.deepEqual(f.actions.at(-1), { action: 'notebook-page', revision: '5', page: 1 });
    f.pad('button-6');
    // The first page has no page before it.
    assert.equal(f.actions.filter(action => action.action === 'notebook-page').length, 1);
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'PageDown', bubbles: true, cancelable: true }));
    assert.deepEqual(f.actions.at(-1), { action: 'notebook-page', revision: '5', page: 1 });
  } finally { f.dispose(); }
});

test('a full screen draws the image the HUD names for it: a refreshed painting fills its place, the title under the game\'s name', () => {
  const f = fixture();
  try {
    const png = 'data:image/png;base64,AA==', webp = 'data:image/webp;base64,AQ==';
    const art = { revision: 's1', images: [{ id: 'screen.title', image: png }, { id: 'refreshed.screen.title', image: webp, smooth: true }] };
    const screen = () => f.root.querySelector('.dagger-entry-screen');
    const name = () => f.root.querySelector('.dagger-entry-name');
    f.publish({ mode: 'title', uiArt: art, uiArtRevision: art.revision, gameName: 'Daggerfall', screens: { 'screen.title': 'refreshed.screen.title' } });
    assert.equal(screen().src, webp);
    assert.equal(screen().dataset.refreshed, '', 'A refreshed screen is laid out as a painting, not fitted as pixel art.');
    assert.equal(name().hidden, false);
    assert.equal(name().textContent, 'Daggerfall');
    // Classic art: the classic title, whose logo is its own, and no name over it.
    f.publish({ mode: 'title', uiArt: art, uiArtRevision: art.revision, gameName: 'Daggerfall', screens: { 'screen.title': 'screen.title' } });
    assert.equal(screen().src, png);
    assert.equal(screen().dataset.refreshed, undefined);
    assert.equal(name().hidden, true);
  } finally { f.dispose(); }
});

test('a refreshed title with a scene draws the town through the window alive, its logo for the game\'s name, under the title\'s controls', () => {
  const f = fixture();
  try {
    const png = 'data:image/png;base64,AA==', webp = id => `data:image/webp;base64,${Buffer.from(id).toString('base64')}`;
    const titleScene = {
      town: { id: 'refreshed.screen.title', width: 1600, height: 900 },
      clouds: { id: 'refreshed.title-scene.clouds', drift: 240, cycleSeconds: 60 },
      sea: { id: 'refreshed.title-scene.sea', place: { x: 500, y: 350, width: 1000, height: 100 }, frames: 48, framesPerSecond: 12 },
      window: { id: 'refreshed.title-scene.window', width: 2560, height: 1440, opening: { x: 200, y: 0, width: 1800, height: 1200 },
        flames: [{ x: 2268, y: 901, radius: 333 }, { x: 1787, y: 940, radius: 333 }] },
      lights: [{ x: 100, y: 600, lamp: false }, { x: 400, y: 800, lamp: true }, { x: 900, y: 500, lamp: false }],
      logo: { id: 'refreshed.title-scene.logo', place: { x: 920, y: 199, width: 721, height: 567 } },
    };
    const ids = ['refreshed.screen.title', 'refreshed.title-scene.clouds', 'refreshed.title-scene.sea', 'refreshed.title-scene.window',
      'refreshed.title-scene.logo'];
    const art = { revision: 's1', titleScene, images: [{ id: 'screen.title', image: png }, ...ids.map(id => ({ id, image: webp(id), smooth: true }))] };
    const sceneEl = () => f.root.querySelector('.dagger-title-scene');
    const screen = () => f.root.querySelector('.dagger-entry-screen');
    const options = [{ id: 'daggerfall.classic', title: 'Classic Daggerfall' }, { id: 'daggerfall.town-start', title: 'Developer: Charing town start' }];
    f.publish({ mode: 'title', uiArt: art, uiArtRevision: art.revision, gameName: 'Daggerfall', screens: { 'screen.title': 'refreshed.screen.title' },
      bundles: { current: 'daggerfall.classic', options } });
    // The scene stands in for the painting: the town, two cloud copies, the sea's strip, the window, a glow for every light and flame.
    assert.equal(sceneEl().hidden, false);
    assert.equal(screen().hidden, true, 'the painting the scene is made from is not drawn twice');
    assert.equal(f.root.querySelector('.dagger-entry').dataset.backdrop, undefined, 'the scene fills the window, so no blurred copy lies behind it');
    assert.equal(sceneEl().querySelector('.dagger-title-scene-town').src, webp('refreshed.screen.title'));
    assert.equal(sceneEl().querySelectorAll('.dagger-title-scene-clouds').length, 2);
    assert.ok(sceneEl().querySelector('.dagger-title-scene-sea').style.backgroundImage.includes(webp('refreshed.title-scene.sea')));
    assert.equal(sceneEl().querySelector('.dagger-title-scene-window').src, webp('refreshed.title-scene.window'));
    assert.equal(sceneEl().querySelectorAll('.dagger-title-scene-lit').length, 2);
    assert.equal(sceneEl().querySelectorAll('.dagger-title-scene-lamp').length, 1);
    assert.equal(sceneEl().querySelectorAll('.dagger-title-scene-flame').length, 2);
    assert.equal(sceneEl().getAttribute('aria-hidden'), 'true', 'a picture, not a control');
    // The game's name is drawn as the scene's logo, at its place in the window; the heading stays for assistive tech, out of sight.
    const name = () => f.root.querySelector('.dagger-entry-name');
    const logo = sceneEl().querySelector('.dagger-title-scene-logo');
    assert.equal(logo.src, webp('refreshed.title-scene.logo'));
    assert.equal(logo.alt, '', 'the heading names the game, so the picture is not read twice');
    assert.deepEqual([logo.style.left, logo.style.top, logo.style.width], ['920px', '199px', '721px']);
    assert.equal(name().hidden, false);
    assert.equal(name().textContent, 'Daggerfall');
    assert.ok(name().classList.contains('dagger-entry-name-drawn'));
    // Every control stays over it.
    assert.equal(sceneEl().parentElement.firstElementChild, sceneEl(), 'the scene is the bottom layer of the title');
    for (const testid of ['entry-create-character', 'entry-bundle']) assert.ok(f.root.querySelector(`[data-testid="${testid}"]`));
    assert.equal(f.root.querySelector('.dagger-entry-begin').hidden, false);

    // Classic art draws the classic title, so the scene goes.
    f.publish({ mode: 'title', uiArt: art, uiArtRevision: art.revision, gameName: 'Daggerfall', screens: { 'screen.title': 'screen.title' } });
    assert.equal(sceneEl().hidden, true);
    assert.equal(screen().hidden, false);
    assert.equal(screen().src, png);
    assert.equal(name().hidden, true, 'the classic title carries its own lettering');

    // A scene whose layers have not all arrived is not drawn: the painting stands until they come, with the name set as text.
    for (const missing of ['refreshed.title-scene.sea', 'refreshed.title-scene.logo']) {
      const partial = { revision: `s2-${missing}`, titleScene, images: art.images.filter(image => image.id !== missing) };
      f.publish({ mode: 'title', uiArt: partial, uiArtRevision: partial.revision, gameName: 'Daggerfall', screens: { 'screen.title': 'refreshed.screen.title' } });
      assert.equal(sceneEl().hidden, true);
      assert.equal(screen().hidden, false);
      assert.equal(screen().src, webp('refreshed.screen.title'));
      assert.equal(name().hidden, false);
      assert.equal(name().classList.contains('dagger-entry-name-drawn'), false);
    }

    // Leaving the title leaves the scene behind.
    f.publish({ mode: 'title', uiArt: art, uiArtRevision: art.revision, gameName: 'Daggerfall', screens: { 'screen.title': 'refreshed.screen.title' } });
    assert.equal(sceneEl().hidden, false);
    f.publish({ mode: 'playing' });
    assert.equal(sceneEl().hidden, true);
    // The page's art outlives a fixture: leave it naming the classic title, as later tests expect.
    f.publish({ mode: 'title', uiArt: { revision: 's3', images: [] }, uiArtRevision: 's3', screens: { 'screen.title': 'screen.title' } });
  } finally { f.dispose(); }
});

test('every menu panel is drawn at one of the standard sizes: wide for the item and reference screens, narrow for the rest', () => {
  const f = fixture();
  try {
    const menu = f.root.querySelector('.dagger-menu');
    assert.equal(menu.dataset.size, 'narrow');
    f.root.querySelector('[data-action="inventory"]').click();
    assert.equal(menu.dataset.size, 'wide');
    f.root.querySelector('.dagger-menu-panel > [data-action="back"]').click();
    assert.equal(menu.dataset.size, 'narrow', 'The home list is narrow.');
    f.root.querySelector('.dagger-menu-home [data-action="rest"]').click();
    assert.equal(menu.dataset.size, 'narrow');
    f.root.querySelector('.dagger-menu-panel > [data-action="back"]').click();
    f.root.querySelector('[data-action="help"]').click();
    assert.equal(menu.dataset.size, 'wide');
  } finally { f.dispose(); }
});

test('classic text reflows into its page, keeping the paragraphs its short lines end', () => {
  const journal = ['Sundas the 1st of Midyear, 3E405:', 'I am on a mission from the emperor to investigate', 'the shade of King Lysandus. His spirit has been',
    'haunting the city of Daggerfall. The emperor', 'himself has charged me with the duty of laying', 'his ghost to rest.',
    'There is also the minor matter of a letter', 'he sent to the Queen of Daggerfall.'].join('\n');
  assert.equal(reflow(journal), ['Sundas the 1st of Midyear, 3E405:',
    'I am on a mission from the emperor to investigate the shade of King Lysandus. His spirit has been haunting the city of Daggerfall. The emperor himself has charged me with the duty of laying his ghost to rest.',
    'There is also the minor matter of a letter he sent to the Queen of Daggerfall.'].join('\n\n'));
  // Centred lines lose the spaces that centred them, a blank line divides paragraphs, and a short heading stands alone.
  assert.equal(reflow('          Page 1\n   \n   The very first thing you want to do is to check\n   your controls.'),
    'Page 1\n\nThe very first thing you want to do is to check your controls.');
  assert.equal(reflow('Every line of one\nsentence joins.'), 'Every line of one sentence joins.');
});

test('help pages name the controls the player has bound, on the device in use, and turn with the pages', () => {
  const f = fixture();
  try {
    const help = [
      { title: 'Getting around', paragraphs: [[{ text: 'Hold ' }, { action: 'run' }, { text: ' to run.' }]] },
      { title: 'Saving', paragraphs: [[{ text: 'Quick save with ' }, { action: 'quick-save' }, { text: '.' }]] },
    ];
    const controls = { diagnostic: '', bindings: [
      { id: 'run', category: 'movement', label: 'Run', keys: ['ShiftLeft'], fixed: false, buttons: [10] },
      { id: 'quick-save', category: 'saves', label: 'Quick save', keys: ['F5'], fixed: false, buttons: [] }] };
    f.publish({ help, controls });
    f.root.querySelector('[data-action="help"]').click();
    const page = () => f.root.querySelector('.dagger-help-page');
    assert.equal(f.root.querySelector('.dagger-help-root').hidden, false);
    assert.equal(page().querySelector('h3').textContent, 'Getting around');
    assert.equal(page().querySelector('p').textContent, 'Hold Left Shift to run.', 'The key the player bound, not a default.');
    f.publish({ help, controls, inputDevice: 'controller' });
    assert.equal(page().querySelector('p').textContent, 'Hold Left stick press to run.');
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'PageDown', bubbles: true, cancelable: true }));
    assert.equal(page().querySelector('h3').textContent, 'Saving');
    // An action with no button on this device is named by what it does.
    assert.equal(page().querySelector('kbd').textContent, 'Quick save');
    assert.equal(page().querySelector('kbd').classList.contains('is-unbound'), true);
  } finally { f.dispose(); }
});

test('Help offers the tutorial, which starts only when taken and closes the menu for play', () => {
  const f = fixture();
  try {
    const help = [{ title: 'Getting around', paragraphs: [[{ text: 'Walk about.' }]] }];
    f.publish({ help, tutorial: { offer: 'A short tutorial walks you through your first steps.', running: false, page: null } });
    assert.equal(f.actions.some(action => action.action === 'tutorial-start'), false, 'Nothing starts the tutorial unasked.');
    f.root.querySelector('[data-action="help"]').click();
    const offer = f.root.querySelector('.dagger-help-tutorial');
    const take = offer.querySelector('.dagger-help-tutorial-start');
    assert.equal(offer.hidden, false);
    assert.equal(offer.querySelector('p').textContent, 'A short tutorial walks you through your first steps.');
    assert.equal(take.textContent, 'Take the tutorial');
    take.click();
    assert.deepEqual(f.actions.slice(-2), [{ action: 'tutorial-start' }, { action: 'menu', open: false }]);
    assert.equal(f.root.querySelector('.dagger-menu').open, false, 'The tutorial plays over the world, so the menu closes for it.');
    f.publish({ help, tutorial: { offer: 'A short tutorial walks you through your first steps.', running: true, page: null } });
    f.root.querySelector('[data-action="help"]').click();
    assert.equal(take.disabled, true);
    assert.equal(take.textContent, 'Tutorial under way');
    // A game with no tutorial offers none.
    f.publish({ help });
    assert.equal(offer.hidden, true);
  } finally { f.dispose(); }
});

test('a tutorial page names the player\'s controls and reads on, finishes or ends by its own choice', () => {
  const f = fixture();
  try {
    const controls = { diagnostic: '', bindings: [{ id: 'inventory', category: 'interface', label: 'Inventory', keys: ['KeyI'], fixed: false, buttons: [8] }] };
    const page = (index, count) => ({ offer: 'Tutorial.', running: true, page: { index, count,
      content: { title: 'Arm yourself', paragraphs: [[{ text: 'Open your inventory with ' }, { action: 'inventory' }, { text: '.' }]] } } });
    f.publish({ controls, tutorial: page(1, 3) });
    const card = f.root.querySelector('.dagger-tutorial');
    assert.equal(card.open, true);
    assert.equal(card.querySelector('.dagger-tutorial-progress').textContent, 'Tutorial · 2 of 3');
    assert.equal(card.querySelector('h3').textContent, 'Arm yourself');
    assert.equal(card.querySelector('.dagger-tutorial-page p').textContent, 'Open your inventory with I.');
    card.querySelector('.dagger-tutorial-next').click();
    assert.deepEqual(f.actions.at(-1), { action: 'tutorial-continue', page: 1 });
    // Back puts the page aside and reads on; it does not end the tutorial.
    card.dispatchEvent(new window.Event('cancel', { cancelable: true }));
    assert.deepEqual(f.actions.at(-1), { action: 'tutorial-continue', page: 1 });
    card.querySelector('.dagger-tutorial-end').click();
    assert.deepEqual(f.actions.at(-1), { action: 'tutorial-end' });
    f.publish({ controls, tutorial: page(2, 3) });
    assert.equal(card.querySelector('.dagger-tutorial-next').textContent, 'Finish');
    f.publish({ controls, tutorial: { offer: 'Tutorial.', running: true, page: null } });
    assert.equal(card.open, false, 'Between pages the card goes and play runs.');
  } finally { f.dispose(); }
});

test('repeated notebook projections retain note drafts and the focused textarea', () => {
  const f = fixture();
  try {
    const notebook = { revision: '12', book: null, notes: [{ id: 'note:1', text: 'Published note.' }] };
    f.publish({ notebook });
    f.root.querySelector('[data-action="journal"]').click();
    const row = f.root.querySelector('[data-testid="notebook-note-note:1"]');
    const edit = row.querySelector('textarea');
    edit.focus();
    edit.value = 'Unsubmitted draft.';

    f.publish({ notebook });

    assert.equal(f.root.querySelector('[data-testid="notebook-note-note:1"] textarea'), edit);
    assert.equal(edit.value, 'Unsubmitted draft.');
    assert.equal(document.activeElement, edit);
  } finally { f.dispose(); }
});

test('a changed note keeps its text on the way to Save and after a refusal, and takes the text the game saved', () => {
  const f = fixture();
  try {
    const publish = (revision, text) => f.publish({ notebook: { revision, book: null, notes: [{ id: 'note:1', text }] } });
    publish('12', 'Published note.');
    f.root.querySelector('[data-action="journal"]').click();
    const row = f.root.querySelector('[data-testid="notebook-note-note:1"]');
    const edit = row.querySelector('textarea');
    const save = row.querySelector('button');
    edit.focus();
    edit.value = 'Changed note. ';
    save.focus();
    publish('13', 'Published note.');
    assert.equal(edit.value, 'Changed note. ');
    save.click();
    assert.deepEqual(f.actions.at(-1), { action: 'notebook-edit', revision: '13', note: 'note:1', text: 'Changed note.' });
    // Refused: the saved text is as before, and the change can be saved again.
    publish('14', 'Published note.');
    assert.equal(edit.value, 'Changed note. ');
    save.click();
    publish('15', 'Changed note.');
    assert.equal(edit.value, 'Changed note.');
  } finally { f.dispose(); }
});

test('a new note stays in its field until the game has taken it', () => {
  const f = fixture();
  try {
    const kept = { id: 'note:1', text: 'Kept.' };
    const publish = (revision, notes) => f.publish({ notebook: { revision, book: null, notes } });
    publish('3', [kept]);
    f.root.querySelector('[data-action="journal"]').click();
    const input = f.root.querySelector('[aria-label="New notebook note"]');
    const send = () => input.closest('form').dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    input.value = 'New note.';
    send();
    // Refused: the notebook had changed, and the note is not in it.
    publish('4', [kept]);
    assert.equal(input.value, 'New note.');
    send();
    assert.deepEqual(f.actions.at(-1), { action: 'notebook-add', revision: '4', text: 'New note.' });
    publish('5', [kept, { id: 'note:2', text: 'New note.' }]);
    assert.equal(input.value, '');
    // Words begun after sending stay when the sent note arrives.
    input.value = 'Second.';
    send();
    input.value = 'Third, begun.';
    publish('6', [kept, { id: 'note:2', text: 'New note.' }, { id: 'note:3', text: 'Second.' }]);
    assert.equal(input.value, 'Third, begun.');
  } finally { f.dispose(); }
});

test('mode screens follow projection and a mode without a backdrop hides both', () => {
  const f = fixture();
  try {
    const death = f.root.querySelector('.dagger-death');
    const title = f.root.querySelector('.dagger-entry');
    const art = { revision: 'screen-test', images: [
      { id: 'screen.title', image: 'data:image/png;base64,dGl0bGU=' },
      { id: 'screen.death', image: 'data:image/png;base64,ZGVhdGg=' },
    ] };
    f.publish({ mode: 'title', uiArt: art, uiArtRevision: art.revision });
    assert.equal(title.hidden, false);
    assert.equal(death.hidden, true);
    assert.equal(f.root.querySelector('.dagger-entry-screen').getAttribute('src'), art.images[0].image);
    f.publish({ mode: 'dead' });
    assert.equal(title.hidden, true);
    assert.equal(death.hidden, false);
    assert.equal(f.root.querySelector('.dagger-death-screen').getAttribute('src'), art.images[1].image);
    for (const mode of ['playing', 'modal']) {
      f.publish({ mode });
      assert.equal(title.hidden, true);
      assert.equal(death.hidden, true);
    }
  } finally { f.dispose(); }
});

test('the compass slides with the published yaw, names the ruleset heading and clears without a view', () => {
  const f = fixture();
  try {
    f.publish({ view: { yawRadians: 0, interaction: 'aiming', heading: 'north' } });
    assert.equal(f.root.querySelector('.dagger-view').textContent, 'Facing north');
    const wind = letter => [...f.root.querySelectorAll('.dagger-compass-wind')].find(mark => mark.textContent === letter);
    // Facing north, N is at the centre, E a quarter turn right at the edge, S behind and hidden.
    assert.equal(wind('N').style.left, '50%');
    assert.equal(wind('E').style.left, '100%');
    assert.equal(wind('S').hidden, true);
    f.publish({ view: { yawRadians: Math.PI / 2, interaction: 'aiming', heading: 'east' } });
    assert.equal(f.root.querySelector('.dagger-view').textContent, 'Facing east');
    assert.equal(wind('E').style.left, '50%');
    assert.equal(wind('N').style.left, '0%');
    assert.equal(wind('W').hidden, true);
    f.publish();
    assert.equal(f.root.querySelector('.dagger-view').textContent, '');
    assert.equal(f.root.querySelector('.dagger-compass').hidden, true);
  } finally { f.dispose(); }
});

test('quest messages dismiss by durable entry identity even when their text is identical', () => {
  const f = fixture();
  try {
    const message = { instance: 'quest:1', message: 10, delivery: 'popup', heading: 'Message', text: 'Same text.', signoff: null,
      diagnostics: ['%qdt has no context.'], promptId: null, options: [], entryId: 'quest-message:1' };
    f.publish({ quests: { deliveries: [message, { ...message, entryId: 'quest-message:2' }], journal: { active: [], finished: [] }, pending: null } });
    const buttons = f.root.querySelectorAll('.dagger-quest-popup button');
    assert.equal(buttons.length, 2);
    assert.equal(f.root.querySelector('.dagger-quest-popup strong').textContent, 'Message');
    assert.doesNotMatch(f.root.querySelector('.dagger-quest-popup').textContent, /has no context/);
    buttons[1].click();
    assert.deepEqual(f.actions.at(-1), { action: 'quest-dismiss', questInstance: 'quest:1', questDelivery: 'quest-message:2' });
    f.publish({ quests: { deliveries: [message], journal: { active: [], finished: [] }, pending: null } });
    assert.equal(f.root.querySelectorAll('.dagger-quest-popup').length, 1);
  } finally { f.dispose(); }
});

test('a projected quest prompt renders once and returns the selected semantic choice', () => {
  const f = fixture();
  try {
    const prompt = { instance: 'quest:1', message: 1010, delivery: 'prompt', text: 'Will you help?', signoff: null, diagnostics: [], promptId: 'prompt:1', options: [{ id: 3, label: 'Yes' }, { id: 4, label: 'No' }] };
    f.publish({ quests: { deliveries: [prompt], journal: { active: [], finished: [] }, pending: prompt } });
    assert.equal(f.root.querySelector('.dagger-quest-prompt p').textContent, 'Will you help?');
    f.root.querySelector('.dagger-quest-prompt button').click();
    assert.deepEqual(f.actions.at(-1), { action: 'quest-choice', questInstance: 'quest:1', questMessage: 1010, questPrompt: 'prompt:1', questChoice: 3 });
    f.publish({ quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null } });
    assert.equal(f.root.querySelector('.dagger-quest-prompt'), null);
  } finally { f.dispose(); }
});

test('a title that cannot start offers Import, shows the tool while it runs and offers it again after a failure', () => {
  const f = fixture();
  try {
    const q = id => f.root.querySelector(`[data-testid="${id}"]`);
    const blocked = (state, status, output = '') => ({ mode: 'title', unavailable: { title: 'Daggerfall cannot start',
      problems: ['The Daggerfall data is not imported. Choose Import and select the folder Daggerfall is installed in, or its ARENA2 folder.'],
      import: { state, status, output } } });
    f.publish(blocked('idle', 'Import converts your own copy of Daggerfall.'));
    assert.equal(q('entry-unavailable').hidden, false);
    assert.equal(q('entry-import').hidden, false);
    assert.equal(q('entry-import-cancel').hidden, true);
    assert.equal(q('entry-import-output').hidden, true);
    assert.equal(document.activeElement, q('entry-import'));
    // Nothing that starts a game is offered beside it.
    assert.equal(f.root.querySelector('.dagger-entry-begin').hidden, true);
    q('entry-import').click();
    assert.deepEqual(f.actions.at(-1), { action: 'content-import' });

    // While the tool runs its output scrolls below and only Cancel is offered.
    f.publish(blocked('running', 'Importing /games/Daggerfall…', 'staged step 1\nstaged step 2'));
    assert.equal(q('entry-import').hidden, true);
    assert.equal(q('entry-import-cancel').hidden, false);
    assert.equal(q('entry-import-output').textContent, 'staged step 1\nstaged step 2');
    assert.match(f.root.querySelector('.dagger-entry-import-status').textContent, /Importing \/games\/Daggerfall/);
    q('entry-import-cancel').click();
    assert.deepEqual(f.actions.at(-1), { action: 'content-import-cancel' });

    // A failure keeps the last output and offers Import again.
    f.publish(blocked('failed', 'The import was cancelled. Choose Import to try again.', 'staged step 2'));
    assert.equal(q('entry-import').hidden, false);
    assert.equal(q('entry-import-cancel').hidden, true);
    assert.equal(q('entry-import-output').textContent, 'staged step 2');

    // A screen whose content cannot be imported offers no Import.
    f.publish({ mode: 'title', unavailable: { title: 'Daggerfall cannot start', problems: ['No game can be composed.'], import: null } });
    assert.equal(q('entry-import').hidden, true);
  } finally { f.dispose(); }
});

test('the title screen offers the games the product publishes and sends the one chosen', () => {
  const f = fixture();
  try {
    const select = () => f.root.querySelector('[data-testid="entry-bundle"]');
    f.publish({ mode: 'title', bundles: { current: 'daggerfall.classic', options: [
      { id: 'daggerfall.classic', title: 'Classic Daggerfall' }, { id: 'daggerfall.town-start', title: 'Developer: Charing town start' }] } });
    assert.equal(select().parentElement.hidden, false);
    // The game is a cycler a pad can step: it shows the current game's title and steps to the next.
    const cycler = select().querySelector('[data-cycler="Game"]');
    assert.equal(cycler.dataset.value, 'daggerfall.classic');
    assert.equal(cycler.querySelector('output').textContent, 'Classic Daggerfall');
    cycler.querySelector('[aria-label="Next game"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'bundle-select', key: 'daggerfall.town-start' });
    // Stepping only records the choice: the next snapshot names it current and the step keeps focus.
    cycler.querySelector('[aria-label="Next game"]').focus();
    f.publish({ mode: 'title', bundles: { current: 'daggerfall.town-start', options: [
      { id: 'daggerfall.classic', title: 'Classic Daggerfall' }, { id: 'daggerfall.town-start', title: 'Developer: Charing town start' }] } });
    assert.equal(select().parentElement.hidden, false);
    assert.equal(select().querySelector('[data-cycler="Game"] output').textContent, 'Developer: Charing town start');
    assert.equal(document.activeElement, select().querySelector('[aria-label="Next game"]'));
    // Moving away is not undone by the next snapshot.
    f.root.querySelector('[data-testid="entry-create-character"]').focus();
    f.publish({ mode: 'title', bundles: { current: 'daggerfall.town-start', options: [
      { id: 'daggerfall.classic', title: 'Classic Daggerfall' }, { id: 'daggerfall.town-start', title: 'Developer: Charing town start' }] } });
    assert.equal(document.activeElement, f.root.querySelector('[data-testid="entry-create-character"]'));

    // One game is no choice, and a game that has begun offers none.
    f.publish({ mode: 'title', bundles: { current: 'daggerfall.classic', options: [{ id: 'daggerfall.classic', title: 'Classic Daggerfall' }] } });
    assert.equal(select().parentElement.hidden, true);
    f.publish({ mode: 'title', bundles: null });
    assert.equal(select().parentElement.hidden, true);
  } finally { f.dispose(); }
});

test('title character choices are projected and committed through semantic actions', () => {
  const f = fixture();
  try {
    const sheet = { name: 'Nameless', attributes: [], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [], grantedSkills: [], creationAvailable: true };
    f.publish({ mode: 'title', character: { ...sheet, creation: {
      editing: false, current: { name: 'Nameless', race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'class00' },
      races: [{ id: 'breton', label: 'Breton', available: true, restriction: null }],
      careers: [{ id: 'class00', label: 'Mage', available: true, restriction: null }],
      faces: [{ index: 0, mediaId: 'character.head.male.00.0' }], reflexes: [{ value: 2, label: 'Average' }],
    } } });
    f.root.querySelector('[data-testid="character-begin"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-begin' });
    const creation = (name, blocked) => ({ mode: 'title', character: { ...sheet, creation: {
      editing: true, mode: 'character-pick', classQuestionsAvailable: true, current: { name, race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'class00' },
      races: [{ id: 'breton', label: 'Breton', available: true, restriction: null }, { id: 'nord', label: 'Nord', available: true, restriction: null },
        { id: 'argonian', label: 'Argonian', available: false, restriction: 'No complete character media is published.' }],
      careers: [{ id: 'class00', label: 'Mage', available: true, restriction: null }],
      faces: [{ index: 0, mediaId: 'character.head.male.00.0' }, { index: 1, mediaId: 'character.head.male.00.1' }], reflexes: [{ value: 2, label: 'Average' }],
      genders: [{ id: 'male', label: 'Male' }, { id: 'female', label: 'Female' }], blocked, quickStartBlocked: null,
      background: { biographyClassIndex: 0, biography: ['A readable biography.'], attributeBonusPool: 2, remainingAttributePoints: 0, primarySkillPoints: 0, majorSkillPoints: 0, minorSkillPoints: 0,
        questions: [], attributes: [{ id: 'strength', label: 'Strength', rolled: 50, allocated: 2, value: 52, maximum: 100, canAllocate: false }],
        skills: [], startingGrants: [] },
    } } });
    f.publish(creation('', ['Enter a name.']));
    // Every choice is labelled, and the ruleset's reasons hold the commit until the draft is complete.
    for (const label of ['Name', 'Race', 'Gender', 'Face', 'Reflexes', 'Career']) assert.ok([...f.root.querySelectorAll('label')].some(item => item.firstChild?.textContent === label), label);
    const commit = f.root.querySelector('[data-testid="character-commit"]');
    assert.equal(commit.disabled, true);
    assert.match(f.root.querySelector('[data-testid="character-commit-blocked"]').textContent, /Enter a name/);
    // Choices are cyclers a pad can step: the next race skips the one the ruleset marks unavailable, and is sent at once.
    f.root.querySelector('[aria-label="Next race"]').click();
    assert.equal(f.root.querySelector('[data-cycler="Race"]').dataset.value, 'nord');
    assert.equal(f.actions.at(-1).race, 'nord');
    f.root.querySelector('[aria-label="Next race"]').click();
    assert.equal(f.root.querySelector('[data-cycler="Race"]').dataset.value, 'breton');
    // The name is sent as it changes; the ruleset's answer unblocks the commit without rebuilding the field.
    const name = f.root.querySelector('[aria-label="Character name"]');
    name.focus(); name.value = 'Aubk-i'; name.dispatchEvent(new window.Event('change', { bubbles: true }));
    assert.equal(f.actions.at(-1).name, 'Aubk-i');
    f.publish(creation('Aubk-i', []));
    assert.equal(f.root.querySelector('[aria-label="Character name"]'), name);
    assert.equal(document.activeElement, name);
    assert.equal(commit.disabled, false);
    commit.click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-commit', name: 'Aubk-i', race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'class00', backgroundAnswers: '', attributeAllocations: 'strength:2', skillAllocations: '' });
    // The shoulder buttons cross the long form a part at a time.
    f.pad('button-5');
    assert.ok(f.root.querySelector('.dagger-creation-class').contains(document.activeElement), 'RB jumps to the class.');
    f.pad('button-5');
    assert.ok(f.root.querySelector('.dagger-creation-background').contains(document.activeElement), 'RB again jumps to the background.');
    f.pad('button-4'); f.pad('button-4');
    assert.ok(f.root.querySelector('.dagger-creation-identity').contains(document.activeElement), 'LB steps back to the identity.');
    // The ✎ beside the name opens the letter picker, so a pad can type it.
    f.root.querySelector('.dagger-creation-name-row .dagger-letter-picker-open').click();
    const picker = f.root.querySelector('.dagger-letter-picker');
    assert.equal(picker.open, true);
    // It edits what is there: delete a letter, then one more capitalised after the hyphen as a new word.
    picker.querySelector('[aria-label="Delete the last letter"]').click();
    picker.querySelector('[aria-label="Letter K"]').click();
    picker.querySelector('[aria-label="Done"]').click();
    assert.equal(picker.open, false);
    assert.equal(name.value, 'Aubk-K');
    assert.equal(f.actions.at(-1).name, 'Aubk-K');
  } finally { f.dispose(); }
});

test('played characters do not expose character creation controls', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'playing', character: {
      name: 'Aubk-i', attributes: [], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [], grantedSkills: [],
      creationAvailable: false,
      creation: {
        editing: false, current: { name: 'Aubk-i', race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'class00' },
        races: [{ id: 'breton', label: 'Breton', available: true, restriction: null }],
        careers: [{ id: 'class00', label: 'Mage', available: true, restriction: null }],
        faces: [{ index: 0, mediaId: 'character.head.male.00.0' }], reflexes: [{ value: 2, label: 'Average' }],
      },
    } });
    assert.equal(f.root.querySelector('[data-testid="character-begin"]'), null);
    assert.equal(f.root.querySelector('[data-testid="character-commit"]'), null);
  } finally { f.dispose(); }
});

test('title creation renders normalized questions and sends each allocation for the ruleset to bound', () => {
  const f = fixture();
  try {
    const draft = (strength, remaining, canAllocate) => ({ mode: 'title', character: {
      name: 'Nameless', attributes: [], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [], grantedSkills: [], creationAvailable: true,
      creation: { editing: true, mode: 'character-pick', current: { name: 'Nameless', race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'class00' },
        races: [{ id: 'breton', label: 'Breton', available: true, restriction: null }], careers: [{ id: 'class00', label: 'Mage', available: true, restriction: null }], faces: [{ index: 0, mediaId: 'character.head.male.00.0' }], reflexes: [{ value: 2, label: 'Average' }],
        genders: [{ id: 'male', label: 'Male' }, { id: 'female', label: 'Female' }], blocked: remaining > 0 ? [`Spend ${remaining} more bonus points.`, 'Spend 5 more primary skill points.'] : ['Spend 5 more primary skill points.'], quickStartBlocked: null,
        background: { biographyClassIndex: 0, biography: ['A readable biography.'], attributeBonusPool: 6, remainingAttributePoints: remaining, primarySkillPoints: 5, majorSkillPoints: 6, minorSkillPoints: 6,
          questions: [{ number: 1, text: 'Where did you study?', selectedLetter: 'a', answers: [{ letter: 'a', text: 'At home.' }, { letter: 'b', text: 'At court.' }] }],
          attributes: [{ id: 'strength', label: 'Strength', rolled: 50, allocated: strength, value: 50 + strength, maximum: 100, canAllocate }],
          skills: [{ id: 'medical', label: 'Medical', tier: 'primary', rolled: 28, allocated: 1, biographyBonus: 0, value: 29, canAllocate: true }],
          startingGrants: [{ itemId: 'template-113-iron', label: 'Longsword', templateIndex: 113, quantity: 1, sourceEffect: 'IT 3 0 0' }] },
      },
    } });
    f.publish(draft(2, 4, true));
    assert.match(f.root.querySelector('[data-testid="character-biography"]').textContent, /readable biography/);
    assert.equal(f.root.querySelector('[data-testid="character-starting-grants"]').textContent, 'Starting grants: 1 × Longsword.');
    assert.equal(f.root.querySelector('[data-testid="character-background-unsupported-effects"]'), null, 'Effects the game does not model are not told to the player.');
    const add = label => f.root.querySelector(`[aria-label="Add a point to ${label}"]`);
    // What is left and whether a point can go to a row are the ruleset's.
    assert.equal(f.root.querySelector('[data-testid="character-allocation-pools"]').textContent, '4 bonus points left');
    assert.match(f.root.querySelector('h4[data-tier="primary"]').textContent, /5 points left/);
    assert.equal(f.root.querySelector('[data-testid="character-commit"]').disabled, true);
    assert.match(f.root.querySelector('[data-testid="character-commit-blocked"]').textContent, /Spend 4 more bonus points\. Spend 5 more primary skill points\./);
    // A step is sent at once, with the whole draft.
    add('Strength').focus();
    add('Strength').click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-update', name: 'Nameless', race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'class00', backgroundAnswers: '1:a', attributeAllocations: 'strength:3', skillAllocations: 'medical:1' });
    // A second press before the ruleset answers asks from the published draft too, so a step it refuses
    // is never carried into the next one.
    add('Strength').click();
    assert.equal(f.actions.at(-1).attributeAllocations, 'strength:3');
    f.root.querySelector('[aria-label="Add a point to Medical"]').click();
    assert.deepEqual([f.actions.at(-1).attributeAllocations, f.actions.at(-1).skillAllocations], ['strength:2', 'medical:2']);
    // The ruleset's answer redraws the row and keeps focus on the step; when the pool is spent the step is refused.
    f.publish(draft(6, 0, false));
    assert.equal(f.root.querySelector('[aria-label="Attributes strength"]').textContent, '+6');
    assert.equal(add('Strength').disabled, true);
    assert.equal(f.root.querySelector('[data-testid="character-allocation-pools"]').textContent, '0 bonus points left');
    assert.equal(document.activeElement, f.root.querySelector('[aria-label="Remove a point from Strength"]'), 'Focus moves to the nearest step still usable.');
    f.root.querySelector('[aria-label="Next background question 1"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-update', name: 'Nameless', race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'class00', backgroundAnswers: '1:b', attributeAllocations: 'strength:6', skillAllocations: 'medical:1' });
    f.root.querySelector('[data-testid="character-background-reroll"]').click();
    assert.equal(f.actions.at(-1).action, 'character-background-reroll');
  } finally { f.dispose(); }
});

test('quick start sends the draft identity and career without background fields, as the ruleset allows', () => {
  const f = fixture();
  try {
    const publish = quickStartBlocked => f.publish({ mode: 'title', character: {
      name: 'Nameless', attributes: [], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [], grantedSkills: [], creationAvailable: true,
      creation: { editing: true, current: { name: '', race: 'breton', gender: 'female', faceIndex: 0, reflexes: 2, career: 'class00' },
        races: [{ id: 'breton', label: 'Breton', available: true, restriction: null }], careers: [{ id: 'class00', label: 'Mage', available: true, restriction: null }], faces: [{ index: 0, mediaId: 'character.head.female.00.0' }], reflexes: [{ value: 2, label: 'Average' }],
        genders: [{ id: 'male', label: 'Male' }, { id: 'female', label: 'Female' }], blocked: ['Enter a name.', 'Roll a background.'], quickStartBlocked,
        background: null },
    } });
    publish(null);
    const quickStart = f.root.querySelector('[data-testid="character-quick-start"]');
    assert.equal(quickStart.disabled, false);
    assert.equal(f.root.querySelector('[data-testid="character-commit"]').disabled, true, 'An ordinary commit still needs a name and a background.');
    quickStart.click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-quick-start', name: '', race: 'breton', gender: 'female', faceIndex: 0, reflexes: 2, career: 'class00' });
    publish('Choose each trained skill once.');
    assert.equal(quickStart.disabled, true);
    assert.equal(quickStart.dataset.tooltip, 'Choose each trained skill once.');
  } finally { f.dispose(); }
});

test('loot sits beside the pack: Take moves a chosen part of a stack or a whole item, and Take All takes everything', () => {
  const f = fixture();
  try {
    const row = (key, overrides) => ({ key, definition: key, label: key, quantity: '1', weight: 1, value: 1, details: '', icon: null,
      condition: null, identified: true, gridSlot: null, equippedSlots: [], compatibleSlots: [], ...overrides });
    f.publish({ mode: 'modal',
      inventory: { gridCapacity: 80, revision: '1', message: '', equipmentChange: null, slots: [], items: [row('stack:gold', { label: 'Gold', quantity: '25', stackable: true, gridSlot: 0 })],
        encumbrance: { currentClassicUnits: 4000, maximumClassicUnits: 20000, canMove: true, currentKilograms: 10, maximumKilograms: 50 } },
      loot: { container: '2000:1', revision: '3', title: 'Rat — loot', message: 'Choose an item to take, or take everything.',
        items: [row('stack:5', { label: 'Arrows', quantity: '12', stackable: true, weightKilograms: .1, value: 1 }), row('unique:9', { label: 'Dagger' })] } });
    const panel = f.root.querySelector('.dagger-loot');
    const source = panel.querySelector('[data-transfer-side="source"]');
    const pack = panel.querySelector('[data-transfer-side="pack"]');
    assert.equal(document.activeElement, source.querySelector('[data-transfer-key="stack:5"]'), 'The loot screen opens on its first Take.');
    assert.match(pack.textContent, /Gold × 25/, 'The pack pane shows what the player carries.');
    assert.equal(pack.querySelector('button'), null, 'Nothing is put into a corpse.');
    assert.match(panel.querySelector('.dagger-transfer-load').textContent, /Load 10 \/ 50 kg/);
    // A stack's row states the whole stack's weight and worth from one arrow's.
    assert.match(source.querySelector('[data-transfer-item="stack:5"]').textContent, /1\.2 kg · 12 gold/);
    const quantity = source.querySelector('[data-transfer-item="stack:5"] .dagger-stepper input');
    assert.equal(quantity.max, '12');
    assert.equal(source.querySelector('[data-transfer-item="unique:9"] .dagger-stepper'), null, 'A unique item is taken whole.');
    quantity.value = '4';
    quantity.dispatchEvent(new window.Event('change', { bubbles: true }));
    source.querySelector('[data-transfer-key="stack:5"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'loot-take', container: '2000:1', revision: '3', item: 'stack:5', amount: 4 });
    source.querySelector('[data-transfer-key="unique:9"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'loot-take', container: '2000:1', revision: '3', item: 'unique:9', amount: 1 });
    // Take all sits at the window's foot with Exit and Back, first in their focus order, not over the panes.
    const takeAll = f.root.querySelector('.dagger-loot-take-all');
    assert.equal(panel.contains(takeAll), false);
    assert.deepEqual([...f.root.querySelectorAll('.dagger-menu-panel > button:not([hidden])')].map(button => button.textContent),
      ['Take all', 'Exit loot', 'Back to menu']);
    takeAll.click();
    assert.deepEqual(f.actions.at(-1), { action: 'loot-take-all', container: '2000:1', revision: '3' });
    f.publish({ mode: 'modal', loot: { container: '2000:1', revision: '4', title: 'Rat — loot', message: 'Took all 2 items.', items: [] } });
    assert.equal(takeAll.disabled, true);
    assert.match(source.textContent, /Nothing left to take/);
  } finally { f.dispose(); }
});

test('an empty loot panel presents its owner message exactly once', () => {
  const f = fixture();
  try {
    const message = 'Empty. This container remains open until Exit.';
    f.publish({ mode: 'modal', loot: { container: '2000:1', revision: '1', title: 'Rat — loot', items: [], message } });
    const panel = f.root.querySelector('.dagger-loot');
    assert.equal(panel.textContent.split(message).length - 1, 1);
    f.publish({ mode: 'modal', loot: { container: '2000:1', revision: '2', title: 'Rat — loot', items: [], message: 'Loot changed. Choose the item again.' } });
    assert.match(panel.textContent, /Loot changed/);
    assert.doesNotMatch(panel.textContent, /Empty\./);
  } finally { f.dispose(); }
});

test('frame art awaits the first publication and reports unchanged missing sets once per panel', () => {
  const warnings = [];
  const warn = console.warn;
  console.warn = message => warnings.push(message);
  try {
    art.adopt({ revision: '', images: [] });
    art.reportMissingArt('test-inventory', ['panel', 'slot']);
    assert.equal(warnings.length, 0);
    art.adopt({ revision: 'partial-publication', images: [] });
    for (let frame = 0; frame < 4; frame++) {
      art.reportMissingArt('test-inventory', ['slot', 'panel']);
      art.reportMissingArt('test-loot', ['panel']);
    }
    assert.equal(warnings.length, 2);
    art.reportMissingArt('test-inventory', []);
    art.reportMissingArt('test-inventory', ['slot']);
    assert.equal(warnings.length, 3);
  } finally { console.warn = warn; art.adopt({ revision: '', images: [] }); }
});

test('kit art keeps how each image is drawn and drops a malformed statement', () => {
  try {
    art.adopt({ revision: 'kit', images: [
      { id: 'ui.stone.window.v2', image: 'data:image/png;base64,AA==', display: { scale: 0.5, slice: [64, 64, 64, 64], hotspot: null } },
      { id: 'ui.cursor.grab.v2', image: 'data:image/png;base64,AA==', display: { scale: 0.5, slice: null, hotspot: [32, 32] } },
      { id: 'ui.stone.bad.v2', image: 'data:image/png;base64,AA==', display: { scale: 0.5, slice: [1, 2, 3], hotspot: [-1, 0] } },
      { id: 'ui.stone.unscaled.v2', image: 'data:image/png;base64,AA==', display: { scale: 0 } },
      { id: 'screen.title', image: 'data:image/png;base64,AA==' },
    ] });
    assert.deepEqual(art.display('ui.stone.window.v2'), { scale: 0.5, slice: [64, 64, 64, 64], hotspot: null });
    assert.deepEqual(art.display('ui.cursor.grab.v2'), { scale: 0.5, slice: null, hotspot: [32, 32] });
    assert.deepEqual(art.display('ui.stone.bad.v2'), { scale: 0.5, slice: null, hotspot: null });
    assert.equal(art.display('ui.stone.unscaled.v2'), null);
    assert.equal(art.display('screen.title'), null);
    assert.notEqual(art.image('screen.title'), null);
    art.adopt({ revision: 'next', images: [] });
    assert.equal(art.display('ui.stone.window.v2'), null);
  } finally { art.adopt({ revision: '', images: [] }); }
});

test('pending level up shows permanent and live values and sends guarded semantic choices', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'playing', character: {
      name: 'Aubk-i', attributes: [{ id: 'strength', label: 'Strength', value: 48, permanent: 50 }], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [], grantedSkills: [], creationAvailable: false, creation: null,
      levelUp: { title: 'Level up', level: 2, bonusPool: 4, remainingPoints: 4, healthGain: 6, canCommit: false,
        attributes: [{ id: 'strength', label: 'Strength', permanent: 50, live: 48, pending: 0, canAllocate: true }, { id: 'intelligence', label: 'Intelligence', permanent: 100, live: 100, pending: 0, canAllocate: false }] },
    } });
    assert.match(f.root.querySelector('[data-testid="character-sheet-attribute-strength"]').textContent, /48 live \/ 50 permanent/);
    assert.match(f.root.querySelector('[data-testid="character-level-up-summary"]').textContent, /4 of 4 points remain; health gain 6/);
    f.root.querySelector('[data-testid="character-level-up-strength"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-level-allocate', attribute: 'strength' });
    assert.equal(f.root.querySelector('[data-testid="character-level-up-intelligence"]').disabled, true);
    assert.equal(f.root.querySelector('[data-testid="character-level-up-commit"]').disabled, true);
    f.publish({ mode: 'playing', character: {
      name: 'Aubk-i', attributes: [{ id: 'strength', label: 'Strength', value: 48, permanent: 50 }], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [], grantedSkills: [], creationAvailable: false, creation: null,
      levelUp: { title: 'Level up', level: 2, bonusPool: 4, remainingPoints: 0, healthGain: 6, canCommit: true,
        attributes: [{ id: 'strength', label: 'Strength', permanent: 50, live: 48, pending: 4, canAllocate: false }] },
    } });
    f.root.querySelector('[data-testid="character-level-up-commit"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-level-commit' });
  } finally { f.dispose(); }
});

test('character sheet refreshes owner-published progression, resistance, affiliation, and retained history', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'playing', character: {
      name: 'Aubk-i', attributes: [], skills: [], equipment: [{ label: 'Iron Longsword', slots: ['Right Hand'], details: 'Condition: 2/2 (100%); Unidentified magical item', condition: { current: 2, maximum: 2, percentage: 100, broken: false }, identified: false }], resources: [], grantedSkills: [{ id: 'short-blade', tier: 'minor', label: 'Short Blade', tierLabel: 'Minor skill' }], creationAvailable: false,
      progression: { level: 2, experience: 750, skillProgress: 15, nextLevelSkillProgress: 17, pendingLevelUp: false },
      resistances: [{ id: 'resistance-fire', label: 'Resistance Fire', value: 15, permanent: 25 }],
      affiliations: [{ faction: 'Mephala', guildGroup: 'Daedra', rank: 1, reputation: 6, recognition: 3 }],
      history: { biography: ['A first retained account.'] },
    } });
    assert.match(f.root.querySelector('[aria-label="Player progression"]').textContent, /15 \/ 17 skill total/);
    assert.match(f.root.querySelector('[data-testid="character-sheet-resistance-resistance-fire"]').textContent, /15 live \/ 25 permanent/);
    assert.match(f.root.querySelector('[data-testid="character-sheet-affiliation-Mephala"]').textContent, /Rank 1.*Reputation 6.*Recognition 3/);
    assert.equal(f.root.querySelector('[data-testid="character-sheet-history-0"]').textContent, 'A first retained account.');
    const granted = f.root.querySelector('[data-testid="character-sheet-granted-short-blade"]');
    assert.equal(granted.textContent, 'Minor skill');
    assert.match(granted.parentElement.textContent, /Short Blade/);
    const equipment = [...f.root.querySelectorAll('.dagger-character-section')].find(section => section.querySelector('h3')?.textContent === 'Equipped items');
    assert.match(equipment.textContent, /Unidentified magical item/);

    f.publish({ mode: 'playing', character: {
      name: 'Aubk-i', attributes: [], skills: [], equipment: [{ label: 'Dagger of Fire', slots: ['Right Hand'], details: 'Condition: 1/2 (50%); Enchantment: Fire', condition: { current: 1, maximum: 2, percentage: 50, broken: false }, identified: true }], resources: [], grantedSkills: [], creationAvailable: false,
      progression: { level: 2, experience: 900, skillProgress: 17, nextLevelSkillProgress: 17, pendingLevelUp: true },
      resistances: [{ id: 'resistance-fire', label: 'Resistance Fire', value: 25, permanent: 25 }],
      affiliations: [{ faction: 'Mephala', guildGroup: 'Daedra', rank: 2, reputation: 9, recognition: 4, rankTitle: 'Journeyman' }],
      legalStandings: [{ region: 17, regionName: 'Daggerfall', reputation: -25, standing: 'a criminal', banished: true, current: true, label: 'Daggerfall: a criminal, banished' }],
      history: { biography: ['A revised retained account.'] },
    } });
    assert.match(f.root.querySelector('[aria-label="Player progression"]').textContent, /17 \/ 17 skill total.*Level up ready/);
    assert.match(f.root.querySelector('[data-testid="character-sheet-resistance-resistance-fire"]').textContent, /^25$/);
    assert.match(f.root.querySelector('[data-testid="character-sheet-affiliation-Mephala"]').textContent, /Journeyman.*Reputation 9.*Recognition 4/);
    const legal = f.root.querySelector('[data-testid="character-sheet-legal-17"]');
    assert.match(legal.parentElement.textContent, /Daggerfall: a criminal, banished/);
    assert.equal(f.root.querySelector('[data-testid="character-sheet-history-0"]').textContent, 'A revised retained account.');
    assert.match(equipment.textContent, /Dagger of Fire.*Condition: 1\/2 \(50%\).*Enchantment: Fire/);
  } finally { f.dispose(); }
});

test('character sheet groups skills by career group with their uses toward the next rise', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'playing', character: {
      name: 'Aubk-i', attributes: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [], grantedSkills: [], creationAvailable: false,
      skillGroups: [{ id: 'primary', label: 'Primary skills' }, { id: 'major', label: 'Major skills' }, { id: 'minor', label: 'Minor skills' }, { id: 'miscellaneous', label: 'Miscellaneous skills' }],
      skills: [{ id: 'swimming', label: 'Swimming', value: 12, permanent: 12, group: 'miscellaneous', uses: 0, usesNeeded: 40, mastered: false },
        { id: 'long-blade', label: 'Long Blade', value: 40, permanent: 38, group: 'primary', uses: 12, usesNeeded: 48, mastered: false },
        { id: 'archery', label: 'Archery', value: 100, permanent: 100, group: 'major', uses: 0, usesNeeded: 90, mastered: true }],
      legalStandings: [{ region: 17, regionName: 'Daggerfall', reputation: 4, standing: 'respected', banished: false, current: true, label: 'Daggerfall: respected' }],
    } });
    const skills = [...f.root.querySelectorAll('.dagger-character-section')].find(section => section.querySelector('h3')?.textContent === 'Skills');
    // The groups in the ruleset's order, an empty group left out.
    assert.deepEqual([...skills.querySelectorAll('.dagger-character-group')].map(group => group.textContent), ['Primary skills', 'Major skills', 'Miscellaneous skills']);
    const blade = f.root.querySelector('[data-testid="character-sheet-skill-long-blade"]').parentElement;
    assert.equal(blade.dataset.tooltip, '12 of 48 uses toward the next rise.');
    assert.equal(blade.querySelector('[role="meter"]').getAttribute('aria-valuenow'), '25');
    assert.equal(f.root.querySelector('[data-testid="character-sheet-skill-archery"]').parentElement.dataset.tooltip, 'Archery can rise no further by use.');
    assert.match(f.root.querySelector('[data-testid="character-sheet-legal-17"]').textContent, /Daggerfall: respected.*Reputation 4.*Current region/);
  } finally { f.dispose(); }
});

test('a focused character-sheet row keeps focus through unchanged and changed snapshots', () => {
  const f = fixture();
  try {
    const character = (health, strength, reputation, condition) => ({ name: 'Aubk-i', skills: [], progression: { level: 1, experience: 0 }, grantedSkills: [], creationAvailable: false,
      resources: [{ id: 'health', label: 'Health', current: health, maximum: 31, description: 'Health.' }],
      attributes: [{ id: 'strength', label: 'Strength', value: strength, permanent: strength, description: 'Strength.' }],
      resistances: [{ id: 'resistance-fire', label: 'Resistance Fire', value: 0, permanent: 0, description: 'Fire.' }],
      affiliations: [{ faction: 'Mages Guild', guildGroup: 'Guild', rank: 1, reputation, recognition: 3, description: `Reputation ${reputation}.` }],
      legalStandings: [{ region: 17, regionName: 'Daggerfall', reputation, standing: 'respected', banished: false, current: true, label: 'Daggerfall: respected', description: 'Law.' }],
      equipment: [{ label: 'Iron Dagger', slots: ['Right Hand'], details: `Iron Dagger · condition ${condition}`, condition: { current: condition, maximum: 100, percentage: condition, broken: false } }] });
    f.publish({ mode: 'playing', character: character(31, 45, 6, 90) });
    f.root.querySelector('[data-action="character"]').click();
    const rowOf = testid => f.root.querySelector(`[data-testid="${testid}"]`).parentElement;
    const targets = [() => rowOf('character-sheet-attribute-strength'), () => rowOf('character-sheet-health'),
      () => rowOf('character-sheet-resistance-resistance-fire'), () => rowOf('character-sheet-affiliation-Mages Guild'),
      () => rowOf('character-sheet-legal-17'), () => f.root.querySelector('.dagger-character-equipment')];
    let step = 0;
    for (const target of targets) {
      f.publish({ mode: 'playing', character: character(31, 45, 6, 90) });
      target().focus();
      const held = target();
      // An unchanged snapshot leaves the very same row focused.
      f.publish({ mode: 'playing', character: character(31, 45, 6, 90) });
      assert.equal(document.activeElement, held, `row kind ${step} keeps focus through a repeated snapshot`);
      // A changed one rebuilds the rows, and focus returns to the same row.
      f.publish({ mode: 'playing', character: character(30, 46, 7, 80) });
      assert.equal(document.activeElement.dataset.row, held.dataset.row, `row kind ${step} keeps focus when its values change`);
      step++;
    }
  } finally { f.dispose(); }
});

test('every character-sheet value explains itself through the drawn tooltip, on hover and on focus', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'playing', character: {
      name: 'Aubk-i', skills: [], progression: { level: 1, experience: 0 }, grantedSkills: [], creationAvailable: false,
      attributes: [{ id: 'strength', label: 'Strength', value: 45, permanent: 45, description: 'Strength governs encumbrance and weapon damage.' }],
      resources: [{ id: 'health', label: 'Health', current: 31, maximum: 31, description: 'You die when your health reaches zero.' }],
      resistances: [{ id: 'resistance-fire', label: 'Resistance Fire', value: 0, permanent: 0, description: 'How well you resist fire spells and effects.' }],
      affiliations: [{ faction: 'Mages Guild', guildGroup: 'Guild', rank: 1, reputation: 6, recognition: 3, description: 'You are Apprentice of Mages Guild.' }],
      legalStandings: [{ region: 17, regionName: 'Daggerfall', reputation: 4, standing: 'respected', banished: false, current: true, label: 'Daggerfall: respected',
        description: 'Your legal reputation in Daggerfall is 4.' }],
      equipment: [{ label: 'Iron Dagger', slots: ['Right Hand'], details: 'Iron Dagger · 1 - 5 points of damage' }],
    } });
    f.root.querySelector('[data-action="character"]').click();
    const tip = () => f.root.querySelector('.dagger-tooltip');
    for (const [testid, text] of [['character-sheet-attribute-strength', /Strength governs/], ['character-sheet-health', /health reaches zero/],
      ['character-sheet-resistance-resistance-fire', /resist fire/], ['character-sheet-affiliation-Mages Guild', /Apprentice/],
      ['character-sheet-legal-17', /legal reputation in Daggerfall/]]) {
      const row = f.root.querySelector(`[data-testid="${testid}"]`).parentElement;
      assert.equal(row.tabIndex, 0, `${testid} takes focus`);
      row.dispatchEvent(new window.Event('pointerover', { bubbles: true }));
      assert.equal(tip().hidden, false); assert.match(tip().textContent, text);
      row.dispatchEvent(new window.Event('pointerout', { bubbles: true }));
      row.focus();
      assert.match(tip().textContent, text, `${testid} explains itself on focus`);
      row.blur();
    }
    const worn = [...f.root.querySelectorAll('.dagger-character-equipment')][0];
    worn.dispatchEvent(new window.Event('pointerover', { bubbles: true }));
    assert.match(tip().textContent, /1 - 5 points of damage/);
  } finally { f.dispose(); }
});

test('custom class editor sends typed skills traits and exposes eligibility reasons', () => {
  const f = fixture();
  try {
    const snapshot = { mode: 'title', character: {
      name: 'Nameless', attributes: [], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [], grantedSkills: [], creationAvailable: true,
      creation: {
        editing: true, current: { name: 'Nameless', race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'custom' },
        races: [{ id: 'breton', label: 'Breton', available: true, restriction: null }], careers: [{ id: 'custom', label: 'Custom class', available: true, restriction: null }],
        faces: [{ index: 0, mediaId: 'character.head.male.00.0' }], reflexes: [{ value: 2, label: 'Average' }], genders: [{ id: 'male', label: 'Male' }, { id: 'female', label: 'Female' }], blocked: ['Choose each trained skill once.'], quickStartBlocked: 'Choose each trained skill once.',
        custom: { name: 'Nightblade', primarySkills: ['mysticism', 'alteration', 'thaumaturgy'], majorSkills: ['illusion', 'destruction', 'restoration'], minorSkills: ['medical', 'short-blade', 'blunt-weapon', 'dragonish', 'daedric', 'dodging'], hitPointsPerLevel: 12,
          advantages: [{ id: 'increased-magery', target: '1.5' }], disadvantages: [{ id: 'forbidden-material', target: 'steel' }], eligibility: ['Choose each trained skill once.'],
          skills: [['mysticism', 'Mysticism'], ['alteration', 'Alteration'], ['thaumaturgy', 'Thaumaturgy'], ['illusion', 'Illusion'], ['destruction', 'Destruction'], ['restoration', 'Restoration'], ['medical', 'Medical'], ['short-blade', 'Short Blade'], ['blunt-weapon', 'Blunt Weapon'], ['dragonish', 'Dragonish'], ['daedric', 'Daedric'], ['dodging', 'Dodging']].map(([id, label]) => ({ id, label })),
          advantageOptions: [{ id: 'increased-magery:1.5', label: 'Increased magery (1.5)' }, { id: 'acute-hearing', label: 'Acute hearing' }, { id: 'regenerate-health:immersed', label: 'Regenerate health (immersed)' }],
          disadvantageOptions: [{ id: 'forbidden-material:steel', label: 'Forbidden material (steel)' }, { id: 'damage:sunlight', label: 'Damage (sunlight)' }],
          hitPointsPerLevelRange: { minimum: 4, maximum: 30, default: 8 }, skillCounts: { primary: 3, major: 3, minor: 6 }, traitSlots: 7 },
      },
    } };
    f.publish(snapshot);
    assert.equal(f.root.querySelector('[data-testid="character-custom-class"]').hidden, false);
    assert.match(f.root.querySelector('[data-testid="character-custom-eligibility"]').textContent, /Choose each trained skill once/);
    // The counts, the HP bounds and the trait names are the ruleset's.
    assert.equal(f.root.querySelectorAll('[data-cycler^="Minor skills "]').length, 6);
    assert.equal(f.root.querySelectorAll('[data-cycler^="Advantages "]').length, 7);
    const hp = f.root.querySelector('[aria-label="Hit points per level"]');
    assert.equal(hp.min, '4'); assert.equal(hp.max, '30'); assert.equal(hp.value, '12');
    const minorSkill = f.root.querySelector('[data-cycler="Minor skills 2"]');
    assert.equal(minorSkill.dataset.value, 'short-blade');
    assert.equal(minorSkill.querySelector('output').textContent, 'Short Blade');
    assert.equal(f.root.querySelector('[data-cycler="Advantages 1"] output').textContent, 'Increased magery (1.5)');
    // A custom-class choice is sent as it changes, so the eligibility shown is always the ruleset's.
    f.root.querySelector('[aria-label="Next minor skills 2"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-update', name: 'Nameless', race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'custom',
      primarySkills: 'mysticism,alteration,thaumaturgy', majorSkills: 'illusion,destruction,restoration', minorSkills: 'medical,blunt-weapon,blunt-weapon,dragonish,daedric,dodging', hitPointsPerLevel: 12, advantages: 'increased-magery:1.5', disadvantages: 'forbidden-material:steel' });
    f.root.querySelector('[aria-label="Previous advantages 2"]').click();
    assert.equal(f.actions.at(-1).advantages, 'increased-magery:1.5,regenerate-health:immersed');
    f.root.querySelector('[aria-label="Next disadvantages 2"]').click();
    assert.equal(f.actions.at(-1).disadvantages, 'forbidden-material:steel,forbidden-material:steel');
    // HP per level steps within the ruleset's bounds and is sent.
    f.root.querySelector('[aria-label="More: Hit points per level"]').click();
    assert.equal(f.actions.at(-1).hitPointsPerLevel, 13);
    assert.equal(f.root.querySelector('[data-testid="character-quick-start"]').disabled, true);
  } finally { f.dispose(); }
});

test('the radial\'s readout names how play runs, whether the radial holds the world or not', () => {
  const f = fixture();
  try {
    for (const mode of ['playing', 'modal']) {
      f.publish({ mode });
      assert.equal(f.root.querySelector('.dagger-radial .dagger-title strong').textContent, 'Exploring');
    }
    f.publish({ mode: 'playing', timeControl: { enabled: true, held: false } });
    assert.equal(f.root.querySelector('.dagger-radial .dagger-title strong').textContent, 'Action-driven time');
  } finally { f.dispose(); }
});

test('the HUD title names the site the session projects rather than a fixed label', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'playing', site: { name: 'Castle Necromoghan' } });
    assert.equal(f.root.querySelector('.dagger-title .dagger-site').textContent, 'Castle Necromoghan');
    f.publish({ mode: 'playing', site: { name: 'Charing' } });
    assert.equal(f.root.querySelector('.dagger-title .dagger-site').textContent, 'Charing');
    f.publish({ mode: 'playing', site: null });
    assert.equal(f.root.querySelector('.dagger-title .dagger-site').textContent, '');
  } finally { f.dispose(); }
});

test('save slots list each game with its details, name new saves, and confirm overwrite, load and delete in the drawn confirm', () => {
  const f = fixture();
  try {
    const menu = f.root.querySelector('.dagger-menu');
    const click = action => f.root.querySelector(`[data-action="${action}"]`).click();
    f.publish({ saveSlots: { entries: [{ key: 'slot-1', label: 'Before the dungeon', savedAtUtc: '2026-09-22T00:00:00.0000000Z', ruleset: 'daggerfall',
      character: 'Aubk-i', level: 3, location: 'Daggerfall', worldTime: 'Morndas the 4th of Hearthfire, 3E405, 14:10', playSeconds: 4500 }], diagnostic: null } });
    f.pressEscape();
    assert.equal(menu.open, true);
    click('save-game');
    assert.deepEqual(f.actions.at(-1), { action: 'save-slots' });
    // Each slot shows who, where, the world's date and the time played; saving starts on a new slot.
    const slot = f.root.querySelector('[data-save-slot="slot-1"]');
    assert.match(slot.textContent, /Before the dungeon/);
    assert.match(slot.textContent, /Aubk-i · level 3 · Daggerfall/);
    assert.match(slot.textContent, /Morndas the 4th of Hearthfire, 3E405, 14:10/);
    assert.match(slot.textContent, /played 1 h 15 min/);
    assert.equal(f.root.querySelector('[data-save-slot=""]').getAttribute('aria-pressed'), 'true');
    const label = f.root.querySelector('.dagger-save-slots-label');
    assert.equal(label.value, 'Saved game 2', 'A new save starts with a suggested name a controller can accept.');
    label.value = 'After the dungeon';
    click('save-slot');
    assert.deepEqual(f.actions.at(-1), { action: 'save-slot', label: 'After the dungeon', confirm: false });
    // Overwriting asks in the drawn confirm.
    f.root.querySelector('[data-save-slot="slot-1"]').click();
    assert.equal(label.value, 'Before the dungeon');
    assert.equal(f.root.querySelector('[data-action="save-slot"]').textContent, 'Overwrite');
    const beforeConfirm = f.actions.length;
    click('save-slot');
    assert.match(f.root.querySelector('.dagger-confirm').textContent, /Overwrite "Before the dungeon"/);
    f.answer(false);
    assert.equal(f.actions.length, beforeConfirm);
    click('save-slot');
    f.answer(true);
    assert.deepEqual(f.actions.at(-1), { action: 'save-slot', key: 'slot-1', label: 'Before the dungeon', confirm: true });
    // Loading picks the newest slot; delete asks first.
    click('back');
    click('load-game');
    assert.equal(f.root.querySelector('[data-save-slot="slot-1"]').getAttribute('aria-pressed'), 'true');
    click('delete-slot');
    assert.match(f.root.querySelector('.dagger-confirm').textContent, /Delete "Before the dungeon"\? It cannot be recovered\./);
    f.answer(true);
    assert.deepEqual(f.actions.at(-1), { action: 'delete-slot', key: 'slot-1', confirm: true });
  } finally { f.dispose(); }
});

test('the title asks for saved games and offers Continue for the newest and Load for any, only when there are saves', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'title' });
    assert.deepEqual(f.actions.at(-1), { action: 'save-slots' }, 'The title lists the saves when it appears.');
    const resume = f.root.querySelector('[data-testid="entry-continue"]');
    const load = f.root.querySelector('[data-testid="entry-load"]');
    assert.equal(resume.hidden, true); assert.equal(load.hidden, true);
    const entries = [
      { key: 'quicksave', label: 'Quick save', savedAtUtc: '2026-10-20T10:00:00Z', ruleset: 'daggerfall', character: 'Aubk-i', level: 2, location: 'Charing', worldTime: null, playSeconds: 600 },
      { key: 'slot-1', label: 'Before the dungeon', savedAtUtc: '2026-10-19T10:00:00Z', ruleset: 'daggerfall' }];
    f.publish({ mode: 'title', saveSlots: { entries, diagnostic: null } });
    assert.equal(resume.hidden, false); assert.equal(load.hidden, false);
    resume.click();
    assert.deepEqual(f.actions.at(-1), { action: 'load-slot', key: 'quicksave' });
    load.click();
    const list = f.root.querySelector('.dagger-entry-saves');
    assert.equal(list.hidden, false);
    assert.match(list.textContent, /Aubk-i · level 2 · Charing/);
    list.querySelector('[data-save-slot="slot-1"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'load-slot', key: 'slot-1' });
  } finally { f.dispose(); }
});

test('controls are grouped and named, and a key, a mouse button and a controller button rebind with swap, cancel and reset', () => {
  const f = fixture();
  try {
    f.publish({ controls: { diagnostic: '', categories: [{ id: 'movement', label: 'Movement' }, { id: 'interface', label: 'Interface' }], bindings: [
      { id: 'move.forward', category: 'movement', label: 'Move forward', keys: ['KeyW'], fixed: false, fixedReason: null, buttons: [], buttonFixedReason: 'Moving uses the left stick.' },
      { id: 'inventory', category: 'interface', label: 'Inventory', keys: ['KeyI'], fixed: false, fixedReason: null, buttons: [8], buttonFixedReason: null },
      { id: 'menu', category: 'interface', label: 'Game menu', keys: ['Escape'], fixed: true, fixedReason: 'Escape always opens the game menu, so it is never lost.', buttons: [9], buttonFixedReason: 'The menu keeps its own controller button.' },
    ] } });
    f.root.querySelector('[data-action="settings"]').click();
    f.root.querySelector('[data-settings-tab="input"]').click();
    const settings = f.root.querySelector('.dagger-controls-root');
    assert.equal(settings.hidden, false);
    // Grouped under the ruleset's headings, in the player's words, keys and buttons named.
    assert.deepEqual([...settings.querySelectorAll('.dagger-controls-category h3')].map(heading => heading.textContent), ['Movement', 'Interface']);
    const inventory = settings.querySelector('[data-binding="inventory"]');
    assert.match(inventory.textContent, /Inventory.*I.*View/);
    const menu = settings.querySelector('[data-binding="menu"]');
    assert.equal(menu.querySelector('[data-rebind-key]').disabled, true);
    assert.match(menu.querySelector('.dagger-controls-reason').textContent, /Escape always opens the game menu/);
    assert.equal(settings.querySelector('[data-rebind-button="move.forward"]').disabled, true);

    // A key.
    const changeKey = settings.querySelector('[data-rebind-key="move.forward"]');
    changeKey.click();
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'KeyQ', bubbles: true, cancelable: true }));
    assert.deepEqual(f.actions.at(-1), { action: 'controls-rebind', item: 'move.forward', key: 'KeyQ', confirm: false });
    // A mouse button, on the pad the capture offers: the middle button is the Engine's Middle.
    changeKey.click();
    const pad = settings.querySelector('.dagger-controls-mouse-pad');
    assert.equal(pad.hidden, false);
    pad.dispatchEvent(new window.MouseEvent('mousedown', { bubbles: true, button: 1 }));
    assert.deepEqual(f.actions.at(-1), { action: 'controls-rebind', item: 'move.forward', key: 'Middle', confirm: false });
    // A swap is explicit.
    settings.querySelector('[aria-label="Swap conflicting binding"]').checked = true;
    changeKey.click();
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'KeyS', bubbles: true, cancelable: true }));
    assert.equal(f.actions.at(-1).confirm, true);
    settings.querySelector('[aria-label="Swap conflicting binding"]').checked = false;
    // A controller button, pressed on the controller; navigation does not act on it meanwhile.
    settings.querySelector('[data-rebind-button="inventory"]').click();
    assert.match(settings.textContent, /Press a controller button for Inventory\. Menu cancels\./);
    f.pad('button-4');
    assert.deepEqual(f.actions.at(-1), { action: 'controls-rebind-button', item: 'inventory', amount: 4, confirm: false });
    assert.equal(settings.hidden, false, 'The press was the binding, not a menu step.');
    // Menu cancels a controller capture; Escape cancels a key capture.
    const count = f.actions.length;
    settings.querySelector('[data-rebind-button="inventory"]').click();
    f.pad('button-9');
    changeKey.click();
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(f.actions.length, count);
    assert.equal(settings.hidden, false);
    [...settings.querySelectorAll('button')].find(button => button.textContent === 'Reset controls').click();
    assert.deepEqual(f.actions.at(-1), { action: 'controls-reset' });

    // Sound lives on the Game tab: each bus steps by the ruleset's volume step and sends the level.
    f.publish({ controls: { diagnostic: '', bindings: [], volumes: [{ id: 'music', label: 'Music', level: 0.5 }], volumeStep: 0.05 } });
    f.root.querySelector('[data-settings-tab="game"]').click();
    const gameTab = f.root.querySelector('[data-settings-panel="game"]');
    assert.equal(gameTab.hidden, false);
    const music = gameTab.querySelector('[data-volume="music"]');
    assert.equal(music.querySelector('output').textContent, '50%');
    music.querySelector('[data-stepper="down"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'controls-volume', item: 'music', scale: 0.45 });
    assert.equal(music.querySelector('output').textContent, '45%');
  } finally { f.dispose(); }
});

test('Settings shows the Engine video options on the Video tab, mounted once and read again on each opening', async () => {
  const f = fixture();
  const before = video.mounts.length;
  let panel;
  try {
    const videoRoot = f.root.querySelector('.dagger-video-root');
    assert.equal(videoRoot.hidden, true);
    assert.equal(video.mounts.length, before, 'Nothing asks the host for video options until Settings opens the Video tab.');
    f.root.querySelector('[data-action="settings"]').click();
    assert.equal(f.root.querySelector('#dagger-menu-title').textContent, 'Settings');
    assert.equal(videoRoot.hidden, true, 'Settings opens on the Game tab, keeping Video hidden until chosen.');
    assert.equal(video.mounts.length, before);
    f.root.querySelector('[data-settings-tab="video"]').click();
    assert.equal(videoRoot.hidden, false);
    assert.equal(video.mounts.length, before + 1);
    panel = video.mounts.at(-1);
    assert.equal(panel.host, videoRoot);
    assert.deepEqual(panel.options.hide, ['clusteredLighting', 'gpuCulling', 'occlusionCulling']);
    f.root.querySelector('[data-action="settings"]').click();
    await Promise.resolve(); await Promise.resolve();
    assert.equal(video.mounts.length, before + 1, 'Settings mounts the panel once.');
    assert.equal(panel.refreshes, 1, 'Opening Settings again on the Video tab reads the catalogue again.');
  } finally { f.dispose(); }
  await Promise.resolve(); await Promise.resolve();
  assert.equal(panel.disposed, true, 'Closing the UI removes the panel.');
});

test('Settings organizes Game, Input and Video into top tabs navigable by click, keyboard and controller, cancelling rebind capture on tab change', () => {
  const f = fixture();
  try {
    f.publish({ controls: { diagnostic: '', bindings: [
      { id: 'move.forward', category: 'movement', label: 'Move forward', keys: ['KeyW'], fixed: false, fixedReason: null, buttons: [], buttonFixedReason: null },
    ] } });
    f.root.querySelector('[data-action="settings"]').click();
    const tab = name => f.root.querySelector(`[data-settings-tab="${name}"]`);
    const panel = name => f.root.querySelector(`[data-settings-panel="${name}"]`);
    assert.equal(tab('game').getAttribute('aria-selected'), 'true');
    assert.equal(panel('game').hidden, false);
    assert.equal(panel('input').hidden, true);
    assert.equal(panel('video').hidden, true);
    // Page Down / controller RT step forward across tabs; Page Up / LT step back.
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'PageDown', bubbles: true, cancelable: true }));
    assert.equal(tab('input').getAttribute('aria-selected'), 'true');
    assert.equal(panel('input').hidden, false);
    assert.equal(panel('game').hidden, true);
    // Switching away from Input while capturing a key cancels the capture cleanly.
    panel('input').querySelector('[data-rebind-key="move.forward"]').click();
    assert.equal(panel('input').querySelector('.dagger-controls-mouse-pad').hidden, false);
    f.pad('button-7');
    assert.equal(tab('video').getAttribute('aria-selected'), 'true');
    assert.equal(panel('video').hidden, false);
    assert.equal(panel('input').querySelector('.dagger-controls-mouse-pad').hidden, true);
    // Home jumps back to Game, End jumps to Video.
    tab('video').dispatchEvent(new KeyboardEvent('keydown', { code: 'Home', bubbles: true, cancelable: true }));
    assert.equal(tab('game').getAttribute('aria-selected'), 'true');
    tab('game').dispatchEvent(new KeyboardEvent('keydown', { code: 'End', bubbles: true, cancelable: true }));
    assert.equal(tab('video').getAttribute('aria-selected'), 'true');
    f.pad('button-6');
    assert.equal(tab('input').getAttribute('aria-selected'), 'true');
  } finally { f.dispose(); }
});

test('a long menu panel draws its own scrollbar, which follows the scroll, drags with the mouse and pages from its track', () => {
  const f = fixture();
  try {
    const menu = f.root.querySelector('.dagger-menu');
    // The DOM here lays nothing out: the menu is 400 pixels tall over 1600 of Settings.
    let top = 0;
    Object.defineProperty(menu, 'clientHeight', { configurable: true, get: () => 400 });
    Object.defineProperty(menu, 'scrollHeight', { configurable: true, get: () => 1600 });
    Object.defineProperty(menu, 'scrollTop', { configurable: true, get: () => top, set: value => { top = Math.max(0, Math.min(1200, value)); } });
    f.root.querySelector('[data-action="settings"]').click();
    const bar = menu.querySelector('.dagger-scrollbar');
    const thumb = bar.querySelector('.dagger-scrollbar-thumb');
    assert.equal(bar.hidden, false);
    assert.equal(bar.getAttribute('aria-hidden'), 'true', 'Keyed navigation never stops on it.');
    assert.equal(thumb.style.height, '100px', 'The thumb is the share in view.');
    // Whatever scrolls the menu (the wheel, focus moving by keys or pad), the bar follows.
    menu.scrollTop = 600; menu.dispatchEvent(new window.Event('scroll'));
    assert.equal(bar.style.transform, 'translateY(600px)', 'The track stays in view.');
    assert.equal(thumb.style.transform, 'translateY(150px)');
    // Dragging the thumb a quarter of its free travel scrolls a quarter of the content's.
    const pointer = (type, target, clientY) => target.dispatchEvent(Object.assign(new window.MouseEvent(type, { bubbles: true, cancelable: true, clientY, button: 0 }), { pointerId: 1 }));
    pointer('pointerdown', thumb, 200);
    pointer('pointermove', thumb, 275);
    assert.equal(menu.scrollTop, 900);
    pointer('pointerup', thumb, 275);
    pointer('pointermove', thumb, 400);
    assert.equal(menu.scrollTop, 900, 'Released, the thumb no longer drags.');
    // A click on the track above the thumb pages up.
    thumb.getBoundingClientRect = () => ({ top: 225, bottom: 325 });
    pointer('pointerdown', bar, 10);
    assert.equal(menu.scrollTop, 540);
    // A panel that fits shows no bar.
    Object.defineProperty(menu, 'scrollHeight', { configurable: true, get: () => 400 });
    f.publish({});
    assert.equal(bar.hidden, true);
  } finally { f.dispose(); }
});

test('Settings offers lamp shadows beside the shadow budget and sends the whole choice on each change', async () => {
  const f = fixture();
  try {
    f.publish({ controls: { diagnostic: '', bindings: [],
      lampShadows: { lamps: 'main', sectors: 1, outdoors: false, sectorShares: [0, 0.5, 1, 2, 4],
        lampChoices: [{ id: 'off', label: 'Off' }, { id: 'big', label: 'Big lamps' }, { id: 'main', label: 'Main lamps' }, { id: 'all', label: 'All lamps' }] } } });
    f.root.querySelector('[data-action="settings"]').click();
    f.root.querySelector('[data-settings-tab="video"]').click();
    const rows = video.mounts.at(-1).options.productOptions;
    const lamps = rows.find(row => row.id === 'lampShadows');
    const sectors = rows.find(row => row.id === 'shadowSectors');
    const outdoors = rows.find(row => row.id === 'outdoorLampShadows');
    assert.deepEqual([lamps.group, sectors.group, outdoors.group], ['Quality', 'Quality', 'Quality']);
    assert.equal(lamps.value, 'main');
    assert.deepEqual(lamps.choices, [{ value: 'off', label: 'Off' }, { value: 'big', label: 'Big lamps' }, { value: 'main', label: 'Main lamps' }, { value: 'all', label: 'All lamps' }]);
    assert.deepEqual(sectors.choices.map(choice => choice.value), ['0', '0.5', '1', '2', '4']);
    assert.equal(sectors.value, '1');
    lamps.onChange('big');
    assert.deepEqual(f.actions.at(-1), { action: 'controls-lamp-shadows', item: 'big', scale: 1, enabled: false });
    sectors.onChange('0');
    assert.deepEqual(f.actions.at(-1), { action: 'controls-lamp-shadows', item: 'main', scale: 0, enabled: false });
    outdoors.onChange(true);
    assert.deepEqual(f.actions.at(-1), { action: 'controls-lamp-shadows', item: 'main', scale: 1, enabled: true });
  } finally { f.dispose(); }
  await Promise.resolve(); await Promise.resolve();
});

test('Settings offers building outward relief, surface relief strength and reach only with a refreshed art set', async () => {
  const f = fixture();
  try {
    f.publish({ controls: { diagnostic: '', bindings: [], surfaceRelief: null } });
    f.root.querySelector('[data-action="settings"]').click();
    f.root.querySelector('[data-settings-tab="video"]').click();
    assert.equal(video.mounts.at(-1).options.productOptions.find(row => row.id === 'surfaceRelief'), undefined,
      'Classic art draws no relief, so no strength is offered.');
    assert.equal(video.mounts.at(-1).options.productOptions.find(row => row.id === 'exteriorExtrude'), undefined,
      'Classic art draws no building outward relief.');
  } finally { f.dispose(); }
  await Promise.resolve(); await Promise.resolve();
  const g = fixture();
  try {
    g.publish({ controls: { diagnostic: '', bindings: [], surfaceRelief: { extrude: true, strength: 0.6, maximum: 2, step: 0.1, distance: 1, distanceMinimum: 0.5, distanceMaximum: 20, distanceStep: 0.25 } } });
    g.root.querySelector('[data-action="settings"]').click();
    g.root.querySelector('[data-settings-tab="video"]').click();
    const extrude = video.mounts.at(-1).options.productOptions.find(row => row.id === 'exteriorExtrude');
    assert.deepEqual([extrude.group, extrude.kind, extrude.value], ['Buildings', 'toggle', true]);
    extrude.onChange(false);
    assert.deepEqual(g.actions.at(-1), { action: 'controls-exterior-extrude', enabled: false });
    const relief = video.mounts.at(-1).options.productOptions.find(row => row.id === 'surfaceRelief');
    assert.deepEqual([relief.group, relief.kind, relief.min, relief.max, relief.step, relief.value], ['Buildings', 'range', 0, 2, 0.1, 0.6]);
    relief.onChange(0);
    assert.deepEqual(g.actions.at(-1), { action: 'controls-surface-relief', scale: 0 });
    relief.onChange('1.4');
    assert.deepEqual(g.actions.at(-1), { action: 'controls-surface-relief', scale: 1.4 });
    const reach = video.mounts.at(-1).options.productOptions.find(row => row.id === 'reliefDistance');
    assert.deepEqual([reach.group, reach.kind, reach.min, reach.max, reach.step, reach.value], ['Buildings', 'range', 0.5, 20, 0.25, 1]);
    reach.onChange('0.5');
    assert.deepEqual(g.actions.at(-1), { action: 'controls-relief-distance', scale: 0.5 });
  } finally { g.dispose(); }
  await Promise.resolve(); await Promise.resolve();
});

test('Settings offers outward interior relief toggle and sliders in Interiors', async () => {
  const f = fixture();
  try {
    f.publish({
      controls: {
        diagnostic: '',
        bindings: [],
        interiorExtrude: {
          enabled: false,
          depth: 1, depthMinimum: 0.2, depthMaximum: 2, depthStep: 0.1,
          cutoff: 0.35, cutoffMinimum: 0.1, cutoffMaximum: 0.7, cutoffStep: 0.05,
          distance: 1, distanceMinimum: 0.5, distanceMaximum: 3, distanceStep: 0.25,
        },
      },
    });
    f.root.querySelector('[data-action="settings"]').click();
    f.root.querySelector('[data-settings-tab="video"]').click();
    const rows = video.mounts.at(-1).options.productOptions;
    const toggle = rows.find(row => row.id === 'interiorExtrude');
    const depth = rows.find(row => row.id === 'interiorExtrudeDepth');
    const cutoff = rows.find(row => row.id === 'interiorExtrudeCutoff');
    const distance = rows.find(row => row.id === 'interiorExtrudeDistance');
    assert.deepEqual([toggle.group, toggle.kind, toggle.value], ['Interiors', 'toggle', false]);
    assert.deepEqual([depth.group, depth.kind, depth.min, depth.max, depth.step, depth.value], ['Interiors', 'range', 0.2, 2, 0.1, 1]);
    assert.deepEqual([cutoff.group, cutoff.kind, cutoff.min, cutoff.max, cutoff.step, cutoff.value], ['Interiors', 'range', 0.1, 0.7, 0.05, 0.35]);
    assert.deepEqual([distance.group, distance.kind, distance.min, distance.max, distance.step, distance.value], ['Interiors', 'range', 0.5, 3, 0.25, 1]);
    toggle.onChange(true);
    assert.deepEqual(f.actions.at(-1), { action: 'controls-interior-extrude', enabled: true });
    depth.onChange('1.4');
    assert.deepEqual(f.actions.at(-1), { action: 'controls-interior-extrude-depth', scale: 1.4 });
    cutoff.onChange('0.45');
    assert.deepEqual(f.actions.at(-1), { action: 'controls-interior-extrude-cutoff', scale: 0.45 });
    distance.onChange('2.25');
    assert.deepEqual(f.actions.at(-1), { action: 'controls-interior-extrude-distance', scale: 2.25 });
  } finally { f.dispose(); }
  await Promise.resolve(); await Promise.resolve();
});

test('multi-choice prompt uses supplied stable identities and refreshes occurrence', () => {
  const f = fixture();
  try {
    const prompt = { instance: 'quest:2', message: 1072, delivery: 'prompt', text: 'Choose a direction.', signoff: null,
      diagnostics: [], promptId: 'quest:2/source/0/1', options: [{ id: 24, label: 'South' }, { id: 25, label: 'West' }, { id: 28, label: 'Southwest' }] };
    f.publish({ quests: { deliveries: [prompt], journal: { active: [], finished: [] }, pending: prompt } });
    const buttons = f.root.querySelectorAll('.dagger-quest-prompt button');
    assert.equal(buttons.length, 3);
    buttons[2].click();
    assert.deepEqual(f.actions.at(-1), { action: 'quest-choice', questInstance: 'quest:2', questMessage: 1072,
      questPrompt: 'quest:2/source/0/1', questChoice: 28 });
    f.publish({ quests: { deliveries: [], journal: { active: [], finished: [] }, pending: { ...prompt, promptId: 'quest:2/source/0/2' } } });
    f.root.querySelector('.dagger-quest-prompt button').click();
    assert.equal(f.actions.at(-1).questPrompt, 'quest:2/source/0/2');
  } finally { f.dispose(); }
});

test('quest popup and prompt retain pressed buttons across snapshots and keep interface input', () => {
  const f = fixture();
  try {
    const popup = { instance: 'quest:2', entryId: 'opening:1', message: 1, delivery: 'popup', heading: 'Welcome',
      text: 'You awaken in the hold.', signoff: null, diagnostics: [] };
    const prompt = { instance: 'quest:2', message: 2, delivery: 'prompt', text: 'Continue?', signoff: null,
      diagnostics: [], promptId: 'opening:2', options: [{ id: 1, label: 'Yes' }, { id: 0, label: 'No' }] };
    const quests = { deliveries: [popup], journal: { active: [], finished: [] }, pending: prompt };
    f.publish({ quests });
    assert.equal(f.modes.at(-1), 'interface');
    const dismiss = f.root.querySelector('.dagger-quest-message button');
    const no = [...f.root.querySelectorAll('.dagger-quest-prompt button')].find(button => button.textContent === 'No');
    no.dispatchEvent(new window.MouseEvent('pointerdown', { bubbles: true }));
    f.publish({ quests: structuredClone(quests), lastOutcome: 'Another admitted update' });
    assert.equal(f.root.querySelector('.dagger-quest-message button'), dismiss);
    assert.equal([...f.root.querySelectorAll('.dagger-quest-prompt button')].find(button => button.textContent === 'No'), no);
    assert.equal(no.isConnected, true);
    no.dispatchEvent(new window.MouseEvent('pointerup', { bubbles: true }));
    no.click();
    assert.equal(f.actions.at(-1).questChoice, 0);
    assert.equal(f.modes.at(-1), 'interface');
    // Removing a sibling popup must not detach the surviving prompt either.
    f.publish({ quests: { ...quests, deliveries: [] } });
    assert.equal(f.root.querySelector('.dagger-quest-prompt button').parentElement, no.parentElement);
    assert.equal(no.isConnected, true);
    f.publish({ quests: { ...quests, deliveries: [], pending: null } });
    assert.equal(f.modes.at(-1), 'gameplay');
  } finally { f.dispose(); }
});

test('cinematic and menu retain interface input until the last cursor surface closes', () => {
  const f = fixture();
  try {
    f.publish({ cinematic: { source: 'ANIM0000.VID', skipLabel: 'Skip' } });
    assert.equal(f.modes.at(-1), 'interface');
    f.publish({ cinematic: { source: 'ANIM0000.VID', skipLabel: 'Skip' } });
    assert.deepEqual(f.modes, ['interface']);
    f.publish({ cinematic: null });
    assert.equal(f.modes.at(-1), 'gameplay');
    f.pressEscape();
    assert.equal(f.modes.at(-1), 'interface');
    f.publish();
    assert.equal(f.modes.at(-1), 'interface');
    f.pressEscape();
    assert.equal(f.modes.at(-1), 'gameplay');
  } finally { f.dispose(); }
});

test('closing a menu that held the world re-takes gameplay focus once the world resumes, without a click', () => {
  const f = fixture();
  try {
    f.publish();
    assert.deepEqual(f.focuses, []);
    // The menu opens and the product holds the world in a modal while it is open.
    f.pressEscape();
    f.publish({ mode: 'modal' });
    assert.equal(f.modes.at(-1), 'interface');
    // Closing it still waits on the product: the projection says modal until the world resumes.
    f.pressEscape();
    assert.equal(f.modes.at(-1), 'interface');
    assert.deepEqual(f.focuses, []);
    f.publish({ mode: 'playing' });
    assert.equal(f.modes.at(-1), 'gameplay');
    assert.deepEqual(f.focuses, ['gameplay']);
    // Further playing snapshots ask for nothing more.
    f.publish({ mode: 'playing' });
    assert.deepEqual(f.focuses, ['gameplay']);

    // A close while another surface still needs the cursor stays in interface mode and asks for no focus.
    const popup = { instance: 'quest:2', entryId: 'opening:1', message: 1, delivery: 'popup', heading: 'Welcome',
      text: 'You awaken.', signoff: null, diagnostics: [] };
    f.pressEscape();
    f.publish({ mode: 'modal', quests: { deliveries: [popup], journal: { active: [], finished: [] }, pending: null } });
    f.pressEscape();
    f.publish({ mode: 'playing', quests: { deliveries: [popup], journal: { active: [], finished: [] }, pending: null } });
    assert.equal(f.modes.at(-1), 'interface');
    assert.deepEqual(f.focuses, ['gameplay']);
    // The popup's dismissal is the last surface: play resumes and takes focus.
    f.publish({ mode: 'playing', quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null } });
    assert.deepEqual(f.focuses, ['gameplay', 'gameplay']);
  } finally { f.dispose(); }
});

test('the snapshot the C# projection publishes is a HUD the UI renders, dialogue included', async () => {
  // Written by the ruleset suite from a real session (HudSnapshotContractTests); both sides read this file.
  const snapshot = JSON.parse(await readFile(new URL('./fixtures/hud-snapshot.json', import.meta.url), 'utf8'));
  const { isHud } = await import(pathToFileURL(join(output, 'main.js')));
  assert.equal(isHud(snapshot), true, 'The published snapshot must satisfy the UI reader.');
  const f = fixture();
  try {
    f.receive(snapshot);
    const dialogueWindow = f.root.querySelector('.dagger-dialogue');
    assert.equal(dialogueWindow.open, true);
    assert.equal(f.root.querySelector('.dagger-dialogue-target').textContent, snapshot.activation.dialogue.targetLabel);
    assert.equal(f.root.querySelectorAll('.dagger-dialogue-topics button').length, snapshot.activation.dialogue.topics.length);
    assert.equal(f.root.querySelector('.dagger-calendar').textContent, `${snapshot.calendar.date} · ${snapshot.calendar.time}`);
  } finally { f.dispose(); }
});

test('a riddle opens on its answer, and a pad answers it with the letter picker', () => {
  const f = fixture();
  try {
    f.publish({ dungeonText: { actionId: 'door-7', kind: 'ShowTextWithInput', text: 'What walks on four legs at dawn?', revision: '3', requiresAnswer: true } });
    const panel = f.root.querySelector('.dagger-dungeon-text');
    assert.equal(panel.hidden, false);
    const answer = panel.querySelector('.dagger-dungeon-text-answer input');
    assert.equal(document.activeElement, answer, 'Focus starts on the answer.');
    // A pad's accept on the answer opens the letter picker; Done writes the answer, which is sent as typed.
    f.pad('button-0');
    const picker = f.root.querySelector('.dagger-letter-picker');
    assert.equal(picker.open, true);
    for (const letter of 'MAN') picker.querySelector(`[aria-label="Letter ${letter}"]`).click();
    picker.querySelector('[aria-label="Done"]').click();
    assert.equal(answer.value, 'Man');
    assert.equal(document.activeElement, answer, 'Focus returns to the answer.');
    panel.querySelector('.dagger-dungeon-text-answer').dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    assert.deepEqual(f.actions.at(-1), { action: 'dungeon-text-answer', revision: '3', item: 'door-7', text: 'Man' });
    // Back cancels the picker without writing.
    panel.querySelector('.dagger-letter-picker-open').click();
    picker.querySelector('[aria-label="Letter X"]').click();
    f.pad('button-1');
    assert.equal(picker.open, false);
    assert.equal(answer.value, 'Man');
  } finally { f.dispose(); }
});

test('quest letters and popups are read on parchment and an offer is answered as a confirmation is', () => {
  const f = fixture();
  try {
    const letter = { entryId: 'quest-message:1', instance: 'quest:1', message: 1011, delivery: 'letter', heading: 'A letter', text: 'Come at once.', signoff: null, promptId: null, options: [], diagnostics: [] };
    f.publish({ quests: { deliveries: [letter], journal: { active: [], finished: [] }, pending: null,
      offer: { instance: 'quest:2', text: 'Will you help?', diagnostics: [] } } });
    const read = f.root.querySelector('.dagger-quest-letter');
    assert.ok(read.classList.contains('dagger-frame'));
    assert.equal(read.dataset.skin, 'parchment');
    const offer = [...f.root.querySelectorAll('.dagger-quest-message')].find(article => article.textContent.includes('Will you help?'));
    assert.ok(offer.querySelector('.dagger-confirm-choices .dagger-confirm-accept'));
    offer.querySelector('.dagger-confirm-cancel').click();
    assert.deepEqual(f.actions.at(-1), { action: 'quest-offer-answer', questInstance: 'quest:2', confirm: false });
  } finally { f.dispose(); }
});

test('a panel hotkey closes its own panel back to play as it comes up, and switches to another panel, while the menu holds the keyboard', () => {
  const f = fixture();
  try {
    const controls = { diagnostic: '', bindings: [
      { id: 'inventory', category: 'interface', label: 'Inventory', keys: ['KeyI'], fixed: false, buttons: [8] },
      { id: 'character', category: 'interface', label: 'Character', keys: ['KeyC'], fixed: false, buttons: [3] }] };
    f.publish({ controls, panelRequest: { panel: 'inventory', revision: '1' } });
    const menu = f.root.querySelector('.dagger-menu');
    assert.equal(menu.open, true);
    assert.equal(f.root.querySelector('.dagger-inventory-root').hidden, false);
    const key = code => document.dispatchEvent(new KeyboardEvent('keydown', { code, bubbles: true, cancelable: true }));
    // The character key switches panels; the inventory key, pressed over the inventory, closes the menu.
    key('KeyC');
    assert.equal(f.root.querySelector('.dagger-character-root').hidden, false);
    key('KeyC');
    // It closes as the key comes up, so play never receives the release of a press it did not see.
    assert.equal(menu.open, true);
    document.dispatchEvent(new KeyboardEvent('keyup', { code: 'KeyC', bubbles: true, cancelable: true }));
    assert.equal(menu.open, false);
    // Closing returns to play and asks for gameplay focus, which re-takes pointer lock.
    assert.ok(f.focuses.length > 0);
    // The pad's Select toggles the inventory the same way.
    f.publish({ controls, panelRequest: { panel: 'inventory', revision: '2' } });
    assert.equal(menu.open, true);
    f.pad('button-8');
    assert.equal(menu.open, false);
  } finally { f.dispose(); }
});

/** The radial's commands as the ruleset publishes them, with any command's fields replaced. */
function radialCommands(changes = {}) {
  const commands = [['weapon', 'Ready weapon'], ['spells', 'Spells'], ['inventory', 'Inventory'], ['character', 'Character'], ['journal', 'Journal'],
    ['map', 'Map'], ['transport', 'Travel'], ['rest', 'Rest'], ['menu', 'Game menu']];
  return commands.map(([id, label]) => ({ id, label, available: true, reason: null, ...changes[id] }));
}

test('the command radial opens on its request, sends each command\'s own action, and closes by its key, the pad\'s Y or Escape', () => {
  const f = fixture();
  try {
    const activation = { message: '', applied: true, dialogue: null };
    const controls = { diagnostic: '', bindings: [{ id: 'radial', category: 'interface', label: 'Command radial', keys: ['KeyX'], fixed: false, buttons: [3] }] };
    const base = { mode: 'playing', activation, controls, weapon: { drawn: false, name: 'Steel Dagger', state: 'Sheathed' }, radial: radialCommands() };
    let revision = 0;
    const open = () => f.publish({ ...base, panelRequest: { panel: 'radial', revision: String(++revision) } });
    const radial = f.root.querySelector('.dagger-radial');
    const command = id => radial.querySelector(`[data-command="${id}"]`);
    open();
    assert.equal(radial.open, true);
    assert.deepEqual(f.actions.at(-1), { action: 'menu', open: true }, 'The radial holds the world as the menu does.');
    assert.deepEqual([...radial.querySelectorAll('[data-command]')].map(button => button.dataset.command),
      ['weapon', 'spells', 'inventory', 'character', 'journal', 'map', 'transport', 'rest', 'menu']);
    assert.equal(command('weapon').getAttribute('aria-label'), 'Ready weapon');
    assert.equal(command('spells').getAttribute('aria-label'), 'Spells', 'The ruleset names the commands.');
    command('weapon').click();
    assert.equal(radial.open, false);
    assert.deepEqual(f.actions.slice(-2), [{ action: 'menu', open: false }, { action: 'weapon-toggle' }]);
    open();
    command('inventory').click();
    assert.equal(f.root.querySelector('.dagger-menu').open, true, 'A panel command opens the menu on its panel.');
    assert.equal(f.root.querySelector('.dagger-inventory-root').hidden, false);
    f.pressEscape();
    // Its key, the pad's Y and Escape close it, each as Back.
    open();
    const keyX = type => new KeyboardEvent(type, { code: 'KeyX', key: 'x', bubbles: true, cancelable: true });
    // Play can open the radial before the page receives the press that opened it: that press, arriving at once, is
    // taken and leaves the radial open.
    document.dispatchEvent(keyX('keydown'));
    document.dispatchEvent(keyX('keyup'));
    assert.equal(radial.open, true, 'The press that opened the radial does not close it.');
    const now = performance.now;
    performance.now = () => now.call(performance) + 1000;
    const down = keyX('keydown');
    try { document.dispatchEvent(down); } finally { performance.now = now; }
    assert.equal(down.defaultPrevented, true);
    assert.equal(radial.open, true, 'The radial closes as its key comes up, so play never receives a release without its press.');
    const up = keyX('keyup');
    const focusesBefore = f.focuses.length;
    document.dispatchEvent(up);
    assert.equal(up.defaultPrevented, true);
    assert.equal(radial.open, false);
    assert.ok(f.focuses.length > focusesBefore, 'Closing back to play takes gameplay focus at once, as the menu does.');
    open();
    f.pad('button-3');
    assert.equal(radial.open, false);
    open();
    f.pressEscape();
    assert.equal(radial.open, false);
    assert.equal(f.root.querySelector('.dagger-menu').open, false, 'Escape closes the radial without opening the menu.');
  } finally { f.dispose(); }
});

test('the radial draws the ruleset\'s words and availability: a command the rules refuse says why and does nothing', () => {
  const f = fixture();
  try {
    const radial = f.root.querySelector('.dagger-radial');
    const command = id => radial.querySelector(`[data-command="${id}"]`);
    const riding = radialCommands({ weapon: { available: false, reason: 'The reins take your hands while you ride.' } });
    f.publish({ mode: 'playing', radial: riding, panelRequest: { panel: 'radial', revision: '1' } });
    assert.equal(command('weapon').getAttribute('aria-disabled'), 'true');
    assert.equal(command('weapon').classList.contains('is-unavailable'), true);
    command('weapon').focus();
    assert.equal(radial.querySelector('.dagger-radial-label').textContent, 'Ready weapon');
    assert.equal(radial.querySelector('.dagger-radial-reason').textContent, 'The reins take your hands while you ride.');
    const before = f.actions.length;
    command('weapon').click();
    assert.equal(radial.open, true, 'A refused command leaves the radial open.');
    assert.equal(f.actions.length, before, 'A refused command sends nothing.');
    // The words are the ruleset's: a drawn weapon's command reads as sheathing it.
    f.publish({ mode: 'playing', radial: radialCommands({ weapon: { label: 'Sheathe weapon' } }) });
    assert.equal(command('weapon').getAttribute('aria-label'), 'Sheathe weapon');
    assert.equal(command('weapon').getAttribute('aria-disabled'), 'false');
    assert.equal(radial.querySelector('.dagger-radial-reason').textContent, '');
  } finally { f.dispose(); }
});

test('a click anywhere on a command\'s stretch of the ring accepts it once', () => {
  const f = fixture();
  try {
    const radial = f.root.querySelector('.dagger-radial');
    f.publish({ mode: 'playing', radial: radialCommands(), panelRequest: { panel: 'radial', revision: '1' } });
    // jsdom lays nothing out: the ring is 400 pixels across at the origin and the centre 200.
    radial.querySelector('.dagger-radial-ring').getBoundingClientRect = () => ({ left: 0, top: 0, width: 400, height: 400, right: 400, bottom: 400, x: 0, y: 0 });
    Object.defineProperty(radial.querySelector('.dagger-radial-centre'), 'offsetWidth', { value: 200 });
    const at = (type, x, y) => radial.dispatchEvent(new window.MouseEvent(type, { clientX: x, clientY: y, bubbles: true }));
    // Straight up from the centre, between the disc and the weapon's icon.
    at('pointermove', 200, 50);
    assert.equal(document.activeElement?.dataset.command, 'weapon');
    const before = f.actions.length;
    at('click', 200, 50);
    assert.deepEqual(f.actions.slice(before), [{ action: 'menu', open: false }, { action: 'weapon-toggle' }]);
    // The centre and the world outside the ring are no command's.
    f.publish({ mode: 'playing', radial: radialCommands(), panelRequest: { panel: 'radial', revision: '2' } });
    const after = f.actions.length;
    at('click', 200, 200);
    at('click', 200, -100);
    assert.equal(radial.open, true);
    assert.equal(f.actions.length, after);
    // A click on the command itself runs it once, not again for the ring around it.
    radial.querySelector('[data-command="weapon"]').click();
    assert.deepEqual(f.actions.slice(after), [{ action: 'menu', open: false }, { action: 'weapon-toggle' }]);
  } finally { f.dispose(); }
});

test('the HUD has no corner readouts or menu button: the radial holds them, and the title opens no radial', () => {
  const f = fixture();
  try {
    for (const selector of ['.dagger-title', '.dagger-loadout']) assert.ok(f.root.querySelector('.dagger-radial-centre').contains(f.root.querySelector(selector)), selector);
    assert.equal(f.root.querySelector('.dagger-menu-toggle'), null);
    f.publish({ mode: 'title', panelRequest: { panel: 'radial', revision: '1' } });
    assert.equal(f.root.querySelector('.dagger-radial').open, false);
  } finally { f.dispose(); }
});

test('active effects render as a structured list and a playing cinematic offers its skip action', () => {
  const f = fixture();
  try {
    f.publish({
      effects: [{ id: 'effect.7', name: 'Shield', spell: 'Ward', source: 'Iron Longsword', remainingSeconds: 3600,
        remaining: '1 hour remaining', detail: 'Shield. From Iron Longsword. 1 hour remaining.' }],
      cinematic: { source: 'ANIM0000.VID', skipLabel: 'Skip' },
    });
    const effects = f.root.querySelector('.dagger-effects');
    assert.equal(effects.hidden, false);
    const row = effects.querySelector('li[data-effect="effect.7"]');
    assert.match(row.textContent, /Ward: Shield/);
    assert.match(row.textContent, /From Iron Longsword\. 1 hour remaining\./);
    const skip = f.root.querySelector('.dagger-cinematic-skip');
    assert.equal(skip.hidden, false);
    // The hint names what skips on the device in use.
    assert.equal(skip.querySelector('kbd').textContent, 'Any key');
    f.publish({ effects: [{ id: 'effect.7', name: 'Shield', spell: 'Ward', source: 'Iron Longsword', remainingSeconds: 3600,
      remaining: '1 hour remaining', detail: 'Shield. From Iron Longsword. 1 hour remaining.' }], cinematic: { source: 'ANIM0000.VID', skipLabel: 'Skip' }, inputDevice: 'controller' });
    assert.equal(skip.querySelector('kbd').textContent, 'A');
    assert.match(skip.textContent, /Skip$/);
    // A pad press skips it too, even while the UI holds the controller.
    const beforePad = f.actions.length;
    f.pad('button-0');
    assert.equal(f.actions.length, beforePad + 1);
    assert.deepEqual(f.actions.at(-1), { action: 'cinematic-skip' });
    skip.click();
    assert.deepEqual(f.actions.at(-1), { action: 'cinematic-skip' });
    // The shell draws the video above the UI, so any key press skips it and goes no further.
    const before = f.actions.length;
    const escape = new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true });
    document.dispatchEvent(escape);
    assert.equal(f.actions.length, before + 1);
    assert.deepEqual(f.actions.at(-1), { action: 'cinematic-skip' });
    assert.equal(escape.defaultPrevented, true);
    f.publish({ effects: [], cinematic: null });
    assert.equal(effects.hidden, true);
    assert.equal(skip.hidden, true);
    const later = f.actions.length;
    document.dispatchEvent(new KeyboardEvent('keydown', { code: 'KeyX', bubbles: true, cancelable: true }));
    assert.ok(f.actions.slice(later).every(action => action.action !== 'cinematic-skip'));
  } finally { f.dispose(); }
});

test('wagon put is refused for the definitions the ruleset names', () => {
  const f = fixture();
  try {
    f.publish({
      inventory: { gridCapacity: 80,
        revision: '3:1:0', message: 'Inventory ready.', equipmentChange: null,
        items: [{ key: 'unique:9', definition: 'cart-deed', label: 'Cart', quantity: '1', weight: 0, value: 1, details: '', icon: null, condition: null, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [] }],
        slots: [],
      },
      transport: {
        mode: 'cart', onShip: false, canRun: true, summary: 'Overland journeys take the ordinary time on foot. You can run.', travelModifier: 192, oceanMinutesPerMapPixel: 255,
        options: [{ id: 'cart', mode: 'cart', available: true, selected: true, label: 'Cart', message: 'Cart.', travelModifier: 192 }],
        wagon: {
          exists: true, accessible: true, id: 7, usedKilograms: 0, capacityKilograms: 750, storeRevision: '8', message: 'Available.',
          items: [], refusedDefinitions: ['cart-deed'],
        },
      },
    });
    f.root.querySelector('[data-action="inventory"]').click();
    f.root.querySelector('[data-inventory-tab="wagon"]').click();
    assert.equal(f.root.querySelector('.dagger-inventory-wagon [data-transfer-key="unique:9"]').disabled, true);
  } finally { f.dispose(); }
});

test('a load from the menu closes the menu once the loaded session is playing, and a failed load keeps it open', () => {
  const f = fixture();
  try {
    const menu = f.root.querySelector('.dagger-menu');
    const click = action => f.root.querySelector(`[data-action="${action}"]`).click();
    const saveSlots = { entries: [{ key: 'slot-1', label: 'Before the dungeon', savedAtUtc: '2026-09-22T00:00:00.0000000Z', ruleset: 'daggerfall' }], diagnostic: null };
    f.publish({ mode: 'playing', saveSlots });
    f.pressEscape();
    f.publish({ mode: 'modal', saveSlots });
    click('load-game');
    f.root.querySelector('[data-save-slot="slot-1"]').click();
    click('load-slot');
    assert.match(f.root.querySelector('.dagger-confirm').textContent, /Load "Before the dungeon"\? Progress since your last save is lost\./);
    f.answer(true);
    assert.deepEqual(f.actions.at(-1), { action: 'load-slot', key: 'slot-1' });
    f.publish({ mode: 'modal', saveSlots, lastOutcome: 'Load failed: the save is unreadable.' });
    assert.equal(menu.open, true);
    click('load-slot');
    f.answer(true);
    f.publish({ mode: 'playing', saveSlots, lastOutcome: 'Game loaded.' });
    assert.equal(menu.open, false);
    assert.deepEqual(f.actions.at(-1), { action: 'menu', open: false });
  } finally { f.dispose(); }
});

test('an open menu stays open while the product plays when no load was asked for', () => {
  const f = fixture();
  try {
    const menu = f.root.querySelector('.dagger-menu');
    f.publish({ mode: 'playing' });
    f.pressEscape();
    f.publish({ mode: 'playing' });
    assert.equal(menu.open, true);
  } finally { f.dispose(); }
});

test('the game menu tells the product when it opens and closes, because an open menu holds the world', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'playing' });
    f.pressEscape();
    assert.deepEqual(f.actions.at(-1), { action: 'menu', open: true });
    f.pressEscape();
    assert.deepEqual(f.actions.at(-1), { action: 'menu', open: false });
  } finally { f.dispose(); }
});


test('Oghma uses the shared attribute controls with its own title and zero health reward', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'playing', character: {
      name: 'Aubk-i', attributes: [], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [], grantedSkills: [], creationAvailable: false, creation: null,
      levelUp: { title: 'Oghma Infinium', level: 1, bonusPool: 30, remainingPoints: 23, healthGain: 0, canCommit: false,
        attributes: [{ id: 'strength', label: 'Strength', permanent: 50, live: 50, pending: 7, canAllocate: true }] },
    } });
    assert.match(f.root.querySelector('[data-testid="character-level-up-summary"]').textContent, /Oghma Infinium.*23 of 30 points remain; health gain 0/);
    f.root.querySelector('[data-testid="character-level-up-strength"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-level-allocate', attribute: 'strength' });
    assert.equal(f.root.querySelector('[data-testid="character-level-up-commit"]').disabled, true);
  } finally { f.dispose(); }
});

test('tavern lodging renders paid hours and quotes before booking changed duration', () => {
  const f = fixture();
  try {
    const lodging = { key: '17/3/1/2/8', name: 'The Dancing Chasm', days: 1, price: 3, remainingHours: 23, canBook: true, maximumDays: 350 };
    f.publish({ lodging });
    f.root.querySelector('[data-action="rest"]').click();
    assert.equal(f.root.querySelector('.dagger-lodging').hidden, false);
    assert.match(f.root.querySelector('.dagger-lodging-status').textContent, /23 paid hour/);
    const days = f.root.querySelector('.dagger-lodging-days');
    days.value = '2';
    days.dispatchEvent(new window.Event('input', { bubbles: true }));
    assert.equal(f.root.querySelector('.dagger-lodging-book').disabled, true);
    f.root.querySelector('.dagger-lodging-quote').click();
    assert.deepEqual(f.actions.at(-1), { action: 'lodging-quote', key: lodging.key, days: 2 });
    f.publish({ lodging: { ...lodging, days: 2, price: 7 } });
    f.root.querySelector('.dagger-lodging-book').click();
    assert.deepEqual(f.actions.at(-1), { action: 'lodging-book', key: lodging.key, days: 2, amount: 7 });
    f.publish({ lodging: { ...lodging, days: 2, price: 0 } });
    f.root.querySelector('.dagger-lodging-book').click();
    assert.equal(f.actions.at(-1).amount, 0);
    f.publish({ lodging: { ...lodging, canBook: false } });
    assert.equal(f.root.querySelector('.dagger-lodging-book').disabled, true);
    f.publish({ lodging: null });
    assert.equal(f.root.querySelector('.dagger-lodging').hidden, true);
  } finally { f.dispose(); }
});

/** An expedition projection, with what the ruleset publishes of the view, the party and its bars. */
function expedition(overrides = {}) {
  return {
    labels: [], view: { heading: 0, following: true }, destination: null, pin: null, mode: 'cautious', speed: 0, speeds: 3,
    ship: 'none', swimming: false, canBoard: false, shipFare: 100, date: 'Morndas, 1st of Morning Star, 3E 405', time: '08:00',
    weather: 'rain', land: 'Woodlands', here: 'Daggerfall', lodging: 30, remaining: null, transport: 'foot',
    health: { current: 40, maximum: 60 }, fatigue: { current: 3000, maximum: 6400 }, magicka: { current: 10, maximum: 20 },
    canLeave: true, canEnter: true, enterLabel: 'Enter Daggerfall', encounter: null, teleport: false, teleportPlace: null,
    message: null, found: [], bands: [], ...overrides,
  };
}

/** A world map projection over a map, with where the party stands, its leg, the pin and the last Find. */
function worldMap(map, overrides = {}) {
  return { map, party: { x: 207.5, y: 213.5 }, destination: null, pin: null, found: [], travelling: false, canTravel: true, realms: null, ...overrides };
}

test('the travel map is the view the map camera draws into: names stand where the ruleset projects them, a click sets out or pins and a drag, the wheel and the view buttons move the view', () => {
  const f = fixture();
  try {
    f.publish({ expedition: null });
    const screen = f.root.querySelector('.dagger-expedition');
    assert.equal(screen.hidden, true);
    // The page anchors the view where the ruleset's map camera draws.
    const view = screen.querySelector('.dagger-expedition-view');
    assert.equal(f.anchors.get('travel-map'), view);
    assert.equal(screen.querySelector('.dagger-atlas'), null, 'The travel map draws no atlas.');
    f.publish({ expedition: expedition({ labels: [{ name: 'Daggerfall', kind: 'City', across: .25, down: .5 }, { name: 'Your party', kind: 'party', across: .5, down: .5 }],
      view: { heading: 90, following: true } }) });
    assert.equal(screen.hidden, false);
    const labels = [...screen.querySelectorAll('.dagger-expedition-label')];
    assert.deepEqual(labels.map(label => [label.textContent, label.dataset.kind, label.style.left, label.style.top]),
      [['Daggerfall', 'City', '25%', '50%'], ['Your party', 'party', '50%', '50%']]);
    // Wide-zoom geography labels carry their translucent opacity while tiered place kinds keep full opacity.
    f.publish({ expedition: expedition({ labels: [
      { name: 'Iliac Bay', kind: 'bay', across: .55, down: .7, opacity: .85 },
      { name: 'Daggerfall', kind: 'region', across: .2, down: .3, opacity: .6 },
      { name: 'Daggerfall', kind: 'City', across: .25, down: .5 },
    ], view: { heading: 90, following: true } }) });
    const wideLabels = [...screen.querySelectorAll('.dagger-expedition-label')];
    assert.deepEqual(wideLabels.map(label => [label.textContent, label.dataset.kind, label.style.opacity]),
      [['Iliac Bay', 'bay', '0.85'], ['Daggerfall', 'region', '0.6'], ['Daggerfall', 'City', '']]);
    assert.equal(screen.querySelector('.dagger-expedition-compass').style.transform, 'rotate(-90deg)');
    // JSDOM lays nothing out, so a point falls at the middle of the view.
    const press = (type, init) => view.dispatchEvent(new MouseEvent(type, { bubbles: true, clientX: 0, clientY: 0, ...init }));
    press('pointerdown', { button: 0 }); press('pointerup', { button: 0 });
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-go-at', point: [.5, .5] });
    press('pointerdown', { button: 2 }); press('pointerup', { button: 2 });
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-pin-at', point: [.5, .5] });
    press('pointerdown', { button: 0 }); press('pointerup', { button: 0, altKey: true });
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-pin-at', point: [.5, .5] });
    // A drag pans the land, a secondary drag turns and tilts it, and neither sets out.
    const goes = () => f.actions.filter(action => action.action === 'expedition-go-at').length;
    const before = goes();
    press('pointerdown', { button: 0 }); press('pointermove', { clientX: 40, clientY: 20 }); press('pointerup', { button: 0, clientX: 40, clientY: 20 });
    const pan = f.actions.at(-1);
    assert.equal(pan.action, 'expedition-view');
    assert.ok(pan.view[2] < 0 && pan.view[3] > 0 && pan.view[0] === 0 && pan.view[4] === 0, 'Dragging right and down pulls the land with the pointer.');
    press('pointerdown', { button: 2 }); press('pointermove', { clientX: 30, clientY: 0 }); press('pointerup', { button: 2, clientX: 30, clientY: 0 });
    assert.ok(f.actions.at(-1).view[0] > 0, 'A secondary drag turns the view.');
    assert.equal(goes(), before);
    view.dispatchEvent(new window.WheelEvent('wheel', { bubbles: true, cancelable: true, deltaY: -100 }));
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-view', view: [0, 0, 0, 0, 1] });
    // The view's own buttons turn, tilt and zoom; I'm at follows the party again and is pressed while it does.
    const control = label => screen.querySelector(`.dagger-expedition-view-controls [aria-label="${label}"]`);
    control('Turn the view left').click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-view', view: [-15, 0, 0, 0, 0] });
    control('Look down more steeply').click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-view', view: [0, 5, 0, 0, 0] });
    control('Zoom out').click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-view', view: [0, 0, 0, 0, -1] });
    const imAt = [...screen.querySelectorAll('button')].find(node => node.textContent === "I'm at");
    assert.equal(imAt.getAttribute('aria-pressed'), 'true');
    f.publish({ expedition: expedition({ view: { heading: 0, following: false } }) });
    assert.equal(imAt.getAttribute('aria-pressed'), 'false');
    imAt.click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-follow' });
    // The bands in sight are listed, a chasing one marked; choosing one looks at it.
    assert.equal(screen.querySelector('.dagger-expedition-in-sight').textContent, 'No one in sight.');
    f.publish({ expedition: expedition({ bands: [{ name: '3 Orcs', kind: 'monsters', x: 209.4, y: 213.5, camp: true, spotted: false },
      { name: 'Highwayman', kind: 'bandits', x: 206, y: 212.2, camp: false, spotted: true }] }) });
    const bands = [...screen.querySelectorAll('.dagger-expedition-in-sight button')];
    assert.deepEqual(bands.map(band => [band.textContent, band.dataset.spotted]), [['3 Orcs · camped', 'false'], ['Highwayman · giving chase', 'true']]);
    bands[1].click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-look', x: 206, y: 212 });
    // Rich band projections show category badges, clash/hostile markers, tooltips, and a keyboard/click inspection readout.
    f.publish({ expedition: expedition({ bands: [
      { name: 'Court of Daggerfall Envoy', kind: 'courier', category: 'Sealed Envoy', faction: 'Court of Daggerfall', origin: 'Daggerfall', destination: 'Charing', detail: 'Carrying a sealed political dispatch.', isClash: false, hostile: false, x: 208.2, y: 212.4, camp: false, spotted: false },
      { name: '2 Orcs (Orc Surge) vs 2 Knights (Border Patrol)', kind: 'clash', category: 'Faction Clash', faction: null, clashSides: '2 Orcs (Orc Surge) vs 2 Knights (Border Patrol)', detail: 'Active clash between 2 Orcs and 2 Knights.', isClash: true, hostile: false, x: 207.8, y: 213.1, camp: false, spotted: false },
      { name: 'Daggerfall Bounty Hunters', kind: 'hostile', category: 'Bounty Hunters', faction: 'Daggerfall', detail: 'Hostile pursuit band hunting you on the roads.', isClash: false, hostile: true, x: 206.5, y: 212.9, camp: false, spotted: true },
    ] }) });
    const richBands = [...screen.querySelectorAll('.dagger-expedition-in-sight button')];
    assert.equal(richBands.length, 3);
    assert.equal(richBands[0].querySelector('.dagger-expedition-band-badge').textContent, 'Sealed Envoy');
    assert.equal(richBands[1].dataset.clash, 'true');
    assert.equal(richBands[2].dataset.hostile, 'true');
    assert.ok(richBands[0].dataset.tooltip.includes('Court of Daggerfall'));
    assert.ok(richBands[1].dataset.tooltip.includes('Clash: 2 Orcs (Orc Surge) vs 2 Knights (Border Patrol)'));
    // Focusing (keyboard/controller) or clicking a band reveals its inspection readout without hover.
    const detail = screen.querySelector('.dagger-expedition-band-detail');
    assert.equal(detail.hidden, true);
    richBands[0].dispatchEvent(new window.FocusEvent('focus'));
    assert.equal(detail.hidden, false);
    assert.ok(detail.textContent.includes('Sealed Envoy'));
    assert.ok(detail.textContent.includes('Route: Daggerfall to Charing'));
    assert.ok(detail.textContent.includes('Carrying a sealed political dispatch.'));
    richBands[1].click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-look', x: 207, y: 213 });
    assert.ok(detail.textContent.includes('Active clash'));
    assert.ok(detail.textContent.includes('Sides: 2 Orcs (Orc Surge) vs 2 Knights (Border Patrol)'));
    // Clearing bands out of sight hides the inspection readout cleanly.
    f.publish({ expedition: expedition({ bands: [] }) });
    assert.equal(detail.hidden, true);
    // R11079-1 & R11079-2: Duplicate kind+name bands keep BOTH DOM focus and inspection pinned to the selected band's unique id
    // across metadata updates, reordering, and removal (automatic focus fallback never retargets inspection to another band).
    const envoyA = { id: -11, name: 'Court of Daggerfall Envoy', kind: 'courier', category: 'Sealed Envoy', faction: 'Court of Daggerfall', origin: 'Daggerfall', destination: 'Charing', detail: 'Revealed dispatch: Treaty A', isClash: false, hostile: false, x: 208.1, y: 212.1, camp: false, spotted: false };
    const envoyB = { id: -12, name: 'Court of Daggerfall Envoy', kind: 'courier', category: 'Sealed Envoy', faction: 'Court of Daggerfall', origin: 'Daggerfall', destination: 'Chesterwark', detail: 'Revealed dispatch: Treaty B', isClash: false, hostile: false, x: 208.4, y: 212.6, camp: false, spotted: false };
    f.publish({ expedition: expedition({ bands: [envoyA, envoyB] }) });
    const dupButtons = [...screen.querySelectorAll('.dagger-expedition-in-sight button')];
    assert.equal(dupButtons.length, 2);
    // Actually focus envoy B so redraw's focus restoration path is exercised on subsequent refreshes.
    dupButtons[1].focus();
    assert.equal(document.activeElement, dupButtons[1]);
    assert.equal(detail.hidden, false);
    assert.ok(detail.textContent.includes('Treaty B'));
    assert.ok(detail.textContent.includes('Chesterwark'));
    // Re-publish reordered [B, A] with updated mutable route & summary metadata on B: focus AND inspection stay on B with refreshed details.
    const envoyBUpdated = { ...envoyB, destination: 'Wayrest', detail: 'Revealed dispatch: Treaty B (updated)', x: 208.5 };
    f.publish({ expedition: expedition({ bands: [envoyBUpdated, { ...envoyA, x: 208.2 }] }) });
    assert.equal(detail.hidden, false);
    assert.ok(detail.textContent.includes('Treaty B (updated)'));
    assert.ok(detail.textContent.includes('Wayrest'));
    assert.ok(!detail.textContent.includes('Treaty A'));
    assert.equal(document.activeElement?.dataset.redrawKey, 'id:-12');
    // Swap order back to [A, B] with another metadata refresh: focus AND inspection remain on B.
    const envoyBV2 = { ...envoyBUpdated, detail: 'Revealed dispatch: Treaty B (v2)', x: 208.6 };
    f.publish({ expedition: expedition({ bands: [{ ...envoyA, x: 208.3 }, envoyBV2] }) });
    assert.equal(detail.hidden, false);
    assert.ok(detail.textContent.includes('Treaty B (v2)'));
    assert.ok(!detail.textContent.includes('Treaty A'));
    assert.equal(document.activeElement?.dataset.redrawKey, 'id:-12');
    // When focused envoy B leaves PartySight while same-named envoy A remains, inspection clears instead of jumping to envoy A.
    f.publish({ expedition: expedition({ bands: [envoyA] }) });
    assert.equal(detail.hidden, true);
    // Explicit user focus on the remaining envoy A still inspects it normally afterward.
    const remainingButton = screen.querySelector('.dagger-expedition-in-sight button');
    remainingButton.blur();
    remainingButton.focus();
    assert.equal(detail.hidden, false);
    assert.ok(detail.textContent.includes('Treaty A'));
  } finally { f.dispose(); }
});

test('the world map draws the atlas tiles in view, asks for the ones it lacks, names places by zoom, pins a place or a point and travels there', async () => {
  const f = fixture();
  try {
    const levels = [{ level: 0, width: 1000, height: 500, columns: 4, rows: 2 }, { level: 1, width: 2000, height: 1000, columns: 8, rows: 4 },
      { level: 2, width: 4000, height: 2000, columns: 16, rows: 8 }];
    const place = (index, name, tier, x, y, kind = 'City', category = 'town') => ({ region: 17, index, name, kind, category, tier, x, y });
    const map = { worldWidth: 1000, worldHeight: 500, atlas: { tileSize: 256, levels, tiles: [] }, classic: null,
      player: { x: 207, y: 213, heading: 90 },
      regions: [{ region: 17, name: 'Daggerfall', x: 180, y: 180, discovered: 3 }], placesRevision: '3.a',
      places: [place(1, 'Daggerfall', 1, 207, 213), place(2, 'Charing', 2, 241, 132, 'Town'), place(3, 'Caarcun Manor', 3, 220, 220, 'Wealthy home', 'home')],
      legend: [{ category: 'home', label: 'Homes' }, { category: 'town', label: 'Towns' }],
      names: [{ id: 'iliac-bay', name: 'Iliac Bay', kind: 'bay', shownFrom: 'world', x: 480, y: 300 }] };
    // The world map opens from the game menu's travel panel, which closes, and the page says it is open.
    f.publish({});
    const screen = f.root.querySelector('.dagger-world-map');
    assert.equal(screen.hidden, true);
    f.root.querySelector('[data-action="transport"]').click();
    f.root.querySelector('.dagger-travel-open [data-action="world-map"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'world-map', open: true });
    assert.equal(f.root.querySelector('dialog.dagger-menu').open, false);
    assert.equal(screen.hidden, false);
    f.publish({ mode: 'modal', worldMap: worldMap(map) });
    const atlas = screen.querySelector('.dagger-atlas');
    // The map opens on the party, close in, which draws the finest level, and asks for the tiles in view.
    const requests = f.actions.filter(action => action.action === 'atlas-tiles');
    assert.ok(requests.length > 0);
    const asked = requests.flatMap(request => request.tiles);
    assert.ok(requests.every(request => request.tiles.length <= 64));
    assert.ok(asked.every(([level]) => level === 2));
    assert.ok(asked.some(([, column, row]) => column === Math.floor(207 * 4 / 256) && row === Math.floor(213 * 4 / 256)), 'The tile under the party is asked for.');
    const tile = atlas.querySelector('.dagger-atlas-tile');
    assert.equal(tile.getAttribute('src'), null, 'A tile not yet delivered draws nothing.');
    // Tiles stand on whole screen pixels, each meeting its neighbour exactly, so no seam shows between them.
    const placed = new Map([...atlas.querySelectorAll('.dagger-atlas-tile')].map(node => [node.dataset.mediaId, node.style]));
    for (const [id, style] of placed) {
      const [, lvl, c, r] = id.split('.').map(Number);
      assert.ok([style.left, style.top, style.width, style.height].every(value => Number.isInteger(parseFloat(value))), `${id} stands on whole pixels.`);
      const east = placed.get(`atlas.${lvl}.${c + 1}.${r}`), south = placed.get(`atlas.${lvl}.${c}.${r + 1}`);
      if (east) assert.equal(parseFloat(style.left) + parseFloat(style.width), parseFloat(east.left));
      if (south) assert.equal(parseFloat(style.top) + parseFloat(style.height), parseFloat(south.top));
    }
    // A granted tile is drawn from the URL the ruleset names for it, and is asked for no more.
    const [level, column, row] = asked[0];
    const url = '/ui/images/7';
    const granted = { ...map, atlas: { ...map.atlas, tiles: [{ id: `atlas.${level}.${column}.${row}`, url }] } };
    f.publish({ mode: 'modal', worldMap: worldMap(granted) });
    assert.equal(atlas.querySelector(`[data-media-id="atlas.${level}.${column}.${row}"]`).getAttribute('src'), url);
    const before = f.actions.filter(action => action.action === 'atlas-tiles').length;
    f.publish({ mode: 'modal', worldMap: worldMap(granted) });
    assert.equal(f.actions.filter(action => action.action === 'atlas-tiles').length, before);
    // The places travel once: a snapshot of the same revision without them keeps them, and one of a new revision
    // without them asks for them again, once.
    const { places: _places, legend: _legend, ...bare } = map;
    f.publish({ mode: 'modal', worldMap: worldMap(bare) });
    assert.ok(atlas.querySelector('[data-key="17:1"]'));
    const asks = () => f.actions.filter(action => action.action === 'expedition-places').length;
    const opened = asks();
    f.publish({ mode: 'modal', worldMap: worldMap({ ...bare, placesRevision: '4.b' }) });
    f.publish({ mode: 'modal', worldMap: worldMap({ ...bare, placesRevision: '4.b' }) });
    assert.equal(asks(), opened + 1);
    f.publish({ mode: 'modal', worldMap: worldMap(map) });
    const marker = key => atlas.querySelector(`[data-key="17:${key}"]`);
    assert.equal(marker(1).dataset.name, 'Daggerfall');
    assert.equal(atlas.querySelector('.dagger-atlas-player').getAttribute('aria-label'), 'You are here');
    // Choosing a place pins it; so does a click on the land itself.
    marker(1).click();
    assert.deepEqual(f.actions.at(-1), { action: 'world-map-pin', x: 207, y: 213, region: 17, index: 1 });
    atlas.dispatchEvent(new MouseEvent('pointerdown', { bubbles: true, clientX: 0, clientY: 0 }));
    atlas.dispatchEvent(new MouseEvent('pointerup', { bubbles: true, clientX: 0, clientY: 0 }));
    const picked = f.actions.at(-1);
    assert.equal(picked.action, 'world-map-pin');
    assert.ok(Number.isInteger(picked.x) && Number.isInteger(picked.y) && picked.region === undefined);
    // Find asks the ruleset, which pins the best match; a found place centres the map and pins it.
    const find = screen.querySelector('.dagger-world-map-find');
    find.querySelector('input').value = 'Char';
    find.dispatchEvent(new window.Event('submit', { cancelable: true }));
    assert.deepEqual(f.actions.at(-1), { action: 'world-map-find', text: 'Char' });
    const charing = { found: [{ region: 17, index: 2, name: 'Charing', kind: 'Town', x: 241, y: 132 }], pin: { x: 241, y: 132, name: 'Charing' } };
    f.publish({ mode: 'modal', worldMap: worldMap(map, charing) });
    screen.querySelector('.dagger-world-map-found button').click();
    assert.deepEqual(f.actions.at(-1), { action: 'world-map-pin', x: 241, y: 132, region: 17, index: 2 });
    assert.equal(screen.querySelector('.dagger-world-map-pin-label').textContent, 'Charing');
    assert.ok(atlas.querySelector('.dagger-atlas-pin'));
    // The Realms toggle shades each region by the arms it shows, from shapes the map sent once, with a key of the crowns.
    const realms = {
      regions: [{ region: 17, arms: 'seat:daggerfall', colour: '#2f6e3b', liege: true }, { region: 18, arms: 'region:glenpoint', colour: '#2f6e3b', liege: false }],
      key: [{ arms: 'seat:daggerfall', name: 'Kingdom of Daggerfall', blazon: 'Vert, a dragon rampant gules', colour: '#2f6e3b' }],
      outlines: [{ region: 17, path: 'M150 150L250 150L250 250L150 250Z' }, { region: 18, path: 'M250 150L300 150L300 200L250 200Z' }],
    };
    f.publish({ mode: 'modal', worldMap: worldMap(map, { ...charing, realms }) });
    const toggle = screen.querySelector('.dagger-world-map-realms input[type="checkbox"]');
    assert.equal(atlas.querySelectorAll('.dagger-atlas-realms path').length, 0, 'The Realms view starts off.');
    toggle.checked = true;
    toggle.dispatchEvent(new window.Event('change'));
    const { outlines: _outlines, ...shades } = realms;
    f.publish({ mode: 'modal', worldMap: worldMap(map, { ...charing, realms: shades }) });
    // A crown's region is shaded; one that answers to no crown is left unshaded, and follows its liege as it changes.
    const fills = () => [...atlas.querySelectorAll('.dagger-atlas-realms path')].map(shape => [shape.dataset.region, shape.getAttribute('fill')]);
    assert.deepEqual(fills(), [['17', '#2f6e3b'], ['18', 'none']]);
    const annexed = { ...shades, regions: [shades.regions[0], { region: 18, arms: 'seat:wayrest', colour: '#2a4f9e', liege: true }] };
    f.publish({ mode: 'modal', worldMap: worldMap(map, { ...charing, realms: annexed }) });
    assert.deepEqual(fills(), [['17', '#2f6e3b'], ['18', '#2a4f9e']]);
    f.publish({ mode: 'modal', worldMap: worldMap(map, { ...charing, realms: shades }) });
    assert.deepEqual(fills(), [['17', '#2f6e3b'], ['18', 'none']]);
    const key = screen.querySelector('.dagger-world-map-realm-key');
    assert.equal(key.hidden, false);
    assert.match(key.textContent, /Kingdom of Daggerfall/);
    assert.equal(key.querySelector('li').dataset.tooltip, 'Vert, a dragon rampant gules');
    toggle.checked = false;
    toggle.dispatchEvent(new window.Event('change'));
    assert.equal(atlas.querySelector('.dagger-atlas-realms').style.display, 'none');
    assert.equal(key.hidden, true);
    // Travel there sets the party out for the pin and closes the world map.
    screen.querySelector('.dagger-world-map-travel').click();
    assert.deepEqual(f.actions.slice(-2), [{ action: 'world-map-travel', x: 241, y: 132, region: 17, index: 2 }, { action: 'world-map', open: false }]);
    assert.equal(screen.hidden, true);
    // Out on the travel map, the world map opens from it, draws the leg and says time stands still; Back closes it.
    f.publish({ mode: 'modal', expedition: expedition({ canLeave: false }) });
    [...f.root.querySelectorAll('.dagger-expedition button')].find(node => node.textContent === 'World map').click();
    assert.deepEqual(f.actions.at(-1), { action: 'world-map', open: true });
    f.publish({ mode: 'modal', expedition: expedition({ canLeave: false }),
      worldMap: worldMap(map, { travelling: true, destination: { x: 241, y: 132, name: 'Charing' } }) });
    assert.equal(atlas.querySelectorAll('.dagger-atlas-route line').length, 1);
    assert.equal(atlas.querySelector('.dagger-atlas-destination').getAttribute('aria-label'), 'Charing');
    assert.match(screen.querySelector('.dagger-world-map-status').textContent, /time stands still/);
    f.pad('button-1');
    assert.deepEqual(f.actions.at(-1), { action: 'world-map', open: false });
    assert.equal(f.root.querySelector('.dagger-expedition').hidden, false);
    // The classic art set draws the classic world image instead, under the same places.
    const snapshot = JSON.parse(await readFile(new URL('./fixtures/hud-snapshot.json', import.meta.url), 'utf8'));
    f.root.querySelector('.dagger-expedition-side button:nth-of-type(2)');
    [...f.root.querySelectorAll('.dagger-expedition button')].find(node => node.textContent === 'World map').click();
    f.publish({ mode: 'modal', worldMap: worldMap(snapshot.worldMap.map) });
    assert.equal(atlas.querySelector('.dagger-atlas-tile'), null);
    assert.ok(atlas.querySelector('.dagger-atlas-classic'));
  } finally { f.dispose(); }
});

test('the expedition bars set the speed and how the party goes, find and pin places, board a ship and leave or enter', () => {
  const f = fixture();
  try {
    f.publish({ expedition: expedition() });
    const screen = f.root.querySelector('.dagger-expedition');
    assert.match(screen.querySelector('.dagger-expedition-clock').textContent, /^08:00 on .* · Rain$/);
    assert.equal(screen.querySelector('.dagger-expedition-journey').textContent, 'At Daggerfall, on foot.');
    // Speeds: pause and three, the running one pressed.
    const speeds = [...screen.querySelectorAll('[data-speed]')];
    assert.deepEqual(speeds.map(node => node.textContent), ['Pause', 'Slow', 'Fast', 'Fastest']);
    assert.equal(speeds[0].getAttribute('aria-pressed'), 'true');
    speeds[3].click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-speed', speed: 3 });
    // Modes, the camp naming its lodging.
    const modes = [...screen.querySelectorAll('[data-mode]')];
    assert.deepEqual(modes.map(node => node.textContent), ['Cautiously', 'Recklessly', 'Halt', 'Camp · 30 gold']);
    modes[3].click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-mode', mode: 'camp' });
    // The vitals are meters over their pools.
    const fatigue = screen.querySelector('[data-vital="fatigue"]');
    assert.equal(fatigue.getAttribute('role'), 'meter');
    assert.equal(fatigue.querySelector('span').style.height, `${3000 / 6400 * 100}%`);
    // Find asks the ruleset, which pins the best match; a found place turns the view to it and pins it.
    const find = screen.querySelector('.dagger-expedition-find');
    find.querySelector('input').value = 'Char';
    find.dispatchEvent(new window.Event('submit', { cancelable: true }));
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-find', text: 'Char' });
    f.publish({ expedition: expedition({ found: [{ region: 17, index: 2, name: 'Charing', kind: 'Town', x: 241, y: 132 }],
      pin: { x: 241, y: 132, name: 'Charing' } }) });
    screen.querySelector('.dagger-expedition-found button').click();
    assert.deepEqual(f.actions.slice(-2), [{ action: 'expedition-look', x: 241, y: 132 }, { action: 'expedition-pin', x: 241, y: 132, region: 17, index: 2 }]);
    assert.equal(screen.querySelector('.dagger-expedition-pin-label').textContent, 'Charing');
    const press = label => [...screen.querySelectorAll('button')].find(node => node.textContent === label).click();
    press('Go to');
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-look', x: 241, y: 132 });
    press('Travel');
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-go', x: 241, y: 132, region: 17, index: 2 });
    press('Clear');
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-pin' });
    // With no leg, Set pin pins the land under the middle of the view; with one, where the party heads.
    press('Set pin');
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-pin-at', point: [.5, .5] });
    f.publish({ expedition: expedition({ destination: { x: 241, y: 132, name: 'Charing' } }) });
    press('Set pin');
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-pin', x: 241, y: 132 });
    press('Go to centre');
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-go-at', point: [.5, .5] });
    // A ship boards only near a port and the sea; aboard, it goes ashore.
    const ship = [...screen.querySelectorAll('button')].find(node => node.textContent.startsWith('Board ship'));
    assert.equal(ship.disabled, true);
    f.publish({ expedition: expedition({ canBoard: true }) });
    assert.equal(ship.textContent, 'Board ship · 100 gold');
    ship.click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-ship' });
    // Where the party still stands with the player the map closes; once moved on, only Enter leaves it.
    const leave = [...screen.querySelectorAll('button')].find(node => node.textContent === 'Close map');
    leave.click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-leave' });
    f.publish({ expedition: expedition({ canLeave: false, here: null, enterLabel: 'Enter', destination: { x: 241, y: 132, name: 'Charing' },
      remaining: '9 hours', speed: 1 }) });
    assert.equal(leave.hidden, true);
    assert.equal(screen.querySelector('.dagger-expedition-journey').textContent, 'In the woodlands, on foot · heading for Charing, about 9 hours away.');
    screen.querySelector('.dagger-expedition-enter').click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-enter' });
    // A band come upon unseen may be passed by: no panel, and the bottom bar's Enter fights it.
    const panel = screen.querySelector('.dagger-expedition-encounter');
    f.publish({ expedition: expedition({ canLeave: false, message: 'You come upon Orc. Enter to fight, or go on to pass it by.' }) });
    assert.equal(panel.hidden, true);
    // An encounter stops everything but entering, and a centred panel names it with an Enter of its own, focused.
    f.publish({ expedition: expedition({ canLeave: false, enterLabel: 'Enter', message: '3 Orcs caught up with you! Enter to fight.',
      encounter: { title: '3 Orcs', line: 'There is no outrunning them now. Enter to fight.' } }) });
    assert.equal(screen.querySelector('[data-speed="1"]').disabled, true);
    assert.ok([...screen.querySelectorAll('[data-mode]')].every(node => node.disabled));
    assert.equal(screen.querySelector('.dagger-expedition-message').textContent, '3 Orcs caught up with you! Enter to fight.');
    assert.equal(screen.querySelector('.dagger-expedition-enter').disabled, false);
    assert.equal(panel.hidden, false);
    assert.equal(panel.querySelector('h2').textContent, '3 Orcs');
    assert.equal(panel.querySelector('.dagger-expedition-encounter-line').textContent, 'There is no outrunning them now. Enter to fight.');
    const panelEnter = panel.querySelector('.dagger-expedition-encounter-enter');
    assert.equal(document.activeElement, panelEnter);
    panelEnter.click();
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-enter' });
    f.publish({ expedition: expedition() });
    assert.equal(panel.hidden, true);
  } finally { f.dispose(); }
});

test('the travel panel opens the expedition map and closes the menu, and the view moves by pad and keys and the map leaves on Back', async () => {
  const f = fixture();
  try {
    f.publish({});
    f.root.querySelector('[data-action="transport"]').click();
    f.root.querySelector('.dagger-travel-open [data-action="travel-map"]').click();
    assert.ok(f.actions.some(action => action.action === 'expedition-open'));
    assert.equal(f.root.querySelector('dialog.dagger-menu').open, false, 'The menu closes as the map opens.');
    f.publish({ mode: 'modal', expedition: expedition() });
    const view = f.root.querySelector('.dagger-expedition .dagger-expedition-view');
    const moves = () => f.actions.filter(action => action.action === 'expedition-view');
    // Focused, the keys pan, turn, tilt and zoom the view.
    view.focus();
    const key = code => document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { code, key: code, bubbles: true, cancelable: true }));
    for (const code of ['KeyA', 'KeyW', 'KeyQ', 'KeyR', 'Equal']) key(code);
    assert.equal(document.activeElement, view);
    assert.deepEqual(moves().slice(-5).map(action => action.view), [[0, 0, -.25, 0, 0], [0, 0, 0, .25, 0], [-15, 0, 0, 0, 0], [0, 5, 0, 0, 0], [0, 0, 0, 0, 1]]);
    // Accepting the focused view lets the pad's directions pan it, and focus stays on it; the triggers zoom, and Back stops.
    await new Promise(resolve => setTimeout(resolve, 40));
    f.pad('button-0');
    assert.equal(view.getAttribute('aria-pressed'), 'true');
    const count = moves().length;
    for (const button of ['button-15', 'button-13']) f.pad(button);
    await new Promise(resolve => setTimeout(resolve, 40));
    assert.equal(document.activeElement, view);
    assert.deepEqual(moves().slice(count).map(action => action.view), [[0, 0, .25, 0, 0], [0, 0, 0, -.25, 0]]);
    f.pad('button-1');
    assert.equal(view.getAttribute('aria-pressed'), 'false');
    // Back on the map itself leaves it, as Close does, while the party can leave.
    f.pad('button-1');
    assert.deepEqual(f.actions.at(-1), { action: 'expedition-leave' });
    // Once the party has moved on, Back opens the game menu over the map, where the game saves.
    f.publish({ mode: 'modal', expedition: expedition({ canLeave: false }) });
    f.pad('button-1');
    assert.equal(f.root.querySelector('dialog.dagger-menu').open, true);
  } finally { f.dispose(); }
});

for (const kind of ['dungeon', 'interior']) test(`${kind} map controls change only presentation and retain live player position without discovering geometry`, () => {
  const f = fixture();
  try {
    const map = { id: 'privateers', name: "Privateer's Hold", kind, region: null, location: null,
      player: { x: 1, y: 2, z: 3, yaw: .5 }, labels: [], facing: 'north-east', legend: [{ category: 'room', label: 'Room' }],
      areas: [{ id: 'known-room', minX: 0, minZ: 0, maxX: 10, maxZ: 10, minY: 1, maxY: 3, kind: 1, category: 'room' },
        { id: 'known-upper', minX: 0, minZ: 0, maxX: 10, maxZ: 10, minY: 4, maxY: 6, kind: 1, category: 'room' }] };
    f.publish({ map }); f.root.querySelector('[data-action="map"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'map-open', open: true });
    const group = f.root.querySelector('.dagger-map-diagram > g');
    const initial = group.getAttribute('transform'); const count = f.actions.length;
    const press = label => Array.from(f.root.querySelectorAll('.dagger-map-controls button')).find(button => button.textContent === label).click();
    // Accepting the focused diagram starts panning: the pad's directions then move the view, not focus.
    const view = f.root.querySelector('.dagger-map-view');
    view.focus();
    f.pad('button-15');
    assert.equal(group.getAttribute('transform'), initial, 'Before panning starts, a direction moves focus.');
    view.focus();
    f.pad('button-0');
    assert.equal(view.getAttribute('aria-pressed'), 'true');
    f.pad('button-15');
    assert.equal(document.activeElement, view);
    const panned = group.getAttribute('transform');
    assert.notEqual(panned, initial);
    // The triggers zoom, and Back stops panning without leaving the panel.
    f.pad('button-7');
    assert.notEqual(group.getAttribute('transform'), panned);
    f.pad('button-1');
    assert.equal(view.getAttribute('aria-pressed'), 'false');
    assert.equal(f.root.querySelector('.dagger-menu').open, true);
    // The keyboard does the same, and the wheel zooms.
    view.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    const before = group.getAttribute('transform');
    view.dispatchEvent(new KeyboardEvent('keydown', { code: 'ArrowDown', key: 'ArrowDown', bubbles: true, cancelable: true }));
    assert.notEqual(group.getAttribute('transform'), before);
    const zoomed = group.getAttribute('transform');
    f.root.querySelector('.dagger-map-diagram').dispatchEvent(new window.WheelEvent('wheel', { deltaY: -100, bubbles: true, cancelable: true }));
    assert.notEqual(group.getAttribute('transform'), zoomed);
    // A pointer drag pans under capture.
    const svg = f.root.querySelector('.dagger-map-diagram');
    svg.getBoundingClientRect = () => ({ left: 0, top: 0, width: 320, height: 320, right: 320, bottom: 320 });
    const dragFrom = group.getAttribute('transform');
    const pointer = (type, x, y) => svg.dispatchEvent(new window.MouseEvent(type, { bubbles: true, cancelable: true, button: 0, clientX: x, clientY: y }));
    pointer('pointerdown', 100, 100); pointer('pointermove', 140, 100); pointer('pointerup', 140, 100);
    assert.notEqual(group.getAttribute('transform'), dragFrom);
    // A press whose release the map never saw (let go outside it before moving far) is over: later
    // movement with no button held does not pan. Nor does a press the window lost focus during.
    const held = (type, x, y, buttons) => svg.dispatchEvent(new window.MouseEvent(type, { bubbles: true, cancelable: true, button: 0, buttons, clientX: x, clientY: y }));
    const settled = group.getAttribute('transform');
    held('pointerdown', 100, 100, 1); held('pointermove', 103, 100, 1);
    held('pointermove', 160, 120, 0); held('pointermove', 200, 150, 0);
    assert.equal(group.getAttribute('transform'), settled, 'An unpressed move after a missed release does not pan.');
    held('pointerdown', 100, 100, 1); window.dispatchEvent(new window.Event('blur'));
    held('pointermove', 160, 120, 1); held('pointerup', 160, 120, 0);
    assert.equal(group.getAttribute('transform'), settled, 'Losing window focus ends the press.');
    // An ordinary drag still pans afterwards.
    held('pointerdown', 100, 100, 1); held('pointermove', 150, 100, 1); held('pointerup', 150, 100, 0);
    assert.notEqual(group.getAttribute('transform'), settled);
    // The status names the view in words, with no raw coordinates.
    assert.match(f.root.querySelector('.dagger-map-status').textContent, /^Explored (dungeon|interior) · all levels · facing north-east$/);
    assert.doesNotMatch(f.root.querySelector('.dagger-map-status').textContent, /\d/);
    assert.deepEqual([...f.root.querySelectorAll('.dagger-map-legend li')].map(item => item.textContent), ['Room', 'You']);
    press('Zoom in'); press('Rotate right'); press('Level up');
    assert.equal(group.querySelectorAll('rect').length, 1);
    assert.equal(group.querySelector('rect').dataset.id, 'known-room');
    const height = f.root.querySelector('.dagger-map-level'); height.value = '5'; height.dispatchEvent(new window.Event('change', { bubbles: true }));
    assert.equal(group.querySelector('rect').dataset.id, 'known-upper');
    assert.equal(f.actions.length, count);
    f.publish({ map: { ...map, player: { ...map.player, x: 8 } } });
    assert.match(group.querySelector('[data-player]').getAttribute('transform'), /translate\(8 3\)/);
    assert.equal(group.querySelectorAll('rect').length, 1);
    f.root.querySelector('[data-action="back"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'map-open', open: false });
  } finally { f.dispose(); }
});

test('dungeon map notes are added at the player, edited and removed through the discovery owner', () => {
  const f = fixture();
  try {
    const map = { id: 'privateers', name: "Privateer's Hold", kind: 'dungeon', region: null, location: null, canAddNote: true,
      player: { x: 1, y: 2, z: 3, yaw: 0 }, areas: [],
      labels: [{ id: 'note-1', name: 'Stairs down', x: 1, y: 2, z: 3, selected: false, note: true },
        { id: 'entrance', name: 'Entrance', x: 0, y: 2, z: 0, selected: false, note: false }] };
    f.publish({ map }); f.root.querySelector('[data-action="map"]').click();
    const form = f.root.querySelector('.dagger-map-note');
    assert.equal(form.hidden, false);
    form.querySelector('input').value = '  Lever room ';
    form.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    assert.deepEqual(f.actions.at(-1), { action: 'map-note-add', text: 'Lever room' });
    const note = f.root.querySelector('[data-note="note-1"]');
    const edit = note.querySelector('.dagger-map-note-edit');
    assert.equal(edit.querySelector('input').value, 'Stairs down');
    edit.querySelector('input').value = ' Stairs down, then left ';
    edit.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    assert.deepEqual(f.actions.at(-1), { action: 'map-note-edit', note: 'note-1', text: 'Stairs down, then left' });
    note.querySelector('button').click();
    assert.deepEqual(f.actions.at(-1), { action: 'map-note-remove', note: 'note-1' });
    assert.equal(f.root.querySelector('.dagger-map-buildings').textContent.match(/Remove note/g).length, 1);
    f.publish({ map: { ...map, kind: 'city', region: 17, location: 45, canAddNote: false, labels: [] } });
    assert.equal(form.hidden, true);
  } finally { f.dispose(); }
});

test('a place with no map says which place, as the product names it', () => {
  const f = fixture();
  try {
    f.publish({ map: null, mapAbsence: null }); f.root.querySelector('[data-action="map"]').click();
    const status = f.root.querySelector('.dagger-map-status');
    // Waiting for the map just asked for says nothing it does not know.
    assert.equal(status.textContent, '');
    f.publish({ map: null, mapAbsence: 'There is no map of the wilderness.' });
    assert.equal(status.textContent, 'There is no map of the wilderness.');
    assert.equal(f.root.querySelector('.dagger-map-view').hidden, true);
  } finally { f.dispose(); }
});

test('a stationary click on a city map point chooses it by position under pointer capture, and a pan from it does not', () => {
  const f = fixture();
  // Pointer capture as a browser does it: after a press captures, the release and click go to the captor.
  let captured = null;
  const proto = window.Element.prototype;
  const saved = [proto.setPointerCapture, proto.hasPointerCapture, proto.releasePointerCapture];
  proto.setPointerCapture = function () { captured = this; };
  proto.hasPointerCapture = function () { return captured === this; };
  proto.releasePointerCapture = function () { if (captured === this) captured = null; };
  try {
    const map = { id: '17/45', name: 'Charing', kind: 'city', region: 17, location: 45, player: { x: 0, y: 0, z: 0, yaw: 0 }, areas: [],
      labels: [{ id: '0/0/3', name: 'The Odd Tome', x: 1, y: 0, z: 2, selected: false }] };
    f.publish({ map }); f.root.querySelector('[data-action="map"]').click();
    const svg = f.root.querySelector('.dagger-map-diagram');
    svg.getBoundingClientRect = () => ({ left: 0, top: 0, width: 320, height: 320, right: 320, bottom: 320 });
    const point = f.root.querySelector('[data-label-id="0/0/3"]');
    const at = (target, type, x, y, buttons) => target.dispatchEvent(new window.MouseEvent(type, { bubbles: true, cancelable: true, button: 0, buttons, clientX: x, clientY: y, detail: type === 'click' ? 1 : 0 }));
    const choices = () => f.actions.filter(action => action.action === 'map-building').length;
    // The window's Servo sends pointer events inside the diagram to the <svg>, so the point is found
    // by position: at zoom 3.5 the point (1, 2) sits 3.5 and 7 diagram units from the centre.
    const [x, y] = [163.5, 167];
    assert.equal(point.querySelector('text').getAttribute('display'), 'none');
    at(svg, 'pointermove', x + 2, y, 0);
    assert.equal(point.querySelector('text').getAttribute('display'), 'inline');
    at(svg, 'pointermove', 40, 40, 0);
    assert.equal(point.querySelector('text').getAttribute('display'), 'none');
    // Focus rings the point and names it, as attributes.
    point.focus();
    assert.equal(point.querySelector('circle').getAttribute('stroke'), '#ffe077');
    assert.equal(point.querySelector('text').getAttribute('display'), 'inline');
    // Press and release in place: the click on the diagram chooses the point under it.
    at(svg, 'pointerdown', x, y, 1);
    const captor = captured;
    assert.equal(captor, svg);
    at(captor, 'pointerup', x, y, 0); at(captor, 'click', x, y, 0);
    assert.equal(choices(), 1);
    assert.deepEqual(f.actions.filter(action => action.action === 'map-building').at(-1), { action: 'map-building', region: 17, destination: 45, item: '0/0/3' });
    // A click away from every point chooses nothing.
    at(svg, 'pointerdown', 40, 40, 1); at(captured, 'pointerup', 40, 40, 0); at(svg, 'click', 40, 40, 0);
    assert.equal(choices(), 1);
    // A press on the point that travels pans the map, and its trailing click chooses nothing.
    const group = svg.querySelector(':scope > g');
    const before = group.getAttribute('transform');
    at(svg, 'pointerdown', x, y, 1);
    at(captured, 'pointermove', x + 60, y + 20, 1);
    const target = captured;
    at(target, 'pointerup', x + 60, y + 20, 0); at(target, 'click', x + 60, y + 20, 0);
    assert.notEqual(group.getAttribute('transform'), before);
    assert.equal(choices(), 1);
  } finally { [proto.setPointerCapture, proto.hasPointerCapture, proto.releasePointerCapture] = saved; f.dispose(); }
});

test('city map selection sends the actual location and placed building identity to the shared owner', () => {
  const f = fixture();
  try {
    const map = { id: '17/45', name: 'Charing', kind: 'city', region: 17, location: 45,
      player: { x: 0, y: 0, z: 0, yaw: 0 }, areas: [],
      labels: [{ id: '0/0/3', name: 'City Wall', x: 1, y: 0, z: 2, selected: false },
        { id: '1/0/3', name: 'City Wall', x: 103.4, y: 0, z: 2, selected: false }] };
    f.publish({ map });
    const buttons = f.root.querySelectorAll('.dagger-map-buildings button');
    assert.equal(buttons.length, 2); buttons[1].click();
    assert.deepEqual(f.actions.at(-1), { action: 'map-building', region: 17, destination: 45, item: '1/0/3' });
    f.publish({ map: { ...map, labels: map.labels.map(label => ({ ...label, selected: label.id === '1/0/3' })) } });
    assert.equal(f.root.querySelector('[data-building="1/0/3"]').getAttribute('aria-pressed'), 'true');
    assert.match(f.root.querySelector('.dagger-map-target').textContent, /City Wall/);
  } finally { f.dispose(); }
});


test('character draft screens consume the published mode art and every pick part with semantic actions', async () => {
  const { MODE_SCREENS, screenForMode } = await import(pathToFileURL(join(output, 'screens.js')));
  // Which published screen each mode shows is checked against the data container by the ruleset suite
  // (PublishedContentDeliveryTests); this test drives the DOM with fixture images standing in for them.
  for (const mode of ['character-generation', 'character-pick']) {
    const id = screenForMode(mode);
    assert.ok(MODE_SCREENS.some(row => row.mode === mode && row.screen === id));
  }
  const f = fixture();
  try {
    const ids = ['screen.title', 'screen.character-generation', 'screen.pick.02', 'screen.pick.background'];
    const images = ids.map((id, index) => ({ id, image: 'data:image/png;base64,' + Buffer.from(`fixture-${index}-${id}`).toString('base64') }));
    const art = { revision: 'character-screen-fixture', images };
    const character = { name: 'Nameless', attributes: [], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [], grantedSkills: [], creationAvailable: true };
    const creation = { editing: true, mode: 'character-pick', classQuestionsAvailable: true, classQuiz: null, blocked: ['Enter a name.', 'Roll a background.'],
      current: { name: 'Nameless', race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'class00' },
      races: [{ id: 'breton', label: 'Breton', available: true, restriction: null }],
      careers: [{ id: 'class00', label: 'Mage', available: true, restriction: null }, { id: 'class01', label: 'Spellsword', available: true, restriction: null }],
      faces: [{ index: 0, mediaId: 'character.head.male.00.0' }], reflexes: [{ value: 2, label: 'Average' }] };
    const entry = f.root.querySelector('.dagger-entry');
    f.publish({ mode: 'title', character: { ...character, creation: { ...creation, editing: false, mode: null } }, uiArt: art, uiArtRevision: art.revision });
    f.root.querySelector('[data-testid="entry-create-character"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-begin' });
    f.publish({ mode: 'title', character: { ...character, creation }, pickScreens: ['screen.pick.02', 'screen.pick.background'] });
    assert.equal(entry.dataset.mode, 'character-pick');
    assert.equal(entry.querySelector('.dagger-entry-screen').src, images[2].image);
    assert.equal(entry.querySelector('[data-media-id="screen.pick.background"]').src, images[3].image);
    assert.equal(entry.querySelectorAll('[data-testid="character-commit"]').length, 1);
    assert.equal(f.root.querySelectorAll('[data-testid="character-commit"]').length, 1, 'The one character editor is moved, not copied.');
    assert.equal(entry.querySelector('.dagger-entry-begin').hidden, true);
    entry.querySelector('[data-testid="character-class-questions"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-class-questions', name: 'Nameless', race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'class00' });
    f.publish({ mode: 'title', character: { ...character, creation: { ...creation, mode: 'character-generation', classQuiz: {
      answered: 0, total: 10, question: { number: 22, text: 'A source question', answers: [{ index: 0, text: 'First answer' }, { index: 1, text: 'Second answer' }, { index: 2, text: 'Third answer' }] },
    } } } });
    assert.equal(entry.dataset.mode, 'character-generation');
    assert.equal(entry.querySelector('.dagger-entry-screen').src, images[1].image);
    assert.equal(entry.querySelector('[data-media-id="screen.pick.background"]'), null);
    entry.querySelector('[data-testid="class-answer-1"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-class-answer', question: 22, answer: 1 });
    const back = [...entry.querySelectorAll('button')].find(button => button.textContent === 'Choose a class instead'); back.click();
    assert.deepEqual(f.actions.at(-1), { action: 'character-class-back' });
    f.publish({ mode: 'title', character: { ...character, creation }, pickScreens: ['screen.pick.02'] });
    assert.equal(entry.dataset.mode, 'character-pick');
    // Leaving the questions lands on the career they chose, not on the name at the top of the editor.
    const career = entry.querySelector('[data-cycler="Career"]');
    assert.equal(career.contains(document.activeElement), true);
    // Without a rolled background the commit is refused by the control, which says why.
    assert.equal(entry.querySelector('[data-testid="character-commit"]').disabled, true);
    assert.match(entry.querySelector('[data-testid="character-commit-blocked"]').textContent, /Roll a background/);
    f.publish({ mode: 'title', character: { ...character, creation: { ...creation, editing: false, mode: null } } });
    assert.equal(entry.dataset.mode, 'title');
    assert.equal(entry.querySelector('.dagger-entry-screen').src, images[0].image);
    f.publish({ mode: 'playing', character: { ...character, creationAvailable: false } });
    assert.equal(entry.hidden, true);
  } finally { f.dispose(); }
});


test('teleport presents the paid anchor choice and sends current semantic actions', () => {
  const f = fixture();
  try {
    const options=anchorSet=>[{id:'anchor',label:'Set anchor',available:true},{id:'recall',label:'Recall to anchor',available:anchorSet}];
    f.publish({mode:'modal',teleport:{revision:'cast.12',options:options(false)}});
    const panel=f.root.querySelector('.dagger-teleport');
    assert.equal(panel.hidden,false);
    let buttons=panel.querySelectorAll('button');
    assert.equal(buttons[1].disabled,true);
    buttons[0].click();
    assert.deepEqual(f.actions.at(-1),{action:'teleport-select',revision:'cast.12',key:'anchor'});
    f.publish({teleport:{revision:'cast.13',options:options(true)}});
    buttons=panel.querySelectorAll('button');assert.equal(buttons[1].disabled,false);
    buttons[1].click();assert.deepEqual(f.actions.at(-1),{action:'teleport-select',revision:'cast.13',key:'recall'});
    buttons[2].click();assert.deepEqual(f.actions.at(-1),{action:'teleport-select',revision:'cast.13',key:'cancel'});
    f.publish({teleport:null});assert.equal(panel.hidden,true);assert.equal(panel.children.length,0);
  } finally {f.dispose();}
});

test('dispel choice renders published bundles and sends current select and cancel actions', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'modal', dispel: { revision: 'cast.8', options: [{ id: 'cast.2', label: 'True invisibility' }] } });
    const panel = f.root.querySelector('.dagger-dispel');
    assert.equal(panel.hidden, false);
    const buttons = panel.querySelectorAll('button');
    assert.equal(buttons[0].textContent, 'True invisibility');
    buttons[0].click();
    assert.deepEqual(f.actions.at(-1), { action: 'dispel-select', revision: 'cast.8', key: 'cast.2' });
    buttons[1].click();
    assert.deepEqual(f.actions.at(-1), { action: 'dispel-cancel', revision: 'cast.8' });
    f.publish({ dispel: null });
    assert.equal(panel.hidden, true);
    assert.equal(panel.querySelectorAll('button').length, 0);
  } finally { f.dispose(); }
});


test('detected contacts are compass marks at their bearings, the nearest named, and read as a list', () => {
  const f = fixture();
  try {
    const imp = { kind: 'actor', id: '2000', label: 'Imp', distance: 4.5, bearingRadians: Math.PI / 4, distanceLabel: '5 m', direction: 'north-east', items: [] };
    const rat = { kind: 'actor', id: '2001', label: 'Rat', distance: 20, bearingRadians: Math.PI, distanceLabel: '20 m', direction: 'south', items: [] };
    f.publish({ view: { yawRadians: 0, interaction: 'aiming', heading: 'north' },
      detectors: [{ source: 'cast.2', kind: 'magic', label: 'Detect magic', contacts: [imp, rat] },
        { source: 'cast.3', kind: 'treasure', label: 'Detect treasure', contacts: [] }] });
    const marks = [...f.root.querySelectorAll('.dagger-compass-contact')];
    assert.deepEqual(marks.map(mark => mark.dataset.contact), ['2000', '2001']);
    // The imp is an eighth of a turn right of north; the rat is behind and out of view.
    assert.equal(marks[0].style.left, '75%');
    assert.equal(marks[0].dataset.detector, 'magic');
    assert.equal(marks[0].textContent, 'Imp · 5 m');
    assert.equal(marks[1].hidden, true);
    // Turning to face the rat brings it to the centre.
    f.publish({ view: { yawRadians: Math.PI, interaction: 'aiming', heading: 'south' },
      detectors: [{ source: 'cast.2', kind: 'magic', label: 'Detect magic', contacts: [imp, rat] }, { source: 'cast.3', kind: 'treasure', label: 'Detect treasure', contacts: [] }] });
    assert.equal(f.root.querySelector('[data-contact="2001"]').style.left, '50%');
    const list = f.root.querySelector('.dagger-detectors');
    assert.equal(list.hidden, false);
    assert.match(list.textContent, /Detect magic: Imp, 5 m north-east; Rat, 20 m south/);
    assert.match(list.textContent, /Detect treasure: none nearby/);
    f.publish({ detectors: [] });
    assert.equal(list.hidden, true);
    assert.equal(f.root.querySelectorAll('.dagger-compass-contact').length, 0);
    assert.equal(f.actions.length, 0);
  } finally { f.dispose(); }
});

test('spellbook rows describe the chosen spell and its details panel readies, casts and unreadies it', () => {
  const f=fixture();
  try {
    const spells={available:[{key:'spell.023',name:'Troll\'s Blood',cost:12,icon:3,school:'restoration'}],ready:null,result:'',
      icons:{media:'spell.icons',columns:20,count:69},schools:[{id:'destruction',label:'Destruction'},{id:'restoration',label:'Restoration'}]};
    f.publish({spells,controls:{diagnostic:'',bindings:[{id:'recast',category:'magic',keys:['KeyQ'],fixed:false},{id:'abort-spell',category:'magic',keys:['KeyE'],fixed:false}]}});
    f.root.querySelector('[data-action="spells"]').click();
    const panel=f.root.querySelector('.dagger-spells-root');
    assert.equal(panel.hidden,false);
    assert.equal(f.root.querySelector('#dagger-menu-title').textContent,'Known spells');
    assert.match(panel.querySelector('.dagger-spellbook-keys').textContent,/Cast: Q · Abort: E/);
    // Tabs count each school and close the empty ones.
    assert.equal(panel.querySelector('[data-spell-school="restoration"]').textContent,'Restoration 1');
    assert.equal(panel.querySelector('[data-spell-school="destruction"]').disabled,true);
    // The only row is chosen, and choosing it again asks for its description.
    assert.equal(panel.querySelector('[data-action="spell-select"]').getAttribute('aria-pressed'),'true');
    panel.querySelector('[data-action="spell-select"][data-spell="spell.023"]').click();
    assert.deepEqual(f.actions.at(-1),{action:'spell-info',key:'spell.023'});
    panel.querySelector('[data-action="spell-ready"]').click();
    assert.deepEqual(f.actions.at(-1),{action:'spell-ready',key:'spell.023'});
    f.publish({spells:{...spells,ready:'spell.023',result:'Ready'}});
    assert.match(panel.textContent,/Ready/);assert.match(panel.textContent,/12 magicka/);
    panel.querySelector('[data-action="spell-unready"]').click();
    assert.deepEqual(f.actions.at(-1),{action:'spell-unready'});
    panel.querySelector('[data-action="spell-cast"]').click();
    assert.deepEqual(f.actions.slice(-2),[{action:'menu',open:false},{action:'spell-cast'}]);
    // Casting a spell that is not the readied one readies it first.
    f.publish({spells:{...spells,ready:null}});
    panel.querySelector('[data-action="spell-cast"]').click();
    assert.deepEqual(f.actions.slice(-3),[{action:'spell-ready',key:'spell.023'},{action:'menu',open:false},{action:'spell-cast'}]);
    // Double-clicking a row readies it.
    panel.querySelector('[data-action="spell-select"]').dispatchEvent(new window.MouseEvent('dblclick',{bubbles:true}));
    assert.deepEqual(f.actions.at(-1),{action:'spell-ready',key:'spell.023'});
    // The school tab filters the rows.
    panel.querySelector('[data-spell-school="restoration"]').click();
    assert.equal(panel.querySelectorAll('[data-action="spell-select"]').length,1);
    panel.querySelector('[data-spell-school="all"]').click();
    f.publish({spells:{...spells,available:[],ready:null,result:'UnknownSpell'}});
    assert.equal(panel.querySelector('[data-spell]'),null);assert.match(panel.textContent,/No available known spells/);
    f.publish({spells:{available:[{key:'bad',name:'Bad',cost:NaN}],ready:'bad',result:''}});
    assert.equal(panel.querySelector('[data-spell]'),null);
  } finally {f.dispose();}
});

test('identify formats authoritative choices and sends a semantic batch selection without optimistic item changes', () => {
  const f=fixture();
  try {
    f.publish({identify:{revision:'cast:9',cost:5,options:[{id:'409',label:'Unidentified sword'},{id:'all',label:'All unidentified items'}]}});
    const panel=f.root.querySelector('.dagger-identify');
    assert.equal(panel.hidden,false);
    assert.match(panel.querySelector('h2').textContent,/5 magicka/);
    [...panel.querySelectorAll('button')].find(button=>button.textContent==='All unidentified items').click();
    assert.deepEqual(f.actions.at(-1),{action:'identify-select',revision:'cast:9',key:'all'});
    assert.equal(panel.querySelectorAll('button').length,3);
    [...panel.querySelectorAll('button')].find(button=>button.textContent==='Cancel').click();
    assert.deepEqual(f.actions.at(-1),{action:'identify-cancel',revision:'cast:9'});
    f.publish({identify:null});assert.equal(panel.hidden,true);assert.equal(panel.children.length,0);
  } finally {f.dispose();}
});


test('committed character summary stays at the entry screen and sends launch restart and abandon actions', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'title', character: {
      name: 'New adventurer', attributes: [], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [], grantedSkills: [], creationAvailable: true,
      creation: { editing: false, current: { name: 'New adventurer', race: 'breton', gender: 'male', faceIndex: 0, reflexes: 2, career: 'class00' },
        races: [], careers: [], faces: [], reflexes: [], summary: ['New adventurer — Mage.', '100 gold plus biography grants.', 'Spell: Shock'] },
    } });
    const summary = f.root.querySelector('[data-testid="new-game-summary"]');
    assert.ok(summary.closest('.dagger-entry'));
    assert.match(summary.textContent, /Spell: Shock/);
    f.root.querySelector('[data-testid="new-game-launch"]').click(); assert.deepEqual(f.actions.at(-1), { action: 'begin' });
    f.root.querySelector('[data-testid="character-begin"]').click(); assert.deepEqual(f.actions.at(-1), { action: 'character-begin' });
    f.root.querySelector('[data-testid="new-game-abandon"]').click(); assert.deepEqual(f.actions.at(-1), { action: 'character-cancel' });
  } finally { f.dispose(); }
});

test('the spell seller and spellbook redraw their tiles when only the art choice changes', () => {
  const f=fixture();
  try {
    art.adopt({revision:'tiles',images:[{id:'spell.selectors',image:'data:image/png;base64,AA=='},{id:'refreshed.spell.target.0',image:'data:image/webp;base64,AA==',smooth:true}]});
    const tile=(x,y,width,image=null,aspect=null)=>({x,y,width,height:16,image,aspect});
    // Both art sets are delivered together, so choosing one changes only which image a tile names.
    const selectors=refreshed=>({media:'spell.selectors',width:40,height:80,
      targets:[0,1,2,3,4].map(index=>tile(0,index*16,24,refreshed && index===0 ? 'refreshed.spell.target.0' : null,refreshed && index===0 ? 2 : null)),elements:[0,1,2,3,4].map(index=>tile(24,index*16,16))});
    const publish=refreshed=>f.publish({spells:{available:[{key:'spell.023',name:'Heal',cost:15}],ready:'spell.023',result:'',selectors:selectors(refreshed),
      sale:{revision:'seller-1',provider:'Mage',offers:[{key:'spell.023',name:'Heal',castingCost:15,price:60,known:true}]},
      information:{key:'spell.023',name:'Heal',target:'Self',element:'Magic',rangeType:0,elementType:4,details:[]}},
      activation:{mode:'talk',message:'',applied:true,dialogue:{...offering(['spells','Buy spells']),revision:'seller-1',targetLabel:'Mage',greeting:'Welcome',tone:'normal',question:null,reply:null,topics:[],diagnostics:[]}}});
    const target=root=>root.querySelector('.dagger-spell-selectors .dagger-spell-tile-target').style.backgroundImage;
    publish(true);f.openService('spells');
    const sales=f.root.querySelector('.dagger-dialogue-spells');
    assert.match(target(sales),/image\/webp/);
    const aspect=root=>root.querySelector('.dagger-spell-selectors .dagger-spell-tile-target').style.getPropertyValue('--tile-aspect');
    assert.equal(aspect(sales),'2','A refreshed tile keeps its own shape, not the classic tile\'s.');
    publish(false);assert.match(target(sales),/image\/png/,'Choosing classic art redraws the seller\'s tile from the atlas.');
    assert.equal(aspect(sales),String(24/16),'A classic tile keeps the shape of its rect of the atlas.');
    publish(true);assert.match(target(sales),/image\/webp/,'Choosing refreshed art again redraws it refreshed.');
    f.root.querySelector('[data-action="spells"]').click();
    const book=f.root.querySelector('.dagger-spells-root');
    assert.match(target(book),/image\/webp/);
    publish(false);assert.match(target(book),/image\/png/,'The spellbook\'s tile follows the art choice too.');
    publish(true);assert.match(target(book),/image\/webp/);
  } finally {art.adopt({revision:'',images:[]});f.dispose();}
});

test('spell seller and spellbook use confirmed semantic changes and source settings', () => {
  const f=fixture();
  try {
    const spells={available:[{key:'spell.023',name:'Heal',cost:15},{key:'spell.001',name:'Unavailable spell',cost:0,canCast:false}],
      ready:'spell.023',result:'',sale:{revision:'seller-1',provider:'Mage',offers:[
        {key:'spell.002',name:'Cure',castingCost:12,price:48,known:false},
        {key:'spell.023',name:'Heal',castingCost:15,price:60,known:true}]},
      information:{key:'spell.023',name:'Heal',target:'Self',element:'Magic',rangeType:0,elementType:4,details:['restoration: magnitude 1–10.']}};
    f.publish({spells,activation:{mode:'talk',message:'',applied:true,dialogue:{...offering(['spells','Buy spells']),revision:'seller-1',targetLabel:'Mage',greeting:'Welcome',tone:'normal',question:null,reply:null,topics:[],diagnostics:[]}}});
    f.openService('spells');
    const sales=f.root.querySelector('.dagger-dialogue-spells');
    assert.equal(sales.querySelector('[data-action="spell-buy"][data-spell="spell.023"]').disabled,true);
    const buy=sales.querySelector('[data-action="spell-buy"][data-spell="spell.002"]');
    buy.click(); assert.match(f.root.querySelector('.dagger-confirm').textContent,/Buy this spell for 48 gold\?/);
    f.answer(false); assert.equal(f.actions.some(action=>action.action==='spell-buy'),false);
    buy.click(); f.answer(true); assert.deepEqual(f.actions.at(-1),{action:'spell-buy',key:'spell.002',revision:'seller-1',amount:48,confirm:true});
    sales.querySelector('[data-action="spell-info"]').click();assert.deepEqual(f.actions.at(-1),{action:'spell-info',key:'spell.002'});
    f.root.querySelector('[data-action="spells"]').click();
    const book=f.root.querySelector('.dagger-spells-root');
    // The readied spell is chosen first, with its description beside it.
    assert.match(book.textContent,/magnitude 1–10/);
    assert.match(book.textContent,/Target: Self; element: Magic/);
    assert.deepEqual([...book.querySelectorAll('.dagger-spell-selectors .dagger-spell-tile')].map(tile=>tile.className),
      ['dagger-spell-tile dagger-spell-tile-target','dagger-spell-tile dagger-spell-tile-element'],'The targeting and element tiles stand beside their names.');
    book.querySelector('[data-action="spell-delete"]').click();f.answer(true);assert.deepEqual(f.actions.at(-1),{action:'spell-delete',key:'spell.023',confirm:true});
    book.querySelector('[data-action="spell-delete"]').click();f.answer(false);
    assert.equal(f.actions.filter(action=>action.action==='spell-delete').length,1);
    book.querySelector('[data-action="spell-select"][data-spell="spell.001"]').click();
    assert.match(book.querySelector('.dagger-spellbook-row:nth-child(2)').textContent,/Unavailable spell.*Unavailable/);
    assert.equal(book.querySelector('[data-action="spell-ready"][data-spell="spell.001"]').disabled,true);
    assert.equal(book.querySelector('[data-action="spell-cast"]').disabled,true);
  } finally { f.dispose(); }
});


test('property offers stay in the inventory panel, and its storage is a Storage tab on the transfer layout', () => {
  const f = fixture();
  try {
    const row = (key, overrides) => ({ key, definition: key, label: key, quantity: '1', weight: 0, value: 1, details: '', icon: null,
      condition: null, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [], ...overrides });
    f.publish({ inventory: { gridCapacity: 80, revision: 'ui-revision', message: '', equipmentChange: null, slots: [],
        items: [row('stack:coins', { label: 'Gold', quantity: '4', stackable: true }), row('unique:3', { label: 'Sword', equippedSlots: ['right-hand'], gridSlot: null })] },
      property: { bankAvailable: true, offers: [{ key: 'ship/small', name: 'Small ship', price: '100000', salePrice: '85000',
        owned: false, canBuy: true, canSell: false, canEnter: false, enterable: false }], storage: { key: 'house/17/4/A.RMB/0/0/1', revision: '12',
          items: [row('stack:stored', { label: 'Gold piece', quantity: '2', stackable: true })],
          storeRefusals: [{ item: 'unique:3', reason: 'Unequip that item before storing it.' }] } } });
    f.root.querySelector('[data-action="inventory"]').click();
    [...f.root.querySelectorAll('.dagger-property-root button')].find(button => button.textContent === 'Buy').click();
    assert.match(f.root.querySelector('.dagger-confirm').textContent, /Buy Small ship for 100000 gold\?/);
    f.answer(true);
    assert.deepEqual(f.actions.at(-1), { action: 'property-buy', key: 'ship/small' });
    f.root.querySelector('[data-inventory-tab="storage"]').click();
    const storage = f.root.querySelector('.dagger-inventory-storage');
    assert.equal(storage.hidden, false);
    assert.equal(f.root.querySelector('.dagger-inventory-pack').hidden, true);
    const stored = storage.querySelector('[data-transfer-side="source"]');
    const pack = storage.querySelector('[data-transfer-side="pack"]');
    // A part of a carried stack is stored; the worn sword says why it is not offered.
    const amount = pack.querySelector('[data-transfer-item="stack:coins"] .dagger-stepper input');
    amount.value = '3';
    amount.dispatchEvent(new window.Event('change', { bubbles: true }));
    pack.querySelector('[data-transfer-key="stack:coins"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'property-put', key: 'house/17/4/A.RMB/0/0/1', item: 'stack:coins', revision: '12', amount: 3 });
    assert.equal(pack.querySelector('[data-transfer-key="unique:3"]').disabled, true);
    assert.match(pack.querySelector('[data-transfer-item="unique:3"]').textContent, /Unequip that item before storing it\./);
    stored.querySelector('[data-transfer-key="stack:stored"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'property-take', key: 'house/17/4/A.RMB/0/0/1', item: 'stack:stored', revision: '12', amount: 2 });
    f.publish({ property: { bankAvailable: false, offers: [], storage: null } });
    assert.equal(f.root.querySelector('.dagger-property-root').hidden, true);
    assert.equal(f.root.querySelector('[data-inventory-tab="storage"]'), null);
    assert.equal(f.root.querySelector('.dagger-inventory-pack').hidden, false);
  } finally { f.dispose(); }
});

test('live banking dialogue emits bank-open with its actual revision', () => {
  const f = fixture();
  try {
    const dialogue = { ...TALK, revision: 'bank-7', targetLabel: 'Bank teller', greeting: 'Welcome', tone: 'normal',
      topics: [], diagnostics: [], bankAvailable: true };
    f.publish({ activation: { dialogue } });
    f.root.querySelector('[data-bank-open]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'bank-open', revision: 'bank-7' });
    f.publish({ activation: { dialogue: { ...dialogue, bankAvailable: false } } });
    assert.equal(f.root.querySelector('[data-bank-open]'), null);
  } finally { f.dispose(); }
});

test('arrows step over the topics of a closed directory list to the next list', () => {
  const f = fixture();
  try {
    f.publish({ activation: { dialogue: { ...TALK, revision: 'd-1', targetLabel: 'Hrolf', greeting: 'Well met.', tone: 'normal', question: null, reply: null,
      diagnostics: [], topicGroups: [{ id: 'places', label: 'Where is…' }], topics: [
        { id: 'direction:building:1', label: 'Where is The Gem?', group: 'places', category: 'Gem stores' },
        { id: 'direction:building:2', label: 'Where is The Store?', group: 'places', category: 'General stores' }] } } });
    const [gems, general] = f.root.querySelectorAll('.dagger-dialogue-topic-category > summary');
    assert.equal(document.activeElement, gems);
    gems.dispatchEvent(new KeyboardEvent('keydown', { code: 'ArrowDown', bubbles: true, cancelable: true }));
    assert.equal(document.activeElement, general, 'The closed list\'s own topics are not stops.');
  } finally { f.dispose(); }
});

test('a conversation opens on its first topic, and keys hide the hover highlight until the pointer moves', () => {
  const f = fixture();
  try {
    f.publish({ activation: { dialogue: { ...TALK, revision: 'd-1', targetLabel: 'Hrolf', greeting: 'Well met.', tone: 'normal', question: null, reply: null,
      diagnostics: [], topics: [{ id: 'news', label: 'Any news?', group: 'talk' }], topicGroups: [{ id: 'talk', label: 'Ask about' }] } } });
    assert.equal(document.activeElement.dataset.topic, 'news', 'The tone choice would take the arrows.');
    const hud = f.root.querySelector('.dagger-hud') ?? f.root;
    document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { code: 'ArrowDown', bubbles: true, cancelable: true }));
    assert.equal(hud.classList.contains('keyed-navigation'), true);
    document.dispatchEvent(new window.MouseEvent('pointermove', { bubbles: true, movementX: 0, movementY: 0 }));
    assert.equal(hud.classList.contains('keyed-navigation'), true, 'A pointer event without movement is not the player moving the mouse.');
    const moved = new window.MouseEvent('pointermove', { bubbles: true });
    Object.defineProperty(moved, 'movementX', { value: 4 });
    document.dispatchEvent(moved);
    assert.equal(hud.classList.contains('keyed-navigation'), false);
  } finally { f.dispose(); }
});

test('the conversation groups its topics under the published headings, keeps a short log, and summoning pays only after the confirm', () => {
  const f = fixture();
  try {
    const groups = [{ id: 'talk', label: 'Ask about' }, { id: 'quests', label: 'Your business' }, { id: 'places', label: 'Where is…' }, { id: 'services', label: 'Services' }];
    const dialogue = (revision, question, reply) => ({ ...offering(['summoning', 'Summon a Daedra']), revision, targetLabel: 'Hrolf', greeting: 'Well met.', tone: 'normal', question, reply, diagnostics: [],
      bankAvailable: true, topicGroups: groups, topics: [
        { id: 'news', label: 'Any news?', group: 'talk' }, { id: 'directions', label: 'The Odd Blades', key: 'place.7', group: 'places', category: 'Weaponsmiths' },
        { id: 'directions', label: 'Where is Hrolf?', key: 'npc.3', group: 'places', category: 'People' },
        { id: 'donate', label: 'Donate gold', group: 'services' }] });
    const summoning = { revision: 'summon-1', provider: 'Hrolf', offerRevision: null, prince: null, message: null, diagnostics: [],
      quote: { key: 'azura', name: 'Azura', quest: 'Q0C00Y00', gold: 2000, eligible: true, reason: null } };
    const publish = (value) => f.publish({ activation: { dialogue: value }, spells: { available: [], ready: null, result: '', summoning } });
    publish(dialogue('d-1', null, null));
    f.openService('talk');
    const sections = [...f.root.querySelectorAll('.dagger-dialogue-topic-group')];
    assert.deepEqual(sections.map(section => section.querySelector('h3').textContent), ['Ask about', 'Where is…', 'Services'], 'Empty groups are left out.');
    // The directory's lists are closed, counted sections; an opened one stays open while the conversation lasts.
    const lists = [...sections[1].querySelectorAll('.dagger-dialogue-topic-category')];
    assert.deepEqual(lists.map(list => list.querySelector('summary').textContent), ['Weaponsmiths · 1', 'People · 1']);
    assert.equal(lists.some(list => list.open), false);
    assert.equal(lists[0].querySelector('[data-topic="directions"]').dataset.key, 'place.7');
    lists[0].open = true; lists[0].dispatchEvent(new window.Event('toggle'));
    assert.ok(sections[2].querySelector('[data-bank-open]'), 'The bank sits with the services.');
    // Donation takes its amount from the stepper.
    f.root.querySelector('.dagger-dialogue-donation input').value = '50';
    f.root.querySelector('.dagger-dialogue-donation input').dispatchEvent(new window.Event('change', { bubbles: true }));
    f.root.querySelector('[data-topic="donate"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'dialogue-topic', revision: 'd-1', topic: 'donate', amount: 50 });
    // Each exchange joins the log, newest last, and a repeated projection adds nothing.
    publish(dialogue('d-2', 'Any news?', 'They say the harbour flooded.'));
    publish(dialogue('d-2', 'Any news?', 'They say the harbour flooded.'));
    publish(dialogue('d-3', 'Where is The Odd Blades?', 'North of the temple.'));
    assert.equal(f.root.querySelector('[data-topic-category="Weaponsmiths"]').open, true);
    assert.equal(f.root.querySelector('[data-topic-category="People"]').open, false);
    const log = [...f.root.querySelectorAll('.dagger-dialogue-log li')];
    assert.deepEqual(log.map(entry => entry.querySelector('.dagger-dialogue-reply').textContent), ['They say the harbour flooded.', 'North of the temple.']);
    assert.equal(log[1].classList.contains('is-latest'), true);
    // Summoning pays only through the confirm, which names the loss on failure.
    f.openService('summoning');
    const pay = [...f.root.querySelectorAll('.dagger-dialogue-summoning button')].find(button => button.textContent === 'Pay and summon');
    const count = f.actions.length;
    pay.click();
    assert.match(f.root.querySelector('.dagger-confirm').textContent, /Pay 2000 gold to summon Azura\? The payment is lost if the summoning fails\./);
    f.answer(false);
    assert.equal(f.actions.length, count);
    pay.click();
    f.answer(true);
    assert.deepEqual(f.actions.at(-1), { action: 'daedra-summon', revision: 'summon-1', key: 'azura', amount: 2000, confirm: true });
    // A new conversation starts with an empty log.
    f.publish({ activation: { dialogue: null } });
    publish({ ...dialogue('d-9', null, null), targetLabel: 'Someone else' });
    assert.equal(f.root.querySelectorAll('.dagger-dialogue-log li').length, 0);
  } finally { f.dispose(); }
});

test('a person screen: the chooser lists the published services, each page draws only its own, and Back steps page, chooser, closed', () => {
  const f = fixture();
  try {
    const item = { key: 'stack:shop.arrows', definition: 'template-131', label: 'Arrows', quantity: '10', maximumQuantity: 10, unitPrice: '7',
      currentCondition: 10, maximumCondition: 10, identified: true, stolen: false, canBuy: true, canSell: false };
    const merchant = { revision: 'shop-1', provider: 'Smith', quality: 10, gold: '100', buyAvailable: true, sellAvailable: true,
      repairAvailable: false, identifyAvailable: false, result: '', largeTradeGold: 500, stock: [item], playerItems: [], repairs: [] };
    const training = { providerFaction: 1, membershipFaction: 1, member: true, rank: 0, price: 100, durationSeconds: 3600, durationHours: 1,
      cooldownReadySecond: 0, skills: [{ id: 'medical', label: 'Medical', permanentValue: 10, maximumValue: 50, trainable: true }] };
    const dialogue = { ...offering(['trade', 'Buy and sell'], ['training', 'Training']), revision: 'person-1', targetLabel: 'Hrolf',
      greeting: 'Well met.', tone: 'normal', question: null, reply: null, diagnostics: [],
      topics: [{ id: 'news', label: 'Any news?' }], merchant, training };
    f.publish({ activation: { message: '', applied: true, dialogue } });
    const window_ = f.root.querySelector('.dagger-dialogue');
    const shown = () => [...f.root.querySelectorAll('.dagger-dialogue-page')].filter(page => !page.hidden).map(page => page.dataset.page);
    const page = id => f.root.querySelector(`.dagger-dialogue-page[data-page="${id}"]`);
    const close = f.root.querySelector('.dagger-dialogue-close');
    const back = f.root.querySelector('.dagger-dialogue-back');

    // Contact opens on the chooser, which lists exactly the services published, in order and by their names.
    assert.equal(window_.open, true);
    assert.deepEqual(shown(), ['services']);
    const choices = [...f.root.querySelectorAll('.dagger-dialogue-service-list button')];
    assert.deepEqual(choices.map(choice => [choice.dataset.service, choice.textContent]), [['talk', 'Talk'], ['trade', 'Buy and sell'], ['training', 'Training']]);
    assert.equal(document.activeElement, choices[0], 'The chooser opens on its first service.');
    assert.equal(back.hidden, true);

    // Trade is the transfer layout on a page of its own, and opens on its content rather than a button that leaves.
    choices[1].click();
    assert.deepEqual(shown(), ['trade']);
    assert.equal(window_.dataset.page, 'trade');
    assert.equal(window_.dataset.skin, undefined, 'Trade is worked in the stone chrome.');
    assert.ok(page('trade').querySelector('.dagger-transfer [data-transfer-item="stack:shop.arrows"]'), 'Trade draws the shared transfer layout.');
    assert.ok(page('trade').contains(document.activeElement), 'The trade page opens on its content.');
    assert.notEqual(document.activeElement, close);
    assert.equal(back.hidden, false);
    const tabs = [...f.root.querySelectorAll('.dagger-dialogue-tabs [role="tab"]')];
    assert.deepEqual(tabs.map(tab => tab.getAttribute('aria-selected')), ['false', 'true', 'false']);

    // The shoulder buttons step between the services, wrapping; each page draws only its own service.
    f.pad('button-5');
    assert.deepEqual(shown(), ['training']);
    assert.equal(document.activeElement, page('training').querySelector('[data-training-skill="medical"]'));
    f.pad('button-5');
    assert.deepEqual(shown(), ['talk']);
    assert.equal(window_.dataset.skin, 'parchment', 'Talk is read on parchment.');
    assert.equal(document.activeElement, page('talk').querySelector('[data-topic="news"]'), 'Talk opens on its first topic, not the tone choice.');
    f.pad('button-4');
    assert.deepEqual(shown(), ['training']);

    // Back steps from a page to the chooser, on the service just left, and from the chooser ends the conversation.
    f.pad('button-1');
    assert.deepEqual(shown(), ['services']);
    assert.equal(document.activeElement.dataset.service, 'training');
    assert.equal(f.actions.length, 0, 'Stepping back to the chooser sends nothing.');
    f.pad('button-1');
    assert.deepEqual(f.actions.at(-1), { action: 'dialogue-close', revision: 'person-1' });

    // Escape does the same, and Back to services is the pointer's way out of a page.
    f.root.querySelector('.dagger-dialogue-service-list [data-service="talk"]').click();
    const escape = () => document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    escape();
    assert.deepEqual(shown(), ['services']);
    f.openService('trade');
    back.click();
    assert.deepEqual(shown(), ['services']);
    const sent = f.actions.length;
    escape();
    assert.equal(f.actions.length, sent + 1);
    assert.deepEqual(f.actions.at(-1), { action: 'dialogue-close', revision: 'person-1' });

    // A person who offers only talk opens straight on it, with no chooser to step back to: Back ends the conversation.
    f.publish({ activation: { dialogue: null } });
    assert.equal(window_.open, false);
    f.publish({ activation: { message: '', applied: true, dialogue: { ...TALK, revision: 'person-2', targetLabel: 'A townsperson',
      greeting: 'Hello.', tone: 'normal', question: null, reply: null, diagnostics: [], topics: [{ id: 'news', label: 'Any news?' }] } } });
    assert.deepEqual(shown(), ['talk']);
    assert.equal(f.root.querySelector('.dagger-dialogue-tabs').hidden, true);
    assert.equal(back.hidden, true);
    assert.equal(document.activeElement, page('talk').querySelector('[data-topic="news"]'));
    f.pad('button-5');
    assert.deepEqual(shown(), ['talk'], 'With one service the shoulder buttons have nothing to step to.');
    f.pad('button-1');
    assert.deepEqual(f.actions.at(-1), { action: 'dialogue-close', revision: 'person-2' });
  } finally { f.dispose(); }
});

test('refreshed icons are drawn smoothed and spell icons draw their own refreshed image; classic art keeps its square pixels', async () => {
  const f = fixture();
  try {
    const row = (key, label, icon) => ({ key, definition: 'template-131', label, icon, quantity: '1', maximumQuantity: 1, unitPrice: '7',
      currentCondition: 10, maximumCondition: 10, identified: true, stolen: false, canBuy: true, canSell: false });
    const merchant = { revision: 'merchant-1', provider: 'Guild officer', quality: 10, gold: '100', buyAvailable: true, sellAvailable: false,
      repairAvailable: false, identifyAvailable: false, result: '', largeTradeGold: 500, playerItems: [], repairs: [],
      stock: [row('stack:refreshed', 'Arrows', 'refreshed.inventory.icon.arrow'), row('stack:classic', 'Gold', 'inventory.icon.gold-piece')] };
    const png = 'data:image/png;base64,AA==', webp = 'data:image/webp;base64,AA==';
    f.publish({ uiArtRevision: 'r1', uiArt: { revision: 'r1', images: [
      { id: 'refreshed.inventory.icon.arrow', image: webp, smooth: true }, { id: 'inventory.icon.gold-piece', image: png },
      { id: 'spell.icons', image: png }, { id: 'refreshed.spell.icon.0', image: webp, smooth: true }] },
      activation: { dialogue: { ...offering(['trade', 'Buy']), revision: 'merchant-1', targetLabel: 'Guild officer', greeting: 'Welcome.',
        tone: 'normal', question: null, reply: null, topics: [], diagnostics: [], merchant } } });
    f.openService('trade');
    const icon = key => f.root.querySelector(`[data-transfer-side="source"] [data-transfer-item="${key}"] .dagger-transfer-icon img`);
    assert.equal(icon('stack:refreshed').style.imageRendering, 'auto', 'Refreshed art is drawn smoothed.');
    assert.equal(icon('stack:classic').style.imageRendering, '', 'Classic art keeps the square pixels its styles ask for.');

    const { spellIcon } = await import(pathToFileURL(join(output, 'spell-icon.js')).href);
    const atlas = { media: 'spell.icons', columns: 20, count: 69, images: ['refreshed.spell.icon.0', ...Array(68).fill(null)] };
    const own = spellIcon(atlas, 0);
    assert.ok(own.style.backgroundImage.includes(webp), 'A cell with a refreshed image draws that image.');
    assert.equal(own.style.imageRendering, 'auto');
    const cell = spellIcon(atlas, 1);
    assert.ok(cell.style.backgroundImage.includes(png), 'A cell without one draws its part of the classic atlas.');
    assert.equal(cell.style.imageRendering, '');
  } finally { f.dispose(); }
});

test('spell icons and tiles that all have refreshed images are ready without the classic atlas, which is never sent for them', async () => {
  const f = fixture();
  try {
    const webp = 'data:image/webp;base64,AA==', png = 'data:image/png;base64,AA==';
    const own = Array.from({ length: 69 }, (_, index) => `refreshed.spell.icon.${index}`);
    const tile = (index, kind) => ({ x: 0, y: index * 16, width: 16, height: 16, image: `refreshed.spell.${kind}.${index}` });
    const tiles = kind => Array.from({ length: 5 }, (_, index) => tile(index, kind));
    f.publish({ uiArtRevision: 'r1', uiArt: { revision: 'r1', images: [...own, ...tiles('target').map(cell => cell.image), ...tiles('element').map(cell => cell.image)]
      .map(id => ({ id, image: webp, smooth: true })) } });
    const { spellIconsReady, spellSelectorsReady } = await import(pathToFileURL(join(output, 'spell-icon.js')).href);
    assert.equal(spellIconsReady({ media: 'spell.icons', columns: 20, count: 69, images: own }), true);
    assert.equal(spellSelectorsReady({ media: 'spell.selectors', width: 40, height: 80, targets: tiles('target'), elements: tiles('element') }), true);
    // A cell without its own image still waits for the atlas, as classic art does.
    assert.equal(spellIconsReady({ media: 'spell.icons', columns: 20, count: 69, images: [...own.slice(1), null] }), false);
    assert.equal(spellIconsReady({ media: 'spell.icons', columns: 20, count: 69, images: null }), false);
    f.publish({ uiArtRevision: 'r1', uiArtDemandedRevision: 'r1.1', uiArtDemanded: { revision: 'r1.1', images: [{ id: 'spell.icons', image: png }] } });
    assert.equal(spellIconsReady({ media: 'spell.icons', columns: 20, count: 69, images: null }), true);
  } finally { f.dispose(); }
});

test('enchanted items shimmer in the pack and the shop, stealable stock glints, and both follow the art choice', async () => {
  const f = fixture();
  // The glints turn on timers, which would keep the test process alive once it ends.
  const { useGlints } = await import(pathToFileURL(join(output, 'glint.js')).href);
  try {
    const png = 'data:image/png;base64,AA==', webp = 'data:image/webp;base64,AA==';
    const glint = (media, frames, fps, slot) => ({ media, width: frames * 10, height: 10,
      frames: Array.from({ length: frames }, (_, index) => ({ x: index * 10, y: 0, width: 10, height: 10 })), framesPerSecond: fps, slot });
    const whole = { x: 0, y: 0, width: 1, height: 1 };
    const classic = { magic: glint('effect.glint.magic', 9, 1 / .15, whole), coins: glint('effect.glint.coins', 8, 1 / .08, whole) };
    const refreshed = { magic: glint('refreshed.effect.glint.magic', 9, 1 / .15, { x: .25, y: .25, width: .5, height: .5 }),
      coins: glint('refreshed.effect.glint.coins', 8, 1 / .08, whole) };
    const item = (key, enchanted) => ({ key, definition: 'template-113', label: key, quantity: '1', weight: 4, weightKilograms: 1, value: 10, details: '',
      icon: 'item.sword', condition: { current: 10, maximum: 10, percentage: 100, broken: false }, identified: true,
      gridSlot: key === 'unique:1' ? 0 : 1, equippedSlots: [], compatibleSlots: [], enchanted });
    const stock = (key, enchanted) => ({ key, definition: 'template-113', label: key, icon: 'item.sword', quantity: '1', maximumQuantity: 1, unitPrice: '7',
      currentCondition: 10, maximumCondition: 10, identified: true, stolen: false, canBuy: true, canSell: false, enchanted });
    const merchant = { revision: 'merchant-1', provider: 'Smith', quality: 10, gold: '100', buyAvailable: true, sellAvailable: false,
      repairAvailable: false, identifyAvailable: false, result: '', largeTradeGold: 500, playerItems: [], repairs: [], shopliftAvailable: true,
      stock: [stock('stack:plain', false), stock('unique:9', true)] };
    const publish = glints => f.publish({ uiArtRevision: 'g1', uiArt: { revision: 'g1', images: [{ id: 'item.sword', image: png },
        { id: 'effect.glint.magic', image: png }, { id: 'effect.glint.coins', image: png },
        { id: 'refreshed.effect.glint.magic', image: webp, smooth: true }, { id: 'refreshed.effect.glint.coins', image: webp, smooth: true }] },
      inventory: { gridCapacity: 80, revision: '1', message: '', equipmentChange: null, slots: [], items: [item('unique:1', true), item('unique:2', false)], glints },
      activation: { dialogue: { ...offering(['trade', 'Buy']), revision: 'merchant-1', targetLabel: 'Smith', greeting: 'Welcome.',
        tone: 'normal', question: null, reply: null, topics: [], diagnostics: [], merchant } } });
    publish(classic);
    const cell = key => f.root.querySelector(`.dagger-inventory-grid [data-inventory-item="${key}"]`);
    assert.ok(cell('unique:1').querySelector('.dagger-glint-magic'), 'An enchanted item in the pack shimmers.');
    assert.equal(cell('unique:2').querySelector('.dagger-glint'), null, 'A plain item does not.');
    f.openService('trade');
    const picture = key => f.root.querySelector(`[data-transfer-side="source"] [data-transfer-item="${key}"] .dagger-transfer-icon`);
    assert.ok(picture('stack:plain').querySelector('.dagger-glint-coins'), 'Stock the player may steal glints with coins behind it.');
    assert.equal(picture('stack:plain').firstElementChild.className, 'dagger-glint dagger-glint-coins', 'The coins lie behind the icon.');
    assert.ok(picture('unique:9').querySelector('.dagger-glint-magic'), 'Enchanted stock shimmers too.');
    const root = window.document.documentElement.style;
    assert.match(root.getPropertyValue('--glint-magic-image'), /image\/png/);
    assert.equal(root.getPropertyValue('--glint-magic-size'), '900% 100%');
    assert.equal(root.getPropertyValue('--glint-magic-rendering'), 'pixelated');
    assert.equal(root.getPropertyValue('--glint-magic-width'), '100%');
    publish(refreshed);
    assert.match(root.getPropertyValue('--glint-magic-image'), /image\/webp/, 'Choosing refreshed art draws the refreshed glint.');
    assert.equal(root.getPropertyValue('--glint-magic-rendering'), 'auto');
    // The slot holds the classic frame: a refreshed frame twice its size spills half a slot past each edge.
    assert.equal(root.getPropertyValue('--glint-magic-width'), '200%');
    assert.equal(root.getPropertyValue('--glint-magic-left'), '-50%');
    merchant.shopliftAvailable = false; merchant.revision = 'merchant-2';
    publish(refreshed);
    assert.equal(picture('stack:plain').querySelector('.dagger-glint-coins'), null, 'Stock that cannot be stolen does not glint.');
  } finally { f.dispose(); useGlints(null); }
});

test('a quest item the shop may not take shows why on its row and offers no Sell', () => {
  const f = fixture();
  try {
    const kept = { key: 'unique:21', definition: 'template-116', label: 'Sealed letter', quantity: 1, maximumQuantity: 1, unitPrice: 5,
      currentCondition: 1, maximumCondition: 1, identified: true, stolen: false, canBuy: false, canSell: false, refusal: 'You cannot remove this item.' };
    const sold = { ...kept, key: 'unique:22', label: 'Dagger', canSell: true, refusal: null };
    const merchant = { revision: 'merchant-1', provider: 'Shopkeeper', quality: 10, gold: '100', buyAvailable: false,
      sellAvailable: true, repairAvailable: false, identifyAvailable: false, result: '', largeTradeGold: 500, stock: [], playerItems: [kept, sold], repairs: [] };
    f.publish({ activation: { dialogue: { ...offering(['trade', 'Sell']), revision: 'merchant-1', targetLabel: 'Shopkeeper', greeting: 'Welcome.',
      tone: 'normal', question: null, reply: null, topics: [], diagnostics: [], merchant } } });
    f.openService('trade');

    const pack = f.root.querySelector('.dagger-dialogue-merchant [data-transfer-side="pack"]');
    const keptRow = pack.querySelector('[data-transfer-item="unique:21"]');
    assert.equal(keptRow.querySelector('.dagger-transfer-refusal').textContent, 'You cannot remove this item.');
    assert.equal(keptRow.querySelector('[data-transfer-command="merchant-sell"]'), null);
    const soldRow = pack.querySelector('[data-transfer-item="unique:22"]');
    assert.equal(soldRow.querySelector('.dagger-transfer-refusal'), null);
    assert.notEqual(soldRow.querySelector('[data-transfer-command="merchant-sell"]'), null);
  } finally { f.dispose(); }
});

test('the shop is the transfer layout: line totals, confirms for large trades and theft, and service-only rows', () => {
  const f = fixture();
  try {
    const stack = { key: 'stack:shop.arrows', definition: 'template-131', label: 'Arrows', icon: 'item.arrows', quantity: '100', maximumQuantity: 100, unitPrice: '7',
      currentCondition: 10, maximumCondition: 10, identified: true, stolen: false, canBuy: true, canSell: false };
    const player = { key: 'unique:17', definition: 'template-113', label: 'Worn sword', quantity: 1, maximumQuantity: 1, unitPrice: 20,
      currentCondition: 3, maximumCondition: 10, identified: false, stolen: false, canBuy: false, canSell: false };
    const dialogue = (merchant) => ({ ...offering(['trade', 'Buy']), revision: 'merchant-1', targetLabel: 'Guild officer', greeting: 'Welcome.', tone: 'normal',
      question: null, reply: null, topics: [], diagnostics: [], merchant });
    const baseMerchant = { revision: 'merchant-1', provider: 'Guild officer', quality: 10, gold: '100', buyAvailable: true,
      sellAvailable: false, repairAvailable: false, identifyAvailable: false, result: '', largeTradeGold: 500, stock: [stack], playerItems: [], repairs: [] };
    const png = 'data:image/png;base64,AA==';
    f.publish({ uiArtRevision: 'r1', uiArt: { revision: 'r1', images: [{ id: 'item.arrows', image: png }] }, activation: { dialogue: dialogue(baseMerchant) } });
    f.openService('trade');

    const shop = f.root.querySelector('.dagger-dialogue-merchant');
    const stockRow = shop.querySelector('[data-transfer-side="source"] [data-transfer-item="stack:shop.arrows"]');
    assert.match(stockRow.textContent, /7 gold each/);
    assert.equal(stockRow.querySelector('.dagger-transfer-icon img').src, png, 'A shop row draws the icon its item draws in the pack.');
    const quantity = stockRow.querySelector('.dagger-stepper input');
    assert.equal(quantity.max, '100', 'The bound is the projected maximum.');
    assert.equal(stockRow.querySelector('.dagger-transfer-total').textContent, '7 gold');
    // More than one asks the ruleset for the whole line's price: the trade formula rounds the line once, so the
    // unit price times the amount is not what it costs. The total waits for that quote.
    const choose = amount => { quantity.value = String(amount); quantity.dispatchEvent(new window.Event('change', { bubbles: true })); };
    const quoted = (amount, total) => f.publish({ activation: { dialogue: dialogue({ ...baseMerchant,
      quote: { item: 'stack:shop.arrows', side: 'buy', amount, total, confirm: total >= 500 } }) } });
    choose(3);
    assert.deepEqual(f.actions.at(-1), { action: 'merchant-quote', revision: 'merchant-1', item: 'stack:shop.arrows', key: 'buy', amount: 3 });
    assert.equal(stockRow.querySelector('.dagger-transfer-total').textContent, '… gold');
    quoted(3, 20);
    assert.equal(stockRow.querySelector('.dagger-transfer-total').textContent, '20 gold', 'The line total is the ruleset quote.');
    assert.equal(stockRow.querySelector('.dagger-stepper input').value, '3', 'The chosen amount survives the quote arriving.');
    // A small purchase goes straight through.
    stockRow.querySelector('[data-transfer-command="merchant-buy"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'merchant-buy', revision: 'merchant-1', item: 'stack:shop.arrows', amount: 3 });
    // 72 × 7 is 504 by the unit price, but the line quotes 499: no confirmation, as the ruleset says.
    choose(72); quoted(72, 499);
    stockRow.querySelector('[data-transfer-command="merchant-buy"]').click();
    assert.equal(f.root.querySelector('.dagger-confirm')?.open ?? false, false);
    assert.deepEqual(f.actions.at(-1), { action: 'merchant-buy', revision: 'merchant-1', item: 'stack:shop.arrows', amount: 72 });
    // 71 × 7 is 497, but the line quotes 500: at the large-trade amount it asks first, naming the real total.
    choose(71);
    const count = f.actions.length;
    stockRow.querySelector('[data-transfer-command="merchant-buy"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'merchant-quote', revision: 'merchant-1', item: 'stack:shop.arrows', key: 'buy', amount: 71 },
      'A trade chosen before its quote waits for it.');
    quoted(71, 500);
    assert.match(f.root.querySelector('.dagger-confirm').textContent, /Buy 71 × Arrows for 500 gold\?/);
    f.answer(false);
    assert.equal(f.actions.filter(action => action.action === 'merchant-buy').length, 2, 'No buys nothing.');
    stockRow.querySelector('[data-transfer-command="merchant-buy"]').click();
    f.answer(true);
    assert.deepEqual(f.actions.at(-1), { action: 'merchant-buy', revision: 'merchant-1', item: 'stack:shop.arrows', amount: 71, confirm: true });
    assert.ok(f.actions.length > count);
    // Stealing is set apart and always asks.
    const steal = stockRow.querySelector('[data-transfer-command="merchant-shoplift"]');
    assert.equal(steal.classList.contains('is-danger'), true);
    choose(1);
    steal.click();
    assert.match(f.root.querySelector('.dagger-confirm').textContent, /Steal Arrows\? If you are caught, it is a crime\./);
    f.answer(true);
    assert.deepEqual(f.actions.at(-1), { action: 'merchant-shoplift', revision: 'merchant-1', item: 'stack:shop.arrows', amount: 1 });

    const serviceOnly = { ...baseMerchant, buyAvailable: false, repairAvailable: true, stock: [], playerItems: [{ ...player, canRepair: true, canIdentify: false, repairCost: '45', identifyCost: null }],
      repairs: [{ requestId: 'repair-1', durableItemId: '9', definition: 'iron-dagger', dueMinute: 900, ready: true, label: 'Iron Dagger', status: 'Ready' }] };
    f.publish({ activation: { dialogue: dialogue(serviceOnly) } });
    const repairRow = shop.querySelector('[data-transfer-side="pack"] [data-transfer-item="unique:17"]');
    assert.match(repairRow.textContent, /condition 3\/10/);
    assert.equal(repairRow.querySelector('.dagger-stepper'), null, 'A single item has no quantity.');
    const repair = repairRow.querySelector('[data-transfer-command="merchant-repair"]');
    assert.equal(repair.textContent, 'Repair · 45 gold');
    repair.click();
    assert.deepEqual(f.actions.at(-1), { action: 'merchant-repair', revision: 'merchant-1', item: 'unique:17' });
    assert.match(shop.querySelector('.dagger-shop-repairs').textContent, /Iron Dagger · Ready/);
    shop.querySelector('[data-repair="repair-1"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'merchant-collect-repair', revision: 'merchant-1', key: 'repair-1' });

    const identifyOnly = { ...serviceOnly, repairAvailable: false, identifyAvailable: true, repairs: [], playerItems: [{ ...player, canRepair: false, canIdentify: true, identifyCost: '0' }] };
    f.publish({ activation: { dialogue: dialogue(identifyOnly) } });
    const identify = shop.querySelector('[data-transfer-command="merchant-identify"]');
    assert.equal(identify.textContent, 'Identify · 0 gold');
    identify.click();
    assert.deepEqual(f.actions.at(-1), { action: 'merchant-identify', revision: 'merchant-1', item: 'unique:17' });
  } finally { f.dispose(); }
});

test('merchant and magic service price tooltips display authoritative breakdown lines for buy, sell, stack quotes, repair, identify, spells and enchanting', () => {
  const f = fixture();
  try {
    const buyLines = ['Base value: 100 gold', 'Shop markup (average shop): +100 gold', '+15% grain shortage in Glenpoint (severity 1): +30 gold', 'Total: 230 gold'];
    const stackLines = ['Base value (3 × 100 gold): 300 gold', 'Shop markup (average shop): +300 gold', '+15% grain shortage in Glenpoint (severity 1): +90 gold', 'Total: 690 gold'];
    const sellLines = ['Base value: 100 gold', 'Merchant offer & mercantile: −60 gold', 'Court Factor — Wayrest (member): +8 gold', 'Total: 48 gold'];
    const repairLines = ['Base repair fee: 40 gold', '+12% regional market in Glenpoint: +5 gold', 'Total: 45 gold'];
    const identifyLines = ['Base identification fee: 20 gold', '+25% witch hunt in Glenpoint (severity 1): +5 gold', 'Total: 25 gold'];
    const spellLines = ['Base spell price: 40 gold', '+25% witch hunt in Glenpoint (severity 1): +10 gold', 'Total: 50 gold'];
    const makerLines = ['Base spell construction: 240 gold', '+25% witch hunt in Glenpoint (severity 1): +60 gold', 'Total: 300 gold'];
    const enchantLines = ['Base enchanting cost: 800 gold', '+25% witch hunt in Glenpoint (severity 1): +200 gold', 'Total: 1,000 gold'];

    const stock = {
      key: 'stack:shop.sword', definition: 'template-113', label: 'Longsword', quantity: '5', maximumQuantity: 5, unitPrice: '230',
      priceBreakdown: buyLines, currentCondition: 100, maximumCondition: 100, identified: true, stolen: false, canBuy: true, canSell: false,
    };
    const packItem = {
      key: 'unique:21', definition: 'template-113', label: 'Worn Blade', quantity: 1, maximumQuantity: 1, unitPrice: '48',
      priceBreakdown: sellLines, currentCondition: 40, maximumCondition: 100, identified: false, stolen: false, canBuy: false, canSell: true,
      canRepair: true, repairCost: '45', repairPriceBreakdown: repairLines,
      canIdentify: true, identifyCost: '25', identifyPriceBreakdown: identifyLines,
    };
    const merchant = {
      revision: 'shop-tip-1', provider: 'Master Smith', quality: 10, gold: '500', buyAvailable: true, sellAvailable: true,
      repairAvailable: true, identifyAvailable: true, result: '', largeTradeGold: 500, stock: [stock], playerItems: [packItem], repairs: [],
    };
    const spells = {
      available: [], ready: null, result: '',
      sale: { revision: 'sale-1', provider: 'Mage', offers: [{ key: 'spell.002', name: 'Shock', castingCost: 10, price: 50, known: false, priceBreakdown: spellLines }] },
      maker: {
        revision: 'maker-1', provider: 'Mage',
        limits: { nameLength: 31, icons: 4, effects: 3, duration: 10, chance: 10, magnitude: 10, perLevels: 10 },
        targets: [{ value: 0, label: 'Caster' }], elements: [{ value: 4, label: 'Magic' }],
        effects: [{ key: 'e1', name: 'Heal', school: 'Restoration', type: 1, subType: 0, duration: false, chance: false, magnitude: true, targets: 1, elements: 16 }],
        draft: { name: 'Mend', element: 4, rangeType: 0, icon: 0, effects: [] },
        quote: { key: 'draft-1', gold: 300, spellPoints: 12, eligible: true, reason: null, priceBreakdown: makerLines },
      },
      itemMaker: {
        revision: 'enc-1', provider: 'Enchanter', eligible: true,
        items: [{ key: 'unique:21', name: 'Worn Blade', capacity: 500, quantity: 1 }],
        settings: [{ key: 'feather', name: 'Feather Weight', cost: 200, forced: [] }],
        draft: { item: 'unique:21', name: 'Light Blade', settings: ['feather'] },
        quote: { key: 'enc-q1', capacity: 500, power: 200, gold: 1000, eligible: true, reason: null, payloads: [{ key: 'feather', name: 'Feather Weight', cost: 200, forced: [] }], priceBreakdown: enchantLines },
      },
    };
    const dialogue = (m) => ({
      ...offering(['trade', 'Trade'], ['buy-spells', 'Buy spells'], ['spell-maker', 'Make spells'], ['item-maker', 'Enchant']),
      revision: 'dlg-tip-1', targetLabel: 'Master Smith', greeting: 'Welcome.', tone: 'normal', question: null, reply: null, topics: [], diagnostics: [], merchant: m,
    });

    f.publish({ activation: { dialogue: dialogue(merchant) }, spells });
    f.openService('trade');

    const shop = f.root.querySelector('.dagger-dialogue-merchant');
    const stockRow = shop.querySelector('[data-transfer-side="source"] [data-transfer-item="stack:shop.sword"]');
    const buyTotal = stockRow.querySelector('.dagger-transfer-total');
    const buyBtn = stockRow.querySelector('[data-transfer-command="merchant-buy"]');
    assert.equal(buyTotal.dataset.tooltip, buyLines.join('\n'));
    assert.equal(buyBtn.dataset.tooltip, buyLines.join('\n'));
    // Keyboard/controller focus on Buy displays the rendered parchment tooltip with all lines.
    buyBtn.dispatchEvent(new window.FocusEvent('focusin', { bubbles: true }));
    const tip = f.root.querySelector('.dagger-tooltip');
    assert.equal(tip.hidden, false);
    assert.equal(tip.textContent, buyLines.join('\n'));

    // Stepping quantity to 3 switches the tooltip to the stack quote's authoritative breakdown.
    const qtyInput = stockRow.querySelector('.dagger-stepper input');
    qtyInput.value = '3';
    qtyInput.dispatchEvent(new window.Event('change', { bubbles: true }));
    f.publish({
      activation: {
        mode: 'talk',
        dialogue: dialogue({ ...merchant, quote: { item: 'stack:shop.sword', side: 'buy', amount: 3, total: 690, confirm: true, priceBreakdown: stackLines } }),
      },
      spells,
    });
    assert.equal(buyTotal.dataset.tooltip, stackLines.join('\n'));
    assert.equal(buyBtn.dataset.tooltip, stackLines.join('\n'));

    // Player pack row: sell, repair, and identify each carry their own breakdown tooltip.
    const packRow = shop.querySelector('[data-transfer-side="pack"] [data-transfer-item="unique:21"]');
    assert.equal(packRow.querySelector('.dagger-transfer-total').dataset.tooltip, sellLines.join('\n'));
    assert.equal(packRow.querySelector('[data-transfer-command="merchant-sell"]').dataset.tooltip, sellLines.join('\n'));
    assert.equal(packRow.querySelector('[data-transfer-command="merchant-repair"]').dataset.tooltip, repairLines.join('\n'));
    assert.equal(packRow.querySelector('[data-transfer-command="merchant-identify"]').dataset.tooltip, identifyLines.join('\n'));

    // Magic services: spell sales, spell maker, and item maker each attach their breakdown tooltip.
    assert.equal(f.root.querySelector('[data-action="spell-buy"][data-spell="spell.002"]').dataset.tooltip, spellLines.join('\n'));
    assert.equal(f.root.querySelector('.dagger-dialogue-spellmaker [role="status"]').dataset.tooltip, makerLines.join('\n'));
    const spellMakerBuy = [...f.root.querySelectorAll('.dagger-dialogue-spellmaker button')].find(b => b.textContent === 'Buy constructed spell');
    assert.equal(spellMakerBuy.dataset.tooltip, makerLines.join('\n'));
    const itemMakerBuy = [...f.root.querySelectorAll('.dagger-dialogue-itemmaker button')].find(b => b.textContent === 'Enchant item');
    assert.equal(itemMakerBuy.dataset.tooltip, enchantLines.join('\n'));
  } finally { f.dispose(); }
});

test('create item presents authoritative paid choices and submits a selection or a cancel without optimistic inventory', () => {
  const f = fixture();
  try {
    f.publish({mode:'modal', createItem:{revision:'cast.42', options:[{id:'steel-102',label:'Steel Cuirass'},{id:'robes',label:'Robes'}]}});
    const panel=f.root.querySelector('.dagger-create-item');
    assert.equal(panel.hidden,false); assert.equal(panel.querySelectorAll('button').length,3);
    panel.querySelectorAll('button')[1].click();
    assert.deepEqual(f.actions.at(-1),{action:'create-item-select',revision:'cast.42',key:'robes'});
    assert.equal(panel.hidden,false);
    panel.querySelector('[data-escape]').click();
    assert.deepEqual(f.actions.at(-1),{action:'create-item-cancel',revision:'cast.42'});
    f.publish({createItem:null}); assert.equal(panel.hidden,true); assert.equal(panel.children.length,0);
  } finally { f.dispose(); }
});


test('spellmaker draws its fields from the published limits, picks an icon, keeps typing on repeated projection, previews and confirms one purchase', () => {
  const f=fixture();
  try {
    const settings={key:'free-action',type:26,subType:-1,durationBase:3,durationMod:7,durationPerLevel:2,
      chanceBase:1,chanceMod:1,chancePerLevel:1,magnitudeBaseLow:1,magnitudeBaseHigh:1,magnitudeLevelBase:1,magnitudeLevelHigh:1,magnitudePerLevel:1};
    const targets=['Self','Touch','Single target at range','Area around self','Area at range'].map((label,value)=>({value,label}));
    const elements=['Fire','Cold','Poison','Shock','Magic'].map((label,value)=>({value,label}));
    const limits={nameLength:31,icons:69,effects:3,duration:60,chance:100,magnitude:100,perLevels:20};
    // The tiles: one atlas, a refreshed image for the first targeting tile and the atlas for the rest.
    const tile=(x,y,width,image=null,aspect=null)=>({x,y,width,height:16,image,aspect});
    const selectors={media:'spell.selectors',width:40,height:80,
      targets:[0,1,2,3,4].map(index=>tile(0,index*16,24,index===0 ? 'refreshed.spell.target.0' : null)),elements:[0,1,2,3,4].map(index=>tile(24,index*16,16))};
    art.adopt({revision:'tiles',images:[{id:'spell.selectors',image:'data:image/png;base64,AA=='},{id:'refreshed.spell.target.0',image:'data:image/webp;base64,AA==',smooth:true}]});
    const maker={revision:'maker-1',provider:'Mage',targets,elements,selectors,limits,effects:[{key:'free-action',name:'Free action',type:26,subType:-1,school:'restoration',duration:true,chance:false,magnitude:false,targets:31,elements:16}],
      draft:{name:'Freedom',element:4,rangeType:0,icon:68,effects:[settings]},quote:{key:'draft-2',gold:300,spellPoints:15,eligible:true,reason:null}};
    const publish=()=>f.publish({spells:{available:[],ready:null,result:'',maker},activation:{mode:'talk',message:'',applied:true,
      dialogue:{...offering(['spell-maker','Make spells']),revision:'maker-1',targetLabel:'Mage',greeting:'Welcome',tone:'normal',question:null,reply:null,topics:[],diagnostics:[]}}});
    publish();f.openService('spell-maker');const root=f.root.querySelector('.dagger-dialogue-spellmaker');
    assert.match(root.textContent,/300 gold · 15 magicka/);
    const buy=[...root.querySelectorAll('button')].find(b=>b.textContent==='Buy constructed spell');
    buy.click();f.answer(false);assert.equal(f.actions.some(a=>a.action==='spellmaker-buy'),false);
    buy.click();f.answer(true);assert.deepEqual(f.actions.at(-1),{action:'spellmaker-buy',revision:'maker-1',key:'draft-2',amount:300,confirm:true});
    const form=root.querySelector('form');const name=form.querySelector('[name="name"]');
    assert.equal(name.maxLength,31);
    name.value='New name';name.dispatchEvent(new window.Event('input',{bubbles:true}));assert.equal(buy.disabled,true);
    publish();assert.equal(root.querySelector('[name="name"]'),name);assert.equal(name.value,'New name');
    // The published limits shape the form: three effect slots, 69 icons, and only the settings this effect has, each bounded.
    assert.equal(root.querySelectorAll('.dagger-maker-effect').length,3);
    assert.equal(root.querySelectorAll('[data-spell-icon]').length,69);
    assert.equal(root.querySelector('[data-spell-icon="68"]').getAttribute('aria-checked'),'true');
    const durationBase=root.querySelector('[aria-label="Effect 1: Duration base"]');
    assert.equal(durationBase.max,'60');assert.equal(durationBase.value,'3');
    assert.equal(root.querySelector('[aria-label="Effect 1: Duration per levels"]').max,'20');
    assert.equal(root.querySelector('[aria-label="Effect 1: Chance base"]'),null);
    root.querySelector('[data-spell-icon="4"]').click();
    assert.equal(root.querySelector('[data-spell-icon="4"]').getAttribute('aria-checked'),'true');
    // The target and element are picked by their tiles, each named beside it; the draft's choices start checked.
    const choice=(group,value)=>root.querySelector(`[aria-label="${group}"] [data-choice="${value}"]`);
    assert.equal(choice('Element',0).textContent,'Fire');
    assert.equal(choice('Element',4).getAttribute('aria-checked'),'true');
    assert.equal(choice('Target',0).getAttribute('aria-checked'),'true');
    // A tile with refreshed art draws it smoothed; the others are cut from the classic atlas at their rect.
    const refreshedTile=choice('Target',0).querySelector('.dagger-spell-tile');
    assert.match(refreshedTile.style.backgroundImage,/image\/webp/);
    assert.equal(refreshedTile.style.imageRendering,'auto');
    const atlasTile=choice('Element',2).querySelector('.dagger-spell-tile');
    assert.match(atlasTile.style.backgroundImage,/image\/png/);
    assert.equal(atlasTile.style.backgroundSize,'250% 500%');
    assert.equal(atlasTile.style.backgroundPosition,'100% 50%');
    choice('Target',2).click();
    assert.equal(choice('Target',2).getAttribute('aria-checked'),'true');
    assert.equal(choice('Target',0).getAttribute('aria-checked'),'false');
    form.dispatchEvent(new window.Event('submit',{bubbles:true,cancelable:true}));
    const action=f.actions.at(-1);assert.equal(action.action,'spellmaker-draft');assert.equal(action.revision,'maker-1');
    assert.deepEqual(JSON.parse(action.text),{name:'New name',element:4,rangeType:2,icon:4,effects:[settings]});
    assert.ok([...root.querySelectorAll('option')].some(option=>option.textContent==='restoration: Free action'));
    f.publish({spells:{available:[],ready:null,result:'',maker:null}});assert.equal(root.childElementCount,0);
  } finally {art.adopt({revision:'',images:[]});f.dispose();}
});

test('quest escort portraits use published art and remove only ended quest overlays', () => {
  const f = fixture();
  try {
    const face = { instance: 'first', symbol: 'contact', name: 'Existing Giver', mediaId: 'character.head.male.00.0' };
    const art = { revision: 'escort-art', images: [{ id: face.mediaId, image: 'data:image/png;base64,cG9ydHJhaXQ=' }] };
    f.publish({ uiArt: art, quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null, escortFaces: [face, { ...face, instance: 'second' }] } });
    let portraits = f.root.querySelectorAll('.dagger-escort-faces img');
    assert.equal(portraits.length, 2);
    assert.equal(portraits[0].alt, face.name);
    assert.equal(portraits[0].src, art.images[0].image);
    f.publish({ uiArt: art, quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null, escortFaces: [{ ...face, instance: 'second' }] } });
    portraits = f.root.querySelectorAll('.dagger-escort-faces img');
    assert.equal(portraits.length, 1);
    assert.equal(portraits[0].dataset.questInstance, 'second');
    f.publish({ uiArt: art, quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null, escortFaces: [] } });
    assert.equal(f.root.querySelector('.dagger-escort-faces'), null);

    // Contracted companion portraits project live health share bar and stance badge (#11105).
    const companion = { ...face, instance: 'party:1001', symbol: 'companion', name: 'Alden the Guard', healthShare: 0.65, stance: 'follow' };
    f.publish({ uiArt: art, quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null, escortFaces: [companion] } });
    const card = f.root.querySelector('.dagger-escort-face');
    assert.ok(card);
    assert.equal(card.querySelector('.dagger-escort-health').getAttribute('aria-valuenow'), '65');
    assert.equal(card.querySelector('.dagger-escort-health-fill').style.width, '65%');
    assert.equal(card.querySelector('.dagger-escort-stance').textContent, 'Follow');
    f.publish({ uiArt: art, quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null, escortFaces: [{ ...companion, healthShare: 1, stance: 'wait' }] } });
    assert.equal(f.root.querySelector('.dagger-escort-health').getAttribute('aria-valuenow'), '100');
    assert.equal(f.root.querySelector('.dagger-escort-stance').textContent, 'Wait');
  } finally { f.dispose(); }
});

test('companion portrait renders placeholder and warns when missing, then swaps to face when uiArtDemanded arrives (#11218)', () => {
  const f = fixture();
  const warnings = [];
  const originalWarn = console.warn;
  console.warn = (...args) => warnings.push(args.join(' '));
  try {
    const baseArt = { revision: 'hud-base-art', images: [{ id: 'character.head.male.00.0', image: 'data:image/png;base64,bWFsZQ==' }] };
    const companion = {
      instance: 'party:companion',
      symbol: 'actor:85073632782733',
      name: 'Belladayne Greenfield',
      mediaId: 'refreshed.character.head.female.00.2',
      healthShare: 1,
      stance: 'follow',
    };

    // Snapshot 1: companion appears in escortFaces before demanded portrait arrives -> placeholder + warning, no broken img.
    f.publish({
      uiArtRevision: baseArt.revision,
      uiArt: baseArt,
      uiArtDemandedRevision: `${baseArt.revision}.1`,
      quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null, escortFaces: [companion] },
    });
    assert.equal(f.root.querySelector('.dagger-escort-faces img'), null, 'Missing portrait must not render a broken <img> with alt text.');
    const placeholder = f.root.querySelector('.dagger-escort-placeholder');
    assert.ok(placeholder, 'Missing portrait renders a placeholder face.');
    assert.equal(placeholder.dataset.artMissing, companion.mediaId);
    assert.equal(placeholder.getAttribute('aria-label'), companion.name);
    assert.ok(warnings.some(msg => msg.includes('escorts') && msg.includes(companion.mediaId)), 'Missing portrait must be reported once.');

    // Snapshot 2: demanded portrait arrives with IDENTICAL escortFaces and uiArtRevision; only uiArtDemandedRevision advances.
    const demanded = {
      revision: `${baseArt.revision}.1`,
      from: 0,
      images: [{ id: companion.mediaId, image: 'data:image/webp;base64,ZmVtYWxl', smooth: true }],
    };
    f.publish({
      uiArtRevision: baseArt.revision,
      uiArtDemandedRevision: demanded.revision,
      uiArtDemanded: demanded,
      quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null, escortFaces: [companion] },
    });
    assert.equal(f.root.querySelector('.dagger-escort-placeholder'), null, 'Placeholder must be replaced once demanded art arrives.');
    const img = f.root.querySelector('.dagger-escort-faces img');
    assert.ok(img, 'Companion portrait <img> must render once demanded art arrives.');
    assert.equal(img.src, demanded.images[0].image);
    assert.equal(img.alt, companion.name);
  } finally {
    console.warn = originalWarn;
    f.dispose();
  }
});

test('session replacement during loading waits until loading clears to send art-request so demanded companion faces adopt (#11218)', () => {
  const f = fixture();
  try {
    // Session 1 (title screen) adopts revision r1 and its initial demanded portraits.
    f.publish({
      mode: 'title',
      uiArtRevision: 'r1',
      uiArt: { revision: 'r1', images: [{ id: 'ui.stone.window.v2', image: 'data:image/png;base64,a2l0' }] },
      uiArtDemandedRevision: 'r1.1',
      uiArtDemanded: { revision: 'r1.1', from: 0, images: [{ id: 'refreshed.character.head.male.00.7', image: 'data:image/webp;base64,bWFsZQ==', smooth: true }] },
    });
    const actionsBeforeLoad = f.actions.length;

    // Session 2 replaces session 1 while the host loading screen is up (host drops inputs during loading).
    // The DOM must NOT spend its art-request cooldown while loading is open.
    f.publish({
      mode: 'playing',
      loading: { title: 'Starting a new game', label: 'Entering the world', step: 1, steps: 2, fraction: 0.5 },
      uiArtRevision: 'r2',
      uiArtDemandedRevision: 'r2.1',
    });
    assert.equal(f.actions.length, actionsBeforeLoad, 'Must not spend art-request while loading screen holds host input.');

    // Loading clears -> DOM immediately requests r2 so artRevision catches up to the new session.
    f.publish({
      mode: 'playing',
      loading: null,
      uiArtRevision: 'r2',
      uiArtDemandedRevision: 'r2.1',
    });
    assert.deepEqual(f.actions.at(-1), { action: 'art-request', revision: 'r2' }, 'Must request the new session art as soon as loading clears.');

    // Server replies with r2 + its initial demanded block, then later demands a female companion head on hire.
    f.publish({
      mode: 'playing',
      loading: null,
      uiArtRevision: 'r2',
      uiArt: { revision: 'r2', images: [{ id: 'ui.stone.window.v2', image: 'data:image/png;base64,a2l0' }] },
      uiArtDemandedRevision: 'r2.1',
      uiArtDemanded: { revision: 'r2.1', from: 0, images: [{ id: 'refreshed.character.head.male.00.7', image: 'data:image/webp;base64,bWFsZQ==', smooth: true }] },
    });
    f.publish({
      mode: 'playing',
      loading: null,
      uiArtRevision: 'r2',
      uiArtDemandedRevision: 'r2.2',
      uiArtDemanded: { revision: 'r2.2', from: 1, images: [{ id: 'refreshed.character.head.female.00.2', image: 'data:image/webp;base64,ZmVtYWxl', smooth: true }] },
      quests: {
        deliveries: [],
        journal: { active: [], finished: [] },
        pending: null,
        escortFaces: [{
          instance: 'party:companion',
          symbol: 'actor:85073632782733',
          name: 'Belladayne Greenfield',
          mediaId: 'refreshed.character.head.female.00.2',
          healthShare: 1,
          stance: 'follow',
        }],
      },
    });
    assert.equal(f.root.querySelector('.dagger-escort-placeholder'), null);
    const img = f.root.querySelector('.dagger-escort-faces img');
    assert.ok(img, 'Female companion portrait must adopt and render immediately after session replacement.');
    assert.equal(img.src, 'data:image/webp;base64,ZmVtYWxl');
  } finally {
    f.dispose();
  }
});


test('racial form projection closes and suppresses inventory until human form returns', () => {
  const f = fixture();
  try {
    const character = { name: 'Aubk-i', attributes: [], skills: [], resources: [], progression: { level: 1, experience: 0 }, equipment: [],
      identity: { race: 'breton', raceLabel: 'Breton', donorRaceId: 1, portrait: '', gender: 'female', faceIndex: 0, career: 'class00', careerLabel: 'Mage', media: [], selectedMedia: [],
        racialOverride: { name: 'Werewolf', beastForm: true, suppressInventory: true } } };
    f.root.querySelector('[data-action="inventory"]').click();
    character.identity.selectedMedia = [{layer:'background',mediaId:'beast.body'},{layer:'head',mediaId:'beast.head'}];
    const uiArt = {revision:'beast-art',images:[{id:'beast.body',image:'data:image/png;base64,Ym9keQ=='},{id:'beast.head',image:'data:image/png;base64,aGVhZA=='}]};
    f.publish({ character, uiArt });
    assert.deepEqual([...f.root.querySelectorAll('.dagger-character-art img')].map(img=>img.dataset.mediaId), ['beast.body','beast.head']);
    assert.equal(f.root.querySelector('[data-action="inventory"]').disabled, true);
    assert.match(f.root.querySelector('.dagger-character-overview').textContent, /Werewolf · Beast form/);
    assert.match(f.root.querySelector('.dagger-character-overview').textContent, /CareerMage/, 'The sheet names the career, not its id.');
    assert.equal(f.root.querySelector('.dagger-menu').classList.contains('has-inventory'), false);
    character.identity.racialOverride.beastForm = false;
    character.identity.racialOverride.suppressInventory = false;
    character.identity.selectedMedia = [];
    f.publish({ character });
    assert.equal(f.root.querySelectorAll('.dagger-character-art img').length,0);
    assert.equal(f.root.querySelector('[data-action="inventory"]').disabled, false);
    f.root.querySelector('[data-action="inventory"]').click();
    assert.equal(f.root.querySelector('.dagger-menu').classList.contains('has-inventory'), true);
  } finally { f.dispose(); }
});

test('character entry displays the authoritative refusal above its opaque screen', () => {
  const f = fixture();
  try {
    const refusal = 'Character choice was not accepted: Allocate all attribute bonus points before committing.';
    f.publish({ mode: 'title', lastOutcome: refusal });
    const entry = f.root.querySelector('.dagger-entry');
    assert.equal(entry.hidden, false);
    assert.equal(entry.querySelector('.dagger-entry-outcome').textContent, refusal);
    assert.equal(entry.querySelector('.dagger-entry-outcome').getAttribute('role'), 'status');
  } finally { f.dispose(); }
});

test('legal interaction shows charges and submits only authoritative arrest trial and prison choices', () => {
  const f = fixture();
  try {
    const legal = {revision:'charge:Arrest:1',phase:'arrest',title:'Halt! City watch',charges:['Theft'],message:'Surrender or resist.',
      choices:[{id:'yield',label:'Surrender'},{id:'resist',label:'Resist arrest'},{id:'escape',label:'Run for it'}]};
    f.publish({mode:'modal',legal});
    const panel=f.root.querySelector('.dagger-legal');
    assert.equal(panel.hidden,false); assert.equal(panel.getAttribute('aria-modal'),'true');
    assert.match(panel.textContent,/Theft/); assert.equal(panel.querySelectorAll('button').length,3);
    panel.querySelector('button').click();
    assert.deepEqual(f.actions.at(-1),{action:'legal-choice',revision:legal.revision,key:'yield'});
    assert.equal(panel.dataset.phase,'arrest');
    f.publish({mode:'modal',legal:{...legal,revision:'charge:Court:1',phase:'court',title:'Before the court',
      choices:[{id:'guilty',label:'Plead guilty'},{id:'etiquette',label:'Debate'},{id:'streetwise',label:'Lie'}]}});
    panel.querySelectorAll('button')[2].click();
    assert.deepEqual(f.actions.at(-1),{action:'legal-choice',revision:'charge:Court:1',key:'streetwise'});
    f.publish({mode:'modal',legal:{...legal,revision:'charge:Prison:1',phase:'prison',title:'In prison',choices:[{id:'continue',label:'Continue sentence'}]}});
    assert.equal(panel.dataset.phase,'prison'); panel.querySelector('button').click();
    assert.deepEqual(f.actions.at(-1),{action:'legal-choice',revision:'charge:Prison:1',key:'continue'});
    f.publish({legal:null}); assert.equal(panel.hidden,true); assert.equal(panel.children.length,0);
  } finally {f.dispose();}
});

test('potion maker selects an owned recipe or an ingredient experiment through the dialogue', () => {
  const f=fixture();
  try {
    const potionMaker={revision:'mix-1',provider:'Apothecary',eligible:true,minimumIngredients:1,maximumIngredients:8,
      ingredients:[{template:62,name:'Aloe',quantity:2},{template:31,name:'Petals',quantity:1}],
      recipes:[{key:1,name:'Test recipe',ingredients:[62,31],available:true}]};
    const publish=()=>f.publish({spells:{available:[],ready:null,result:'',potionMaker},activation:{mode:'talk',message:'',applied:true,
      dialogue:{...offering(['potion-maker','Make potions']),revision:'mix-1',targetLabel:'Apothecary',greeting:'Welcome',tone:'normal',question:null,reply:null,topics:[],diagnostics:[]}}});
    publish();f.openService('potion-maker');const root=f.root.querySelector('.dagger-dialogue-potionmaker');const recipe=root.querySelector('select');
    recipe.value='1';recipe.dispatchEvent(new window.Event('change'));
    const aloe=root.querySelector('[aria-label="Aloe"]');assert.equal(aloe.value,'1');publish();assert.equal(root.querySelector('[aria-label="Aloe"]'),aloe);
    root.querySelector('form').dispatchEvent(new window.Event('submit',{cancelable:true}));
    assert.deepEqual(f.actions.at(-1),{action:'potion-mix',revision:'mix-1',text:'[62,31]'});
    aloe.value='2';aloe.dispatchEvent(new window.Event('input'));assert.equal(recipe.value,'');
    root.querySelector('form').dispatchEvent(new window.Event('submit',{cancelable:true}));assert.equal(f.actions.at(-1).text,'[62,62,31]');
    // Each ingredient's stepper is bounded by what is carried and the ruleset's most per mix.
    assert.equal(aloe.max,'2');assert.match(root.querySelector('.dagger-potion-count').textContent,/of 8 ingredients/);
    f.publish({spells:{available:[],ready:null,result:'',potionMaker:{...potionMaker,eligible:false}}});assert.equal(root.querySelector('form'),null);
  } finally {f.dispose();}
});

test('item maker edits named settings, shows forced payloads, and confirms the quoted purchase', () => {
  const f=fixture();
  try {
    const setting={key:'enchantment.15.18',name:'Soul Bound: Ghost',cost:-300,forced:['Feather Weight','Item Deteriorates','Low Damage']};
    const itemMaker={revision:'enchant-1',provider:'Enchanter',eligible:true,items:[{key:'stack:rubies',name:'Ruby',capacity:1800,quantity:3}],settings:[setting],
      draft:{item:'stack:rubies',name:'Ghost ruby',settings:[setting.key]},quote:{key:'draft-1',capacity:1800,power:-300,gold:1000,eligible:true,reason:null,payloads:[setting,{key:'forced',name:'Feather Weight',cost:100,forced:[]}]}};
    const publish=()=>f.publish({spells:{available:[],ready:null,result:'',itemMaker},activation:{mode:'talk',message:'',applied:true,
      dialogue:{...offering(['item-maker','Make magic items']),revision:'enchant-1',targetLabel:'Enchanter',greeting:'Welcome',tone:'normal',question:null,reply:null,topics:[],diagnostics:[]}}});
    publish();f.openService('item-maker');const root=f.root.querySelector('.dagger-dialogue-itemmaker');assert.match(root.textContent,/-300\/1800 power · 1000 gold/);assert.match(root.textContent,/Feather Weight/);
    const buy=[...root.querySelectorAll('button')].find(b=>b.textContent==='Enchant item');buy.click();f.answer(false);assert.equal(f.actions.length,0);
    buy.click();f.answer(true);assert.deepEqual(f.actions.at(-1),{action:'itemmaker-buy',revision:'enchant-1',key:'draft-1',amount:1000,confirm:true});
    const name=root.querySelector('[name="enchanted-name"]');name.value='Changed';name.dispatchEvent(new window.Event('input',{bubbles:true}));assert.equal(buy.disabled,true);
    publish();assert.equal(root.querySelector('[name="enchanted-name"]'),name);
    root.querySelector('form').dispatchEvent(new window.Event('submit',{cancelable:true}));assert.deepEqual(JSON.parse(f.actions.at(-1).text),{item:'stack:rubies',name:'Changed',settings:[setting.key]});
  } finally {f.dispose();}
});

test('summoning offers retain semantic accept and refuse actions and close with the projection', async () => {
  const f=fixture();
  try {
    const { renderSummoning, isSummoningProjection }=await import(pathToFileURL(join(output,'main.js')));
    const view={revision:'dialogue.3',provider:'Witch',quote:null,offerRevision:'7',prince:'Clavicus Vile',message:'Bring the Masque.',diagnostics:['%qdt has no context.']};
    assert.equal(isSummoningProjection(view),true);
    f.publish({spells:{available:[],ready:null,result:'',summoning:view}});
    assert.equal(f.root.querySelector('.dagger-daedric-offer').open,true);
    assert.equal(f.modes.at(-1),'interface');
    assert.doesNotMatch(f.root.querySelector('.dagger-daedric-offer').textContent,/has no context/);
    assert.match(f.root.querySelector('.dagger-text-diagnostics').textContent,/%qdt has no context/);
    f.publish({spells:{available:[],ready:null,result:'',summoning:null}});
    assert.equal(f.root.querySelector('.dagger-daedric-offer').open,false);
    assert.equal(f.modes.at(-1),'gameplay');
    const root=document.createElement('div');const actions=[];
    renderSummoning(root,view,action=>actions.push(action));
    assert.match(root.textContent,/Bring the Masque/);
    root.querySelectorAll('button')[0].click();root.querySelectorAll('button')[1].click();
    assert.deepEqual(actions,[{action:'daedra-answer',revision:'7',confirm:true},{action:'daedra-answer',revision:'7',confirm:false}]);
    renderSummoning(root,{...view,offerRevision:null,quote:{key:'7:1:2:4',name:'Hircine',quest:'X0C00Y00',gold:200000,eligible:false,reason:'Today is not a Daedric summoning day.'}},action=>actions.push(action));
    assert.match(root.textContent,/not a Daedric summoning day/);assert.equal(root.querySelector('button').disabled,true);
    renderSummoning(root,null,()=>{});assert.equal(root.childElementCount,0);
  }finally{f.dispose();}
});

test('vampire character projection displays clan and published media while retaining inventory access', () => {
  const f = fixture();
  try {
    const character = { name:'Aubk-i',attributes:[],skills:[],resources:[],progression:{level:1,experience:0},equipment:[],
      identity:{race:'dark-elf',raceLabel:'Dark Elf',donorRaceId:4,portrait:'',gender:'female',faceIndex:0,career:'mage',media:[],
        selectedMedia:[{layer:'background',mediaId:'vampire.background'},{layer:'head.female.0',mediaId:'vampire.head'}],
        racialOverride:{name:'Vampire',vampireClan:'Lyrezi',beastForm:false,suppressInventory:false}}};
    f.publish({character,uiArt:{revision:'vampire',images:[{id:'vampire.background',image:'data:image/png;base64,Ym9keQ=='},{id:'vampire.head',image:'data:image/png;base64,aGVhZA=='}]}});
    assert.match(f.root.querySelector('.dagger-character-overview').textContent,/Vampire · Lyrezi/);
    assert.match(f.root.querySelector('.dagger-character-overview').textContent,/Dark Elf/);
    assert.doesNotMatch(f.root.querySelector('.dagger-character-overview').textContent,/dark-elf/);
    assert.equal(f.root.querySelector('[data-action="inventory"]').disabled,false);
    assert.deepEqual([...f.root.querySelectorAll('.dagger-character-art img')].map(img=>img.dataset.mediaId),['vampire.background','vampire.head']);
    character.identity.racialOverride=null;character.identity.selectedMedia=[];f.publish({character});
    assert.doesNotMatch(f.root.querySelector('.dagger-character-overview').textContent,/Vampire/);
  } finally { f.dispose(); }
});

test('quest offer preserves its identity in accept and decline actions', () => {
  const f = fixture();
  try {
    f.publish({ mode: 'modal', quests: { deliveries: [], journal: { active: [], finished: [] }, pending: null, escortFaces: [],
      offer: { instance: 'work:7', text: 'Retrieve the selected heirloom for this provider.', diagnostics: [] } } });
    const article = [...f.root.querySelectorAll('.dagger-quest-message')].find(x => x.textContent.includes('Retrieve the selected'));
    assert.ok(article);
    const buttons = [...article.querySelectorAll('button')];
    buttons.find(b => b.textContent === 'Accept').click();
    assert.deepEqual(f.actions.at(-1), { action: 'quest-offer-answer', questInstance: 'work:7', confirm: true });
    buttons.find(b => b.textContent === 'Decline').click();
    assert.deepEqual(f.actions.at(-1), { action: 'quest-offer-answer', questInstance: 'work:7', confirm: false });
  } finally { f.dispose(); }
});


test('guild topics keep their semantic action and confirmation key', () => {
  const f = fixture();
  try {
    for (const [id, key, label] of [['join', null, 'Join guild'], ['join', 'yes', 'Yes, join'], ['join', 'no', 'No'], ['teleport', null, 'Guild teleportation'], ['spymaster', null, 'Consult spymaster']]) {
      f.publish({ activation: { message: '', dialogue: {
        ...TALK, revision: 'guild-1', targetLabel: 'Guild provider', greeting: 'Welcome', tone: 'normal', question: '', reply: '', diagnostics: [],
        topics: [{ id, key, label }], questContacts: [] } } });
      f.root.querySelector('.dagger-dialogue-topics button').click();
      assert.equal(f.actions.at(-1).action, 'dialogue-topic');
      assert.equal(f.actions.at(-1).topic, id);
      assert.equal(f.actions.at(-1).key ?? null, key);
      assert.equal(f.actions.at(-1).revision, 'guild-1');
    }
  } finally { f.dispose(); }
});

for (const path of ['Escape', 'toggle', 'panel request']) test(`menu open via ${path} reports the world hold once`, () => {
  const f = fixture();
  try {
    f.publish();
    if (path === 'Escape') document.dispatchEvent(new KeyboardEvent('keydown', { code: 'Escape', bubbles: true, cancelable: true }));
    else if (path === 'toggle') f.pressEscape();
    else f.publish({ panelRequest: { panel: 'transport', revision: '5' } });
    assert.equal(f.root.querySelector('.dagger-menu').open, true);
    assert.deepEqual(f.actions.filter(action => action.action === 'menu'), [{ action: 'menu', open: true }]);
    f.publish({ mode: 'modal', panelRequest: path === 'panel request' ? { panel: 'transport', revision: '5' } : null });
    assert.deepEqual(f.actions.filter(action => action.action === 'menu'), [{ action: 'menu', open: true }]);
    f.root.querySelector('[data-action="resume"]').click();
    assert.deepEqual(f.actions.filter(action => action.action === 'menu').at(-1), { action: 'menu', open: false });
  } finally { f.dispose(); }
});


test('identical courier letters share one footer and dismiss all source deliveries', () => {
  const f = fixture();
  try {
    const letter = { instance: 'quest:1', message: 1026, delivery: 'letter', heading: 'Letter', text: 'Meet me in Daggerfall.',
      signoff: 'Brisienna', diagnostics: [], entryId: 'letter:1' };
    const second = { ...letter, instance: 'quest:2', entryId: 'letter:2' };
    const other = { ...letter, instance: 'quest:3', entryId: 'letter:3', text: 'Another message.' };
    const quests = { deliveries: [letter, second, other], journal: { active: [], finished: [] }, pending: null };
    f.publish({ quests });
    const letters = f.root.querySelectorAll('.dagger-quest-letter');
    assert.equal(letters.length, 2);
    assert.equal(letters[0].lastElementChild.tagName, 'BUTTON');
    assert.equal(letters[0].lastElementChild.previousElementSibling.textContent, 'Brisienna');
    const button = letters[0].lastElementChild;
    f.publish({ quests });
    assert.equal(f.root.querySelector('.dagger-quest-letter button'), button);
    button.click();
    assert.deepEqual(f.actions.slice(-2), [
      { action: 'quest-dismiss', questInstance: 'quest:1', questDelivery: 'letter:1' },
      { action: 'quest-dismiss', questInstance: 'quest:2', questDelivery: 'letter:2' },
    ]);
  } finally { f.dispose(); }
});

test('arrival projection immediately replaces the departure place and calendar', () => {
  const f = fixture();
  try {
    f.publish({ site: { name: "Privateer's Hold" }, calendar: { date: '1 Morning Star', time: '00:00' } });
    f.publish({ site: { name: 'Daggerfall' }, calendar: { date: '9 Morning Star', time: '05:00' }, panelRequest: { revision: 1, panel: 'resume' } });
    assert.equal(f.root.querySelector('.dagger-site').textContent, 'Daggerfall');
    assert.equal(f.root.querySelector('.dagger-calendar').textContent, '9 Morning Star · 05:00');
  } finally { f.dispose(); }
});

test('HUD projects the timed message stack and breath without local timers', () => {
  const f = fixture();
  try {
    f.publish({ messages: ['Door unlocked.', 'Your skill improved.'], lastOutcome: 'Your skill improved.',
      breath: { current: 8, maximum: 32, low: true } });
    assert.deepEqual([...f.root.querySelectorAll('.dagger-outcome li')].map(line => line.textContent), ['Door unlocked.', 'Your skill improved.']);
    const breath = f.root.querySelector('.dagger-breath');
    assert.equal(breath.hidden, false);
    assert.equal(breath.querySelector('.dagger-bar span').style.width, '25%');
    assert.equal(breath.querySelector('.dagger-bar').getAttribute('aria-valuenow'), '8');
    assert.equal(breath.querySelector('strong').textContent, '8 / 32');
    assert.equal(breath.classList.contains('low'), true);
    f.publish({ messages: ['Your skill improved.'], lastOutcome: 'Your skill improved.', breath: null });
    assert.deepEqual([...f.root.querySelectorAll('.dagger-outcome li')].map(line => line.textContent), ['Your skill improved.']);
    assert.equal(breath.hidden, true);
    f.publish({ messages: [] });
    assert.equal(f.root.querySelectorAll('.dagger-outcome li').length, 0);
  } finally { f.dispose(); }
});

test('vitals are bars of the published amounts, and the loadout shows the readied spell and the weapon drawn or sheathed', () => {
  const f = fixture();
  try {
    const spells = { available: [{ key: 'spell.023', name: "Troll's Blood", cost: 12, icon: 3, school: 'restoration' }], ready: 'spell.023', result: '',
      icons: { media: 'spell.icons', columns: 20, count: 69 } };
    f.publish({ resources: [{ id: 'health', label: 'Health', current: 15, maximum: 60 }, { id: 'magicka', label: 'Magicka', current: 0, maximum: 0 }],
      spells, weapon: { drawn: true, name: 'Steel Longsword', state: 'Drawn' } });
    const health = f.root.querySelector('[data-vital="health"]');
    assert.equal(health.querySelector('.dagger-bar span').style.width, '25%');
    assert.equal(health.querySelector('[data-resource="health"]').textContent, '15 / 60');
    assert.equal(health.querySelector('.dagger-bar').getAttribute('aria-label'), 'Health');
    assert.equal(f.root.querySelector('[data-vital="magicka"] .dagger-bar span').style.width, '0%');
    assert.equal(f.root.querySelector('.dagger-ready-spell').hidden, false);
    assert.equal(f.root.querySelector('.dagger-ready-spell-name').textContent, "Troll's Blood");
    assert.ok(f.root.querySelector('.dagger-ready-spell-icon .dagger-spell-glyph'));
    const weapon = f.root.querySelector('.dagger-weapon');
    assert.equal(weapon.hidden, false);
    assert.equal(weapon.textContent, 'DrawnSteel Longsword');
    assert.equal(weapon.classList.contains('is-sheathed'), false);
    // Z sheathes it: the projection says so and the HUD shows it.
    f.publish({ spells: { ...spells, ready: null }, weapon: { drawn: false, name: 'Steel Longsword', state: 'Sheathed' } });
    assert.equal(weapon.classList.contains('is-sheathed'), true);
    assert.equal(weapon.querySelector('.dagger-weapon-state').textContent, 'Sheathed');
    assert.equal(f.root.querySelector('.dagger-ready-spell').hidden, true);
    // None of it shows outside play.
    f.publish({ mode: 'title', weapon: { drawn: true, name: 'Steel Longsword', state: 'Drawn' } });
    assert.equal(weapon.hidden, true);
  } finally { f.dispose(); }
});

test('the prompt names what use does to the aimed target and the use binding for the device in use', () => {
  const f = fixture();
  try {
    const controls = { diagnostic: '', bindings: [{ id: 'interact', category: 'combat', label: 'Use', keys: ['KeyF'], fixed: false, buttons: [1] }] };
    f.publish({ controls, prompt: { action: 'Talk to', target: 'Agrynak Wickfield' }, inputDevice: 'keyboard' });
    const prompt = f.root.querySelector('.dagger-prompt');
    assert.equal(prompt.hidden, false);
    assert.equal(prompt.querySelector('kbd').textContent, 'F');
    assert.equal(prompt.querySelector('span').textContent, 'Talk to Agrynak Wickfield');
    f.publish({ controls, prompt: { action: 'Open', target: 'the door' }, inputDevice: 'controller' });
    assert.equal(prompt.querySelector('kbd').textContent, 'B');
    assert.equal(prompt.dataset.device, 'controller');
    assert.equal(prompt.querySelector('span').textContent, 'Open the door');
    f.publish({ controls, prompt: null });
    assert.equal(prompt.hidden, true);
    // The HUD takes no focus in play: nothing in the prompt, compass or loadout can hold it.
    assert.equal(f.root.querySelectorAll('.dagger-prompt :is(button, [tabindex]), .dagger-compass :is(button, [tabindex]), .dagger-loadout :is(button, [tabindex])').length, 0);
  } finally { f.dispose(); }
});


test('the input readout draws the projection\'s line at the bottom of the view and tells it of a press a cursor surface kept from play', () => {
  const f = fixture();
  try {
    const controls = { diagnostic: '', bindings: [
      { id: 'attack', category: 'combat', label: 'Attack', keys: ['Primary'], fixed: false },
      { id: 'kick', category: 'combat', label: 'Kick', keys: ['KeyK'], fixed: false },
      { id: 'inventory', category: 'interface', label: 'Inventory', keys: ['KeyI'], fixed: false }] };
    const claims = () => f.actions.filter(action => action.action === 'input-claimed');
    const key = code => document.dispatchEvent(new KeyboardEvent('keydown', { code, bubbles: true, cancelable: true }));
    const click = target => target.dispatchEvent(new window.MouseEvent('pointerdown', { button: 0, bubbles: true, cancelable: true }));
    f.publish({ controls });
    const readout = f.root.querySelector('.dagger-readout');
    assert.equal(readout.hidden, true, 'Off by default: the projection carries no readout.');
    const state = 'weapon drawn · fastA swing 0.20/0.60 s · guard down · no spell ready · arms: classic sprite';
    f.publish({ controls, readout: { state, refusal: null } });
    assert.equal(readout.hidden, false);
    assert.equal(readout.querySelector('.dagger-readout-state').textContent, state);
    assert.equal(readout.querySelector('.dagger-readout-refusal').textContent, '');
    f.publish({ controls, readout: { state, refusal: 'Attack refused: weapon sheathed' } });
    assert.equal(readout.querySelector('.dagger-readout-refusal').textContent, 'Attack refused: weapon sheathed');
    // It takes no focus and no pointer.
    assert.equal(readout.querySelectorAll('button, [tabindex]').length, 0);

    // In play the press reaches the Engine: nothing is claimed.
    key('KeyK'); click(f.root.querySelector('.dagger-hud'));
    assert.deepEqual(claims(), []);
    // With the menu holding the cursor, a world act's key or a click on the view behind it is told to the ruleset; a
    // key that is no world act, and a click on the menu's own controls, are not.
    f.pressEscape();
    assert.equal(f.modes.at(-1), 'interface');
    key('KeyK'); key('KeyI');
    click(f.root.querySelector('.dagger-menu button'));
    click(f.root.querySelector('.dagger-hud'));
    // The Engine's world canvas is focusable but is the view, so a click on it is told too.
    const canvas = document.createElement('canvas');
    canvas.dataset.rustyApplicationRenderer = 'engine-owned';
    canvas.tabIndex = 0;
    f.root.append(canvas);
    click(canvas);
    assert.deepEqual(claims(), [{ action: 'input-claimed', item: 'kick', key: 'menu' }, { action: 'input-claimed', item: 'attack', key: 'menu' },
      { action: 'input-claimed', item: 'attack', key: 'menu' }]);
    // With the readout off nothing is claimed.
    f.publish({ controls, readout: null });
    key('KeyK');
    assert.equal(claims().length, 3);
    assert.equal(readout.hidden, true);
  } finally { f.dispose(); }
});

test('a missing equipment silhouette is reported and its slot keeps the plain marker', async () => {
  const f = fixture();
  const warnings = [];
  const warn = console.warn;
  console.warn = message => warnings.push(message);
  // The shipped rule that hides an empty slot's marker, read from skin.css; JSDOM does not cascade the
  // skin's sheet, so the test asks which markers its selector reaches.
  const sheet = await readFile(new URL('../../src/ui/skin.css', import.meta.url), 'utf8');
  const start = sheet.indexOf('*/', sheet.indexOf('/* The plain marker gives way')) + 2;
  const hides = sheet.slice(start, sheet.indexOf('{', start)).trim();
  try {
    // Every primitive and icon the kit declares, except the head silhouette.
    const images = [...skin.SKIN_IMAGES, ...skin.ICONS].filter(id => id !== 'ui.icon.equip.head.v2')
      .map(id => ({ id, image: pngHeader(64, 64), display: { scale: 0.5, slice: null, hotspot: null } }));
    f.publish({ uiArt: { revision: 'kit-no-head', images } });
    assert.deepEqual(warnings.filter(message => message.startsWith('skin ')).length, 1);
    assert.match(warnings.find(message => message.startsWith('skin ')), /ui\.icon\.equip\.head\.v2/);
    assert.equal(document.documentElement.style.getPropertyValue('--skin-icon-equip-head'), '');
    const slot = equipment => {
      const button = document.createElement('button');
      button.className = 'dagger-inventory-equipment-slot';
      button.dataset.inventoryEquipment = equipment;
      const mark = document.createElement('span');
      mark.className = 'dagger-inventory-empty-mark';
      button.append(mark);
      f.root.append(button);
      return mark;
    };
    const head = slot('head'), feet = slot('feet');
    // The head slot has no silhouette, so it keeps its plain marker; the feet slot gives way to its silhouette.
    assert.equal(head.matches(hides), false);
    assert.equal(feet.matches(hides), true);
  } finally { console.warn = warn; f.dispose(); art.adopt({ revision: '', images: [] }); skin.applySkin(); document.documentElement.removeAttribute('style'); }
});

test('the skin publishes the kit as custom properties and reports the primitives it lacks', () => {
  const f = fixture();
  const warnings = [];
  const warn = console.warn;
  console.warn = message => warnings.push(message);
  try {
    const kit = [
      { id: 'ui.stone.window.v2', image: pngHeader(256, 256), display: { scale: 0.5, slice: [36, 36, 36, 36], hotspot: null } },
      { id: 'ui.stone.button.focus.v2', image: pngHeader(256, 72), display: { scale: 0.5, slice: [18, 22, 18, 22], hotspot: null } },
      { id: 'ui.stone.texture.v2', image: pngHeader(256, 256), display: { scale: 0.5, slice: null, hotspot: null } },
      { id: 'ui.cursor.grab.v2', image: pngHeader(64, 64), display: { scale: 0.5, slice: null, hotspot: [32, 32] } },
      { id: 'ui.icon.menu.map.v2', image: pngHeader(128, 128), display: { scale: 0.5, slice: null, hotspot: null } },
      { id: 'screen.title', image: pngHeader(320, 200) },
    ];
    f.publish({ uiArt: { revision: 'kit-1', images: kit } });
    const root = document.documentElement.style;
    assert.equal(root.getPropertyValue('--skin-stone-window'), `url("${kit[0].image}")`);
    assert.equal(root.getPropertyValue('--skin-stone-window-slice'), '36 36 36 36');
    assert.equal(root.getPropertyValue('--skin-stone-window-width'), '1.125rem 1.125rem 1.125rem 1.125rem');
    assert.equal(root.getPropertyValue('--skin-stone-window-size'), '8rem 8rem');
    assert.equal(root.getPropertyValue('--skin-stone-button-focus-width'), '.5625rem .6875rem .5625rem .6875rem'.replaceAll('.', '0.'));
    assert.equal(root.getPropertyValue('--skin-stone-texture-size'), '8rem 8rem');
    assert.equal(root.getPropertyValue('--skin-stone-texture-slice'), '');
    assert.equal(root.getPropertyValue('--skin-icon-menu-map'), `url("${kit[4].image}")`);
    // The 2x cursor is drawn at half size with its hotspot halved, falling back to the system cursor.
    assert.equal(root.getPropertyValue('--dagger-cursor-grab'), `image-set(url("${kit[3].image}") 2x) 16 16, grabbing`);
    assert.equal(root.getPropertyValue('--skin-button-face'), '');
    assert.equal(document.documentElement.hasAttribute('data-skin'), true);
    // Classic art is not kit art and publishes no skin property.
    assert.equal(skin.skinProperty('screen.title'), null);
    // The primitives this block lacks are named once; their CSS keeps its plain look.
    assert.equal(warnings.length, 1);
    assert.match(warnings[0], /^skin frame art is not published by this session: /);
    assert.match(warnings[0], /ui\.stone\.button\.v2/);
    assert.doesNotMatch(warnings[0], /ui\.stone\.window\.v2/);
    // A later block that drops an image clears its properties.
    f.publish({ uiArt: { revision: 'kit-2', images: kit.slice(1) } });
    assert.equal(root.getPropertyValue('--skin-stone-window'), '');
    assert.equal(root.getPropertyValue('--skin-stone-window-slice'), '');
  } finally { console.warn = warn; f.dispose(); art.adopt({ revision: '', images: [] }); skin.applySkin(); document.documentElement.removeAttribute('style'); }
});

test('the interface scale fits the reference layout to the window unless the player chose one', () => {
  const range = { minimum: 0.5, maximum: 3, step: 0.25 };
  // Automatic is the exact fit of the 1920x1080 layout (1080p is the minimum the game supports).
  assert.equal(uiScale.chooseScale(1920, 1080, null, range), 1);
  assert.equal(uiScale.chooseScale(2560, 1440, null, range), 1.333);
  assert.equal(uiScale.chooseScale(3840, 2160, null, range), 2);
  assert.equal(uiScale.chooseScale(3440, 1440, null, range), 1.333, 'an ultrawide window is bounded by its height');
  assert.equal(uiScale.chooseScale(7680, 4320, null, range), 3, 'the bounds hold');
  assert.equal(uiScale.chooseScale(1920, 1080, 1.5, range), 1.5, "the player's choice wins");
  assert.equal(uiScale.chooseScale(1920, 1080, 9, range), 3);
  const f = fixture();
  try {
    window.innerWidth = 3840; window.innerHeight = 2160;
    f.publish({ controls: { diagnostic: '', bindings: [], uiScale: null, uiScaleRange: range } });
    assert.deepEqual(f.scales, [2]);
    f.publish({ controls: { diagnostic: '', bindings: [], uiScale: 1.5, uiScaleRange: range } });
    assert.deepEqual(f.scales, [2, 1.5]);
    // Settings steps the scale through the ruleset and offers automatic back.
    f.root.querySelector('[data-action="settings"]').click();
    const group = f.root.querySelector('.dagger-controls-scale');
    assert.equal(group.hidden, false);
    assert.equal(group.querySelector('output').textContent, '1.5×');
    group.querySelector('[aria-label="Larger interface"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'controls-ui-scale', scale: 1.75 });
    group.querySelector('[aria-label="Smaller interface"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'controls-ui-scale', scale: 1.25 });
    [...group.querySelectorAll('button')].find(button => button.textContent === 'Automatic').click();
    assert.deepEqual(f.actions.at(-1), { action: 'controls-ui-scale' });
    f.publish({ controls: { diagnostic: '', bindings: [], uiScale: 3, uiScaleRange: range } });
    assert.equal(group.querySelector('[aria-label="Larger interface"]').disabled, true);
  } finally { f.dispose(); }
});

test('the modesty toggle on the Game tab shows the published choice and asks for its opposite', () => {
  const f = fixture();
  try {
    f.publish({ controls: { diagnostic: '', bindings: [], modesty: false } });
    f.root.querySelector('[data-action="settings"]').click();
    const toggle = f.root.querySelector('[data-settings-panel="game"] [data-setting="modesty"]');
    assert.equal(toggle.textContent, 'Modesty: Off');
    assert.equal(toggle.getAttribute('aria-pressed'), 'false');
    toggle.click();
    assert.deepEqual(f.actions.at(-1), { action: 'controls-modesty', enabled: true });
    // The DOM moves nothing itself: it shows On once the ruleset publishes it.
    assert.equal(toggle.textContent, 'Modesty: Off');
    f.publish({ controls: { diagnostic: '', bindings: [], modesty: true } });
    assert.equal(toggle.textContent, 'Modesty: On');
    assert.equal(toggle.getAttribute('aria-pressed'), 'true');
    toggle.click();
    assert.deepEqual(f.actions.at(-1), { action: 'controls-modesty', enabled: false });
  } finally { f.dispose(); }
});

test('camera motion on the Game tab shows its share as a percentage and asks for each step', () => {
  const f = fixture();
  try {
    f.publish({ controls: { diagnostic: '', bindings: [], cameraMotion: 1, cameraMotionStep: 0.25 } });
    f.root.querySelector('[data-action="settings"]').click();
    const row = () => f.root.querySelector('[data-settings-panel="game"] [data-setting="camera-motion"]');
    assert.equal(row().querySelector('output').textContent, '100%');
    row().querySelector('[data-stepper="down"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'controls-camera-motion', scale: 0.75 });
    f.publish({ controls: { diagnostic: '', bindings: [], cameraMotion: 0, cameraMotionStep: 0.25 } });
    assert.equal(row().querySelector('output').textContent, '0%');
    assert.equal(row().querySelector('[data-stepper="down"]').disabled, true);
  } finally { f.dispose(); }
});

test('settings offer no choice of art: classic art is a developer comparison, not a player setting', () => {
  const f = fixture();
  try {
    f.publish({ controls: { diagnostic: '', bindings: [] } });
    f.root.querySelector('[data-action="settings"]').click();
    const labels = [...f.root.querySelectorAll('label')].map(label => label.textContent);
    assert.equal(labels.some(text => /classic art/i.test(text)), false);
  } finally { f.dispose(); }
});

test('look settings claim complete preferences and refresh after reload', () => {
  const f = fixture();
  try {
    f.publish({ controls: { diagnostic: '', bindings: [], lookSensitivity: 1.5, invertVertical: false } });
    f.root.querySelector('[data-action="settings"]').click();
    f.root.querySelector('[data-settings-tab="input"]').click();
    const sensitivity = f.root.querySelector('[aria-label="Mouse sensitivity multiplier"]');
    const invert = f.root.querySelector('[aria-label="Invert vertical look"]');
    assert.equal(sensitivity.value, '1.5'); assert.equal(invert.checked, false);
    sensitivity.value = '2'; invert.checked = true;
    [...f.root.querySelectorAll('button')].find(b => b.textContent === 'Apply look settings').click();
    assert.deepEqual(f.actions.at(-1), { action: 'controls-look', sensitivity: 2, invert: true });
    f.publish({ controls: { diagnostic: 'Saved', bindings: [], lookSensitivity: 2, invertVertical: true } });
    assert.equal(sensitivity.value, '2'); assert.equal(invert.checked, true);
  } finally { f.dispose(); }
});

test('magic-item shortcut lists only eligible carried items and uses the current inventory owner', () => {
  const f = fixture();
  try {
    const row = (key, canUseMagic, overrides) => ({ key, definition: key, label: key, quantity: '1', weight: 1, value: 1, details: '', icon: null,
      condition: null, identified: true, gridSlot: 0, equippedSlots: [], compatibleSlots: [], canUseMagic, ...overrides });
    const state = { panelRequest: { panel: 'magic-items', revision: '1' }, inventory: { gridCapacity: 80,
      revision: '6:1', message: '', equipmentChange: null, slots: [], items: [row('potion', true),
        row('ring', true, { label: 'Ring of Warding', details: 'Ring of Warding\nCast when used: Shield\nCondition: Used', condition: { current: 18, maximum: 40, percentage: 45, broken: false } }),
        row('book', false)] } };
    f.publish(state);
    const root = f.root.querySelector('.dagger-magic-items');
    assert.equal(root.hidden, false);
    const button = root.querySelector('[data-magic-item="potion"]');
    assert.equal(button.getAttribute('aria-label'), 'Use potion');
    assert.equal(root.querySelectorAll('button').length, 2);
    // A charged item shows its charges (its condition) and its description after the name line.
    const ring = root.querySelector('[data-magic-item="ring"]');
    assert.equal(ring.querySelector('.dagger-magic-item-charges').textContent, 'Charges 18 / 40');
    assert.equal(ring.querySelector('.dagger-magic-item-details').textContent, 'Cast when used: Shield · Condition: Used');
    f.publish(state);
    assert.equal(root.querySelector('button'), button);
    button.click();
    assert.deepEqual(f.actions.findLast(action => action.action === 'inventory-use'), { action: 'inventory-use', revision: '6:1', item: 'potion' });
    assert.equal(f.root.querySelector('.dagger-menu').open, false);
  } finally { f.dispose(); }
});

test('training asks through the drawn confirm with the ruleset price and hours; a changed offer pays nothing; tavern sends its quoted item', () => {
  const f = fixture();
  try {
    const dialogue = { ...offering(['training', 'Training'], ['tavern', 'Food and drink']), revision: 'trainer-1', targetLabel: 'Trainer', greeting: 'Welcome', tone: 'normal',
      question: null, reply: null, topics: [], diagnostics: [],
      training: { providerFaction: 1, membershipFaction: 1, member: true, rank: 0, price: 100, durationSeconds: 10800, durationHours: 3,
        cooldownReadySecond: 0, skills: [{ id: 'medical', label: 'Medical', permanentValue: 10, maximumValue: 50, trainable: true },
          { id: 'archery', label: 'Archery', permanentValue: 50, maximumValue: 50, trainable: false }] },
      tavern: { hungry: true, menu: [{ id: 'wine', label: 'Wine', price: 3 }] } };
    const publish = () => f.publish({ mode: 'playing', activation: { message: '', applied: true, dialogue } });
    publish();
    f.openService('training');
    assert.equal(f.root.querySelector('[data-training-skill="archery"]').disabled, true, 'The ruleset says this skill is mastered here.');
    assert.match(f.root.querySelector('.dagger-dialogue-training-summary').textContent, /100 gold for 3 hours/);
    f.root.querySelector('[data-training-skill="medical"]').click();
    assert.equal(f.actions.length, 0);
    assert.match(f.root.querySelector('.dagger-confirm').textContent, /Train Medical for 100 gold\? It takes 3 hours\./);
    publish(); // A repeated projection must not dismiss the pending choice.
    f.answer(false);
    assert.equal(f.actions.length, 0);
    f.root.querySelector('[data-training-skill="medical"]').click();
    f.answer(true);
    assert.deepEqual(f.actions.pop(), { action: 'training-commit', revision: 'trainer-1', key: 'medical', amount: 100, confirm: true });
    f.root.querySelector('[data-training-skill="medical"]').click(); dialogue.revision = 'trainer-2'; publish();
    f.answer(true); assert.equal(f.actions.length, 0, 'An offer that changed while asked pays nothing.');
    f.openService('tavern');
    f.root.querySelector('[data-tavern-item]').click();
    assert.deepEqual(f.actions.pop(), { action: 'tavern-buy', revision: 'trainer-2', key: 'wine', amount: 3 });
    dialogue.tavern.hungry = false; publish(); assert.equal(f.root.querySelector('[data-tavern-item]').disabled, true);
  } finally { f.dispose(); }
});

test('arrow navigation treats a wide row the focus sits over as in line, ahead of a nearer-centred control off to the side', () => {
  const f = fixture();
  const original = window.HTMLElement.prototype.getBoundingClientRect;
  const originalRects = window.Element.prototype.getClientRects;
  try {
    f.publish({ spells: { available: [{ key: 'a', name: 'Alpha', cost: 8 }], ready: null, result: '' } });
    f.root.querySelector('[data-action="spells"]').click();
    const book = f.root.querySelector('.dagger-spells-root');
    const row = book.querySelector('[data-action="spell-select"]');
    const tab = book.querySelector('[data-spell-school="all"]');
    const back = [...f.root.querySelectorAll('.dagger-menu button')].find(button => button.textContent === 'Back to menu');
    // The spellbook as drawn: a tab far above, a wide row just above, and Back under the row's left end.
    const rects = new Map([[tab, [420, 265, 50, 20]], [row, [422, 432, 233, 28]], [back, [420, 492, 75, 20]]]);
    window.HTMLElement.prototype.getBoundingClientRect = function () {
      const [left, top, width, height] = this === document.documentElement ? [0, 0, 1920, 1080] : rects.get(this) ?? [-9999, -9999, 0, 0];
      return { left, top, width, height, right: left + width, bottom: top + height, x: left, y: top };
    };
    // Only the three drawn controls are laid out; the rest of the page is not.
    window.Element.prototype.getClientRects = function () { return rects.has(this) ? [this.getBoundingClientRect()] : []; };
    back.focus();
    back.dispatchEvent(new KeyboardEvent('keydown', { code: 'ArrowUp', bubbles: true, cancelable: true }));
    assert.equal(document.activeElement, row);
  } finally {
    window.HTMLElement.prototype.getBoundingClientRect = original;
    window.Element.prototype.getClientRects = originalRects;
    f.dispose();
  }
});

test('arrow navigation passes over a control the page cannot focus for the next one in that direction', () => {
  const f = fixture();
  const original = window.HTMLElement.prototype.getBoundingClientRect;
  const originalRects = window.Element.prototype.getClientRects;
  try {
    f.publish({ spells: { available: [{ key: 'a', name: 'Alpha', cost: 8 }], ready: null, result: '' } });
    f.root.querySelector('[data-action="spells"]').click();
    const book = f.root.querySelector('.dagger-spells-root');
    const row = book.querySelector('[data-action="spell-select"]');
    const tab = book.querySelector('[data-spell-school="all"]');
    const back = [...f.root.querySelectorAll('.dagger-menu button')].find(button => button.textContent === 'Back to menu');
    // A column: tab, then row, then Back. The row refuses focus, as the window's Servo refuses an SVG point.
    const rects = new Map([[tab, [420, 100, 75, 20]], [row, [420, 200, 75, 20]], [back, [420, 300, 75, 20]]]);
    window.HTMLElement.prototype.getBoundingClientRect = function () {
      const [left, top, width, height] = this === document.documentElement ? [0, 0, 1920, 1080] : rects.get(this) ?? [-9999, -9999, 0, 0];
      return { left, top, width, height, right: left + width, bottom: top + height, x: left, y: top };
    };
    window.Element.prototype.getClientRects = function () { return rects.has(this) ? [this.getBoundingClientRect()] : []; };
    row.focus = () => {};
    tab.focus();
    tab.dispatchEvent(new KeyboardEvent('keydown', { code: 'ArrowDown', bubbles: true, cancelable: true }));
    assert.equal(document.activeElement, back);
  } finally {
    window.HTMLElement.prototype.getBoundingClientRect = original;
    window.Element.prototype.getClientRects = originalRects;
    f.dispose();
  }
});

test('arrow navigation moves to a control that begins past the focus before a nearer one it overlaps or that sits just off the line', () => {
  const f = fixture();
  const original = window.HTMLElement.prototype.getBoundingClientRect;
  const originalRects = window.Element.prototype.getClientRects;
  try {
    f.publish({ spells: { available: [{ key: 'a', name: 'Alpha', cost: 8 }], ready: null, result: '' } });
    f.root.querySelector('[data-action="spells"]').click();
    const book = f.root.querySelector('.dagger-spells-root');
    const row = book.querySelector('[data-action="spell-select"]');
    const tab = book.querySelector('[data-spell-school="all"]');
    const back = [...f.root.querySelectorAll('.dagger-menu button')].find(button => button.textContent === 'Back to menu');
    // As the window drew a cycler: its ‹ (tab) at the left, its › (back) at the far right of the same
    // line, and a wide button (row) just below whose centre is nearer than the ›.
    const rects = new Map([[tab, [990, 160, 45, 40]], [back, [1607, 160, 45, 40]], [row, [990, 212, 662, 36]]]);
    window.HTMLElement.prototype.getBoundingClientRect = function () {
      const [left, top, width, height] = this === document.documentElement ? [0, 0, 1920, 1080] : rects.get(this) ?? [-9999, -9999, 0, 0];
      return { left, top, width, height, right: left + width, bottom: top + height, x: left, y: top };
    };
    window.Element.prototype.getClientRects = function () { return rects.has(this) ? [this.getBoundingClientRect()] : []; };
    const press = code => document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { code, bubbles: true, cancelable: true }));
    tab.focus(); press('ArrowRight');
    assert.equal(document.activeElement, back, 'Right reaches the control beside the focus, not the wide one below.');
    press('ArrowLeft');
    assert.equal(document.activeElement, tab);
    // As the title drew Begin (tab) with the game cycler's ‹ (row) above and overlapping it, and Create
    // character (back) beside it: right goes beside, never up to the control Begin overlaps.
    rects.set(tab, [805, 1000, 105, 60]); rects.set(row, [845, 943, 45, 40]); rects.set(back, [928, 1000, 185, 60]);
    tab.focus(); press('ArrowRight');
    assert.equal(document.activeElement, back);
    // As the merchant drew a full-width row (row) above an item's Buy (tab) and Steal (back): down enters
    // the item's row at its first control, never at Steal because it sits nearer the wide row's middle.
    rects.set(row, [402, 714, 1100, 34]); rects.set(tab, [766, 888, 72, 44]); rects.set(back, [856, 888, 72, 44]);
    row.focus(); press('ArrowDown');
    assert.equal(document.activeElement, tab);
  } finally {
    window.HTMLElement.prototype.getBoundingClientRect = original;
    window.Element.prototype.getClientRects = originalRects;
    f.dispose();
  }
});

test('spellbook move and sort request canonical order without changing the projection locally', () => {
  const f = fixture();
  try {
    f.publish({ spells: { available: [{ key: 'b', name: 'Beta', cost: 5 }, { key: 'a', name: 'Alpha', cost: 8 }], ready: null, result: '' } });
    const move = f.root.querySelector('[data-action="spell-swap"][data-spell="b"][data-swap-with="a"]');
    move.click(); assert.deepEqual(f.actions.pop(), { action: 'spell-swap', key: 'b', item: 'a' });
    assert.equal(f.root.querySelector('[data-action="spell-select"]').dataset.spell, 'b');
    f.root.querySelector('[data-action="spell-sort"]').click(); assert.deepEqual(f.actions.pop(), { action: 'spell-sort' });
    f.publish({ spells: { available: [{ key: 'a', name: 'Alpha', cost: 8 }, { key: 'b', name: 'Beta', cost: 5 }], ready: null, result: 'Sorted' } });
    assert.equal(f.root.querySelector('[data-action="spell-select"]').dataset.spell, 'a');
  } finally { f.dispose(); }
});


test('action-driven time toggle reflects the product preference and held status', () => {
  const f = fixture();
  try {
    f.publish({ timeControl: { enabled: false, held: false } });
    const toggle = f.root.querySelector('[data-action="action-driven-time"]');
    assert.equal(toggle.getAttribute('aria-pressed'), 'false');
    toggle.click();
    assert.deepEqual(f.actions.at(-1), { action: 'action-driven-time', enabled: true });
    f.publish({ timeControl: { enabled: true, held: true } });
    assert.equal(toggle.getAttribute('aria-pressed'), 'true');
    assert.match(f.root.textContent, /Action-driven time/);
    toggle.click();
    assert.deepEqual(f.actions.at(-1), { action: 'action-driven-time', enabled: false });
  } finally { f.dispose(); }
});

test('a select opens the game\'s own list under it, never the window\'s popup, and a click, a key or the pad chooses', () => {
  const f = fixture();
  try {
    const dialogue = { ...TALK, revision: 'dialogue-7', targetLabel: 'A merchant', greeting: 'Well met.', tone: 'normal',
      tones: [{ id: 'polite', label: 'Polite' }, { id: 'normal', label: 'Normal' }, { id: 'blunt', label: 'Blunt' }],
      question: null, reply: null, topics: [], diagnostics: [] };
    f.publish({ mode: 'modal', activation: { message: '', applied: true, dialogue } });
    const select = f.root.querySelector('.dagger-dialogue-tone');
    const list = f.root.querySelector('dialog.dagger-select-list');
    const rows = () => [...list.querySelectorAll('[role="option"]')];
    const press = (target, type = 'pointerdown') => {
      const event = new MouseEvent(type, { bubbles: true, cancelable: true, button: 0, detail: 1 });
      target.dispatchEvent(event);
      return event.defaultPrevented;
    };
    // A press opens the list, and the mouse event that follows the same press neither closes it nor reaches the select.
    assert.equal(press(select), true, 'The press never reaches the window\'s own popup.');
    assert.equal(press(select, 'mousedown'), true);
    assert.equal(list.open, true);
    assert.deepEqual(rows().map(row => row.textContent), ['Polite', 'Normal', 'Blunt']);
    assert.equal(rows()[1].getAttribute('aria-selected'), 'true');
    assert.equal(document.activeElement, rows()[1], 'The current choice takes focus.');
    // A click on the select itself, the press that would run the window's popup, is cancelled.
    assert.equal(press(select, 'click'), true);
    rows()[2].click();
    assert.equal(list.open, false);
    assert.equal(select.value, 'blunt');
    assert.deepEqual(f.actions.at(-1), { action: 'dialogue-tone', revision: 'dialogue-7', tone: 'blunt' });
    assert.equal(document.activeElement, select, 'Focus goes back to the select.');
    // Enter opens it; Escape closes it with the choice unchanged, and the conversation stays open beneath.
    const count = f.actions.length;
    select.dispatchEvent(new KeyboardEvent('keydown', { code: 'Enter', key: 'Enter', bubbles: true, cancelable: true }));
    assert.equal(list.open, true);
    f.pressEscape();
    assert.equal(list.open, false);
    assert.equal(f.root.querySelector('.dagger-dialogue').open, true);
    assert.equal(f.actions.length, count);
    // A press outside closes it unchanged.
    press(select);
    press(f.root.querySelector('#dagger-dialogue-title'));
    assert.equal(list.open, false);
    assert.equal(f.actions.length, count);
    // The pad's accept opens it, its directions move through the options and accept chooses.
    select.focus();
    f.pad('button-0');
    assert.equal(list.open, true);
    assert.equal(document.activeElement, rows()[2]);
    f.pad('button-12');
    assert.equal(document.activeElement, rows()[1]);
    f.pad('button-0');
    assert.equal(list.open, false);
    assert.deepEqual(f.actions.at(-1), { action: 'dialogue-tone', revision: 'dialogue-7', tone: 'normal' });
    // Choosing the option already chosen closes the list and sends nothing.
    const after = f.actions.length;
    select.dispatchEvent(new KeyboardEvent('keydown', { code: 'Space', key: ' ', bubbles: true, cancelable: true }));
    document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { code: 'Enter', key: 'Enter', bubbles: true, cancelable: true }));
    assert.equal(list.open, false);
    assert.equal(f.actions.length, after);
  } finally { f.dispose(); }
});

test('a select\'s list closes with the menu that holds it, and names its groups without making them choices', () => {
  const f = fixture();
  try {
    f.publish({});
    f.pressEscape();
    const select = document.createElement('select');
    const group = document.createElement('optgroup'); group.label = 'Powers';
    group.append(new Option('Cast when used', 'cast'), new Option('Strikes', 'strike'));
    const off = new Option('Unavailable', 'off'); off.disabled = true;
    select.append(group, off);
    f.root.querySelector('.dagger-menu-home').append(select);
    const list = f.root.querySelector('dialog.dagger-select-list');
    select.dispatchEvent(new MouseEvent('pointerdown', { bubbles: true, cancelable: true, button: 0 }));
    assert.equal(list.querySelector('.dagger-select-group').textContent, 'Powers');
    assert.deepEqual([...list.querySelectorAll('[role="option"]')].map(row => [row.textContent, row.getAttribute('aria-disabled')]),
      [['Cast when used', null], ['Strikes', null], ['Unavailable', 'true']]);
    f.root.querySelector('.dagger-menu').close();
    f.root.querySelector('.dagger-menu').dispatchEvent(new Event('close'));
    assert.equal(list.open, false);
  } finally { f.dispose(); }
});

test('a range slider follows a press and a drag, and the arrows step it: input as it moves, change when it settles', () => {
  const f = fixture();
  try {
    f.publish({});
    f.pressEscape();
    // As the Engine's video panel draws a range row: it applies on change and shows the value on input.
    const slider = document.createElement('input');
    slider.type = 'range'; slider.min = '0'; slider.max = '2'; slider.step = '0.5'; slider.value = '1';
    slider.getBoundingClientRect = () => ({ left: 100, right: 300, top: 0, bottom: 20, width: 200, height: 20, x: 100, y: 0 });
    f.root.querySelector('.dagger-menu-home').append(slider);
    const heard = [];
    slider.addEventListener('input', () => heard.push(['input', slider.value]));
    slider.addEventListener('change', () => heard.push(['change', slider.value]));
    const mouse = (type, clientX, buttons = 1) => {
      const event = new MouseEvent(type, { bubbles: true, cancelable: true, button: 0, buttons, clientX });
      slider.dispatchEvent(event);
      return event.defaultPrevented;
    };
    assert.equal(mouse('mousedown', 300), true, 'The press neither selects text nor waits on a handling the window lacks.');
    assert.equal(document.activeElement, slider);
    mouse('mousemove', 150);
    mouse('mousemove', 160);
    mouse('mouseup', 160, 0);
    assert.deepEqual(heard, [['input', '2'], ['input', '0.5'], ['change', '0.5']]);
    heard.length = 0;
    slider.dispatchEvent(new KeyboardEvent('keydown', { code: 'ArrowRight', key: 'ArrowRight', bubbles: true, cancelable: true }));
    slider.dispatchEvent(new KeyboardEvent('keydown', { code: 'End', key: 'End', bubbles: true, cancelable: true }));
    assert.deepEqual(heard, [['input', '1'], ['change', '1'], ['input', '2'], ['change', '2']]);
    // A release outside the window ends the drag at the next move: nothing follows the pointer after it.
    heard.length = 0;
    mouse('mousedown', 100);
    mouse('mousemove', 200, 0);
    mouse('mousemove', 300, 0);
    assert.deepEqual(heard, [['input', '0'], ['change', '0']]);
    // A press that is not on a slider is left alone.
    const elsewhere = new MouseEvent('mousedown', { bubbles: true, cancelable: true, button: 0 });
    f.root.querySelector('#dagger-menu-title').dispatchEvent(elsewhere);
    assert.equal(elsewhere.defaultPrevented, false);
  } finally { f.dispose(); }
});

test('the menus and the HUD select no text, while fields the player types in keep their selection', async () => {
  const css = await readFile(new URL('../../src/ui/styles.css', import.meta.url), 'utf8');
  assert.match(css, /\.dagger-hud, \.dagger-hud \* \{ -webkit-user-select: none; user-select: none; \}/);
  assert.match(css, /\.dagger-hud :is\(input:not\(\[type="range"\]\):not\(\[type="checkbox"\]\):not\(\[type="radio"\]\), textarea, \[contenteditable="true"\]\) \{ -webkit-user-select: text; user-select: text; \}/);
});

test('Quit asks first in the game menu when the game was played since it was kept, quits at once from the title, and shows only where the product can quit', () => {
  const f = fixture();
  try {
    const group = f.root.querySelector('.dagger-menu-home [aria-label="Quit"]');
    const titleQuit = f.root.querySelector('[data-testid="entry-quit"]');
    f.publish({ mode: 'title' });
    assert.equal(titleQuit.hidden, true, 'A product with no window of its own (a streamed game) offers no Quit.');
    f.publish({ mode: 'title', quit: { unsaved: false } });
    assert.equal(titleQuit.hidden, false);
    titleQuit.click();
    assert.deepEqual(f.actions.at(-1), { action: 'quit-game' });
    f.publish({ mode: 'playing', quit: { unsaved: false } });
    f.pressEscape();
    assert.equal(group.hidden, false);
    group.querySelector('[data-action="quit-game"]').click();
    assert.equal(f.root.querySelector('.dagger-confirm').open, false, 'A game kept as it stands quits without asking.');
    assert.deepEqual(f.actions.at(-1), { action: 'quit-game' });
    f.publish({ mode: 'modal', quit: { unsaved: true } });
    const count = f.actions.length;
    group.querySelector('[data-action="quit-game"]').click();
    assert.match(f.root.querySelector('.dagger-confirm').textContent, /Quit without saving\? Everything since your last save is lost\./);
    f.answer(false);
    assert.equal(f.actions.length, count);
    group.querySelector('[data-action="quit-game"]').click();
    f.answer(true);
    assert.deepEqual(f.actions.at(-1), { action: 'quit-game' });
    f.publish({ mode: 'modal', quit: null });
    assert.equal(group.hidden, true);
  } finally { f.dispose(); }
});

test('in-world notice board renders posted entries, sends notice-board-take on lead pickup, reflects picked-up state, and closes via button or Escape', () => {
  const f = fixture();
  try {
    const board = f.root.querySelector('.dagger-notice-board');
    assert.equal(board.hidden, true);

    const openSnapshot = {
      mode: 'modal',
      noticeBoard: {
        revision: '1',
        title: 'Charing Notice Board',
        townName: 'Charing',
        regionName: 'Daggerfall',
        authorityName: 'King Gothryd',
        status: null,
        entries: [
          {
            id: 'notice:dispatch:disp-1',
            kind: 'bounty',
            kindLabel: 'Bounty',
            heading: 'Courier Wanted: Daggerfall',
            body: 'Sealed dispatch bound for Daggerfall. Pays 175 gold.',
            lead: {
              kind: 'courier-delivery',
              actionLabel: 'Take dispatch (175g)',
              pickedUp: false,
              targetSummary: 'Deliver sealed dispatch to Daggerfall',
              rewardGold: 175,
            },
          },
          {
            id: 'notice:sign:1',
            kind: 'sign-rumor',
            kindLabel: 'Notice',
            heading: 'Public Broadsheet',
            body: 'Travelers speak of unrest along the northern roads.',
            lead: null,
          },
        ],
      },
    };
    f.publish(openSnapshot);
    assert.equal(board.hidden, false);
    assert.equal(board.querySelector('.dagger-notice-board-title').textContent, 'Charing Notice Board');
    assert.match(board.querySelector('.dagger-notice-board-meta').textContent, /Charing, Daggerfall · King Gothryd/);
    assert.equal(board.querySelectorAll('.dagger-notice-board-entry').length, 2);

    const takeButton = board.querySelector('.dagger-notice-board-take');
    assert.equal(takeButton.disabled, false);
    assert.equal(takeButton.textContent, 'Take dispatch (175g)');
    takeButton.click();
    assert.deepEqual(f.actions.at(-1), { action: 'notice-board-take', revision: '1', key: 'notice:dispatch:disp-1' });

    // Next snapshot reflects the picked-up lead and status message.
    f.publish({
      mode: 'modal',
      noticeBoard: {
        ...openSnapshot.noticeBoard,
        revision: '2',
        status: 'You take custody of the sealed dispatch.',
        entries: [
          {
            ...openSnapshot.noticeBoard.entries[0],
            lead: { ...openSnapshot.noticeBoard.entries[0].lead, actionLabel: 'Dispatch carried', pickedUp: true },
          },
          openSnapshot.noticeBoard.entries[1],
        ],
      },
    });
    assert.equal(board.querySelector('.dagger-notice-board-status').hidden, false);
    assert.match(board.querySelector('.dagger-notice-board-status').textContent, /sealed dispatch/);
    assert.equal(board.querySelector('.dagger-notice-board-take').disabled, true);
    assert.equal(board.querySelector('.dagger-notice-board-take').textContent, 'Dispatch carried');

    // Escape closes the notice board cleanly via notice-board-close.
    f.pressEscape();
    assert.deepEqual(f.actions.at(-1), { action: 'notice-board-close', revision: '2' });

    // Closing projection hides the board.
    f.publish({ mode: 'playing', noticeBoard: null });
    assert.equal(board.hidden, true);
  } finally { f.dispose(); }
});

test('retainer gear service page renders two-pane transfer with give, take, equip, unequip and refusals', () => {
  const f = fixture();
  try {
    const retainerProjection = {
      revision: '12:7:4',
      name: 'Alden',
      role: 'Companion',
      result: '',
      retainerItems: [
        {
          key: 'unique:501',
          label: 'Steel Broadsword',
          icon: null,
          iconTint: null,
          quantity: '1',
          maximumQuantity: 1,
          value: 120,
          weightKilograms: 2,
          currentCondition: 250,
          maximumCondition: 250,
          identified: true,
          enchanted: false,
          equippedSlots: ['right-hand'],
          equippedSlotLabels: ['Right hand'],
          canEquip: false,
          canUnequip: true,
          equipRefusal: null,
          transferRefusal: 'Unequip before taking.',
        },
        {
          key: 'unique:502',
          label: 'Iron Buckler',
          icon: null,
          iconTint: null,
          quantity: '1',
          maximumQuantity: 1,
          value: 45,
          weightKilograms: 1.5,
          currentCondition: 100,
          maximumCondition: 100,
          identified: true,
          enchanted: false,
          equippedSlots: [],
          equippedSlotLabels: [],
          canEquip: true,
          canUnequip: false,
          equipRefusal: null,
          transferRefusal: null,
        },
      ],
      playerItems: [
        {
          key: 'stack:arrows-1',
          label: 'Arrows',
          icon: null,
          iconTint: null,
          quantity: '12',
          maximumQuantity: 12,
          value: 1,
          weightKilograms: 0.1,
          currentCondition: 0,
          maximumCondition: 0,
          identified: true,
          enchanted: false,
          equippedSlots: [],
          equippedSlotLabels: [],
          canEquip: false,
          canUnequip: false,
          equipRefusal: null,
          transferRefusal: null,
        },
        {
          key: 'unique:101',
          label: 'Equipped Sword',
          icon: null,
          iconTint: null,
          quantity: '1',
          maximumQuantity: 1,
          value: 80,
          weightKilograms: 1.5,
          currentCondition: 100,
          maximumCondition: 100,
          identified: true,
          enchanted: false,
          equippedSlots: ['right-hand'],
          equippedSlotLabels: ['Right hand'],
          canEquip: false,
          canUnequip: false,
          equipRefusal: null,
          transferRefusal: 'Unequip that item before giving it.',
        },
      ],
    };

    f.publish({
      mode: 'modal',
      activation: {
        mode: 'talk',
        message: 'Talking to Alden.',
        applied: true,
        dialogue: {
          ...offering(['retainer', 'Gear']),
          revision: '1',
          targetLabel: 'Alden',
          greeting: 'Ready when you are.',
          tone: 'normal',
          question: null,
          reply: null,
          topics: [{ id: 'dismiss-party', label: 'Part ways here', group: 'services' }],
          diagnostics: [],
          retainer: retainerProjection,
        },
      },
    });

    f.openService('retainer');
    const panel = f.root.querySelector('.dagger-dialogue-retainer');
    assert.equal(panel.hidden, false);

    // Retainer pane shows equipped weapon (Unequip enabled, Take disabled with refusal) and unequipped shield (Equip & Take enabled).
    const swordRow = panel.querySelector('[data-transfer-item="unique:501"]');
    assert.ok(swordRow, 'Equipped weapon row rendered');
    assert.match(swordRow.textContent, /Equipped: Right hand/);
    assert.match(swordRow.textContent, /Unequip before taking\./);
    const unequipBtn = swordRow.querySelector('button[data-transfer-command="retainer-unequip"]');
    const swordTakeBtn = swordRow.querySelector('button[data-transfer-command="retainer-take"]');
    assert.equal(unequipBtn.disabled, false);
    assert.equal(swordTakeBtn.disabled, true);
    unequipBtn.click();
    assert.deepEqual(f.actions.at(-1), { action: 'retainer-unequip', revision: '12:7:4', item: 'unique:501' });

    const shieldRow = panel.querySelector('[data-transfer-item="unique:502"]');
    const equipBtn = shieldRow.querySelector('button[data-transfer-command="retainer-equip"]');
    const shieldTakeBtn = shieldRow.querySelector('button[data-transfer-command="retainer-take"]');
    assert.equal(equipBtn.disabled, false);
    assert.equal(shieldTakeBtn.disabled, false);
    equipBtn.click();
    assert.deepEqual(f.actions.at(-1), { action: 'retainer-equip', revision: '12:7:4', item: 'unique:502' });
    shieldTakeBtn.click();
    assert.deepEqual(f.actions.at(-1), { action: 'retainer-take', revision: '12:7:4', item: 'unique:502' });

    // Player pack pane shows stackable Arrows (Give with amount) and equipped sword (Give disabled with refusal).
    const arrowRow = panel.querySelector('[data-transfer-item="stack:arrows-1"]');
    const arrowInput = arrowRow.querySelector('input[type="number"]');
    assert.ok(arrowInput, 'Stack row has quantity stepper');
    arrowInput.value = '5';
    arrowInput.dispatchEvent(new Event('change', { bubbles: true }));
    arrowRow.querySelector('button[data-transfer-command="retainer-give"]').click();
    assert.deepEqual(f.actions.at(-1), { action: 'retainer-give', revision: '12:7:4', item: 'stack:arrows-1', amount: 5 });

    const equippedPlayerRow = panel.querySelector('[data-transfer-item="unique:101"]');
    assert.equal(equippedPlayerRow.querySelector('button[data-transfer-command="retainer-give"]').disabled, true);
    assert.match(equippedPlayerRow.textContent, /Unequip that item before giving it\./);

    // Status message updates cleanly.
    f.publish({
      mode: 'modal',
      activation: {
        mode: 'talk',
        message: 'Gave 5 × Arrows to Alden.',
        applied: true,
        dialogue: {
          ...offering(['retainer', 'Gear']),
          revision: '1',
          targetLabel: 'Alden',
          greeting: 'Ready when you are.',
          tone: 'normal',
          question: null,
          reply: null,
          topics: [{ id: 'dismiss-party', label: 'Part ways here', group: 'services' }],
          diagnostics: [],
          retainer: { ...retainerProjection, revision: '13:8:5', result: 'Gave 5 × Arrows to Alden.' },
        },
      },
    });
    assert.equal(panel.querySelector('.dagger-retainer-result').textContent, 'Gave 5 × Arrows to Alden.');
  } finally { f.dispose(); }
});

test('non-blocking near-actor comic speech bubbles render during play without opening modals or stealing focus', () => {
  const f = fixture();
  try {
    f.publish({
      mode: 'playing',
      speechBubbles: [
        {
          actorId: 401,
          speakerName: 'Baren Hawkwing',
          kind: 'kin-vendetta',
          text: 'You spilled our blood! House Hawkwing will have its due!',
          screenX: 0.42,
          screenY: 0.36,
          opacity: 1,
          offscreen: 'none',
          distanceMeters: 6.4,
        },
        {
          actorId: 402,
          speakerName: 'Dark Brotherhood Assassin',
          kind: 'assassin',
          text: 'A blood feud bought your death. The Brotherhood collects.',
          screenX: 0.88,
          screenY: 0.34,
          opacity: 0.75,
          offscreen: 'behind-right',
          distanceMeters: 9.2,
        },
      ],
    });

    const layer = f.root.querySelector('.dagger-speech-bubbles');
    assert.equal(layer.hidden, false);
    const cards = [...layer.querySelectorAll('.dagger-speech-bubble')];
    assert.equal(cards.length, 2);
    assert.equal(cards[0].dataset.actorId, '401');
    assert.equal(cards[0].dataset.kind, 'kin-vendetta');
    assert.equal(cards[0].dataset.offscreen, 'none');
    assert.equal(cards[0].querySelector('.dagger-speech-speaker').textContent, 'Baren Hawkwing');
    assert.match(cards[0].querySelector('.dagger-speech-text').textContent, /House Hawkwing/);
    assert.equal(cards[0].querySelector('.dagger-speech-distance').textContent, '6 m');
    assert.equal(cards[1].dataset.kind, 'assassin');
    assert.equal(cards[1].dataset.offscreen, 'behind-right');
    assert.equal(cards[1].style.opacity, '0.75');

    // No modal dialog opened and gameplay stays unpaused.
    assert.equal(f.root.querySelector('.dagger-dialogue').open, false);
    assert.equal(f.root.querySelector('.dagger-menu').open, false);

    // Bubbles hide cleanly when mode leaves playing or the projection empties.
    f.publish({ mode: 'playing', speechBubbles: [] });
    assert.equal(layer.hidden, true);
  } finally { f.dispose(); }
});
