using System.Numerics;
using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The materials of the characters whose skin lives (<see cref="DaggerfallLivingSkin"/>), each opened when its character is
/// first drawn: the set's <c>living.wgsl</c> in the variant of its skin, over its own paint. A livery or a spectre's cast
/// doesn't reach one, as its vertex colours say where its skin is, not what colour it has.
/// </summary>
internal sealed class DaggerfallLivingSkins(Func<IGraphicsService> graphics, Func<IContentService> content) : IDisposable
{
    /// <summary>The furthest the shader may move a point from where its skeleton has it, metres.</summary>
    private const float Reach = .3F;

    private readonly Dictionary<string, (RenderResource Shader, RenderResource Paint, Material Material)> opened = new(StringComparer.Ordinal);

    internal void Wear(IAnimationService engine, Appearance appearance, string id, DaggerfallLivingSkin skin, uint slot)
    {
        if (!opened.TryGetValue(id, out var worn)) opened.Add(id, worn = Open(skin));
        engine.UpdateAnimatedMeshMaterials(new(appearance, new MeshMaterialBinding[] { new(slot, worn.Material) }));
    }

    /// <summary>Lets go of the skins of every character but <paramref name="drawn"/>.</summary>
    internal void Keep(IReadOnlySet<string> drawn)
    {
        foreach (string id in opened.Keys.Where(id => !drawn.Contains(id)).ToArray())
        {
            opened.Remove(id, out var worn);
            worn.Material.Dispose();
            worn.Paint.Dispose();
            worn.Shader.Dispose();
        }
    }

    public void Dispose() => Keep(new HashSet<string>());

    private (RenderResource, RenderResource, Material) Open(DaggerfallLivingSkin skin)
    {
        RenderResource? shader = null, paint = null;
        try
        {
            shader = graphics().OpenShader(content(), skin.Shader.Path, skin.Shader.Sha256, skin.Kind.ToUpperInvariant());
            paint = graphics().OpenTexture(content(), skin.Paint.Path, skin.Paint.Sha256, TextureFilter.Linear, deferred: true).Handle;
            IReadOnlyList<Vector4> v = skin.Values;
            Material material = graphics().CreateMaterial(new MaterialRequest(new Color(1F, 1F, 1F, 1F), paint, .8F, new Color(1F, 1F, 1F, 1F), Vector3.Zero, 0F, true)
            {
                Shader = new MaterialShader(new RenderResourceReference(shader), v[0], v[1], v[2], v[3], default, default)
                {
                    Parameter4 = v[4], Parameter5 = v[5], Parameter6 = v[6], Parameter7 = v[7], Skinned = true, DisplacementBound = Reach,
                },
            });
            return (shader, paint, material);
        }
        catch
        {
            paint?.Dispose();
            shader?.Dispose();
            throw;
        }
    }
}
