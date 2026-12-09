import type { ValidationIssue } from './types';

export class ApiError extends Error {
  readonly status: number;
  readonly issues: ValidationIssue[];

  constructor(message: string, status: number, issues: ValidationIssue[] = []) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.issues = issues;
  }
}

/**
 * Studio proxies the sidecar at `ctx.extBase`, so every request and every file URL the server returns gets that base.
 * The server names its file mounts (`/media/npc/`, …) at `/api/mounts`; strings in a response that start with one of
 * them are rebased.
 */
let base = '';
let mounts: string[] = [];
let studioApi = '';
let studioAssets: Promise<Map<string, string>> | null = null;

export async function attachApiBase(extBase: string, apiBase: string): Promise<void> {
  base = extBase.replace(/\/+$/, '');
  studioApi = apiBase.replace(/\/+$/, '');
  mounts = (await apiRequest<{ mounts: string[] }>('/api/mounts')).mounts;
}

interface StudioCatalog {
  catalog: { records: Array<{ id: string; runtimeFiles: Array<{ path: string }> }> };
}

/** Studio's asset id for each project file its catalog lists, read once per page from Studio's own API. */
export function studioAssetIds(): Promise<Map<string, string>> {
  studioAssets ??= fetch(`${studioApi}/catalog`)
    .then(response => {
      if (!response.ok) throw new ApiError(`Studio's catalog failed (${response.status})`, response.status);
      return response.json() as Promise<StudioCatalog>;
    })
    .then(body => new Map(body.catalog.records.flatMap(record => record.runtimeFiles.map(file => [file.path, record.id] as const))));
  studioAssets.catch(() => (studioAssets = null));
  return studioAssets;
}

/** A server path (`/api/…` or a file mount) as the browser reaches it. */
export const serverUrl = (path: string): string => base + path;

function rebase(value: unknown): unknown {
  if (typeof value === 'string') {
    return value.startsWith('/') && mounts.some(mount => value.startsWith(mount)) ? base + value : value;
  }
  if (Array.isArray(value)) return value.map(rebase);
  if (value && typeof value === 'object') {
    const out: Record<string, unknown> = {};
    for (const [key, item] of Object.entries(value)) out[key] = rebase(item);
    return out;
  }
  return value;
}

export interface RequestOptions {
  method?: 'GET' | 'POST' | 'PUT' | 'DELETE';
  body?: unknown;
  signal?: AbortSignal;
}

export async function apiRequest<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const { method = 'GET', body, signal } = options;
  const init: RequestInit = { method, signal };
  if (body !== undefined) {
    init.headers = { 'Content-Type': 'application/json' };
    init.body = JSON.stringify(body);
  }
  const response = await fetch(serverUrl(path), init);
  let data: Record<string, unknown> = {};
  try {
    data = (await response.json()) as Record<string, unknown>;
  } catch {
    // Fall back to status message below if non-JSON error body.
  }
  if (!response.ok) {
    const message = typeof data.error === 'string' ? data.error : `Request failed (${response.status})`;
    const issues = Array.isArray(data.issues) ? (data.issues as ValidationIssue[]) : [];
    throw new ApiError(message, response.status, issues);
  }
  return rebase(data) as T;
}

export function isAbortError(error: unknown): boolean {
  return error instanceof DOMException && error.name === 'AbortError';
}
