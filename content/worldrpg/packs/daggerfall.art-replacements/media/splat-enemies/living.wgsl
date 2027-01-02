// Skins that live, over any figure with a skeleton (authoring/tools/people/wardrobe/finish/living.py makes what they go by).
// The vertex colour is where a point is on the figure at rest, in metres about its feet, and its alpha how far along a tongue of flame
// it is; the paint's alpha is how much of the living stuff shows there, and none at all where something is worn over it.
#import rusty::types::{Surface, Vertex, Caster}
#import rusty::material::{material, albedo, albedo_sampler}
#import rusty::view::frame
#import rusty::shade::standard_shade

const BOX: f32 = 4.0;

fn hash(p: vec3<f32>) -> f32 {
    var q = fract(p * 0.1031);
    q += dot(q, q.zyx + 31.32);
    return fract((q.x + q.y) * q.z);
}

// 0 to 1, a cell a unit
fn noise(p: vec3<f32>) -> f32 {
    let i = floor(p);
    let f = fract(p);
    let u = f * f * (3.0 - 2.0 * f);
    let x = vec2<f32>(0.0, 1.0);
    let a = mix(mix(hash(i), hash(i + x.yxx), u.x), mix(hash(i + x.xyx), hash(i + x.yyx), u.x), u.y);
    let b = mix(mix(hash(i + x.xxy), hash(i + x.yxy), u.x), mix(hash(i + x.xyy), hash(i + x.yyy), u.x), u.y);
    return mix(a, b, u.z);
}

fn resting(colour: vec3<f32>) -> vec3<f32> {
    return (colour - 0.5) * BOX;
}

// How far a place is from the cracks of a crust, in cells: how much nearer the nearest of a scatter of points is than the next.
fn seam(at: vec3<f32>) -> f32 {
    let bend = at * 0.6;
    let p = at + 1.2 * vec3<f32>(noise(bend), noise(bend + 31.0), noise(bend + 67.0));
    let cell = floor(p);
    var near = vec2<f32>(9.0, 9.0);
    for (var i = 0; i < 27; i++) {
        let c = cell + vec3<f32>(f32(i % 3), f32((i / 3) % 3), f32(i / 9)) - 1.0;
        let d = distance(p, c + vec3<f32>(hash(c), hash(c + 17.0), hash(c + 43.0)));
        near = select(vec2<f32>(near.x, min(near.y, d)), vec2<f32>(d, near.x), d < near.x);
    }
    return near.y - near.x;
}

// What is at its fullest, as eyes are, 0 to 1.
fn full(alpha: f32) -> f32 {
    return smoothstep(0.97, 1.0, alpha);
}

// What is worn over the skin, as armour and cloth are, 0 or 1.
fn worn(alpha: f32) -> f32 {
    return step(alpha, 0.01);
}

// How much a face has of the light of its own eyes, which are at `eyes`, each side.
fn faced(at: vec3<f32>, eyes: vec3<f32>) -> f32 {
    return exp(-distance(vec3<f32>(abs(at.x), at.yz), eyes) / 0.035);
}

// the middle of the chest at rest
const HEART: vec3<f32> = vec3<f32>(0.0, 1.36, 0.04);

// parameters[0]: cells to a metre, metres risen a second, contrast, glow
// parameters[1]: how far a tongue leaps, metres; how far it sways; how far the skin heaves; what a strike adds
// parameters[2..6]: the colours from cool to hot, each from the heat in its w
#ifdef FIRE
// A tongue's own picture has a cell of the sheet to itself, an eighth of it wide with a border: eight tongues side by side, root at
// the top. x is how far off its middle, 0 to 1, y how far along.
fn on_tongue(uv: vec2<f32>) -> vec2<f32> {
    let own = (fract(uv * 8.0) - 1.0 / 64.0) * 32.0 / 31.0;
    return vec2<f32>(abs(fract(own.x * 8.0) * 2.0 - 1.0) / 0.84, own.y);
}

fn flame(at: vec3<f32>, time: f32) -> f32 {
    let cells = material.parameters[0].x;
    let p = at * vec3<f32>(cells, cells * 0.6, cells);
    let up = vec3<f32>(0.0, time * material.parameters[0].y * cells * 0.6, 0.0);
    let bend = vec3<f32>(noise(p * 0.8 - up * 0.6), noise(p * 0.8 - up * 0.5 + 19.0), noise(p * 0.8 - up * 0.6 + 47.0)) - 0.5;
    let q = p + bend * 2.6;
    // ribbons, where the noise passes its middle, and finer ones between
    let wide = 1.0 - abs(2.0 * noise(q - up) - 1.0);
    let fine = 1.0 - abs(2.0 * noise(q * 2.3 - up * 1.7 + 7.0) - 1.0);
    return 0.62 * wide * wide + 0.38 * fine * fine;
}

