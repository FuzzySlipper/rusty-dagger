using Rusty.Engine;

namespace WorldRpg.Kit.Presentation;

/// <summary>
/// What a revealing splat figure covers while modesty is on: the splat groups (the GLB's <c>_GROUP</c>) of the Gaussians
/// that paint what it covers, each tinted wholly to <paramref name="Skin"/> (sRGB-encoded, as the Engine's group tint
/// takes it). A tint only recolours, so the covered figure reads as smooth skin, not cloth.
/// </summary>
public sealed record SplatModesty(IReadOnlyList<byte> Groups, Color Skin);
