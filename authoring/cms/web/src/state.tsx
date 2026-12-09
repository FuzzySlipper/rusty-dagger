import { createContext, type ComponentChildren } from 'preact';
import { useCallback, useContext, useEffect, useMemo, useState } from 'preact/hooks';
import { apiRequest } from './api';
import type { AssetCategory, CatalogOverview } from './types';

export interface AppState {
  catalog: CatalogOverview | null;
  loading: boolean;
  error: string | null;
  refreshCatalog: () => Promise<CatalogOverview>;
  categoryOf: (id: string) => AssetCategory | undefined;
}

const AppContext = createContext<AppState | null>(null);

export function AppProvider({ children }: { children: ComponentChildren }) {
  const [catalog, setCatalog] = useState<CatalogOverview | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const refreshCatalog = useCallback(async () => {
    const data = await apiRequest<CatalogOverview>('/api/catalog');
    setCatalog(data);
    setError(null);
    return data;
  }, []);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    refreshCatalog()
      .catch(err => {
        if (!cancelled) setError(err instanceof Error ? err.message : String(err));
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [refreshCatalog]);

  const categoryOf = useCallback(
    (id: string): AssetCategory | undefined => {
      if (!catalog) return undefined;
      return catalog.categories[id.split('-')[0]];
    },
    [catalog],
  );

  const value = useMemo<AppState>(
    () => ({
      catalog,
      loading,
      error,
      refreshCatalog,
      categoryOf,
    }),
    [catalog, loading, error, refreshCatalog, categoryOf],
  );

  return <AppContext.Provider value={value}>{children}</AppContext.Provider>;
}

export function useApp(): AppState {
  const ctx = useContext(AppContext);
  if (!ctx) throw new Error('useApp must be used inside AppProvider.');
  return ctx;
}
