// The Wardrobe tab: every townsperson, their approved concept art, what their recipe says, and a build of it. The recipes are
// authoring/specs/people/wardrobe.json, read and saved through the Studio; ../wardrobe.py builds them. Bodies are the
// project's own in the Body Library, where they are sculpted.
const BOOK = "authoring/specs/people/wardrobe.json",
  OUT = "local/art/generated/people/wardrobe",
  BODIES = "parahuman-bodies.json",
  CONCEPTS = "local/art/generated/people/dagger-characters",
  DYED = { top: "Top", bottom: "Below", shoe: "Shoes", accent: "Trim" },
  WEAR = {
    tunic: "Tunic",
    "tunic+boots": "Tunic and tall boots",
    "tunic+hose": "Tunic and hose",
    skirt: "Shirt and long skirt",
  };

const same = (a, b) => {
  if (a === b) return true;
  if (!a || !b || typeof a !== "object" || typeof b !== "object") return false;
  const k = Object.keys(a);
  return k.length === Object.keys(b).length && k.every((q) => same(a[q], b[q]));
};
const el = (tag, props = {}, ...kids) => {
  const e = Object.assign(document.createElement(tag), props);
  e.append(...kids);
  return e;
};
async function ask(url, body, method = "POST") {
  const r = await fetch(
    url,
    body === undefined
      ? { cache: "no-cache" }
      : { method, headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) },
  );
  if (!r.ok) {
    const why = await r.json().catch(() => ({}));
    throw Object.assign(new Error(why.error ?? r.statusText), { status: r.status });
  }
  return r.json();
}

