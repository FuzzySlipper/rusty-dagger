import type { Send } from './host.js';
import type { DialogueProjection } from './projection.js';
import { createStepper } from './stepper.js';

/**
 * Daggerfall's stone-and-parchment shell for `RustyWorlds.Presentation.TalkPage`.
 * State arrives as `hud.worldsTalk`; actions claim `worlds.talk` (`worlds.talk.v1`).
 * Daggerfall conversation tone and temple gold donation controls accompany the topic list when
 * `hud.activation.dialogue` is present.
 */
export interface WorldsTalkTopicFacts {
  readonly id: string;
  readonly label: string;
  readonly words: string;
  readonly whyNot: string;
  readonly asked: boolean;
}

export interface WorldsTalkFacts {
  readonly who: string;
  readonly title: string;
  readonly chosen: number;
  readonly topics: readonly WorldsTalkTopicFacts[];
  readonly said: string;
  readonly keys: string;
}

export interface WorldsTalkRequest {
  readonly act: 'choose' | 'point' | 'back' | 'close';
  readonly who?: string;
  readonly line?: number;
  readonly id?: string;
  readonly words?: string;
}

export const WORLDS_TALK_INTENT = 'worlds.talk';
export const WORLDS_TALK_CONTRACT = 'worlds.talk.v1';

export interface WorldsTalkShell {
  readonly dialog: HTMLDialogElement;
  readonly open: () => boolean;
  readonly back: () => void;
  update(value: unknown, dialogue?: DialogueProjection | null): void;
  dispose(): void;
}

export function isWorldsTalkFacts(value: unknown): value is WorldsTalkFacts {
  if (typeof value !== 'object' || value === null) return false;
  const candidate = value as Record<string, unknown>;
  return typeof candidate.who === 'string' && typeof candidate.title === 'string'
    && typeof candidate.chosen === 'number' && Array.isArray(candidate.topics);
}

export function mountWorldsTalk(host: HTMLElement, ask: (request: WorldsTalkRequest) => void, send?: Send): WorldsTalkShell {
  const dialog = document.createElement('dialog');
  dialog.className = 'dagger-worlds-talk dagger-frame';
  dialog.dataset.skin = 'parchment';
  dialog.setAttribute('aria-labelledby', 'dagger-worlds-talk-title');

  const head = document.createElement('header');
  head.className = 'dagger-worlds-head';
  const title = document.createElement('h2');
  title.id = 'dagger-worlds-talk-title';
  title.className = 'dagger-frame-title';
  const leaveButton = document.createElement('button');
  leaveButton.type = 'button';
  leaveButton.textContent = 'Leave';
  leaveButton.addEventListener('click', () => ask({ act: 'close' }));
  head.append(title, leaveButton);

  const controls = document.createElement('div');
  controls.className = 'dagger-worlds-talk-controls';
  controls.hidden = true;

  const toneLabel = document.createElement('label');
  toneLabel.className = 'dagger-worlds-talk-control';
  toneLabel.textContent = 'Tone ';
  const toneSelect = document.createElement('select');
  toneSelect.className = 'dagger-worlds-talk-tone';
  toneSelect.setAttribute('aria-label', 'Conversation tone');
  toneLabel.append(toneSelect);

  const donation = document.createElement('div');
  donation.className = 'dagger-worlds-talk-donation';
  donation.hidden = true;
  const donationLabel = document.createElement('span');
  donationLabel.textContent = 'Donation (gold)';
  const donationAmount = createStepper('Donation in gold');
  donationAmount.limit(1, 2_147_483_647, 100);
  const donateButton = document.createElement('button');
  donateButton.type = 'button';
  donateButton.className = 'dagger-worlds-talk-donate';
  donateButton.textContent = 'Donate';
  donation.append(donationLabel, donationAmount.element, donateButton);

  controls.append(toneLabel, donation);

  const list = document.createElement('div');
  list.className = 'dagger-worlds-talk-topics dagger-panel';
  list.setAttribute('role', 'listbox');

  const said = document.createElement('p');
  said.className = 'dagger-worlds-said';
  said.setAttribute('role', 'status');
  const keys = document.createElement('p');
  keys.className = 'dagger-worlds-keys';

  dialog.append(head, controls, list, said, keys);
  host.append(dialog);

  let facts: WorldsTalkFacts | null = null;
  let activeDialogue: DialogueProjection | null = null;
  let speaker: string | null = null;
  let tonesKey = '';

  toneSelect.addEventListener('change', () => {
    if (activeDialogue && send) send({ action: 'dialogue-tone', revision: activeDialogue.revision, tone: toneSelect.value });
  });
  donateButton.addEventListener('click', () => {
    if (activeDialogue && send)
      send({ action: 'dialogue-topic', revision: activeDialogue.revision, topic: 'donate', amount: donationAmount.value() });
  });
  dialog.addEventListener('cancel', event => { event.preventDefault(); ask({ act: 'back' }); });

  return {
    dialog,
    open: () => dialog.open,
    back: () => { if (facts) ask({ act: 'back' }); },
    update(value, dialogue = null) {
      if (!isWorldsTalkFacts(value)) {
        facts = null;
        activeDialogue = null;
        speaker = null;
        if (dialog.open) dialog.close();
        return;
      }
      if (speaker !== value.who) {
        speaker = value.who;
        donationAmount.limit(1, 2_147_483_647, 100);
      }
      facts = value;
      activeDialogue = dialogue;
      title.textContent = value.title;

      const tones = dialogue?.tones ?? [];
      const hasDonate = Boolean(dialogue?.topics.some(topic => topic.id === 'donate'));
      toneLabel.hidden = tones.length === 0;
      if (tones.length > 0) {
        const nextTonesKey = tones.map(tone => `${tone.id}:${tone.label}`).join('\0');
        if (nextTonesKey !== tonesKey) {
          tonesKey = nextTonesKey;
          toneSelect.replaceChildren(...tones.map(tone => {
            const option = document.createElement('option');
            option.value = tone.id;
            option.textContent = tone.label;
            return option;
          }));
        }
        if (dialogue && toneSelect.value !== dialogue.tone) toneSelect.value = dialogue.tone;
      }
      donation.hidden = !hasDonate;
      controls.hidden = toneLabel.hidden && donation.hidden;

      list.replaceChildren();
      value.topics.forEach((topic, index) => {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = index === value.chosen ? 'dagger-worlds-topic is-chosen' : 'dagger-worlds-topic';
        if (topic.asked) button.classList.add('is-asked');
        if (topic.whyNot !== '') button.classList.add('is-disabled');
        button.dataset.talkTopic = topic.id;
        const prefix = topic.label ? `${topic.label}. ` : '';
        const suffix = topic.whyNot ? ` — ${topic.whyNot}` : topic.asked ? ' ✓' : '';
        button.textContent = `${prefix}${topic.words}${suffix}`;
        button.addEventListener('click', () => {
          if (topic.id === 'donate' && activeDialogue && send) {
            send({ action: 'dialogue-topic', revision: activeDialogue.revision, topic: 'donate', amount: donationAmount.value() });
          } else {
            ask({ act: 'choose', who: value.who, line: index, id: topic.id, words: topic.words });
          }
        });
        list.append(button);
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
