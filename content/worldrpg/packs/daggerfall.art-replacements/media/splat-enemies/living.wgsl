// Skins that live, over any figure with a skeleton (authoring/tools/people/wardrobe/finish/living.py makes what they go by).
// The vertex colour is where a point is on the figure at rest, in metres about its feet, and its alpha how far along a tongue of flame
// it is; the paint's alpha is how much of the living stuff shows there.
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

// 1 in the cracks of a crust, 0 on its plates: where the two nearest of a scatter of points are as near as each other
fn cracks(at: vec3<f32>) -> f32 {
    let p = at * 15.0 + 1.2 * vec3<f32>(noise(at * 9.0), noise(at * 9.0 + 31.0), noise(at * 9.0 + 67.0));
    let cell = floor(p);
    var near = vec2<f32>(9.0, 9.0);
    for (var i = 0; i < 27; i++) {
        let c = cell + vec3<f32>(f32(i % 3), f32((i / 3) % 3), f32(i / 9)) - 1.0;
        let d = distance(p, c + vec3<f32>(hash(c), hash(c + 17.0), hash(c + 43.0)));
        near = select(vec2<f32>(near.x, min(near.y, d)), vec2<f32>(d, near.x), d < near.x);
    }
    return smoothstep(0.14, 0.02, near.y - near.x);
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
    heat = mix(heat, 1.15, smoothstep(0.97, 1.0, paint.a) * (1.0 - surface.tint.a)) + flare - 1.2 * cold;
    // what has burnt out is a crust of ash, with embers in the cracks of it
    if cold > 0.0 {
        heat += cold * cracks(at) * (0.95 + 0.25 * noise(at * 5.0 + vec3<f32>(0.0, 0.0, time * 0.5)));
    }
    let colour = hue(heat);
    var lit = surface;
    let ash = vec3<f32>(0.035, 0.030, 0.028) * (0.35 + 1.3 * noise(at * 60.0)) * (0.5 + form);
    // what burns gives light and takes none, so that a lamp beside it doesn't wash it out
    let burns = smoothstep(0.15, 0.55, heat);
    lit.base = vec4<f32>(mix(colour, ash, cold * smoothstep(0.35, 0.05, heat)) * (1.0 - burns), 1.0);
    lit.roughness = 0.9;
    lit.emission = colour * material.parameters[0].w * burns;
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
