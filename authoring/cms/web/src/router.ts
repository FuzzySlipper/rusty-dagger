import { ASSET_PAGES, type AssetCategory } from './types';

export type Route =
  | { page: 'overview' }
  | { page: 'listing'; category: AssetCategory | 'pipelines' }
  | { page: 'character'; id: string }
  | { page: 'asset'; id: string }
  | { page: 'pipeline'; id: string }
  | { page: 'review'; id: string; stage: string }
  | { page: 'search'; term: string }
  | { page: 'actors'; kind?: 'template' | 'spec'; id?: string }
  | { page: 'cast'; id?: string }
  | { page: 'spawners'; id?: string }
  | { page: 'barks' }
  | { page: 'blocks'; query: Record<string, string> }
  | { page: 'world-blocks'; query: Record<string, string> }
  | { page: 'world-block'; key: string }
  | { page: 'locations'; query: Record<string, string> }
  | { page: 'location'; region: number; index: number; mode?: 'exterior' | 'dungeon' }
  | { page: 'world-map'; region?: number }
  | { page: 'splats'; id?: string };

export const encodeKey = (value: string): string => encodeURIComponent(value);

/**
 * The plugin's route lives in Studio's URL as `&view=/cast/npc-019`. Studio owns history: `navigate` pushes the view and
 * Back/Forward come back through `onRouteChange`.
 */
export interface RouteHost {
  projectId: string;
  pluginId: string;
  navigate: (path: string, opts?: { replace?: boolean }) => void;
}

let host: RouteHost | null = null;
let view = '';
const listeners = new Set<(view: string) => void>();

export function attachRouteHost(next: RouteHost, initial: string): void {
  host = next;
  view = initial;
}

export const currentView = (): string => view;

