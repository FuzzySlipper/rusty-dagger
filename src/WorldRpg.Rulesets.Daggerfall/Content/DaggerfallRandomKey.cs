namespace WorldRpg.Rulesets.Daggerfall.Content;

/// <summary>
/// The ruleset's keyed draws: each draw's own seed, the scope of the player's own rolls (blows, level-ups, rewards;
/// its name is older than the rolls it now holds) and the key of a roll between an attacker and a target in an
/// admitted step. Changing any of them changes every roll drawn with it.
/// </summary>
/// <remarks>
/// Which draws differ between games: every keyed draw a session makes goes through its <see cref="DaggerfallGameRandom"/>,
/// which mixes the game's seed (drawn from the Engine's taped <see cref="Rusty.Engine.IRandomService.NewSeed"/> and kept
/// in saves) into the draw's own, so encounters, bands, foes, blows, loot, locks, afflictions, greetings, weather, quests,
/// prices and creation rolls each differ from one game to the next and replay identically within a recorded session.
/// Draws keyed by saved game-owned state (creation, level-up HP, encounters, dungeon population, quest macros, world
/// treasure, locks, soul trap attempts, afflictions, weather, prices, greetings) also reproduce identically across
/// save/reload, and already-rolled corpse contents persist in the save. Per-step action, fresh corpse loot, and audio
/// draws (<see cref="For"/> and <c>LootRandomKey.For</c> — blows, fresh corpse loot rolls, Wabbajack, sound cues,
/// placement retries) incorporate the Engine's update generation and simulation step, so they replay identically on a tape
/// and roll fresh after a reload. The world
/// itself is the same in every game: the terrain's scoped streams (keyed by cell) and the classic LCG behind building
/// names pass through unmixed. A new keyed draw needs nothing more; a draw that must stay alike in every game is a scoped
/// stream or the LCG, never a keyed draw.
/// </remarks>
internal static class DaggerfallRandomKey
{
    internal const ulong Seed = 0;
    internal const string PlayerScope = "dagger.combat.v1";

    internal static string For(ulong generation, ulong step, long attacker, long target, int salt) => $"generation:{generation}:step:{step}:attacker:{attacker}:target:{target}:salt:{salt}";
}
