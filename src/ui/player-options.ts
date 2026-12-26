import { readPlayerOptions, type PageOptions } from '@rusty-engine/options-menu';
import type { RustyApplicationUiContext } from '@rusty-engine/product-ui';

/**
 * The layout every screen is designed for at UI scale 1: a 1920x1080 window in CSS pixels. At 4K with
 * the operating system at 200% the window is still 1920x1080 CSS pixels, so the scale stays 1 and the
 * kit's 2x art lands one image pixel per device pixel.
 */
export const REFERENCE_WIDTH = 1920;
export const REFERENCE_HEIGHT = 1080;
const LEAST_FIT = .5;
const LARGEST_FIT = 3;

/**
 * The scale at which the reference layout fits the window. It is cut to a thousandth so it never
 * overflows by a rounding error.
 */
export function windowFit(width: number, height: number): number {
  if (!(width > 0) || !(height > 0)) return 1;
  const fit = Math.min(width / REFERENCE_WIDTH, height / REFERENCE_HEIGHT);
  // A tiny epsilon keeps an exact fit (3840/1920 = 2) from rounding down.
  return Math.min(LARGEST_FIT, Math.max(LEAST_FIT, Math.floor(fit * 1000 + 1e-9) / 1000));
}

/** The keys and buttons the player's actions are on, for prompts and for the page's own hotkeys. */
export interface PlayerKeys {
  /** The name of an action's key, or of its controller button; null when it has none. */
  label(action: string, device: 'keyboard' | 'controller'): string | null;
  /** What an action is called, as the options menu calls it. */
  name(action: string): string;
  /** The actions a key or mouse press makes. */
  pressed(event: KeyboardEvent | PointerEvent): readonly { readonly id: string; readonly group: string }[];
  /** Changes whenever any of these does, for a panel that redraws by revision. */
  revision(): string;
}

export interface PlayerOptionsHost {
  /** The Engine's options as the page reads them, which the options menu shares. */
  readonly page: PageOptions;
  readonly keys: PlayerKeys;
  /** Reads the options again, as after a session declared its own. */
  refresh(): void;
  dispose(): void;
}

/** The Engine's names for a DOM event's key, by its place on the keyboard (`KeyG` is `key-g`), or mouse button. */
function controlOf(event: KeyboardEvent | PointerEvent): string {
  if (!('code' in event)) return ['mouse-primary', 'mouse-middle', 'mouse-secondary', 'mouse-back', 'mouse-forward'][event.button] ?? '';
  return /^F\d+$/u.test(event.code) ? event.code.toLowerCase() : event.code.replace(/([a-z])([A-Z0-9])/gu, '$1-$2').toLowerCase();
}

/**
 * The player's options as the page uses them. The Engine keeps the interface size the player chose; here it is a size
 * against the window's own fit, so 100% fills any window as the screens were laid out.
 */
export function mountPlayerOptions(context: RustyApplicationUiContext): PlayerOptionsHost {
  let size = 1;
  let fit = windowFit(window.innerWidth, window.innerHeight);
  const apply = (): void => { if (context.ui.active() && context.ui.scale() !== size * fit) context.ui.setScale(size * fit); };
  const onResize = (): void => { fit = windowFit(window.innerWidth, window.innerHeight); apply(); };
  // Before the options' own listener, which then sizes the interface against the new fit.
  window.addEventListener('resize', onResize);
  apply();
  const page = readPlayerOptions({ ui: {
    ...context.ui,
    active: () => context.ui.active(),
    scale: () => context.ui.scale() === size * fit ? size : context.ui.scale() / fit,
    setScale: (scale: number) => { size = scale; apply(); },
  } });
  const actions = () => page.catalogue()?.actions ?? [];
  let revision = '';
  const unsubscribe = page.subscribe(catalogue => { revision = JSON.stringify(catalogue.actions.map(action => [action.id, action.label, action.now])); });
  return {
    page,
    keys: {
      label: (action, device) => page.label(action, device === 'controller' ? 'controller' : 'keys') || null,
      name: id => actions().find(action => action.id === id)?.label ?? id,
      pressed(event) {
        const control = controlOf(event);
        return actions().filter(action => action.now.keys.some(key => key?.control === control));
      },
      revision: () => revision,
    },
    refresh() { page.refresh().catch(() => undefined); },
    dispose() {
      unsubscribe();
      page.dispose();
      window.removeEventListener('resize', onResize);
    },
  };
}