fn hue(heat: f32) -> vec3<f32> {
    var c = material.parameters[2].rgb;
    for (var i = 3; i < 7; i++) {
        let step = material.parameters[i];
        c = mix(c, step.rgb, smoothstep(step.w - 0.05, step.w + 0.05, heat));
    }
    return c;
}

// how high a tongue stands now, 0 to 1 of its length
fn standing(root: vec3<f32>, time: f32) -> f32 {
    return 0.25 + 0.95 * noise(vec3<f32>(root.x * 31.0 + root.z * 17.0, root.y * 23.0, time * 1.9));
}

fn shade(surface: Surface) -> vec4<f32> {
    let paint = textureSample(albedo, albedo_sampler, surface.uv);
    let at = resting(surface.tint.rgb);
    let time = frame.time.x + surface.instance_parameter.w;
    let flare = surface.instance_parameter.x * material.parameters[1].w;
    let cold = surface.instance_parameter.z;
    let form = dot(paint.rgb, vec3<f32>(0.3, 0.6, 0.1)) * 4.0;
    let view = normalize(frame.camera.xyz - surface.world_position);
    let rim = 1.0 - abs(dot(surface.normal, view));
    var heat = mix(paint.a, 0.6, surface.tint.a) + material.parameters[0].z * (flame(at, time) - 0.42);
    if surface.tint.a > 0.5 {
        let on = on_tongue(surface.uv);
        let stands = standing(at, time) + 0.5 * flare - 1.3 * cold;
        if stands < 0.02 {
            discard;
        }
        let high = on.y / stands;
        let lick = noise(vec3<f32>(at.x * 40.0 + on.x * 2.0, on.y * 5.0 - time * 3.4, at.z * 40.0));
        // round at the root, and in tatters above
        let edge = on.x * (1.0 + 0.9 * smoothstep(0.12, 0.0, on.y)) + 1.5 * high * high - 0.9 * (lick - 0.5) * (0.3 + on.y);
        if edge > 1.0 {
            discard;
        }
        let tongue = 0.98 - 0.46 * high - 0.16 * edge * edge + 0.3 * (lick - 0.5);
        heat = mix(heat, tongue, smoothstep(0.05, 0.38, on.y));
    } else {
        heat += 0.34 * clamp(form - 0.75, -0.9, 0.5) + 0.14 * rim * rim;
    }
    // what is at its hottest, as eyes are, burns steadily
    heat = mix(heat, 1.15, full(paint.a) * (1.0 - surface.tint.a)) + flare - 1.2 * cold;
    // what has burnt out is a crust of ash, with embers in the cracks of it
    if cold > 0.0 {
        heat += cold * smoothstep(0.14, 0.02, seam(at * 15.0)) * (0.95 + 0.25 * noise(at * 5.0 + vec3<f32>(0.0, 0.0, time * 0.5)));
    }
    let colour = hue(heat);
    var lit = surface;
    let ash = vec3<f32>(0.035, 0.030, 0.028) * (0.35 + 1.3 * noise(at * 60.0)) * (0.5 + form);
    // what burns gives light and takes none, so that a lamp beside it doesn't wash it out
    let burns = smoothstep(0.15, 0.55, heat);
    let over = worn(paint.a) * (1.0 - surface.tint.a);
    lit.base = vec4<f32>(mix(mix(colour, ash, cold * smoothstep(0.35, 0.05, heat)) * (1.0 - burns), paint.rgb, over), 1.0);
    lit.roughness = mix(0.9, 0.7, over);
    lit.emission = colour * material.parameters[0].w * burns * (1.0 - over);
    return vec4<f32>(standard_shade(lit).rgb, 1.0);
}

