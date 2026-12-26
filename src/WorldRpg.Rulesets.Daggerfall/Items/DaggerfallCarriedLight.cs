using System.Numerics;
using System.Text.Json;
using Rusty.Engine.Entities;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// The torch, lantern or candle the player carries lit. Its item's own <see cref="DaggerfallItemInstanceMetadata.Lit"/> says
/// which it is, so it is saved with the item and goes out wherever the item leaves the pack; this owner lights and douses
/// it, burns it down and says what light it gives. It burns only while the world runs in play, as the donor's does: resting,
/// travel and menus cost it nothing.
/// </summary>
internal sealed class DaggerfallCarriedLight
{
    private readonly DaggerfallDefinitions definitions;
    private readonly DaggerfallItemInstances instances;
    private readonly DaggerfallItemConditionService condition;
    private readonly EntityDirectory entities;
    private readonly DaggerfallCarriedLightTuning tuning;
    private readonly Action<ulong> destroy;
    private readonly Action<string> report;
    // The item lit last; its metadata says whether it still burns.
    private ulong? held;
    // Seconds burnt of the current unit of condition. Dousing keeps them, so relighting saves nothing.
    private double burnt;

    /// <param name="destroy">Ends a burnt torch or candle, a unique item, by its durable identity.</param>
    /// <param name="report">Tells the player their light went out.</param>
    internal DaggerfallCarriedLight(DaggerfallDefinitions definitions, DaggerfallItemInstances instances, DaggerfallItemConditionService condition,
        EntityDirectory entities, DaggerfallCarriedLightTuning tuning, Action<ulong> destroy, Action<string> report)
    {
        this.definitions = definitions;
        this.instances = instances;
        this.condition = condition;
        this.entities = entities;
        this.tuning = tuning;
        this.destroy = destroy;
        this.report = report;
    }

    /// <summary>Takes up the light that burned when the game was saved, once the player's items are back.</summary>
    internal void Restore()
    {
        foreach (var (id, metadata) in instances.UniqueItems)
            if (metadata.Lit) held = id;
    }

    /// <summary>Whether the player carries a burning light.</summary>
    internal bool Burning => Lit is not null;

    private (ulong Id, DaggerfallItemInstanceMetadata Metadata)? Lit =>
        held is ulong id && instances.ContainsUnique(id) && instances.RequireUnique(id) is { Lit: true } metadata ? (id, metadata) : null;

    /// <summary>Lights the player's item, putting out the one that burns, or puts it out if it is the one.</summary>
    internal DaggerfallInventoryUseResult Use(ulong durableId)
    {
        DaggerfallItemInstanceMetadata metadata = instances.RequireUnique(durableId);
        string name = Name(metadata);
        if (metadata.CurrentCondition == 0) return new(false, $"Your {name} has no fuel left.");
        var burning = Lit;
        if (burning is { } other) instances.ReplaceUnique(other.Id, other.Metadata with { Lit = false });
        if (burning?.Id == durableId) return new(true, $"You douse the {name}.");
        instances.ReplaceUnique(durableId, metadata with { Lit = true });
        held = durableId;
        return new(true, $"You light the {name}.");
    }

    /// <summary>Burns the lit item down by <paramref name="seconds"/> of play. At its end a lantern stays, dark, for its next oil; a torch or candle is gone.</summary>
    internal void Burn(double seconds)
    {
        if (Lit is not { } burning) return;
        burnt += seconds;
        if (burnt < tuning.SecondsPerUnit) return;
        int units = (int)(burnt / tuning.SecondsPerUnit);
        burnt -= units * tuning.SecondsPerUnit;
        EntityId entity = entities.Resolve(new(DurableIdentityKind.Item, burning.Id));
        DaggerfallItemInstanceMetadata left = condition.Damage(
            new UniqueInventoryItem(entity.Value, new InventoryItemId(burning.Metadata.ItemId)), units).Metadata;
        if (left.CurrentCondition > 0) return;
        burnt = 0;
        report($"Your {Name(left)} flickers and dies.");
        if (Template(left).Index != DaggerfallLightSources.Lantern) destroy(burning.Id);
    }

    /// <summary>The flame of the lit item, held at the side of a player standing at <paramref name="body"/>, or null when none burns. <paramref name="outside"/>, the open air takes a stronger one to light the ground as well.</summary>
    internal DaggerfallCarriedFlame? Flame(Vector3 body, float yawRadians, bool outside = false)
    {
        if (Lit is not { } burning) return null;
        Vector3 forward = ActorHeading.Forward(yawRadians);
        Vector3 right = Vector3.Cross(forward, Vector3.UnitY);
        bool guttering = burning.Metadata.CurrentCondition < tuning.GutterBelow;
        return new(body + (right * tuning.Right) + (Vector3.UnitY * tuning.Up) + (forward * tuning.Forward), tuning.Color,
            (outside ? tuning.OutdoorIntensity : tuning.Intensity) * (guttering ? tuning.GutterLevel : 1f), Template(burning.Metadata).CapacityOrTarget * tuning.RangeScale,
            outside ? tuning.OutdoorDecay : tuning.Decay,
            guttering ? tuning.GutterFlicker : null, tuning.CastsShadow);
    }

