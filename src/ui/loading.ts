/**
 * The loading screen: slow work the product has accepted (a new game, a load, a journey, an entrance) shown
 * from the update that accepted it until the world is ready. It is a modal `<dialog>` above every other
 * surface, so the click is acknowledged at once and nothing under it takes a press while the work runs; the
 * product holds the world itself, so this only draws what it publishes.
 *
 * The state arrives as the snapshot's `loading` field from `RustyWorlds.Presentation.LoadingPage.Write`.
 * The bar is determinate when the product measures how far the work has come (`share !== null`) and
 * indeterminate when it does not. When `trouble` is reported (e.g. a stalled first picture), a continue
 * button lets the player proceed anyway through `worlds.loading`.
 */
export interface LoadingProjection {
  readonly title: string;
  readonly says: string;
  /** The share of the work finished (0..1), or null when nothing is measured. */
  readonly share: number | null;
  readonly trouble: string | null;
  readonly key: string;
}

export interface LoadingScreen {
  readonly dialog: HTMLDialogElement;
  /** Whether work is loading and the screen is up. */
  readonly open: () => boolean;
  /** Where focus rests while the screen is up: the frame itself, since it has no controls. */
  readonly initialFocus: () => HTMLElement;
  /** Draws a published loading value: an object shows the screen, null closes it. */
  update(value: unknown): void;
}

export function isLoadingProjection(value: unknown): value is LoadingProjection {
  if (typeof value !== 'object' || value === null) return false;
  const candidate = value as Record<string, unknown>;
  return typeof candidate.title === 'string' && typeof candidate.says === 'string'
    && (candidate.share === null || typeof candidate.share === 'number')
    && (candidate.trouble === null || candidate.trouble === undefined || typeof candidate.trouble === 'string');
}

export function mountLoading(host: HTMLElement, onGoOn?: () => void): LoadingScreen {
  const dialog = document.createElement('dialog');
  dialog.className = 'dagger-loading dagger-frame';
  dialog.setAttribute('aria-labelledby', 'dagger-loading-title');
  dialog.setAttribute('aria-busy', 'true');
  dialog.tabIndex = -1;
  const title = document.createElement('h2');
  title.id = 'dagger-loading-title';
  title.className = 'dagger-frame-title';
  const bar = document.createElement('div');
  bar.className = 'dagger-loading-bar dagger-panel';
  bar.setAttribute('role', 'progressbar');
  bar.setAttribute('aria-labelledby', 'dagger-loading-label');
  bar.setAttribute('aria-valuemin', '0');
  bar.setAttribute('aria-valuemax', '100');
  const fill = document.createElement('div');
  fill.className = 'dagger-loading-fill';
  bar.append(fill);
  const label = document.createElement('p');
  label.id = 'dagger-loading-label';
  label.className = 'dagger-loading-label';
  const trouble = document.createElement('p');
  trouble.className = 'dagger-loading-label';
  trouble.hidden = true;
  const goOn = document.createElement('button');
  goOn.type = 'button';
  goOn.className = 'dagger-button';
  goOn.textContent = 'Continue anyway';
  goOn.hidden = true;
  goOn.addEventListener('click', () => onGoOn?.());
  dialog.append(title, bar, label, trouble, goOn);
  host.append(dialog);
  // Escape cannot dismiss work the product is doing; the screen closes when the product says it is done.
  dialog.addEventListener('cancel', event => event.preventDefault());

  return {
    dialog,
    open: () => dialog.open,
    initialFocus: () => (goOn.hidden ? dialog : goOn),
    update(value) {
      if (!isLoadingProjection(value)) {
        if (dialog.open) dialog.close();
        return;
      }
      title.textContent = value.title;
      label.textContent = value.says;
      const hasTrouble = typeof value.trouble === 'string' && value.trouble.length > 0;
      trouble.hidden = !hasTrouble;
      trouble.textContent = hasTrouble ? value.trouble! : '';
      goOn.hidden = !hasTrouble || !onGoOn;
      const measured = value.share !== null;
      bar.classList.toggle('is-indeterminate', !measured);
      if (measured) {
        const percent = Math.round(Math.min(1, Math.max(0, value.share!)) * 100);
        bar.setAttribute('aria-valuenow', String(percent));
        bar.setAttribute('aria-valuetext', `${value.says}, ${percent}%`);
        fill.style.width = `${percent}%`;
      } else {
        bar.removeAttribute('aria-valuenow');
        bar.setAttribute('aria-valuetext', value.says);
        fill.style.removeProperty('width');
      }
      if (!dialog.open) dialog.showModal();
      if (!hasTrouble) dialog.focus();
    },
  };
}
