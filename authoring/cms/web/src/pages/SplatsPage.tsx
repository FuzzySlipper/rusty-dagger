import { useApp } from '../state';
import { hubUrl, pipelineUrl, splatsUrl } from '../router';
import { SplatViewer } from '../components/StudioViewers';
import { Empty, PageHeading } from '../components/ui';

/** The playable splat characters, each in Asset Studio's splat viewer; their pipelines run in the Hub. */
export function SplatsPage({ id }: { id?: string }) {
  const { catalog } = useApp();
  if (!catalog) return null;
  const playable = catalog.pipelines.filter(pipeline => pipeline.final?.playable);
  const selected = playable.find(pipeline => pipeline.id === id) ?? playable[0];

  return (
    <>
      <PageHeading
        title="Splat characters"
        intro="Playable splat characters from the character stages. Run, check and fix their pipelines in the Asset Studio Hub."
        action={
          <a class="button" href={hubUrl('pipelines')} target="_blank" rel="noopener">
            Open in Hub ↗
          </a>
        }
      />
      {selected?.final?.playable ? (
        <div class="splats-page">
          <nav class="panel splats-list" aria-label="Playable characters">
            {playable.map(pipeline => (
              <a
                key={pipeline.id}
                href={splatsUrl(pipeline.id)}
                aria-current={pipeline.id === selected.id ? 'page' : undefined}
              >
                {pipeline.name} <code>{pipeline.id}</code>
              </a>
            ))}
          </nav>
          <article class="panel">
            <div class="section-heading">
              <h2>{selected.name}</h2>
              <a href={pipelineUrl(selected.id)}>Character stages</a>
            </div>
            <SplatViewer manifest={selected.final.playable} title={selected.name} />
          </article>
        </div>
      ) : (
        <Empty>No character stage has a playable splat yet.</Empty>
      )}
    </>
  );
}