    private DaggerfallItemTemplateDefinition Template(DaggerfallItemInstanceMetadata metadata) =>
        definitions.RequireItem(new DaggerfallItemId(metadata.ItemId)).Template!;

    private string Name(DaggerfallItemInstanceMetadata metadata) => Template(metadata).Name.ToLowerInvariant();
}

/// <summary>The item templates that give light when lit: the donor's IsLightSource.</summary>
internal static class DaggerfallLightSources
{
    internal const int Torch = 247;
    internal const int Lantern = 248;
    internal const int Candle = 253;
    internal const int HolyCandle = 269;

    internal static bool Contains(int? template) => template is Torch or Lantern or Candle or HolyCandle;
}

/// <summary>
/// How a carried light burns and shines. Its reach is the item template's own (<c>capacityOrTarget</c>, in metres), scaled.
/// </summary>
/// <param name="SecondsPerUnit">Seconds of play one unit of the item's condition burns.</param>
/// <param name="GutterBelow">The units left under which the flame gutters.</param>
/// <param name="GutterLevel">A guttering flame's share of its full brightness.</param>
/// <param name="GutterFlicker">The share a guttering flame rises and falls by; otherwise it flickers as the lamps do.</param>
/// <param name="Right">Where the flame is held, in metres to the right of the body's middle (negative is left), above it and ahead of it. Within the body's radius a wall never swallows it.</param>
/// <param name="OutdoorIntensity">Its brightness in the open air, where the night is drawn darker than a room and a common strength hardly shows.</param>
/// <param name="OutdoorDecay">How its light falls off in the open air.</param>
internal sealed record DaggerfallCarriedLightTuning(double SecondsPerUnit, int GutterBelow, float GutterLevel, float GutterFlicker,
    float Right, float Up, float Forward, float RangeScale, float Intensity, float Decay, float OutdoorIntensity, float OutdoorDecay,
    Vector3 Color, bool CastsShadow)
{
    internal static DaggerfallCarriedLightTuning Default { get; } =
        new(20d, 3, .68f, .25f, -.18f, .3f, .12f, 1f, 3f, 1.4f, 20f, 1f, new(1f, .72f, .42f), false);

    internal DaggerfallCarriedLightTuning Validate()
    {
        if (!double.IsFinite(SecondsPerUnit) || SecondsPerUnit <= 0 || GutterBelow < 0)
            throw new ArgumentException("A carried light burns a unit in a positive time and gutters under 0 or more units.");
        if (GutterLevel is not (> 0 and <= 1) || GutterFlicker is not (>= 0 and < 1))
            throw new ArgumentException("A guttering light keeps a share of its brightness up to 1 and flickers by a share under 1.");
        if (!float.IsFinite(Right) || !float.IsFinite(Up) || !float.IsFinite(Forward))
            throw new ArgumentException("A carried light is held at a finite place.");
        if (!float.IsFinite(RangeScale) || RangeScale <= 0 || !float.IsFinite(Intensity) || Intensity <= 0 || !float.IsFinite(Decay) || Decay < 0
            || !float.IsFinite(OutdoorIntensity) || OutdoorIntensity <= 0 || !float.IsFinite(OutdoorDecay) || OutdoorDecay < 0
            || !float.IsFinite(Color.X + Color.Y + Color.Z) || Color.X < 0 || Color.Y < 0 || Color.Z < 0)
            throw new ArgumentException("A carried light has a positive reach and brightness, a falloff of 0 or more and a colour.");
        return this;
    }

    internal static DaggerfallCarriedLightTuning Read(JsonElement section)
    {
        JsonElement color = section.GetProperty("color");
        return new DaggerfallCarriedLightTuning(section.GetProperty("secondsPerUnit").GetDouble(), section.GetProperty("gutterBelow").GetInt32(),
            section.GetProperty("gutterLevel").GetSingle(), section.GetProperty("gutterFlicker").GetSingle(),
            section.GetProperty("right").GetSingle(), section.GetProperty("up").GetSingle(), section.GetProperty("forward").GetSingle(),
            section.GetProperty("rangeScale").GetSingle(), section.GetProperty("intensity").GetSingle(), section.GetProperty("decay").GetSingle(),
            section.GetProperty("outdoorIntensity").GetSingle(), section.GetProperty("outdoorDecay").GetSingle(),
            new(color[0].GetSingle(), color[1].GetSingle(), color[2].GetSingle()), section.GetProperty("castsShadow").GetBoolean()).Validate();
    }
}