fn displace(vertex: Vertex) -> vec3<f32> {
    let at = resting(vertex.color.rgb);
    let time = frame.time.x;
    if vertex.color.a > 0.5 {
        let far = on_tongue(vertex.uv).y;
        // what passes a place on the tongue passed the root a little before
        let p = vec3<f32>(at.x * 11.0 + 3.0, at.y * 11.0 + far * 2.2 - time * 2.6, at.z * 11.0);
        let swing = vec3<f32>(noise(p) - 0.5, 0.0, noise(p + 57.0) - 0.5) * 2.0 * material.parameters[1].y * far;
        return vertex.world_position + swing + vec3<f32>(0.0, material.parameters[1].x * far * far, 0.0);
    }
    return vertex.world_position + vertex.world_normal * material.parameters[1].z * (noise(at * 7.0 - vec3<f32>(0.0, time * 1.3, 0.0)) - 0.5);
}

// flames throw no shadow
fn cast_shadow(caster: Caster) {
    if caster.alpha > 0.0 {
        discard;
    }
}
#endif

// Iron over a furnace: it shows in the cracks of the plate, beats as a heart does, outward from the chest, and runs down the arms into a
// blow.
// parameters[0]: cracked plates to a metre, how wide a crack is, how far its glow spreads over the iron, glow
// parameters[1]: beats a second, how much of the glow beats, what a strike adds, how much of the iron is cracked
// parameters[2..4]: the colours from barely hot to hottest
// parameters[5]: metalness, roughness, how much the iron about a crack is lit by it
// parameters[6]: where its eyes are, and how much they light its face
#ifdef IRON
fn shade(surface: Surface) -> vec4<f32> {
    let paint = textureSample(albedo, albedo_sampler, surface.uv);
    let at = resting(surface.tint.rgb);
    let time = frame.time.x + surface.instance_parameter.w;
    let strike = surface.instance_parameter.x;
    let cold = surface.instance_parameter.z;
    let cells = material.parameters[0];
    let beats = material.parameters[1];
    let split = smoothstep(1.0 - beats.w, 1.25 - beats.w, noise(at * 5.0 + 3.0)) * step(0.02, paint.a);
    let off = seam(at * cells.x);
    let along = (abs(at.x) - 0.20) / 0.42;
    let run = smoothstep(0.0, 0.25, along) * smoothstep(along - 0.35, along, strike * 1.3);
    // two beats and a rest, later the further from the heart
    let beat = fract(time * beats.x - 0.35 * distance(at, HEART));
    let first = (beat - 0.14) * 11.0;
    let second = (beat - 0.40) * 11.0;
    let thump = exp(-first * first) + 0.6 * exp(-second * second);
    let crack = smoothstep(cells.y, cells.y * 0.25, off) * split;
    let round = exp(-off / cells.z) * split;
    var heat = paint.a * (1.0 - beats.y + beats.y * thump) + beats.z * run;
    heat = heat * (crack + 0.30 * round) + 0.30 * run * round;
    let flicker = 0.9 + 0.2 * noise(vec3<f32>(time * 3.0, at.y * 9.0, at.x * 9.0));
    heat = mix(heat, 1.05 * flicker + 0.3 * strike, full(paint.a)) * (1.0 - cold);
    var colour = mix(material.parameters[2].rgb, material.parameters[3].rgb, smoothstep(0.10, 0.55, heat));
    colour = mix(colour, material.parameters[4].rgb, smoothstep(0.60, 1.25, heat));
    var lit = surface;
    lit.base = vec4<f32>(paint.rgb * (1.0 - 0.9 * max(crack, full(paint.a))), 1.0);
    lit.metalness = material.parameters[5].x * step(0.02, paint.a);
    lit.roughness = mix(0.9, material.parameters[5].y, step(0.02, paint.a));
    // the iron about a crack stands in its light
    let near = exp(-off / 0.45) * split * (1.0 - cold) * (paint.a * (1.0 - 0.5 * beats.y + 0.5 * beats.y * thump) + run);
    lit.emission = colour * cells.w * smoothstep(0.02, 0.45, heat) + paint.rgb * material.parameters[3].rgb * material.parameters[5].z * near
        + paint.rgb * material.parameters[4].rgb * material.parameters[6].w * faced(at, material.parameters[6].xyz) * (1.0 - cold);
    return vec4<f32>(standard_shade(lit).rgb, 1.0);
}
#endif