export async function mount(container, ctx) {
  const files = `${ctx.apiBase}/plugin-assets/${ctx.pluginId}/`,
    pack = `${ctx.apiBase}/packs?path=${encodeURIComponent(BOOK)}`,
    library = `${ctx.apiBase}/packs?path=${encodeURIComponent(BODIES)}`,
    host = el("div"),
    root = host.attachShadow({ mode: "open" });
  host.style.height = "100%";
  const cast = el("nav", { ariaLabel: "Townspeople" }),
    sheet = el("main"),
    note = el("p", { role: "status", className: "note" });
  root.append(
    el("link", { rel: "stylesheet", href: new URL("wardrobe.css", import.meta.url) }),
    el("div", { className: "page" }, el("aside", {}, note, cast), sheet),
  );
  container.replaceChildren(host);

  let book,
    bodies,
    built = {},
    who,
    draft,
    gone = false,
    job;
  const say = (text, bad = false) => {
    note.textContent = text;
    note.classList.toggle("bad", bad);
  };
  const read = async () => {
    [book, bodies] = await Promise.all([pack, library].map(async (url) => (await ask(url)).data));
    const found = await Promise.all(
      Object.keys(book.people).map(async (id) => [
        id,
        await ask(`${files}${OUT}/${id}/built.json?${Date.now()}`).catch(() => null),
      ]),
    );
    built = Object.fromEntries(found);
  };
  const state = (id) => {
    if (!built[id]) return "unbuilt";
    const { people, ...shared } = book,
      body = bodies.custom.find((b) => b.key === people[id].body) ?? null;
    return same(built[id].recipe, { ...shared, who: people[id], body }) ? "built" : "changed";
  };
  const SAYS = { unbuilt: "Not built", built: "Built", changed: "Recipe changed" };
  const picture = (id, name) => `${files}${OUT}/${id}/${name}.webp?${built[id].at}`;
  const concept = (id) => `${files}${CONCEPTS}/${book.people[id].concept}/01-concept/approved/front.png`;

  function drawCast() {
    const ids = Object.keys(book.people);
    cast.replaceChildren(
      ...ids.map((id) => {
        const s = state(id),
          face = built[id]
            ? el("span", { className: "figure", style: `background-image:url("${picture(id, "figure")}")` })
            : el("span", { className: "figure" }, el("img", { src: concept(id), alt: "", loading: "lazy" }));
        const b = el(
          "button",
          { type: "button", className: `card ${s}`, onclick: () => open(id) },
          face,
          el("b", { textContent: id }),
          el("span", { className: "name", textContent: book.people[id].name }),
          el("small", { textContent: SAYS[s] }),
        );
        if (id === who) b.setAttribute("aria-current", "true");
        return b;
      }),
    );
    const n = ids.filter((id) => state(id) === "built").length;
    if (!job) say(`${n} of ${ids.length} townspeople built as meshes.`);
  }

  function open(id, tell = true) {
    if (draft && who && !same(draft, book.people[who]) && !confirm(`Leave ${who} without saving?`)) return;
    who = id;
    draft = structuredClone(book.people[id]);
    if (tell) ctx.navigate("/" + id);
    drawCast();
    drawSheet();
  }

  function drawSheet() {
    const show = (name, says, src) =>
      el(
        "figure",
        { className: name },
        el("a", { href: src, target: "_blank" }, el("img", { src, alt: says })),
        el("figcaption", { textContent: says }),
      );
    const shown = el("div", { className: "shown" }, show("concept", "Concept art", concept(who)));
    if (built[who])
      for (const [name, says] of [
        ["figure", "Standing"],
        ["face", "Face"],
        ["walk", "Walking"],
      ])
        shown.append(show(name, says, picture(who, name)));
    sheet.replaceChildren(el("h1", { textContent: `${who} ${draft.name}` }), shown, form());
  }

  function form() {
    const whole = el("textarea", { spellcheck: false, rows: 22, ariaLabel: "Whole recipe" }),
      save = el("button", { type: "button", textContent: "Save" }),
      make = el("button", { type: "button", className: "main", textContent: "Save and build" });
    const refresh = () => {
      whole.value = JSON.stringify(draft, null, 2);
      whole.setCustomValidity("");
      const clean = same(draft, book.people[who]);
      save.disabled = clean;
      make.textContent = clean ? "Build" : "Save and build";
      make.disabled = !!job;
    };
    const field = (label, input) => el("label", {}, el("span", { textContent: label }), input);
    const choose = (options, value, set) => {
      const s = el("select", {}, ...options.map((o) => (Array.isArray(o) ? new Option(o[1], o[0]) : new Option(o))));
      if (value !== undefined && ![...s.options].some((o) => o.value === value)) s.append(new Option(value));
      s.value = value ?? "";
      s.onchange = () => (set(s.value), refresh());
      return s;
    };
    const write = (value, set, type = "text") =>
      el("input", { type, value: value ?? "", oninput: (e) => (set(e.target.value), refresh()) });
    const hair = (draft.hair ??= {}),
      dye = (draft.dye ??= {}),
      pieces = (draft.pieces ??= {}),
      dyes = Object.keys(book.dyes),
      used = (k) => [...new Set(Object.values(book.people).map(k))].filter(Boolean).sort(),
      kinds = [...new Set(Object.values(book.people).flatMap((p) => Object.keys(p.pieces ?? {})))].sort();
    const worn = kinds.map((k) => {
      const box = el("input", { type: "checkbox", checked: k in pieces });
      box.onchange = () => {
        // a piece put back on takes up the settings it was saved with
        if (box.checked) pieces[k] = structuredClone(book.people[who]?.pieces?.[k] ?? {});
        else delete pieces[k];
        refresh();
      };
      return el("label", { className: "tick" }, box, k);
    });
    whole.onchange = () => {
      try {
        draft = JSON.parse(whole.value);
        drawSheet();
      } catch (e) {
        whole.setCustomValidity(e.message);
        whole.reportValidity();
      }
    };
    save.onclick = () => keep().catch((e) => say("Not saved: " + e.message, true));
    make.onclick = () => build().catch((e) => say(e.message, true));
    const swatched = (k, label) => {
      const dot = el("i", { style: `background:${book.dyes[dye[k]] ?? dye[k] ?? "transparent"}` }),
        s = choose(dyes, dye[k], (v) => {
          dye[k] = v;
          dot.style.background = book.dyes[v] ?? v;
        });
      return field(label, el("span", { className: "dye" }, dot, s));
    };
    const out = el(
      "form",
      { onsubmit: (e) => e.preventDefault() },
      el(
        "fieldset",
        {},
        el("legend", { textContent: "Person" }),
        field(
          "Name",
          write(draft.name, (v) => (draft.name = v)),
        ),
        field(
          "Body",
          choose(
            bodies.custom.map((b) => [b.key, b.name]),
            draft.body,
            (v) => (draft.body = v),
          ),
        ),
        el("a", {
          href: `?p=${ctx.projectId}&tab=editor-bodies`,
          textContent: "Sculpt bodies in the Body Library",
        }),
        field(
          "Face",
          choose(
            used((p) => p.face),
            draft.face,
            (v) => (draft.face = v),
          ),
        ),
        field(
          "Skin",
          write(draft.skin, (v) => (draft.skin = v), "color"),
        ),
        field(
          "Hair",
          choose(
            used((p) => p.hair?.["style.hairStyle"]),
            hair["style.hairStyle"],
            (v) => (hair["style.hairStyle"] = v),
          ),
        ),
        field(
          "Hair colour",
          write(hair["style.hairColor"], (v) => (hair["style.hairColor"] = v), "color"),
        ),
      ),
      el(
        "fieldset",
        {},
        el("legend", { textContent: "Clothes" }),
        field(
          "Outfit",
          choose(Object.entries(WEAR), draft.wear?.join("+"), (v) => (draft.wear = v.split("+"))),
        ),
        ...Object.entries(DYED).map(([k, label]) => swatched(k, label)),
        el("div", { className: "worn" }, ...worn),
      ),
      el(
        "details",
        {},
        el("summary", { textContent: "Whole recipe" }),
        el("p", {
          textContent: "Everything else, such as trims, cut, features and stance. Edits here fill in the fields above.",
        }),
        whole,
      ),
      el("div", { className: "acts" }, save, make),
    );
    refresh();
    return out;
  }

  // Someone else may have saved another person since this page read the book: only this one is replaced.
  async function keep() {
    const id = who,
      mine = structuredClone(draft),
      now = (await ask(pack)).data;
    if (!same(now.people[id], book.people[id]) && !same(now.people[id], mine))
      throw new Error(`${id} was changed elsewhere since you opened it. Reload the page, then make your change again.`);
    now.people[id] = mine;
    await ask(pack, now, "PUT");
    book = now;
    drawCast();
    drawSheet();
    say(`${id} saved.`);
  }

  async function build() {
    if (!same(draft, book.people[who])) await keep();
    const id = who;
    job = (await ask(`${ctx.apiBase}/tools/wardrobe-make/run`, { args: { who: id } })).job;
    drawSheet();
    say(`Building ${id}. This takes a few minutes; you can go on working.`);
    follow(job.id, id);
  }

  async function follow(jobId, id) {
    try {
      while (!gone) {
        await new Promise((r) => setTimeout(r, 3000));
        const got = await ask(`${ctx.apiBase}/jobs/${jobId}`);
        if (got.job.status === "queued" || got.job.status === "running") continue;
        job = null;
        await read();
        drawCast();
        if (who === id) drawSheet();
        if (got.job.status === "done") say(`${id} built.`);
        else say(`${id} was not built: ${got.job.error || got.job.status}. See ${OUT}/${id}/build.log.`, true);
        return;
      }
    } catch (e) {
      job = null;
      if (!gone) say(`Lost sight of the build of ${id}: ${e.message}`, true);
    }
  }

  const stop = ctx.onRouteChange((route) => {
    const id = route?.replace(/^\//, "");
    if (id in book.people && id !== who) open(id, false);
  });
  try {
    await read();
    const at = ctx.route?.replace(/^\//, "");
    who = at in book.people ? at : Object.keys(book.people)[0];
    draft = structuredClone(book.people[who]);
    drawCast();
    drawSheet();
  } catch (e) {
    say("The recipes could not be read: " + e.message, true);
  }
  return () => {
    gone = true;
    stop?.();
    host.remove();
  };
}
