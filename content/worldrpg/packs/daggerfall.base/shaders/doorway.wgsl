// The gloom behind an open house door (#12769): a soft, uneven dark that thickens with depth, and while the town's windows
// are lit a warm glow, strongest somewhere inside and fading to the frame.
//
// What a pixel draws hangs on its view ray alone, never on the surface the ray met, so the entry's walls, floor and back
// show no edge between them from any side, and the veils hung inside it are seen only where they lie over something solid:
// the open leaf, and any grass under the house, sink into the gloom the deeper they stand.
//
// The mesh gives, in the doorway's own metres (x along it, y up, z out of the house, from its middle):
//   product_data.xyz: where the surface is. product_data.w: the share a veil hides, 0 for the entry's walls.
//   uv: half the doorway's width and height. normal: out of the house, on every face.
// The material's colour is the gloom's in the light there, its emission the glow's.

#import rusty::types::Surface
#import rusty::view::frame
#import rusty::shade::standard_shade

// Where the glow stands, how far it spreads, and how much taller than wide it is.
const GLOW_AT: vec3<f32> = vec3<f32>(0.08, 0.1, -0.95);
const GLOW_SPREAD: f32 = 0.4;
const GLOW_TALL: f32 = 1.7;
// The share of the glow that reaches everywhere.
const GLOW_HAZE: f32 = 0.06;
// The depth the gloom's unevenness is seen at.
const UNEVEN_DEPTH: f32 = 0.8;
// The gloom lies thickest over the floor, where grass may stand: whole up to one height, thinning up to another that rises
// by so much a metre inside.
const FLOOR_THICK: f32 = 0.97;
const FLOOR_FROM: f32 = 0.1;
const FLOOR_TO: f32 = 0.4;
const FLOOR_RISE: f32 = 0.35;

fn hash(cell: vec2<f32>) -> f32 {
    var p = fract(cell.xyx * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z);
}

fn cloud(at: vec2<f32>) -> f32 {
    let cell = floor(at);
    let within = at - cell;
    let u = within * within * within * (within * (within * 6.0 - 15.0) + 10.0);
    return mix(
        mix(hash(cell), hash(cell + vec2<f32>(1.0, 0.0)), u.x),
        mix(hash(cell + vec2<f32>(0.0, 1.0)), hash(cell + vec2<f32>(1.0, 1.0)), u.x), u.y);
}

fn uneven(at: vec2<f32>) -> f32 {
    return cloud(at) * 0.65 + cloud(at * 2.1 + 17.3) * 0.35;
}

fn shade(given: Surface) -> vec4<f32> {
    let half_size = given.uv;
    let here = given.product_data.xyz;
    let out = normalize(vec3<f32>(given.normal.x, 0.0, given.normal.z));
    let right = vec3<f32>(out.z, 0.0, -out.x);
    let to_eye = frame.camera.xyz - given.world_position;
    let eye = here + vec3<f32>(dot(to_eye, right), to_eye.y, dot(to_eye, out));
    let ray = normalize(here - eye);
    let slope = ray.xy / max(-ray.z, 0.25);

    // Where the ray comes in, and where it is some way inside, each as a share of the doorway from its middle.
    let entered = eye.xy + slope * max(eye.z, 0.0);
    let inside = entered + slope * UNEVEN_DEPTH;
    let drift = frame.time.x * vec2<f32>(0.035, 0.02);
    let patches = uneven(inside * 1.7 + drift);

    // The gloom: nearly nothing down the middle, a little light left toward the frame.
    let off = length(inside / half_size);
    let gloom = mix(0.1, 0.8, smoothstep(0.35, 1.9, off)) * mix(0.45, 1.45, patches);

    // The glow: how near the ray passes to its heart.
    let squash = vec3<f32>(1.0, 1.0 / GLOW_TALL, 1.0);
    let toward = (GLOW_AT - eye) * squash;
    let along = normalize(ray * squash);
    let miss = dot(toward, toward) - pow(dot(toward, along), 2.0);
    let edge = 1.0 - smoothstep(vec2<f32>(0.3), vec2<f32>(1.05), abs(entered) / half_size);
    let glow = GLOW_HAZE + exp(-miss / (2.0 * GLOW_SPREAD * GLOW_SPREAD)) * mix(0.2, 1.0, edge.x * edge.y) * mix(0.35, 1.5, patches);

    var opacity = 1.0;
    if given.product_data.w > 0.0 {
        let over_floor = here.y + half_size.y;
        let thin = given.product_data.w * mix(0.6, 1.4, uneven(here.xy * 2.3 + here.z * 7.1 - drift));
        opacity = mix(FLOOR_THICK, thin, smoothstep(FLOOR_FROM, FLOOR_TO - here.z * FLOOR_RISE, over_floor));
    }

    var lit = given;
    // One light for the whole entry, that behind its lintel, so no sun or shadow draws a shape inside.
    let behind_lintel = vec3<f32>(0.0, half_size.y, -UNEVEN_DEPTH) - here;
    lit.world_position = given.world_position + right * behind_lintel.x + vec3<f32>(0.0, behind_lintel.y, 0.0) + out * behind_lintel.z;
    lit.normal = out;
    // The screen's own occlusion would darken the corners.
    lit.occlusion = 1.0;
    lit.base = vec4<f32>(given.tint.rgb * gloom, opacity);
    lit.emission = given.emission * glow;
    return standard_shade(lit);
}
