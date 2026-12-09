# Concept art for a Dagger character

How a Daggerfall townsperson becomes the high-resolution front painting the rest of the character pipeline starts from
(`01-concept/approved/front.png` in a character's folder). This is the route every villager front was made by.

The classic sprite is never shown to the image model. It is about 75 px tall, and a model given it copies its low-resolution
oddities: blocky folds, a pose that is a walking frame, 1995 CG shading. Instead the sprite is read once, by a person or an
agent, into a plain costume description, and the painting is drawn from that text alone. The painting agrees with the
classic on what she wears and what colour it is. It owes nothing to the sprite's pixels.

```
classic frames (5 views, 75 px)  ──1 describe──▶  costume brief (one sentence, briefs.json)
                                                        │
                                  ──2 front────▶  New B front painting, 832×1216 (front.py)
                                                        │
                                  ──3 review───▶  Patch marks it; edits only after his mark
                                                        │
                                                        ▼
                                  01-concept/approved/front.png  →  back painting, pair check, scaffold …
```

The sprite-anchored route (the sprite itself as the image input) is a separate experiment and is not part of this route.
See [`sprite-anchored-wip/`](sprite-anchored-wip/README.md).

## Run it for a new character

Run the commands from the Rusty Dagger repository root. Working images and their sidecars go under
`local/art/generated/studies/people-concept/`. That directory also holds the copied sample runs for 128 and 456
on the authoring host.

1. **Sheet of the classic frames.**

   ```sh
   python3 authoring/tools/people/concept/sheet.py 456
   ```

   The sheet shows the five directional frames (front, front-right, right, back-right, back), enlarged without smoothing.
   They come from rusty-dagger's reference export, `local/art/reference/daggerfall-remaining-directional-unmirrored-r01/townspeople/`.
   A character that is not a townsperson needs its own frames on a sheet like this one.

2. **Write the costume brief.** Follow [`describe.md`](describe.md): one sentence, neutral, read from all five views. Add it
   to `briefs.json` under the character's id with its pronoun, and add any guess to `uncertainty`. This is the step that
   carries the classic's design forward, so take the time to get it right. All 24 townspeople already have one.

3. **Front painting.**

   ```sh
   python3 authoring/tools/people/concept/front.py 456 --seeds 1,2,3
   python3 authoring/tools/people/concept/front.py 456 --print
   ```

   The output includes `front-s1.png`, `front.prompt.txt` and a graph JSON per image. Use `--comfy URL` to select
   the producer host. The script assembles the prompt from four parts. Only the brief changes from one character to the next:
   1. the style line;
   2. the brief;
   3. the turnaround stance: costume fitting / turnaround sheet front view, symmetrical, arms in a wide A, slate ground,
      light from overhead;
   4. the ink-and-gouache art-direction paragraph.

   It runs [`front-template.graph.json`](front-template.graph.json) on the GPU lab's ComfyUI, about 6 s an image:
   - `krea2_turbo_fp8_scaled`;
   - LoRAs Brom 0.35, Elmore 0.45 and RetroInk 0.45 ("New B");
   - 832×1216, 8 steps, cfg 1, euler/simple.

   This is the graph villager 456's approved front was made with. Checked 2026-11-20: `front.py 456` rebuilds her recorded
   prompt word for word, except "his body" in the light sentence, now "her body" (the recorded fronts all said "his").
   Seed 1 matches her approved design.

4. **Submit and review.** Compare the candidates against the classic sheet for garments, colours, patterns, hood,
   belt, pouch and footwear. Submit candidates to [Studio's concepts](../../../cms/README.md#concept-art)
   with their actual prompt, seed, and saved workflow graph. Use the character's ID for the submission, such as
   `npc-456` for brief ID `456`. Download the selected image with `studio concept approved` for the back view
   or scaffold.

What comes next (back painting, pair check, scaffold, orbit) is the character route on the wiki: `rusty-dagger/splat-characters`.

## Custom-Trained Krea 2 Style LoRA (`rusty-dagger-style-v1-krea2`)

For newer `txt2img` or Stage 2 style passes, a custom house-style LoRA trained on our curated Rusty Dagger character set (`961` images, rank 32, `krea2_raw_bf16`) is available on the shared NAS (`/mnt/den-nas-dev/comfy/models/loras/`) and synced to `gpu-lab`, `den-nimo`, and `den-m5`:

- **LoRA file:** `rusty-dagger-style-v1-krea2.safetensors`
- **Base inference graph:** `krea2_turbo_fp8_scaled.safetensors`, `qwen3vl_4b_fp8_scaled.safetensors` (`type: krea2`), `qwen_image_vae.safetensors`, `832×1216` (or `1024×1024`), `8` steps, `cfg 1.0`, `euler / simple` (same base nodes as [`front-template.graph.json`](front-template.graph.json)).
- **Trigger token:** `rd_gouache` (put at the start of the prompt).
- **Strength sweet spot on Krea 2 Turbo:** **`0.55–0.65` (default `0.60`)**. Do not run at `0.80–1.00` on `krea2_turbo_fp8_scaled`—high strengths overdrive Turbo contrast and crush `#30343b` dark slate backgrounds toward black/teal.
- **Pose freedom:** At `0.55–0.60`, the LoRA does not force an A-pose when prompted for static, three-quarter, or dynamic stances.

### Recommended `txt2img` recipes

1. **Warm paperback pulp cover (`txt2img`, 1-pass — cleanest default):**
   - **LoRAs:** `rusty-dagger-style-v1-krea2.safetensors` @ `0.60` + `Retro_Dark_Fantasy_Illustration_krea2_3352765_epoch_8.safetensors` @ `0.35–0.45` (drop `RetroInk` to `0.25` or omit it for softer oil brushwork).
   - **Prefix:** `rd_gouache, dark_fantasy_illustration. `
   - **Style cue:**
     > Painted in the lush, warm tradition of classic 1980s and 1990s paperback pulp fantasy novel cover art: rich dry-brush oil and opaque matte gouache brushwork, painterly tonal modeling with warm luminous skin and weathered fabric and metal textures, subtle soft dark-umber painted edges rather than hard comic-book ink outlines, vivid grounded local pigments, soft even overhead daylight, well-lit expressive face. Plain flat dark slate-grey background, RGB 48,52,59, no floor, no scenery, no cast shadow, no border.
   - **Avoid in 1-pass `txt2img`:** Do not prompt `"pen-and-ink contour lines"` + `"crosshatching"` alongside `RetroInk >= 0.45` at `denoise = 1.0`—Turbo snaps into thick pure-black comic outlines and flat cartoon faces.

2. **Non-toony ink-wash matte gouache (`txt2img`, 2-pass Krea 2 only — matches existing CMS art with no model swap):**
   - **Pass 1 (`denoise = 1.0`, no `RetroInk`):** `rusty-dagger-style-v1-krea2.safetensors` @ `0.30–0.55` with a realistic dark-umber ink-and-wash character prompt. Leaving `RetroInk` out of Pass 1 locks realistic adult facial structure, anatomy, and `#30343b` slate.
   - **Pass 2 (`denoise = 0.38`):** Refine Pass 1 with `rusty-dagger-style-v1-krea2.safetensors` @ `0.60` (pure weathered matte gouache) or `0.60` + `RetroInk` @ `0.35` (crisp fine-umber fold seams and graphic gouache planes without tooniness).

## Pose-Locking with Qwen-Image 2.1 → Styling in Krea 2 (Pure `txt2img` Friendly)

When a project needs exact, repeatable character poses from `txt2img` (for rigging, turnarounds, or matched lineups) before applying a custom Krea 2 style LoRA, run **Qwen-Image 2.1 + Fun ControlNet Union** as Stage 1 and style the output in Krea 2 as Stage 2. This works cleanly out of the box with stock Qwen-Image 2.1, or with our custom-trained Qwen 2.1 style LoRA **`rusty-dagger-style-v1-qwen21.safetensors`** (installed in `/mnt/den-nas-dev/comfy/models/loras/` and synced to `gpu-lab`, `den-nimo`, `den-m5`): attach it to the Qwen UNET via `LoraLoaderModelOnly` at **`0.50–0.65` (default `0.55`)** with trigger `rd_gouache`—do not run at `>= 0.80` on `qwen_image_2.1_int8_convrot`, where high LoRA strength overflows INT8 quantization.

### Stage 1 — Qwen-Image 2.1 Pose Lock (`832×1216`, 25 steps, `cfg 1.0`)

- **Base models:** `qwen_image_2.1_int8_convrot.safetensors`, `qwen3vl_8b_int8_convrot.safetensors` (`type: qwen_image`), `qwen_image_2.1_vae_bf16.safetensors`, wrapped with `QwenImage21Cache`.
- **Pure `txt2img` (no sprite or portrait input):** Simply leave `images.image_1` unconnected on `TextEncodeQwenImage21` (`min: 0` reference images).
- **ControlNet pose-lock wiring** (implemented in [`sprite-anchored-wip/sprite_front.py`](sprite-anchored-wip/sprite_front.py) and [`sprite-anchored-wip/ui-workflows/rusty-concept-apose-poselock-2stage.json`](sprite-anchored-wip/ui-workflows/rusty-concept-apose-poselock-2stage.json)):
  - Load `qwen_image_2.1_fun_controlnet_union_int8_convrot.safetensors` via `ModelPatchLoader` and attach it through `ZImageFunControlnet` (`model` ← `QwenImage21Cache`, `vae` ← `qwen_image_2.1_vae_bf16`).
  - **Pose control (`image`):** Use [`sprite-anchored-wip/pose-lock/dwpose-832x1216.png`](sprite-anchored-wip/pose-lock/dwpose-832x1216.png) (`strength = 1.00`, `start_percent = 0.0`, `end_percent = 0.60` for painterly freedom or `0.95` for strict silhouette lock). The DWPose stick figure enforces our canonical 22° arm spread, forward elbow bend, palm-inward curled hands, and parallel hip-width feet with **zero body-proportion bias** across male, female, stocky, robed, or armored builds. Optional depth presets [`xbot-depth-832x1216.png`](sprite-anchored-wip/pose-lock/xbot-depth-832x1216.png) and [`ybot-depth-832x1216.png`](sprite-anchored-wip/pose-lock/ybot-depth-832x1216.png) are bundled when stricter `0°` foot-angle depth lock is needed.
  - **Background border lock (optional, recommended for clean cutouts):** Pass `inpaint_image` = [`slate-bg-832x1216.png`](sprite-anchored-wip/pose-lock/slate-bg-832x1216.png) and `mask` = `ImageToMask` (`channel: "red"`) of [`xbot-regen-mask-832x1216.png`](sprite-anchored-wip/pose-lock/xbot-regen-mask-832x1216.png) (or `ybot-regen-mask-832x1216.png`) to keep the outer canvas flat `#30343b` slate.

### Stage 2 — Style Pass in Krea 2 Turbo (`img2img`, 8 steps, `cfg 1.0`, `euler / simple`)

Encode Stage 1's output with `qwen_image_vae.safetensors` and denoise with `krea2_turbo_fp8_scaled.safetensors` + your style LoRA stack (e.g. `rusty-dagger-style-v1-krea2.safetensors` @ `0.60`, solo or with `RetroInk` @ `0.35`). **Match Stage 1's style wording to the Stage 2 target** because low-denoise Stage 2 preserves Stage 1's underlying linework:

- **Warm pulp oil/gouache finish:** Prompt Stage 1 for *soft dry-brush oil and opaque matte gouache with zero pen-and-ink outlines or crosshatching*, then run Stage 2 at **`denoise = 0.45–0.48`**.
- **Crisp ink-wash / tabletop matte gouache finish:** Prompt Stage 1 for *delicate dark-umber pen-and-ink seams and fine fold crosshatching with muted gouache washes*, then run Stage 2 at **`denoise = 0.38`**.

### Ready-to-run Dual Custom-RD ComfyUI UI workflows (`RD-Qwen 0.55 → RD-Krea 0.60`, zero third-party LoRAs)

Bundled in `sprite-anchored-wip/ui-workflows/` and mirrored to the `gpu-lab` ComfyUI sidebar:
- [`rusty-concept-rd-2stage-txt2img.json`](sprite-anchored-wip/ui-workflows/rusty-concept-rd-2stage-txt2img.json) — pure `txt2img` (no reference image)
- [`rusty-concept-rd-2stage-sprite.json`](sprite-anchored-wip/ui-workflows/rusty-concept-rd-2stage-sprite.json) — sprite-anchored `img2img` (1:1 style match to `txt2img`)
- [`rusty-concept-rd-2stage-poselock-txt2img.json`](sprite-anchored-wip/ui-workflows/rusty-concept-rd-2stage-poselock-txt2img.json) — pure `txt2img` with Qwen 2.1 Fun ControlNet Union DWPose + `#30343b` slate border lock

## Asset Studio Hub Registry (`studio imggen`)

All concept-art pipelines, bundled pose-lock assets, training datasets, and promoted house-style LoRAs are registered in `authoring/imggen/` and promoted to the shared **Asset Studio Hub** (`hub:<id>`) so other projects can inspect, adopt (`studio imggen hub use <id>`), or run them directly:

| Workflow ID (Hub) | Active | Deliverable & Lineage |
| --- | --- | --- |
| `rd-character-front` | `v2` | Pure `txt2img` front painting (`v1`: New B `front.py` → `v2`: Dual-RD Soft Warm Pulp `RD-Qwen 0.55 → RD-Krea 0.60, d=0.45`) |
| `rd-character-front-poselock` | `v2` | Riggable empty-handed 22° A-pose front with bundled DWPose + slate + regen mask assets (`v1`: New B → `v2`: Dual-RD Soft Warm Pulp) |
| `rd-character-front-sprite` | `v2` | Sprite-anchored 2-stage repaint preserving classic pose/props (`v1`: New B → `v2`: Dual-RD Soft Warm Pulp) |
| `rd-character-back` | `v1` | Single-stage 180° back view from an approved front painting (MiniMax H3 `p-h3-image_w4a8`, `back_ph3.py`) |
| `rd-character-turnaround-4view` | `v1` | Aligned 4-view orthographic turnaround sheet `4096×1536` (MiniMax H3 `p-h3-image_w4a8`, `turnaround_4view_ph3.py`) |
| `rd-character-view-polish` | `v2` | Low-denoise (`d=0.22`) brushwork polish on sliced turnaround views (`v1`: New B → `v2`: Custom RD-Krea 0.60) |

Training lineage (also in Hub): dataset `rd-style@v1` (961 curated pairs, trigger `rd_gouache`) and LoRA models `rd-style-krea2` (`rusty-dagger-style-v1-krea2.safetensors`, default `0.60`) and `rd-style-qwen21` (`rusty-dagger-style-v1-qwen21.safetensors`, default `0.55`).

```sh
# Inspect from any project
studio imggen hub list
studio imggen workflow show hub:rd-character-front-poselock
studio imggen workflow diff hub:rd-character-front 1 2

# Run directly with automatic asset upload, PNG tagging, and SQLite provenance
studio imggen run hub:rd-character-front-poselock --host den-m5 --seeds 1-3 --out-dir /tmp/out \
  --var "subject=A stern temple witch-finder in a long black greatcoat..." --var possessive=his
```

## Why each part is there

- **Brief, not sprite.** On 2026-11-08 the 24 townspeople were described from their classic frames for the parts-rig
  work, Rusty Dagger #10670 (rusty-dagger `local/evidence/10670-townsperson/cast/gen.py`). The same sentences then fed the
  New B style study (`live-evidence/townsperson-all24-ab-20261108/`). The classic townspeople are 1995 CG renders whose
  proportions and stances are not worth keeping, but whose costumes are.
- **New B** (`Brom 0.35 + Elmore 0.45 + RetroInk 0.45`) won the style matrix: Patch picked it over New A (0.40 each) across
  all 24. See crew thread den-01M6ZZ734GS6PM7AM72KF87451, section 4.
  - Brom alone, or Frazetta, crushes the shadows.
  - Elmore alone is too photographic.
  - RetroInk at 0.75 blacks out faces.
- **Turnaround wording** (2026-11-14). The first prompt asked for a stance in words and gave a turned "heroic" stance.
  "The front view of a costume fitting or character turnaround sheet, symmetrical neutral standing pose" squared 27 of 27
  test images, where literal pose wording changed nothing. Shading "the same on both sides of the figure" and light "from
  directly overhead" even out the side light. Patch chose the wide A arms it gives over arms at the hips, which gave film
  and ghosts in bakes. Details: `live-evidence/h3-orbit-control-20261114-r01/notes.txt`.
- **Slate ground, RGB 48,52,59.** A flat ground cuts out cleanly for the keyframes and the clay passes.
- **No post-processing.** The OKLab back-projection pass left a mottled sheen and was dropped.

## Files

| File | What |
|---|---|
| `briefs.json` | The costume brief per character, its pronoun, its classic folder and any uncertainty; the region phrases |
| `describe.md` | How to write a brief |
| `sheet.py` | Classic frames sheet for describing |
| `front.py` | Brief → prompt → front paintings on ComfyUI |
| `front-template.graph.json` | The ComfyUI graph (456's approved front, `live-evidence/h3-orbit-control-20261114-r01/village/456-stB.png.graph.json`) |
| `back_ph3.py` | Back-view candidates from a selected front image |
| `sprite-anchored-wip/` | The separate sprite-anchored experiment and its two-stage graph |