// Flesh that is alive piece by piece: it breathes, here and there a muscle jumps, and blood goes through its veins from the heart.
// parameters[0]: veins to a metre, how wide, how dark, how much a pulse lights them
// parameters[1]: breaths a second, how deep in metres, how far a muscle jumps, pulses a second
// parameters[2]: the veins' colour, and how much a strike fills them
// parameters[3]: the blood's colour as it passes, and how much it reddens the skin
// parameters[4]: roughness; [5]: its eyes' light; [6]: where they are, and how much they light its face
#ifdef FLESH
fn vein(at: vec3<f32>) -> f32 {
    let p = at * material.parameters[0].x;
    let q = p + 1.5 * vec3<f32>(noise(p * 1.7), noise(p * 1.7 + 23.0), noise(p * 1.7 + 41.0));
    let wide = abs(2.0 * noise(q) - 1.0);
    let fine = abs(2.0 * noise(q * 2.1 + 9.0) - 1.0);
    let w = material.parameters[0].y;
    let here = smoothstep(0.42, 0.62, noise(at * 6.0 + 77.0));
    return here * max(smoothstep(w, w * 0.3, wide), 0.6 * smoothstep(w * 0.9, w * 0.2, fine));
}

fn shade(surface: Surface) -> vec4<f32> {
    let paint = textureSample(albedo, albedo_sampler, surface.uv);
    let at = resting(surface.tint.rgb);
    let time = frame.time.x + surface.instance_parameter.w;
    let strike = surface.instance_parameter.x;
    let hurt = surface.instance_parameter.y;
    let cold = surface.instance_parameter.z;
    let shows = paint.a * (1.0 - full(paint.a));
    let blood = vein(at) * shows;
    let wave = pow(0.5 + 0.5 * cos(6.2832 * (time * material.parameters[1].w - 1.1 * distance(at, HEART))), 5.0);
    let fills = max(wave, strike * material.parameters[2].w) * (1.0 - cold);
    var skin = mix(paint.rgb, paint.rgb * material.parameters[2].rgb, min(blood * material.parameters[0].z, 1.0));
    let red = (0.35 * wave + strike + hurt) * shows * material.parameters[3].w * (1.0 - cold);
    skin = mix(skin, skin * vec3<f32>(1.55, 0.72, 0.66), min(red * (0.4 + 0.9 * noise(at * 9.0)), 1.0));
    let grey = dot(skin, vec3<f32>(0.3, 0.6, 0.1));
    skin = mix(skin, mix(vec3<f32>(grey), skin, 0.35) * vec3<f32>(0.72, 0.78, 0.68), cold);
    var lit = surface;
    lit.base = vec4<f32>(skin * (1.0 - 0.9 * full(paint.a)), 1.0);
    lit.roughness = material.parameters[4].x;
    lit.emission = material.parameters[3].rgb * material.parameters[0].w * blood * fills + material.parameters[5].rgb * (full(paint.a) + skin * material.parameters[6].w * faced(at, material.parameters[6].xyz)) * (1.0 - cold);
    return vec4<f32>(standard_shade(lit).rgb, 1.0);
}

fn displace(vertex: Vertex) -> vec3<f32> {
    let at = resting(vertex.color.rgb);
    let moves = material.parameters[1];
    let time = frame.time.x;
    let chest = smoothstep(0.34, 0.06, distance(at * vec3<f32>(0.8, 1.0, 1.0), HEART - vec3<f32>(0.0, 0.06, 0.0)));
    let breath = chest * moves.y * (0.5 + 0.5 * sin(6.2832 * moves.x * time));
    // each moment another few places jump
    let moment = time * 0.9;
    let which = noise(at * 6.5 + floor(moment) * 19.0);
    let jump = smoothstep(0.60, 0.78, which) * pow(sin(3.1416 * fract(moment)), 2.0) * (0.65 + 0.35 * sin(time * 41.0));
    let body = smoothstep(1.56, 1.46, at.y) * smoothstep(0.62, 0.52, abs(at.x));
    return vertex.world_position + vertex.world_normal * body * (breath + moves.z * jump);
}
#endif

