import type { Send } from './host.js';
import type { DaggerHud } from './projection.js';
import type { PlayerKeys } from './player-options.js';

/** Whether an action's press acts in the world (fighting and using, and recasting), which a surface holding the cursor keeps from play. */
const actsInWorld = (action: { readonly id: string; readonly group: string }): boolean => action.group === 'Combat and use' || action.id === 'recast';

/**
 * The UI's own claim on input, told to the developer's input readout. While a DOM surface holds the cursor the Engine
 * keeps every key and click from play, so a world act's binding pressed then (an attack click on the view behind the
 * developer tools, a kick key over the menu) reaches no rule and nothing says so. While the readout is on, such a
 * press is reported as an `input-claimed` action naming the binding and the surface; the ruleset words and shows it.
 * A press on a control of the surface itself, or typing in a field, is the surface's own and is not reported.
 *
 * @param claim The surface holding the cursor now, in words (`menu`, `developer tools`), or null in play.
 */
export function mountInputClaims(send: Send, keys: PlayerKeys, claim: () => string | null): { update(value: DaggerHud): void; dispose(): void } {
  let latest: DaggerHud | null = null;
  const report = (event: KeyboardEvent | PointerEvent, own: string): void => {
    const surface = latest?.readout ? claim() : null;
    // The Engine's renderer canvas is focusable, but it is the view behind the surface, not one of its controls.
    const control = event.target instanceof Element ? event.target.closest(own) : null;
    if (surface === null || (control !== null && !control.matches('[data-rusty-application-renderer]'))) return;
    const binding = keys.pressed(event).find(actsInWorld);
    if (binding) send({ action: 'input-claimed', item: binding.id, key: surface });
  };
  const onKey = (event: KeyboardEvent): void => { if (!event.repeat) report(event, 'input, textarea, select, [contenteditable="true"]'); };
  const onPointer = (event: PointerEvent): void => report(event, 'button, a, input, select, textarea, label, [role], [tabindex], dialog, .dagger-developer');
  document.addEventListener('keydown', onKey, true);
  document.addEventListener('pointerdown', onPointer, true);
  return {
    update(value) { latest = value; },
    dispose() {
      document.removeEventListener('keydown', onKey, true);
      document.removeEventListener('pointerdown', onPointer, true);
    },
  };
}
