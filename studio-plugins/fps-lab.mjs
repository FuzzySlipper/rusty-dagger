// The first-person lab's tab in Asset Studio: the game's arms, weapons and holds, as `authoring/tools/fp-arms/lab.py setup`
// lists them in local/build/fp-arms/lab/lab.json.

const LAB = 'local/build/fp-arms/lab/lab.json';

export async function mount(container, ctx) {
  const answer = await fetch(`${ctx.apiBase}/plugin-assets/${encodeURIComponent(ctx.pluginId)}/${LAB}`);
  if (!answer.ok) {
    container.textContent = 'The lab has nothing to show yet. Run authoring/tools/fp-arms/build.sh, then authoring/tools/fp-arms/lab.py setup.';
    return undefined;
  }
  return ctx.mountMotionWorkspace(container, { ...ctx.config, ...(await answer.json()) });
}
