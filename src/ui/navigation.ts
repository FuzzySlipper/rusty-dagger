import type { RustyApplicationInterfaceInputObservation, RustyApplicationUiContext } from '@rusty-engine/product-ui';

/**
 * The one owner of keyboard and controller navigation in game UI.
 *
 * Every surface that takes the cursor registers here: the menu, the dialogue, the death and title
 * screens, the questions the product asks, the confirmation. The topmost open surface is the
 * focus scope. Inside it the controller's directions and the keyboard's arrows move focus to the
 * nearest control in that direction, so lists and slot grids both work with no surface keeping a
 * controller table of its own. Accept presses the focused control, Back and Escape go to the
 * surface, the shoulder buttons step a surface's panels, and the triggers (or Page Up and Page
 * Down) turn the pages of whatever the surface shows, as a book or a list of quests.
 *
 * A control that uses the directions itself, as a map the player pans, claims them: navigation
 * first offers each direction to the focused control as a cancellable `dagger-direction` event, and
 * Back as a cancellable `dagger-back` event, and moves focus or steps back only when nothing claimed it.
 *
 * A focused `<select>` or number field takes left and right as a change of its value, so a
 * controller can operate the choices and amounts game UI still draws with native controls; accept
 * on a select opens its list (`select-list.ts`).
 */
export interface NavigationSurface {
  /** Diagnostic name; also the `data-nav-surface` the root carries. */
  readonly name: string;
  readonly root: HTMLElement;
  /** Higher layers sit above lower ones when several are open. */
  readonly layer: number;
  isOpen(): boolean;
  /**
   * Escape, or the controller's Back. A surface without it is a question the product needs an
   * answer to: Escape and Back leave it alone.
   */
  back?(source: 'escape' | 'controller'): void;
  /** The shoulder buttons: step to the previous or next panel. */
  panel?(direction: -1 | 1): void;
  /** The triggers, or Page Up and Page Down: turn a page of what the surface shows. */
  page?(direction: -1 | 1): void;
  /** What turning a page does here now ("Pages", "Zoom"), or null when it does nothing. */
  pageHint?(): string | null;
  /**
   * A surface with a navigation of its own, as the Engine's options menu has: while it is topmost the keys go past this
   * one, and what the controller does is handed to it.
   */
  controller?(observation: RustyApplicationInterfaceInputObservation): void;
  /** The control that takes focus when the surface opens, when its first control is not it. */
  initialFocus?(): HTMLElement | null;
}

export interface Navigation {
  register(surface: NavigationSurface): () => void;
  /** The open surface navigation acts in, or null in play. */
  topmost(): NavigationSurface | null;
  /** Re-read which surfaces are open; focus moves into one that has just become topmost. */
  refresh(): void;
  /** Move focus as a direction would. Exposed for surfaces that map their own keys. */
  move(direction: Direction): void;
  dispose(): void;
}

export type Direction = 'up' | 'down' | 'left' | 'right';

export const FOCUSABLE = 'button:not(:disabled),select:not(:disabled),input:not(:disabled),textarea:not(:disabled),a[href],summary,[tabindex="0"]';

/** The Engine's normalized controller identities, read in the standard gamepad layout. */
export const CONTROLLER = Object.freeze({
  accept: 'button-0', back: 'button-1', menu: 'button-9',
  previousPanel: 'button-4', nextPanel: 'button-5', previousPage: 'button-6', nextPage: 'button-7',
  up: 'button-12', down: 'button-13', left: 'button-14', right: 'button-15',
  horizontalAxis: 'axis-0', verticalAxis: 'axis-1', axisThreshold: 0.55,
});

const ARROWS: Readonly<Record<string, Direction>> = { ArrowUp: 'up', ArrowDown: 'down', ArrowLeft: 'left', ArrowRight: 'right' };
const TEXT_ENTRY = 'input:not([type="number"]):not([type="range"]):not([type="checkbox"]):not([type="radio"]),textarea,[contenteditable="true"]';

/** The event a focused control receives before a direction moves focus away from it. */
export const DIRECTION_EVENT = 'dagger-direction';
/** The event a focused control receives before Back leaves its surface. */
export const BACK_EVENT = 'dagger-back';