export function onViewChange(listener: (view: string) => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

/** Show a view; `fromHost` is a change Studio already made to its URL (Back/Forward). */
export function showView(next: string, fromHost = false): void {
  view = next;
  if (!fromHost) host?.navigate(next);
  for (const listener of listeners) listener(next);
}

/** The Studio URL of a plugin route, `cast/npc-019`, so links open in a new tab and survive reload. */
export function link(path: string): string {
  const params = new URLSearchParams({ p: host?.projectId ?? '', tab: `plugin:${host?.pluginId ?? ''}` });
  if (path) params.set('view', `/${path}`);
  return `?${params}`;
}

/** The plugin view an href leads to, or null when it leads anywhere else. */
export function viewOfHref(href: string): string | null {
  if (!host) return null;
  const url = new URL(href, location.href);
  if (url.origin !== location.origin || url.pathname !== location.pathname) return null;
  const params = url.searchParams;
  if (params.get('p') !== host.projectId || params.get('tab') !== `plugin:${host.pluginId}`) return null;
  return params.get('view') ?? '';
}

/** Follow a plugin link from code. */
export function go(href: string): void {
  const next = viewOfHref(href);
  if (next !== null) showView(next);
}

export const pageUrl = (page: string): string => link(page);
export const subjectUrl = (id: string): string => link(`character/${encodeKey(id)}`);
export const assetUrl = (id: string): string => link(`asset/${encodeKey(id)}`);
export const pipelineUrl = (id: string): string => link(`pipeline/${encodeKey(id)}`);
export const stageUrl = (id: string, stage: string): string => link(`review/${encodeKey(id)}/${encodeKey(stage)}`);
export const searchUrl = (term: string): string => link(`search/${encodeKey(term)}`);
export const actorsUrl = (): string => link('actors');
export const actorTemplateUrl = (id: string): string => link(`actors/template/${encodeKey(id)}`);
export const actorSpecUrl = (id: string): string => link(`actors/spec/${encodeKey(id)}`);
export const castUrl = (id?: string): string => link(id ? `cast/${encodeKey(id)}` : 'cast');
export const spawnerUrl = (id?: string): string => link(id ? `spawners/${encodeKey(id)}` : 'spawners');
export const barksUrl = (): string => link('barks');

function withQuery(page: string, filters: Record<string, string | number | undefined>): string {
  const params = new URLSearchParams();
  for (const [k, v] of Object.entries(filters)) {
    if (v !== undefined && v !== '') params.set(k, String(v));
  }
  const qs = params.toString();
  return link(qs ? `${page}?${qs}` : page);
}

export const blocksUrl = (filters: Record<string, string | number | undefined> = {}): string => withQuery('blocks', filters);
export const worldBlocksUrl = (filters: Record<string, string | number | undefined> = {}): string =>
  withQuery('world-blocks', filters);
export const worldBlockUrl = (key: string): string => link(`world-block/${encodeKey(key)}`);
export const locationsUrl = (filters: Record<string, string | number | undefined> = {}): string =>
  withQuery('locations', filters);
export const locationUrl = (region: number, index: number, mode?: 'exterior' | 'dungeon'): string =>
  link(mode === 'dungeon' ? `location/${region}/${index}/dungeon` : `location/${region}/${index}`);
export const worldMapUrl = (region?: number): string => link(region !== undefined ? `world-map/${region}` : 'world-map');
export const splatsUrl = (id?: string): string => link(id ? `splats/${encodeKey(id)}` : 'splats');
/** An asset in Studio's catalog, with its viewers, ratings and this plugin's inspector. */
export const studioAssetUrl = (id: string): string =>
  `?${new URLSearchParams({ p: host?.projectId ?? '', tab: 'catalog', asset: id })}`;

/** A character's concept art in Studio's concepts tab, where it is submitted and approved. */
export const conceptsUrl = (id: string): string =>
  `?${new URLSearchParams({ p: host?.projectId ?? '', tab: 'concepts', subject: id })}`;

/** One of Studio's own tabs for this project (the splat pipelines, review batches and feed). */
export const hubUrl = (tab?: 'pipelines' | 'feed'): string =>
  `?${new URLSearchParams({ p: host?.projectId ?? '', ...(tab ? { tab } : {}) })}`;

function safeDecode(value: string): string {
  try {
    return decodeURIComponent(value);
  } catch {
    return value;
  }
}

export function parseView(view: string): Route {
  const raw = view.startsWith('/') ? view.slice(1) : view;
  const [pathPart, queryPart = ''] = raw.split('?');
  const [page = 'overview', encoded = '', ...rest] = pathPart.split('/');
  const id = encoded ? safeDecode(encoded) : '';
  const stage = rest.length ? safeDecode(rest.join('/')) : '';

  if (page === 'character' && id) return { page: 'character', id };
  if (page === 'asset' && id) return { page: 'asset', id };
  if (page === 'pipeline' && id) return { page: 'pipeline', id };
  if (page === 'review' && id && stage) return { page: 'review', id, stage };
  if (page === 'search' && id) return { page: 'search', term: id };
  if (page === 'actors') {
    if ((id === 'template' || id === 'spec') && stage) return { page: 'actors', kind: id, id: stage };
    return { page: 'actors' };
  }
  if (page === 'cast') return id ? { page: 'cast', id } : { page: 'cast' };
  if (page === 'spawners') return id ? { page: 'spawners', id } : { page: 'spawners' };
  if (page === 'barks') return { page: 'barks' };
  if (page === 'blocks') {
    const query: Record<string, string> = {};
    if (queryPart) {
      for (const [k, v] of new URLSearchParams(queryPart).entries()) {
        query[k] = v;
      }
    }
    return { page: 'blocks', query };
  }
  if (page === 'world-blocks') {
    const query: Record<string, string> = {};
    if (queryPart) {
      for (const [k, v] of new URLSearchParams(queryPart).entries()) {
        query[k] = v;
      }
    }
    return { page: 'world-blocks', query };
  }
  if (page === 'world-block' && encoded) {
    const fullKey = rest.length ? safeDecode([encoded, ...rest].join('/')) : id;
    return { page: 'world-block', key: fullKey };
  }
  if (page === 'locations') {
    const query: Record<string, string> = {};
    if (queryPart) {
      for (const [k, v] of new URLSearchParams(queryPart).entries()) {
        query[k] = v;
      }
    }
    return { page: 'locations', query };
  }
  if (page === 'location' && encoded && rest.length >= 1) {
    const region = Number(id);
    const index = Number(safeDecode(rest[0]));
    const mode = rest[1] === 'dungeon' ? 'dungeon' : 'exterior';
    if (Number.isInteger(region) && Number.isInteger(index)) {
      return { page: 'location', region, index, mode };
    }
  }
  if (page === 'world-map') {
    const reg = encoded ? Number(id) : NaN;
    return Number.isInteger(reg) ? { page: 'world-map', region: reg } : { page: 'world-map' };
  }
  if (page === 'splats') return id ? { page: 'splats', id } : { page: 'splats' };
  if (page === 'pipelines') return { page: 'listing', category: 'pipelines' };
  if ((ASSET_PAGES as string[]).includes(page)) {
    return { page: 'listing', category: page as AssetCategory };
  }
  return { page: 'overview' };
}

export function activeSection(
  route: Route,
  categoryOf: (id: string) => AssetCategory | undefined,
): string {
  switch (route.page) {
    case 'overview':
      return 'overview';
    case 'listing':
      return route.category;
    case 'character':
    case 'asset':
      return categoryOf(route.id) ?? 'overview';
    case 'pipeline':
    case 'review':
      return 'pipelines';
    case 'actors':
      return 'actors';
    case 'cast':
      return 'cast';
    case 'spawners':
      return 'spawners';
    case 'barks':
      return 'barks';
    case 'blocks':
      return 'blocks';
    case 'world-blocks':
    case 'world-block':
      return 'world-blocks';
    case 'locations':
    case 'location':
      return 'locations';
    case 'world-map':
      return 'world-map';
    case 'splats':
      return 'splats';
    case 'search':
      return '';
  }
}
