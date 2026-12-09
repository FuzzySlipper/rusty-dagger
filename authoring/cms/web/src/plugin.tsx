import { render } from 'preact';
import css from '../style.css';
import { attachApiBase } from './api';
import { App } from './App';
import { Inspector, type StudioAsset } from './Inspector';
import { attachRouteHost, showView, viewOfHref } from './router';
import { AppProvider } from './state';

/** What Studio hands a plugin module (asset-studio `PluginTabView.tsx`). */
interface StudioPluginContext {
  projectId: string;
  pluginId: string;
  apiBase: string;
  extBase: string;
  route: string;
  navigate: (path: string, opts?: { replace?: boolean }) => void;
  onRouteChange: (listener: (path: string) => void) => () => void;
}

async function attach(container: HTMLElement, ctx: StudioPluginContext, route: string, className: string) {
  attachRouteHost(ctx, route);
  await attachApiBase(ctx.extBase, ctx.apiBase);
  const style = document.createElement('style');
  style.textContent = css;
  const root = document.createElement('div');
  root.className = className;
  root.addEventListener('click', followPluginLink);
  container.replaceChildren(style, root);
  return root;
}

/** A plain click on a link to a plugin view changes the view in place; any other click is the browser's. */
function followPluginLink(event: MouseEvent) {
  if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
  const anchor = (event.target as Element).closest('a[href]') as HTMLAnchorElement | null;
  if (!anchor || (anchor.target && anchor.target !== '_self')) return;
  const view = viewOfHref(anchor.href);
  if (view === null) return;
  event.preventDefault();
  showView(view);
}

/**
 * Mesh formats Studio's `<as-mesh-viewer>` draws through this plugin, in the catalog and anywhere else. Studio imports
 * this module on every page, so the loader and its Three.js arrive with the first mesh.
 */
export const meshLoaders = {
  '.rstatmsh': async (url: string, context: Parameters<typeof import('./viewer/studioMeshLoader').loadRstatmsh>[1]) =>
    (await import('./viewer/studioMeshLoader')).loadRstatmsh(url, context),
};

/** Studio's `tab` slot: the whole authoring workspace. */
export async function mount(container: HTMLElement, ctx: StudioPluginContext) {
  const root = await attach(container, ctx, ctx.route, 'dagger-cms');
  const stop = ctx.onRouteChange(view => showView(view, true));
  render(
    <AppProvider>
      <App />
    </AppProvider>,
    root,
  );
  return () => {
    stop();
    render(null, root);
  };
}

/** Studio's `inspector` slot in its asset detail: the Daggerfall records the file depicts. */
export async function mountInspector(container: HTMLElement, ctx: StudioPluginContext & { asset: StudioAsset }) {
  const root = await attach(container, ctx, '', 'dagger-cms dagger-inspector');
  render(<Inspector asset={ctx.asset} />, root);
  return () => render(null, root);
}
