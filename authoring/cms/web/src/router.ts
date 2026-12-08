import { ASSET_PAGES, type AssetCategory } from './types';

export type Route =
  | { page: 'overview' }
  | { page: 'listing'; category: AssetCategory | 'pipelines' }
  | { page: 'character'; id: string }
  | { page: 'concepts'; id: string }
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
  | { page: 'puppet-studio'; id?: string; stage?: string }
  | { page: 'service' };

export const encodeKey = (value: string): string => encodeURIComponent(value);

export const subjectUrl = (id: string): string => `#character/${encodeKey(id)}`;
export const conceptsUrl = (id: string): string => `#concepts/${encodeKey(id)}`;
export const assetUrl = (id: string): string => `#asset/${encodeKey(id)}`;
export const pipelineUrl = (id: string): string => `#pipeline/${encodeKey(id)}`;
export const stageUrl = (id: string, stage: string): string => `#review/${encodeKey(id)}/${encodeKey(stage)}`;
export const searchUrl = (term: string): string => `#search/${encodeKey(term)}`;
export const actorsUrl = (): string => '#actors';
export const actorTemplateUrl = (id: string): string => `#actors/template/${encodeKey(id)}`;
export const actorSpecUrl = (id: string): string => `#actors/spec/${encodeKey(id)}`;
export const castUrl = (id?: string): string => (id ? `#cast/${encodeKey(id)}` : '#cast');
export const spawnerUrl = (id?: string): string => (id ? `#spawners/${encodeKey(id)}` : '#spawners');
export const barksUrl = (): string => '#barks';
export const blocksUrl = (filters: Record<string, string | number | undefined> = {}): string => {
  const params = new URLSearchParams();
  for (const [k, v] of Object.entries(filters)) {
    if (v !== undefined && v !== '') params.set(k, String(v));
  }
  const qs = params.toString();
  return qs ? `#blocks?${qs}` : '#blocks';
};
export const worldBlocksUrl = (filters: Record<string, string | number | undefined> = {}): string => {
  const params = new URLSearchParams();
  for (const [k, v] of Object.entries(filters)) {
    if (v !== undefined && v !== '') params.set(k, String(v));
  }
  const qs = params.toString();
  return qs ? `#world-blocks?${qs}` : '#world-blocks';
};
export const worldBlockUrl = (key: string): string => `#world-block/${encodeKey(key)}`;
export const locationsUrl = (filters: Record<string, string | number | undefined> = {}): string => {
  const params = new URLSearchParams();
  for (const [k, v] of Object.entries(filters)) {
    if (v !== undefined && v !== '') params.set(k, String(v));
  }
  const qs = params.toString();
  return qs ? `#locations?${qs}` : '#locations';
};
export const locationUrl = (region: number, index: number, mode?: 'exterior' | 'dungeon'): string =>
  mode === 'dungeon' ? `#location/${region}/${index}/dungeon` : `#location/${region}/${index}`;
export const worldMapUrl = (region?: number): string =>
  region !== undefined ? `#world-map/${region}` : '#world-map';
export const puppetStudioUrl = (id?: string, stage?: string): string => {
  if (id && stage) return `#puppet-studio/${encodeKey(id)}/${encodeKey(stage)}`;
  return id ? `#puppet-studio/${encodeKey(id)}` : '#puppet-studio';
};
export const serviceUrl = (): string => '#service';
/** Rusty Dagger in the Asset Studio Hub on this host (the splat pipelines, review batches and feed). */
export const hubUrl = (tab?: 'pipelines' | 'feed'): string =>
  `${location.protocol}//${location.hostname}:7860/?p=rusty-dagger${tab ? `&tab=${tab}` : ''}`;

function safeDecode(value: string): string {
  try {
    return decodeURIComponent(value);
  } catch {
    return value;
  }
}

export function parseHash(hash: string): Route {
  const raw = hash.startsWith('#') ? hash.slice(1) : hash;
  const [pathPart, queryPart = ''] = raw.split('?');
  const [page = 'overview', encoded = '', ...rest] = pathPart.split('/');
  const id = encoded ? safeDecode(encoded) : '';
  const stage = rest.length ? safeDecode(rest.join('/')) : '';

  if (page === 'character' && id) return { page: 'character', id };
  if (page === 'concepts' && id) return { page: 'concepts', id };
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
  if (page === 'puppet-studio') {
    if (id && stage) return { page: 'puppet-studio', id, stage };
    return id ? { page: 'puppet-studio', id } : { page: 'puppet-studio' };
  }
  if (page === 'service') return { page: 'service' };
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
    case 'concepts':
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
    case 'puppet-studio':
      return 'puppet-studio';
    case 'service':
      return 'service';
    case 'search':
      return '';
  }
}
