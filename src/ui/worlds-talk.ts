/**
 * Daggerfall's stone-and-parchment shell for `RustyWorlds.Presentation.TalkPage`.
 * State arrives as `hud.worldsTalk`; actions claim `worlds.talk` (`worlds.talk.v1`).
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
  update(value: unknown): void;
  dispose(): void;
}

export function isWorldsTalkFacts(value: unknown): value is WorldsTalkFacts {
  if (typeof value !== 'object' || value === null) return false;
  const candidate = value as Record<string, unknown>;
  return typeof candidate.who === 'string' && typeof candidate.title === 'string'
    && typeof candidate.chosen === 'number' && Array.isArray(candidate.topics);
}

export function mountWorldsTalk(host: HTMLElement, ask: (request: WorldsTalkRequest) => void): WorldsTalkShell {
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

  const list = document.createElement('div');
  list.className = 'dagger-worlds-talk-topics dagger-panel';
  list.setAttribute('role', 'listbox');

  const said = document.createElement('p');
  said.className = 'dagger-worlds-said';
  said.setAttribute('role', 'status');
  const keys = document.createElement('p');
  keys.className = 'dagger-worlds-keys';

  dialog.append(head, list, said, keys);
  host.append(dialog);

  let facts: WorldsTalkFacts | null = null;
  dialog.addEventListener('cancel', event => { event.preventDefault(); ask({ act: 'back' }); });

  return {
    dialog,
    open: () => dialog.open,
    back: () => { if (facts) ask({ act: 'back' }); },
    update(value) {
      if (!isWorldsTalkFacts(value)) {
        facts = null;
        if (dialog.open) dialog.close();
        return;
      }
      facts = value;
      title.textContent = value.title;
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
        button.addEventListener('click', () => ask({ act: 'choose', who: value.who, line: index, id: topic.id, words: topic.words }));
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