/** Offer a direction (or Back) to the focused control; true when it claimed it. */
function claimed(name: string, detail?: Direction): boolean {
  const active = document.activeElement;
  if (!(active instanceof Element)) return false;
  // The event is made by the element's own window, as a document hosted in another realm needs.
  const Event = active.ownerDocument.defaultView?.CustomEvent ?? CustomEvent;
  return !active.dispatchEvent(new Event(name, { detail, bubbles: true, cancelable: true }));
}

export interface NavigationOptions {
  /** Escape or Back with no surface open: the product's play-time Escape. */
  readonly onPlayEscape?: () => void;
  /** A controller button no surface claimed, for surface-independent shortcuts. */
  readonly onButton?: (button: string) => void;
  /** Takes a controller press before navigation does, as a playing cinematic does. */
  readonly captureButton?: (button: string) => boolean;
  /** The controller's accept on a text field: a pad cannot type, so this opens a way to (the letter picker). */
  readonly editText?: (field: HTMLInputElement | HTMLTextAreaElement) => void;
}

export function mountNavigation(shell: HTMLElement, context: RustyApplicationUiContext, options: NavigationOptions = {}): Navigation {
  const surfaces: NavigationSurface[] = [];
  const lastFocus = new Map<NavigationSurface, HTMLElement>();
  const returnFocus = new Map<NavigationSurface, HTMLElement | null>();
  let current: NavigationSurface | null = null;
  let held: { horizontal: number; vertical: number } = { horizontal: 0, vertical: 0 };
  let device: 'keyboard' | 'controller' = 'keyboard';
  // Hints name the controls of the device in use for what the topmost surface accepts. They sit
  // inside that surface, because a modal dialog draws in the top layer above anything outside it.
  const hints = document.createElement('p');
  hints.className = 'dagger-input-hints';
  hints.setAttribute('aria-hidden', 'true');
  const drawHints = (): void => {
    const top = topmost();
    if (top === null || top.controller) { hints.remove(); return; }
    const page = top.pageHint?.() ?? null;
    const parts = device === 'controller'
      ? [['A', 'Select'], ...(top.back ? [['B', 'Back']] : []), ...(top.panel ? [['LB / RB', 'Panels']] : []), ...(page ? [['LT / RT', page]] : [])]
      : [['Enter', 'Select'], ...(top.back ? [['Esc', 'Back']] : []), ['Tab', 'Next'], ...(page ? [['PgUp / PgDn', page]] : [])];
    const text = parts.map(([key, label]) => `${key} ${label}`).join(' · ');
    if (hints.textContent !== text) hints.replaceChildren(...parts.flatMap(([key, label], index) => {
      const glyph = document.createElement('kbd'); glyph.textContent = key!;
      return [...(index > 0 ? [' · '] : []), glyph, ` ${label}`];
    }));
    hints.dataset.device = device;
    if (hints.parentElement !== top.root) top.root.append(hints);
  };
  const useDevice = (next: 'keyboard' | 'controller'): void => {
    shell.classList.toggle('controller-navigation', next === 'controller');
    // While keys or a controller move focus, the pointer's hover is not drawn: only the focused control
    // is lit, so a button left under a still cursor never looks like the one Enter would press.
    shell.classList.add('keyed-navigation');
    if (next !== device) { device = next; drawHints(); }
  };

  const open = (): NavigationSurface[] => surfaces.filter(surface => surface.isOpen()).sort((a, b) => b.layer - a.layer);
  const topmost = (): NavigationSurface | null => open()[0] ?? null;
  const visible = (element: HTMLElement): boolean => element.getClientRects().length > 0 || !hasLayout();
  // A closed disclosure keeps its contents laid out but unseen, so only its summary can take focus.
  const folded = (element: HTMLElement): boolean => element.closest('details:not([open]) > :not(summary)') !== null;
  const focusables = (scope: HTMLElement): HTMLElement[] =>
    Array.from(scope.querySelectorAll<HTMLElement>(FOCUSABLE)).filter(element => visible(element) && !element.closest('[hidden]') && !folded(element));

  /** A control focus can land on now: connected, inside the surface, enabled and not in a hidden part of it. */
  const usable = (surface: NavigationSurface, element: HTMLElement | null | undefined): element is HTMLElement =>
    element != null && element.isConnected && surface.root.contains(element) && element.matches(FOCUSABLE)
      && !element.closest('[hidden]') && visible(element);
  const focusInto = (surface: NavigationSurface): void => {
    const remembered = lastFocus.get(surface);
    const preferred = [remembered, surface.initialFocus?.(), surface.root.querySelector<HTMLElement>('[autofocus]')];
    const target = preferred.find(candidate => usable(surface, candidate)) ?? focusables(surface.root)[0] ?? null;
    target?.focus({ preventScroll: false });
  };

  const refresh = (): void => {
    const top = topmost();
    drawHints();
    if (top?.controller) { current = top; return; }
    // The same surface can lose its focused control, as when one of several stacked messages is
    // dismissed; focus goes back into it rather than being left on nothing.
    if (top === current) {
      if (top !== null && !top.root.contains(document.activeElement)) focusInto(top);
      return;
    }
    const previous = current;
    current = top;
    // A surface that closes gives focus back to what held it before it opened, when that is
    // still on screen; a surface that opens takes focus unless focus is already inside it.
    if (previous && !previous.isOpen()) {
      const back = returnFocus.get(previous);
      returnFocus.delete(previous);
      if (top === null && back?.isConnected) back.focus({ preventScroll: true });
    }
    if (top && !top.root.contains(document.activeElement)) {
      if (!returnFocus.has(top)) returnFocus.set(top, document.activeElement instanceof HTMLElement ? document.activeElement : null);
      focusInto(top);
    }
  };

  const onFocusIn = (event: FocusEvent): void => {
    const target = event.target instanceof HTMLElement ? event.target : null;
    if (!target) return;
    for (const surface of surfaces) if (surface.root.contains(target)) lastFocus.set(surface, target);
    // What the page keys do can follow focus, as from a journal's quests to its book.
    drawHints();
  };

  const move = (direction: Direction): void => {
    const scope = topmost()?.root;
    if (!scope) return;
    if (scope.contains(document.activeElement) && claimed(DIRECTION_EVENT, direction)) return;
    const items = focusables(scope);
    if (items.length === 0) return;
    const active = document.activeElement instanceof HTMLElement && scope.contains(document.activeElement) ? document.activeElement : null;
    if (!active) { items[direction === 'up' || direction === 'left' ? items.length - 1 : 0]?.focus(); return; }
    // A control the page cannot focus (the window's Servo focuses no SVG element) is passed over for the next nearest.
    for (let pool = items; ;) {
      const candidate = nearest(active, pool, direction);
      if (!candidate) { active.focus(); return; }
      // Entering a row of tabs from outside it lands on the tab that is shown, not the nearest one.
      const tablist = candidate.matches('[role="tab"]') ? candidate.closest('[role="tablist"]') : null;
      const next = tablist && !tablist.contains(active) ? tablist.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]') ?? candidate : candidate;
      next.focus();
      if (document.activeElement !== active) return;
      pool = pool.filter(item => item !== candidate && item !== next);
    }
  };

  /** A focused choice or amount takes left and right as a change of its value. */
  const adjust = (direction: -1 | 1): boolean => {
    const active = document.activeElement;
    if (active instanceof HTMLSelectElement && !active.disabled && active.options.length > 0) {
      const next = Math.min(active.options.length - 1, Math.max(0, active.selectedIndex + direction));
      if (next !== active.selectedIndex) {
        active.selectedIndex = next;
        active.dispatchEvent(new Event('input', { bubbles: true }));
        active.dispatchEvent(new Event('change', { bubbles: true }));
      }
      return true;
    }
    if (active instanceof HTMLInputElement && !active.disabled && (active.type === 'number' || active.type === 'range')) {
      const before = active.value;
      try { if (direction > 0) active.stepUp(); else active.stepDown(); } catch { return true; }
      if (active.value !== before) {
        active.dispatchEvent(new Event('input', { bubbles: true }));
        active.dispatchEvent(new Event('change', { bubbles: true }));
      }
      return true;
    }
    return false;
  };

  const back = (source: 'escape' | 'controller'): void => {
    const top = topmost();
    if (top?.root.contains(document.activeElement) && claimed(BACK_EVENT)) return;
    if (top) top.back?.(source);
    else options.onPlayEscape?.();
  };

  const onKeyDown = (event: KeyboardEvent): void => {
    if (event.defaultPrevented) return;
    useDevice('keyboard');
    const top = topmost();
    if (top?.controller) return;
    if (event.code === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      if (!event.repeat) back('escape');
      return;
    }
    if (!top) return;
    const target = event.target instanceof Element ? event.target : null;
    if (event.code === 'Tab') {
      // Tab stays inside the surface that holds the cursor, as a modal dialog's focus does.
      const items = focusables(top.root);
      const index = items.indexOf(document.activeElement as HTMLElement);
      if (index < 0 || (!event.shiftKey && index === items.length - 1) || (event.shiftKey && index === 0)) {
        event.preventDefault();
        event.stopPropagation();
        items[event.shiftKey ? items.length - 1 : 0]?.focus();
      }
      return;
    }
    if (event.ctrlKey || event.altKey || event.metaKey || target?.closest(`${TEXT_ENTRY},select`)) return;
    if ((event.code === 'PageUp' || event.code === 'PageDown') && top.page && top.pageHint?.()) {
      event.preventDefault();
      top.page(event.code === 'PageUp' ? -1 : 1);
      return;
    }
    const direction = ARROWS[event.code];
    if (direction === undefined || !top.root.contains(target)) return;
    if ((direction === 'left' || direction === 'right') && target?.matches('input[type="number"],input[type="range"]')) return;
    event.preventDefault();
    move(direction);
  };

  const press = (button: string): void => {
    if (options.captureButton?.(button)) return;
    const top = topmost();
    if (button === CONTROLLER.accept && top) {
      const active = document.activeElement instanceof HTMLElement && top.root.contains(document.activeElement) ? document.activeElement : null;
      if (!active || !active.matches(FOCUSABLE)) { move('down'); return; }
      if (active.matches(TEXT_ENTRY)) {
        if (active instanceof HTMLInputElement || active instanceof HTMLTextAreaElement) options.editText?.(active);
        return;
      }
      active.click();
    } else if (button === CONTROLLER.back && top) back('controller');
    else if ((button === CONTROLLER.previousPanel || button === CONTROLLER.nextPanel) && top?.panel)
      top.panel(button === CONTROLLER.previousPanel ? -1 : 1);
    else if ((button === CONTROLLER.previousPage || button === CONTROLLER.nextPage) && top?.page && top.pageHint?.())
      top.page(button === CONTROLLER.previousPage ? -1 : 1);
    else if (top && (button === CONTROLLER.up || button === CONTROLLER.down)) move(button === CONTROLLER.up ? 'up' : 'down');
    else if (top && (button === CONTROLLER.left || button === CONTROLLER.right)) {
      if (!adjust(button === CONTROLLER.left ? -1 : 1)) move(button === CONTROLLER.left ? 'left' : 'right');
    } else options.onButton?.(button);
  };

  const unsubscribe = context.input?.subscribe(observation => {
    useDevice('controller');
    const owner = topmost();
    if (owner?.controller) { owner.controller(observation); return; }
    const { fact } = observation;
    if (fact.kind === 'controller-axis' && (fact.axis === CONTROLLER.verticalAxis || fact.axis === CONTROLLER.horizontalAxis)) {
      const vertical = fact.axis === CONTROLLER.verticalAxis;
      const sign = Math.abs(fact.value) < CONTROLLER.axisThreshold ? 0 : Math.sign(fact.value);
      const previous = vertical ? held.vertical : held.horizontal;
      held = vertical ? { ...held, vertical: sign } : { ...held, horizontal: sign };
      if (sign === 0 || sign === previous || !topmost()) return;
      if (vertical) move(sign < 0 ? 'up' : 'down');
      else if (!adjust(sign < 0 ? -1 : 1)) move(sign < 0 ? 'left' : 'right');
      return;
    }
    if (fact.kind === 'controller-button' && fact.edge === 'pressed') press(fact.button);
  }) ?? null;

  const onBlur = (): void => { held = { horizontal: 0, vertical: 0 }; };
  const onPointerMove = (event: PointerEvent): void => {
    if (event.movementX !== 0 || event.movementY !== 0) shell.classList.remove('keyed-navigation');
  };
  document.addEventListener('keydown', onKeyDown, true);
  document.addEventListener('focusin', onFocusIn);
  window.addEventListener('blur', onBlur);
  document.addEventListener('pointermove', onPointerMove, true);

  return {
    register(surface) {
      surface.root.dataset.navSurface = surface.name;
      surfaces.push(surface);
      return () => {
        const index = surfaces.indexOf(surface);
        if (index >= 0) surfaces.splice(index, 1);
        lastFocus.delete(surface);
        returnFocus.delete(surface);
        if (current === surface) current = null;
      };
    },
    topmost,
    refresh,
    move,
    dispose() {
      unsubscribe?.();
      document.removeEventListener('keydown', onKeyDown, true);
      document.removeEventListener('focusin', onFocusIn);
      window.removeEventListener('blur', onBlur);
      document.removeEventListener('pointermove', onPointerMove, true);
      hints.remove();
      surfaces.length = 0;
    },
  };
}

