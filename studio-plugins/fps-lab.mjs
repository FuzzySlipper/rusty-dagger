// The first-person lab's tab in Asset Studio: the game's arms, weapons and holds, as `authoring/tools/fp-arms/lab.py setup`
// lists them in local/build/fp-arms/lab/lab.json. A clip with a spec of ours can have its weapon keys edited there; `lab.py save`
// writes and bakes it.

const LAB = 'local/build/fp-arms/lab/lab.json';
// A draft in the ignored folder wins over a tracked spec, as in lab.py.
const SPECS = ['local/authoring/fp-lab', 'authoring/motion/fps'];

export async function mount(container, ctx) {
  const file = (path) => fetch(`${ctx.apiBase}/plugin-assets/${encodeURIComponent(ctx.pluginId)}/${path}`, { cache: 'no-store' });
  const answer = await file(LAB);
  if (!answer.ok) {
    container.textContent = 'The lab has nothing to show yet. Run authoring/tools/fp-arms/build.sh, then authoring/tools/fp-arms/lab.py setup.';
    return undefined;
  }

  const specText = async (clip) => {
    for (const folder of SPECS) {
      const found = await file(`${folder}/${clip}.motion.json`);
      if (found.ok) return found.text();
    }
    throw new Error(`${clip} has no spec`);
  };
  const weaponLayer = (spec) => spec.layers.find((l) => l.weaponIk === 'R' && (l.mode ?? 'set') === 'set');
  const ask = async (path, body) => {
    const got = await fetch(`${ctx.apiBase}/${path}`, body && { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    const said = await got.json().catch(() => ({}));
    if (!got.ok) throw new Error(said.error ?? `HTTP ${got.status}`);
    return said.job;
  };

  /** What each open clip's file said, to notice when somebody else changes it. */
  const opened = new Map();
  const clipSpecs = {
    async open({ id, edit }) {
      const text = await specText(id);
      const spec = JSON.parse(text);
      const layer = weaponLayer(spec);
      if (layer.keys.some((k) => k.idle)) {
        // Such a key is wherever the family's idle starts. Save leaves it to the idle again unless it was changed.
        const { t, ease, ...start } = weaponLayer(JSON.parse(await specText(edit.idle))).keys[0];
        layer.keys = layer.keys.map((k) => (k.idle ? { ...structuredClone(start), ...k } : k));
      }
      opened.set(id, text);
      return spec;
    },
    async save({ id }, spec) {
      if ((await specText(id)) !== opened.get(id)) throw new Error(`the spec of ${id} has changed on disk since you opened it. Reload the page to start from it.`);
      let job = await ask('tools/fps-clip-save/run', { args: { clip: id, spec: JSON.stringify(spec) } });
      while (job.status === 'queued' || job.status === 'running') {
        await new Promise((r) => setTimeout(r, 400));
        job = await ask(`jobs/${job.id}`);
      }
      if (job.status !== 'done') throw new Error(job.error || job.status);
      opened.set(id, await specText(id));
    },
    keyNote: (key) => (key.idle ? 'This key follows the idle. Whatever you change here stops following it.' : undefined),
  };

  const lab = await answer.json();
  return ctx.mountMotionWorkspace(container, { ...ctx.config, ...lab, animations: { ...lab.animations, clipSpecs } });
}