// Ice that is seen into: cracks lie at two depths under its faces, a light drifts about behind them, and frost glitters on top. A wound
// whitens it with new cracks, and when it dies its light goes out.
// parameters[0]: cracked pieces to a metre, how deep the nearer cracks lie and the further ones, glow
// parameters[1]: how fast the light drifts, how much the frost glitters, how frosted it is, what a strike adds
// parameters[2]: the light's colour; [3]: the cracks'; [4]: its rim's, and how clear it is
// parameters[5]: roughness
#ifdef ICE
fn shade(surface: Surface) -> vec4<f32> {
    let paint = textureSample(albedo, albedo_sampler, surface.uv);
    let at = resting(surface.tint.rgb);
    // where the view goes on to under the skin, as the figure is at rest: what a step along the skin is there, by what it is here
    let dx = dpdx(surface.world_position);
    let dy = dpdy(surface.world_position);
    let ax = dpdx(at);
    let ay = dpdy(at);
    let view = normalize(surface.world_position - frame.camera.xyz);
    let n = surface.normal;
    let down = max(-dot(view, n), 0.45);
    let aside = (view + n * dot(-view, n)) / down;
    let xx = dot(dx, dx);
    let xy = dot(dx, dy);
    let yy = dot(dy, dy);
    let det = max(xx * yy - xy * xy, 1e-20);
    let u = dot(aside, dx);
    let v = dot(aside, dy);
    let slide = ((u * yy - v * xy) * ax + (v * xx - u * xy) * ay) / det;
    let facing = cross(dx, dy);
    let inner = cross(ax, ay);
    let inward = -normalize(inner + vec3<f32>(0.0, 1e-12, 0.0)) * sign(dot(facing, n));
    let under = inward + clamp(slide, vec3<f32>(-1.6), vec3<f32>(1.6));
    let grain = length(fwidth(at));

    let time = frame.time.x + surface.instance_parameter.w;
    let strike = surface.instance_parameter.x;
    let hurt = surface.instance_parameter.y;
    let cold = surface.instance_parameter.z;
    let ice = material.parameters[0];
    let near = at + under * ice.y;
    let far = at + under * ice.z;
    let one = smoothstep(0.10, 0.01, seam(near * ice.x)) * smoothstep(0.35, 0.60, noise(near * 7.0 + 5.0));
    let two = smoothstep(0.16, 0.0, seam(far * ice.x * 0.6 + 9.0));
    let drift = vec3<f32>(0.0, -time, 0.6 * time) * material.parameters[1].x;
    let behind = smoothstep(0.34, 0.72, noise(far * 6.0 + drift) * 0.7 + noise(far * 13.0 - drift * 1.7) * 0.3);
    let light = paint.a * paint.a * (0.25 + 0.95 * behind) * (1.0 + material.parameters[1].w * strike) * (1.0 - cold);
    let rim = pow(1.0 - clamp(dot(-view, n), 0.0, 1.0), 3.0);

    let fresh = smoothstep(0.12 * max(hurt, 0.8 * cold), 0.0, seam(at * ice.x * 1.5)) * step(0.01, hurt + cold);
    let frost = material.parameters[1].z * smoothstep(0.40, 0.95, noise(at * 60.0) * 0.35 + noise(at * 170.0) * 0.25 + 0.55 * clamp(n.y, 0.0, 1.0));
    let grit = at * 260.0;
    let cell = floor(grit);
    let bit = smoothstep(0.42, 0.12, distance(grit, cell + 0.5));
    let turn = fract(hash(cell) * 9.0 + dot(view, vec3<f32>(3.1, 4.7, 2.9)) * 1.7);
    let spark = bit * smoothstep(0.95, 1.0, turn) * step(0.80, hash(cell + 7.0)) * smoothstep(0.006, 0.0015, grain);

    var lit = surface;
    let over = worn(paint.a);
    let clear = material.parameters[4].w;
    var base = paint.rgb * mix(1.0, 0.45 + 0.5 * two, clear);
    base = mix(base, vec3<f32>(0.80, 0.90, 0.95), clamp(0.55 * one * clear + 0.7 * frost + 0.85 * fresh * hurt + 0.25 * cold, 0.0, 1.0));
    base = base * (1.0 - 0.8 * max(fresh, full(paint.a)) * cold);
    lit.base = vec4<f32>(mix(base, paint.rgb, over), 1.0);
    lit.roughness = mix(mix(material.parameters[5].x, 0.8, clamp(frost + 0.6 * cold, 0.0, 1.0)), 0.7, over);
    lit.emission = (ice.w * (material.parameters[2].rgb * light + material.parameters[3].rgb * (0.5 * one + 0.8 * two) * (0.12 * (1.0 - cold) + light))
        + material.parameters[4].rgb * rim * (1.0 - 0.7 * cold)
        + vec3<f32>(0.9, 1.0, 1.1) * (spark * material.parameters[1].y + 0.3 * fresh * hurt)
        + material.parameters[3].rgb * full(paint.a) * (1.6 + 2.0 * strike) * (1.0 - cold)) * (1.0 - over);
    return vec4<f32>(standard_shade(lit).rgb, 1.0);
}
#endif
