/**
 * Daggerfall's stone-and-parchment shell for `RustyWorlds.Presentation.JournalPage`.
 * State arrives as `hud.worldsJournal`; actions claim `worlds.journal` (`worlds.journal.v1`).
 */
export interface WorldsJournalLineFacts {
  readonly id: string;
  readonly name: string;
  readonly under: string;
}

export interface WorldsJournalTextFacts {
  readonly id: string;
  readonly revision: number;
  readonly title: string;
  readonly by: string;
  readonly words: string | null;
  readonly spot: number;
  readonly drawn: boolean;
  readonly own: boolean;
}

export interface WorldsJournalWritingFacts {
  readonly words: string;
  readonly most: number;
  readonly types: boolean;
  readonly isNew: boolean;
  readonly rows: readonly string[];
  readonly row: number;
  readonly column: number;
  readonly large: boolean;
}

export interface WorldsJournalFacts {
  readonly asked: number;
  readonly lines: readonly WorldsJournalLineFacts[] | null;
  readonly chosen: string | null;
  readonly kind: string;
  readonly asks: boolean;
  readonly back: boolean;
  readonly text: WorldsJournalTextFacts | null;
  readonly writing: WorldsJournalWritingFacts | null;
  readonly said: string;
  readonly keys: string;
}

export interface WorldsJournalRequest {
  readonly act: 'choose' | 'open' | 'turn' | 'new' | 'change' | 'shift' | 'remove' | 'type' | 'letter' | 'keep' | 'back' | 'close' | 'have' | 'want' | 'breaks';
  readonly number?: number;
  readonly id?: string;
  readonly steps?: number;
  readonly words?: string;
  readonly row?: number;
  readonly column?: number;
  readonly revision?: number;
  readonly where?: readonly number[];
}

export const WORLDS_JOURNAL_INTENT = 'worlds.journal';
export const WORLDS_JOURNAL_CONTRACT = 'worlds.journal.v1';

export interface WorldsJournalShell {
  readonly dialog: HTMLDialogElement;
  readonly open: () => boolean;
  readonly back: () => void;
  update(value: unknown): void;
  dispose(): void;
}

export function isWorldsJournalFacts(value: unknown): value is WorldsJournalFacts {
  if (typeof value !== 'object' || value === null) return false;
  const candidate = value as Record<string, unknown>;
  return typeof candidate.asked === 'number' && typeof candidate.kind === 'string'
    && typeof candidate.said === 'string' && typeof candidate.keys === 'string';
}

