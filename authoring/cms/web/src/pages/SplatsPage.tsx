import { useState } from 'preact/hooks';
import { useApp } from '../state';
import { hubUrl, pipelineUrl, splatsUrl } from '../router';
import { SplatViewer } from '../components/StudioViewers';
import { Empty, PageHeading } from '../components/ui';
import type { SplatCharacter } from '../types';

/** The playable splat characters, each in Asset Studio's splat viewer; their pipelines run in Studio's Pipelines. */
export function SplatsPage({ id }: { id?: string }) {
  const { catalog } = useApp();
  if (!catalog) return null;
  const selected = catalog.splats.find(character => character.id === id) ?? catalog.splats[0];

  return (
    <>
      <PageHeading
        title="Splat characters"
        intro="Every splat character in its newest body: the finished one where there is one, else the bake of its character stages."
        action={
          <a class="button" href={hubUrl('pipelines')}>
            Studio pipelines
          </a>
        }
      />
      {selected ? (
        <div class="splats-page">
          <nav class="panel splats-list" aria-label="Playable characters">
            {catalog.splats.map(character => (
              <a
                key={character.id}
                href={splatsUrl(character.id)}
                aria-current={character.id === selected.id ? 'page' : undefined}
              >
                {character.name} <code>{character.id}</code>
                {character.bodies[0].label === 'Finished body' ? <small> · finished</small> : null}
              </a>
            ))}
          </nav>
          <SplatBodies key={selected.id} character={selected} />
        </div>
      ) : (
        <Empty>No character has a playable splat yet.</Empty>
      )}
    </>
  );
}

function SplatBodies({ character }: { character: SplatCharacter }) {
  const [shown, setShown] = useState(0);
  return (
    <article class="panel">
      <div class="section-heading">
        <h2>{character.name}</h2>
        <div class="actions" role="group" aria-label="Body">
          {character.bodies.length > 1 && character.bodies.map((body, index) => (
            <button
              key={body.manifest}
              type="button"
              class={index === shown ? 'button primary' : 'button'}
              aria-pressed={index === shown}
              onClick={() => setShown(index)}
            >
              {body.label}
            </button>
          ))}
          {character.stages ? <a href={pipelineUrl(character.id)}>Character stages</a> : null}
        </div>
      </div>
      <SplatViewer manifest={character.bodies[shown].manifest} title={character.name} />
    </article>
  );
}
