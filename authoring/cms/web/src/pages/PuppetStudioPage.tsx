import { useCallback, useEffect, useRef, useState } from 'preact/hooks';
import { apiRequest } from '../api';

interface WorkspacePreset {
  id: string;
  label: string;
  path: string;
}

interface PuppetStudioStatus {
  running: boolean;
  workspace: string;
  port: number;
  baseUrl: string;
  puppetStudioPath: string | null;
  error: string | null;
  presets: WorkspacePreset[];
}

type SubView = 'lineage' | 'splats' | 'vdtm' | 'wall' | 'drafts';

const SUB_VIEWS: Array<{ id: SubView; label: string; title: string }> = [
  { id: 'lineage', label: 'Lineage & Mannequin', title: 'Unified Pipeline Lineage, 3D Mannequin Editor, and Splat Tools' },
  { id: 'splats', label: 'Splats', title: 'Bound 3DGS Splat Pipelines' },
  { id: 'vdtm', label: 'VDTM 3D', title: 'Bone-Local VDTM 3D Orbit Viewer' },
  { id: 'wall', label: 'Triage Wall', title: '2D Puppet Triage Wall' },
  { id: 'drafts', label: 'Drafts', title: 'Concept & Draft Review' },
];

function buildFrameUrl(subView: SubView, charId?: string, stage?: string, bust = false): string {
  const qp = new URLSearchParams();
  if (charId) qp.set('char', charId);
  if (stage) qp.set('stage', stage);
  if (bust) qp.set('t', String(Date.now()));
  const qs = qp.toString();
  const hash = subView === 'wall' ? '#wall' : `#${subView}`;
  return `/puppet-studio/${qs ? `?${qs}` : ''}${hash}`;
}

export function PuppetStudioPage({ id, stage }: { id?: string; stage?: string }) {
  const [status, setStatus] = useState<PuppetStudioStatus | null>(null);
  const [subView, setSubView] = useState<SubView>('lineage');
  const [starting, setStarting] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [frameSrc, setFrameSrc] = useState<string>('');
  const frameRef = useRef<HTMLIFrameElement>(null);

  const ensureStarted = useCallback(
    async (opts: { workspace?: string; restart?: boolean } = {}) => {
      setStarting(true);
      setError(null);
      try {
        const res = await apiRequest<PuppetStudioStatus>('/api/puppet-studio/start', {
          method: 'POST',
          body: JSON.stringify({
            workspace: opts.workspace ?? null,
            restart: Boolean(opts.restart),
          }),
        });
        setStatus(res);
        if (!res.running) {
          setError(res.error || 'Puppet Studio failed to start.');
        } else {
          setFrameSrc(buildFrameUrl(subView, id, stage, Boolean(opts.restart || opts.workspace)));
        }
      } catch (err) {
        setError(err instanceof Error ? err.message : String(err));
      } finally {
        setStarting(false);
      }
    },
    [id, stage, subView],
  );

  useEffect(() => {
    void ensureStarted();
  }, [id, stage]);

  function handleSubViewChange(next: SubView) {
    setSubView(next);
    const frame = frameRef.current;
    if (status?.running && frame?.contentWindow) {
      try {
        frame.contentWindow.location.hash = next === 'wall' ? '#wall' : `#${next}`;
        const btn = frame.contentDocument?.querySelector<HTMLButtonElement>(`#view-group button[data-view="${next}"]`);
        btn?.click();
        return;
      } catch {
        // Fallback to src reload
      }
    }
    if (status?.running) {
      setFrameSrc(buildFrameUrl(next, id, stage, false));
    }
  }

  const openHref = buildFrameUrl(subView, id, stage, false);

  return (
    <section class="puppet-studio-page">
      <div class="puppet-studio-bar">
        <div class="puppet-studio-group">
          <div class="puppet-seg" role="group" aria-label="Puppet Studio view">
            {SUB_VIEWS.map(v => (
              <button
                key={v.id}
                type="button"
                class={subView === v.id ? 'active' : undefined}
                title={v.title}
                onClick={() => handleSubViewChange(v.id)}
              >
                {v.label}
              </button>
            ))}
          </div>
          {status?.presets?.length ? (
            <select
              aria-label="Puppet Studio workspace"
              value={status.workspace}
              onChange={ev => {
                const nextWs = (ev.currentTarget as HTMLSelectElement).value;
                if (nextWs && nextWs !== status.workspace) {
                  void ensureStarted({ workspace: nextWs });
                }
              }}
            >
              {status.presets.map(p => (
                <option key={p.id} value={p.path}>
                  {p.label}
                </option>
              ))}
            </select>
          ) : null}
        </div>
        <div class="puppet-studio-group">
          <span class={`chip ${status?.running ? 'approved' : error ? 'failed' : ''}`}>
            {starting ? 'Starting…' : status?.running ? `Running (:${status.port})` : 'Offline'}
          </span>
          <button
            type="button"
            disabled={!status?.running}
            onClick={() => setFrameSrc(buildFrameUrl(subView, id, stage, true))}
          >
            Reload
          </button>
          <button type="button" disabled={starting} onClick={() => void ensureStarted({ restart: true })}>
            Restart
          </button>
          <a class="button" href={openHref} target="_blank" rel="noopener">
            Open ↗
          </a>
        </div>
      </div>

      {error ? (
        <div class="panel puppet-studio-error">
          <h3>Puppet Studio unavailable</h3>
          <p class="muted">{error}</p>
        </div>
      ) : null}

      <div class="puppet-studio-stage">
        {starting && !frameSrc ? (
          <div class="puppet-studio-loading">
            <p>Starting embedded Puppet Studio (Go server) on Rusty Dagger characters…</p>
          </div>
        ) : null}
        {frameSrc ? (
          <iframe
            ref={frameRef}
            class="puppet-studio-frame"
            src={frameSrc}
            title="Embedded Puppet Studio"
          />
        ) : null}
      </div>
    </section>
  );
}