/** Whether the page lays anything out; a DOM with no layout navigates in document order. */
function hasLayout(): boolean {
  return document.documentElement.getBoundingClientRect().width > 0;
}

/**
 * The control nearest `from` in a direction: the closest centre ahead of it, with distance across
 * the direction (to the control's nearer edge) weighted so a control in line wins over a nearer
 * one off to the side. A control that begins past the focused one's edge is preferred to one that
 * only has its centre ahead, so a wide control just below never takes "right" from the one beside
 * the focus, nor a small one the focus overlaps. With no layout, up and left are the previous
 * control in document order and down and right the next.
 */
function nearest(from: HTMLElement, items: readonly HTMLElement[], direction: Direction): HTMLElement | null {
  const index = items.indexOf(from);
  if (!hasLayout()) {
    const step = direction === 'up' || direction === 'left' ? -1 : 1;
    return items[(index + step + items.length) % items.length] ?? null;
  }
  const origin = from.getBoundingClientRect();
  const ox = origin.left + origin.width / 2, oy = origin.top + origin.height / 2;
  let best: HTMLElement | null = null, bestClear: HTMLElement | null = null;
  let bestScore = Infinity, bestClearScore = Infinity;
  for (const item of items) {
    if (item === from) continue;
    const rect = item.getBoundingClientRect();
    const x = rect.left + rect.width / 2, y = rect.top + rect.height / 2;
    const along = direction === 'up' ? oy - y : direction === 'down' ? y - oy : direction === 'left' ? ox - x : x - ox;
    if (along <= 1) continue;
    // Across is the gap between the two controls' spans, nothing when they overlap: a wide row the
    // focus sits over counts as in line, and from a wide control every control under it does, so the
    // first of them (in document order) is where a row is entered rather than whichever sits under
    // the wide control's middle.
    const across = direction === 'up' || direction === 'down'
      ? Math.max(0, rect.left - origin.right, origin.left - rect.right) : Math.max(0, rect.top - origin.bottom, origin.top - rect.bottom);
    const score = along + across * 3;
    if (score < bestScore) { bestScore = score; best = item; }
    // Clear of the origin: it begins past the origin's edge in the direction (a pixel of border aside).
    const clear = direction === 'up' ? rect.bottom <= origin.top + 1 : direction === 'down' ? rect.top >= origin.bottom - 1
      : direction === 'left' ? rect.right <= origin.left + 1 : rect.left >= origin.right - 1;
    if (clear && score < bestClearScore) { bestClearScore = score; bestClear = item; }
  }
  if (bestClear) return bestClear;
  if (best) return best;
  // Past the last control in a direction, a vertical list wraps the way the old menu cycling did.
  if (direction === 'up' || direction === 'down') return items[(index + (direction === 'up' ? -1 : 1) + items.length) % items.length] ?? null;
  return null;
}
