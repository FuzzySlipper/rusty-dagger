using Rusty.Engine;
using Rusty.Engine.Testing;
using WorldRpg.Kit;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Encounters;
using WorldRpg.Rulesets.Daggerfall.Policies;
using WorldRpg.Rulesets.Daggerfall.Travel;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallGameRandomTests
{
    [Fact]
    public void A_keyed_draw_takes_the_games_seed_with_its_own_and_the_worlds_streams_pass_through_unmixed()
    {
        KeyedRandomFake engine = KeyedRandomFake.Create(0);
        KeyedRngRequest draw = new(7, "daggerfall.encounter.v1", "sequence:1:roll", 0, 99);
        ulong Drawn(ulong game)
        {
            new DaggerfallGameRandom(engine.Service, game).DrawKeyed(draw);
            KeyedRngRequest sent = engine.Requests[^1];
            Assert.Equal(draw with { Seed = sent.Seed }, sent);
            return sent.Seed;
        }

        // Another game draws the same key from another seed; the same game draws it from the same one, as a load does.
        Assert.NotEqual(Drawn(1), Drawn(2));
        Assert.Equal(Drawn(1), Drawn(1));
        // A zero game seed leaves the draw's own seed as it was.
        Assert.Equal(7UL, Drawn(0));

        // Fresh games draw their seeds from the Engine's taped NewSeed(), producing distinct values on the real Engine.
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions());
        host.Call(real =>
        {
            Assert.Equal(64, Enumerable.Range(0, 64).Select(_ => DaggerfallGameRandom.NewSeed(real.Random)).Distinct().Count());
            string revA = DaggerfallUiArt.Empty(real.Random).Revision;
            string revB = DaggerfallUiArt.Empty(real.Random).Revision;
            Assert.Equal(16, revA.Length);
            Assert.NotEqual(revA, revB);
        });

        // Given identical Engine NewSeed() values (as during replay), both game seed and UI art revision match exactly.
        IRandomService tapedA = new FixedSeedRandom(0x1234_5678_9ABC_DEF0UL);
        IRandomService tapedB = new FixedSeedRandom(0x1234_5678_9ABC_DEF0UL);
        Assert.Equal(0x1234_5678_9ABC_DEF0UL, DaggerfallGameRandom.NewSeed(tapedA));
        Assert.Equal(DaggerfallUiArt.Empty(tapedA).Revision, DaggerfallUiArt.Empty(tapedB).Revision);
        Assert.Equal("123456789abcdef0", DaggerfallUiArt.Empty(tapedA).Revision);

        // The world's streams (terrain by cell) and the classic LCG (building names) are the same in every game.
        IRandomService minimum = RandomMinimum.Create();
        Lcg15Request lcg = new(12345, 100);
        Assert.Equal(minimum.DrawLcg15(lcg), new DaggerfallGameRandom(minimum, 1).DrawLcg15(lcg));
        Assert.Equal(minimum.DrawLcg15(lcg), new DaggerfallGameRandom(minimum, 2).DrawLcg15(lcg));
    }

    [Fact]
    public void Overland_map_place_turn_seed_is_stable_across_runs_and_distinct_per_place()
    {
        uint charing = DaggerfallOverlandMap.PlaceTurnSeed(17, 4);
        uint hold = DaggerfallOverlandMap.PlaceTurnSeed(17, 179);
        Assert.Equal(charing, DaggerfallOverlandMap.PlaceTurnSeed(17, 4));
        Assert.NotEqual(charing, hold);
        Assert.NotEqual(DaggerfallOverlandMap.PlaceTurnSeed(17, 4), DaggerfallOverlandMap.PlaceTurnSeed(4, 17));
    }

    [Fact]
    public void Encounter_selection_depends_on_saved_sequence_not_unsaved_engine_generation()
    {
        KeyedRandomFake firstRandom = KeyedRandomFake.Create(0);
        KeyedRandomFake secondRandom = KeyedRandomFake.Create(0);
        DaggerfallEncounterRequest request = new(DaggerfallEncounterContext.Dungeon, PlayerLevel: 5, DungeonType: 2, EnemyAlert: true);
        ActorPose pose = new(new WorldPoint(0, 0, 0), 0);

        DaggerfallEncounterRuntime first = new(TestPayload.Definitions, new DaggerfallGameRandom(firstRandom.Service, 42));
        DaggerfallEncounterRuntime second = new(TestPayload.Definitions, new DaggerfallGameRandom(secondRandom.Service, 42));

        // Simulate post-reload generation reset (generation 99 vs generation 1) at the same saved sequence.
        _ = first.Select(request, generation: 99, "17/179/dungeon", pose);
        _ = second.Select(request, generation: 1, "17/179/dungeon", pose);

        Assert.NotEmpty(firstRandom.Requests);
        Assert.Equal(firstRandom.Requests, secondRandom.Requests);
        Assert.DoesNotContain(firstRandom.Requests, r => r.Key.Contains("generation:", StringComparison.Ordinal));
    }

    [Fact]
    public void Fresh_corpse_loot_keys_depend_on_death_generation_and_step()
    {
        string replayA = LootRandomKey.For(generation: 12, update: 340, actor: 9001, roll: "gold");
        string replayB = LootRandomKey.For(generation: 12, update: 340, actor: 9001, roll: "gold");
        string afterReloadGeneration = LootRandomKey.For(generation: 1, update: 340, actor: 9001, roll: "gold");
        string afterReloadStep = LootRandomKey.For(generation: 12, update: 341, actor: 9001, roll: "gold");

        Assert.Equal(replayA, replayB);
        Assert.NotEqual(replayA, afterReloadGeneration);
        Assert.NotEqual(replayA, afterReloadStep);

        KeyedRandomFake engine = KeyedRandomFake.Create(0);
        DaggerfallGameRandom gameRandom = new(engine.Service, 77);
        gameRandom.DrawKeyed(new KeyedRngRequest(LootRandomKey.Seed, LootRandomKey.Scope, replayA, 1, 100));
        gameRandom.DrawKeyed(new KeyedRngRequest(LootRandomKey.Seed, LootRandomKey.Scope, afterReloadGeneration, 1, 100));
        Assert.NotEqual(engine.Requests[0].Key, engine.Requests[1].Key);
    }

    private sealed class FixedSeedRandom(ulong seed) : IRandomService
    {
        private readonly IRandomService _inner = RandomMinimum.Create();
        public KeyedRngReceipt DrawKeyed(KeyedRngRequest request) => _inner.DrawKeyed(request);
        public Rng CreateScoped(ScopedRngCreateRequest request) => _inner.CreateScoped(request);
        public Rng ForkScoped(ScopedRngForkRequest request) => _inner.ForkScoped(request);
        public RngValue NextU64(Rng stream) => _inner.NextU64(stream);
        public RngValue NextBoundedU32(ScopedRngBoundedRequest request) => _inner.NextBoundedU32(request);
        public RngValue NextBool(Rng stream) => _inner.NextBool(stream);
        public RngValue NewSeed() => new(seed);
        public Lcg15Receipt DrawLcg15(Lcg15Request request) => _inner.DrawLcg15(request);
    }
}