export function mountWorldsJournal(host: HTMLElement, ask: (request: WorldsJournalRequest) => void): WorldsJournalShell {
  const dialog = document.createElement('dialog');
  dialog.className = 'dagger-worlds-journal dagger-frame';
  dialog.dataset.skin = 'parchment';
  dialog.setAttribute('aria-labelledby', 'dagger-worlds-journal-title');

  const head = document.createElement('header');
  head.className = 'dagger-worlds-head';
  const title = document.createElement('h2');
  title.id = 'dagger-worlds-journal-title';
  title.className = 'dagger-frame-title';
  const backButton = document.createElement('button');
  backButton.type = 'button';
  backButton.textContent = 'Back';
  const closeButton = document.createElement('button');
  closeButton.type = 'button';
  closeButton.textContent = 'Close';
  head.append(title, backButton, closeButton);

  const list = document.createElement('div');
  list.className = 'dagger-worlds-journal-list dagger-panel';
  list.setAttribute('role', 'listbox');

  const reading = document.createElement('section');
  reading.className = 'dagger-worlds-journal-reading';
  const by = document.createElement('p');
  by.className = 'dagger-book-author';
  const sheet = document.createElement('div');
  sheet.className = 'dagger-worlds-journal-sheet';
  const pages = document.createElement('div');
  pages.className = 'dagger-book-controls';
  const prevButton = document.createElement('button');
  prevButton.type = 'button';
  prevButton.textContent = 'Previous page';
  const pageCount = document.createElement('span');
  pageCount.className = 'dagger-worlds-journal-page';
  const nextButton = document.createElement('button');
  nextButton.type = 'button';
  nextButton.textContent = 'Next page';
  pages.append(prevButton, pageCount, nextButton);
  reading.append(by, sheet, pages);

  const writing = document.createElement('section');
  writing.className = 'dagger-worlds-journal-writing';
  const draft = document.createElement('textarea');
  draft.setAttribute('aria-label', 'Journal note');
  const writeActs = document.createElement('div');
  writeActs.className = 'dagger-worlds-acts';
  const keepButton = document.createElement('button');
  keepButton.type = 'button';
  keepButton.textContent = 'Keep note';
  const cancelWrite = document.createElement('button');
  cancelWrite.type = 'button';
  cancelWrite.textContent = 'Cancel';
  writeActs.append(keepButton, cancelWrite);
  writing.append(draft, writeActs);

  const foot = document.createElement('footer');
  foot.className = 'dagger-worlds-foot';
  const said = document.createElement('p');
  said.className = 'dagger-worlds-said';
  said.setAttribute('role', 'status');
  const acts = document.createElement('div');
  acts.className = 'dagger-worlds-acts';
  const readButton = document.createElement('button');
  readButton.type = 'button';
  readButton.textContent = 'Read';
  const freshButton = document.createElement('button');
  freshButton.type = 'button';
  freshButton.textContent = 'New note';
  const editButton = document.createElement('button');
  editButton.type = 'button';
  editButton.textContent = 'Edit note';
  const removeButton = document.createElement('button');
  removeButton.type = 'button';
  removeButton.textContent = 'Remove';
  acts.append(readButton, freshButton, editButton, removeButton);
  const keys = document.createElement('p');
  keys.className = 'dagger-worlds-keys';
  foot.append(said, acts, keys);

  dialog.append(head, list, reading, writing, foot);
  host.append(dialog);

  let facts: WorldsJournalFacts | null = null;
  let sent = 0;
  let cachedWords = '';
  let cachedRevision: number | null = null;
  let cachedStarts: number[] = [0];
  let sentBreaksRevision: number | null = null;
  const pageStarts = (words: string): number[] => {
    const starts = [0];
    let index = words.indexOf('\f');
    while (index >= 0) {
      const next = index + 1;
      if (next > starts[starts.length - 1]! && next <= words.length) starts.push(next);
      index = words.indexOf('\f', next);
    }
    return starts;
  };
  const pageAt = (starts: readonly number[], spot: number): number => {
    let page = 0;
    while (page + 1 < starts.length && starts[page + 1]! <= spot) page++;
    return page;
  };
  const onPage = (words: string, starts: readonly number[], page: number): string =>
    words.slice(starts[page] ?? 0, starts[page + 1] ?? words.length).replace(/^[\f\n ]+|[\f\n ]+$/g, '');
  const send = (act: WorldsJournalRequest['act'], extra: Partial<WorldsJournalRequest> = {}): void => {
    if (facts) ask({ act, number: ++sent, ...extra });
  };

  backButton.addEventListener('click', () => send('back'));
  closeButton.addEventListener('click', () => send('close'));
  prevButton.addEventListener('click', () => send('turn', { steps: -1 }));
  nextButton.addEventListener('click', () => send('turn', { steps: 1 }));
  readButton.addEventListener('click', () => send('open'));
  freshButton.addEventListener('click', () => send('new'));
  editButton.addEventListener('click', () => send('change'));
  removeButton.addEventListener('click', () => send('remove'));
  keepButton.addEventListener('click', () => send('keep'));
  cancelWrite.addEventListener('click', () => send('back'));
  draft.addEventListener('input', () => send('type', { words: draft.value }));
  dialog.addEventListener('cancel', event => { event.preventDefault(); send('back'); });

  return {
    dialog,
    open: () => dialog.open,
    back: () => send('back'),
    update(value) {
      if (!isWorldsJournalFacts(value)) {
        facts = null;
        cachedWords = '';
        cachedRevision = null;
        cachedStarts = [0];
        sentBreaksRevision = null;
        if (dialog.open) dialog.close();
        return;
      }
      facts = value;
      if (value.asked > sent) sent = value.asked;
      const text = value.text;
      if (text) {
        if (text.words !== null && cachedRevision !== text.revision) {
          cachedWords = text.words;
          cachedRevision = text.revision;
          cachedStarts = pageStarts(cachedWords);
          sentBreaksRevision = text.revision;
          ask({ act: 'have', revision: text.revision });
          ask({ act: 'breaks', revision: text.revision, where: cachedStarts });
        } else if (text.words === null && cachedRevision !== text.revision) {
          ask({ act: 'want' });
        } else if (!text.drawn && cachedRevision === text.revision && sentBreaksRevision !== text.revision) {
          sentBreaksRevision = text.revision;
          ask({ act: 'breaks', revision: text.revision, where: cachedStarts });
        }
      } else {
        cachedWords = '';
        cachedRevision = null;
        cachedStarts = [0];
        sentBreaksRevision = null;
      }
      title.textContent = text?.title ?? (value.writing ? (value.writing.isNew ? 'New note' : 'Edit note') : 'Journal');
      backButton.hidden = !value.back;
      list.hidden = value.lines === null;
      if (value.lines !== null) {
        list.replaceChildren();
        let heading = '';
        for (const line of value.lines) {
          if (line.under !== heading) {
            heading = line.under;
            const label = document.createElement('h3');
            label.className = 'dagger-worlds-under';
            label.textContent = heading;
            list.append(label);
          }
          const row = document.createElement('button');
          row.type = 'button';
          row.className = line.id === value.chosen ? 'dagger-worlds-line is-chosen' : 'dagger-worlds-line';
          row.dataset.journalId = line.id;
          row.textContent = line.name;
          row.addEventListener('click', () => (facts?.chosen === line.id ? send('open') : send('choose', { id: line.id })));
          list.append(row);
        }
      }
      reading.hidden = text === null;
      if (text) {
        by.hidden = text.by === '';
        by.textContent = text.by ? `By ${text.by}` : '';
        const currentPage = pageAt(cachedStarts, text.spot);
        sheet.textContent = onPage(cachedWords, cachedStarts, currentPage);
        pages.hidden = cachedStarts.length <= 1;
        prevButton.disabled = currentPage <= 0;
        nextButton.disabled = currentPage >= cachedStarts.length - 1;
        pageCount.textContent = cachedStarts.length > 1 ? `Page ${currentPage + 1} of ${cachedStarts.length}` : '';
      }
      writing.hidden = value.writing === null;
      if (value.writing) {
        draft.maxLength = value.writing.most;
        if (draft.value !== value.writing.words) draft.value = value.writing.words;
      }
      acts.hidden = value.writing !== null;
      const kind = text ? (text.own ? 'note' : 'text') : value.kind;
      readButton.hidden = text !== null || kind === '' || kind === 'mark';
      freshButton.hidden = text !== null;
      editButton.hidden = kind !== 'note';
      removeButton.hidden = text !== null || (kind !== 'note' && kind !== 'mark');
      removeButton.textContent = value.asks ? 'Confirm remove' : 'Remove';
      said.textContent = value.said;
      keys.textContent = value.keys;
      if (!dialog.open) dialog.showModal();
    },
    dispose() {
      dialog.remove();
    },
  };
}
