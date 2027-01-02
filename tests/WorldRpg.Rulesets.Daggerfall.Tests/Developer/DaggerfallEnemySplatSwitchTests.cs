using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Rusty.Engine;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Combat;
using WorldRpg.Kit.Presentation;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Tests.Support;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// <see cref="DaggerfallEnemySplatSwitch"/> built without the session: shipped human enemy splats, the geometry
/// variants (<c>gaussians</c>, <c>core</c>, <c>hybrid</c>), combat clip playback, livery tinting,
/// and classic sprite fallback.
/// </summary>
public sealed class DaggerfallEnemySplatSwitchTests
{
    /// <summary>An activity of <paramref name="kind"/>, begun as the <paramref name="sequence"/>th.</summary>
    private static ActorActivity Doing(ActorActivityKind kind, uint sequence) => new(kind, sequence, 1, 0, ActorActivity.IsOneShot(kind) ? 60UL : 0UL, 0)
        { Blow = kind == ActorActivityKind.Strike ? sequence : 0 };

    [Fact]
    public void Every_human_enemy_mobile_id_maps_to_a_shipped_splat_with_its_drawn_bodies_and_combat_clips()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        // The human fighters are the people (npc-NNN) who fight: the enemy classes' fifteen, and King Lysandus's spectre
        // (npc-075) and the orc sellsword hires (npc-503, npc-504), whose looks name them. A static NPC only stands.
        Dictionary<string, DaggerfallSplatEnemy> humans = enemies.Characters
            .Where(pair => pair.Key.StartsWith("npc-", StringComparison.Ordinal) && pair.Value.Role != "static").ToDictionary();
        Assert.Equal(18, humans.Count);
        Assert.All(["npc-503", "npc-504"], id => Assert.Empty(humans[id].Bindings));

        // Every Daggerfall human enemy mobile ID (128..146) maps cleanly for both Male and Female.
        for (int mobileId = 128; mobileId <= 146; mobileId++)
        {
            string? male = enemies.Resolve(mobileId, "Male");
            string? female = enemies.Resolve(mobileId, "Female");
            Assert.NotNull(male);
            Assert.NotNull(female);
            Assert.True(enemies.Characters.ContainsKey(male), $"Mobile {mobileId} Male -> {male}");
            Assert.True(enemies.Characters.ContainsKey(female), $"Mobile {mobileId} Female -> {female}");
        }

        // The classes' fifteen and the two orcs are finished meshes (#12345, #13403, #13428): the hybrid body alone, its paint's slot stated for a livery to
        // tint, and clips made on its own skeleton to fight in, each strike marked where it lands. The spectre carries the shared
        // combat clips' fits and the bodies the game draws (the hybrid: its splats over a skinned base mesh; gaussians and core,
        // the variants a developer compares it with).
        string[] requiredClips = ["combat-idle", "mage-idle", "run", "attack-sword", "attack-sword-2", "attack-melee", "attack-melee-2", "attack-cast", "attack-bow", "hurt", "death"];
        string[] ownClips = ["idle", "combat-idle", "run", "attack-sword", "attack-sword-2", "attack-cast", "attack-bow", "hurt", "death"];
        foreach ((string id, DaggerfallSplatEnemy enemy) in humans)
        {
            if (id == "npc-075")
            {
                Assert.All(["gaussians", "core", "hybrid"], variant => Assert.True(enemy.Bodies.ContainsKey(variant), $"{id} missing variant {variant}"));
                Assert.All(requiredClips, clip => Assert.True(enemy.Fits.ContainsKey(clip), $"{id} missing fit for {clip}"));
                continue;
            }
            FinishedMesh(id, enemy);
        }

        void FinishedMesh(string id, DaggerfallSplatEnemy enemy)
        {
            Assert.True(enemy.PaintedMesh, $"{id} has more than its hybrid body");
            Assert.True(enemy.PaintSlot is not null, $"{id} states no paint slot");
            if (enemy.Clips!.ContainsKey("take-off"))
            {
                // The imp (#13443) flies: it has its flight and a perch to come down to, one marked strike, and falls by its hit body.
                Assert.All(["idle", "walk", "hurt", "perch", "land"], clip => Assert.True(enemy.Clips.ContainsKey(clip), $"{id} missing its own {clip}"));
                Assert.True(enemy.Strikes!.ContainsKey("attack-melee"), $"{id} has no marked attack-melee");
                Assert.NotEmpty(enemy.HitBody!);
                return;
            }
            if (id is "creature-009" or "creature-014")
            {
                // The were-creatures (#13452) go hunched on claws: one marked strike, and no run or death clip, so they fall by their hit body.
                Assert.All(["idle", "walk", "hurt"], clip => Assert.True(enemy.Clips.ContainsKey(clip), $"{id} missing its own {clip}"));
                Assert.True(enemy.Strikes!.ContainsKey("attack-melee"), $"{id} has no marked attack-melee");
                Assert.NotEmpty(enemy.HitBody!);
                return;
            }
            Assert.All(ownClips, clip => Assert.True(enemy.Clips!.ContainsKey(clip), $"{id} missing its own {clip}"));
            // The two strikes its role takes turns with.
            string[] blows = enemy.Role is "staff" or "caster" ? ["attack-melee", "attack-melee-2"] : ["attack-sword", "attack-sword-2"];
            Assert.All(blows, clip => Assert.True(enemy.Strikes!.ContainsKey(clip), $"{id} has no marked {clip}"));
            Assert.NotEqual(enemy.Clips![blows[0]].Sha256, enemy.Clips[blows[1]].Sha256);
        }

        // A creature (creature-NNN) is the classic monster of mobile NNN, of either gender, the domestic animals apart. The undead
        // are finished meshes as the classes are (#13408), and so are the orcs, the imp, the spriggan, the were-creatures, the atronachs, the daedra, the giant, the gargoyle and the centaur (#13432, #13443, #13452, #13458, #13469, #13482, #13487). Another humanoid one, on the Mixamo bones, has its gaussians and core
        // bodies and every combat clip fitted; one on its own rig its gaussians and its own walk.
        string[] creatures = [.. enemies.Characters.Where(pair => pair.Key.StartsWith("creature-", StringComparison.Ordinal) && pair.Value.Scenery is null)
            .Select(pair => pair.Key)];
        Assert.NotEmpty(creatures);
        foreach (string id in creatures)
        {
            int mobileId = int.Parse(id.AsSpan("creature-".Length), System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(mobileId < 128, $"{id} is not a classic monster");
            Assert.Equal(id, enemies.Resolve(mobileId, null));
            Assert.Equal(id, enemies.Resolve(mobileId, "Female"));
            DaggerfallSplatEnemy creature = enemies.Characters[id];
            if (creature.PaintedMesh)
            {
                FinishedMesh(id, creature);
                continue;
            }
            if (creature.Clips is { } own)
            {
                Assert.True(creature.Bodies.ContainsKey("gaussians"), $"{id} missing its gaussians");
                Assert.True(own.ContainsKey("walk"), $"{id} missing its own walk");
                Assert.Empty(creature.Fits);
                continue;
            }
            Assert.All(["gaussians", "core"], variant => Assert.True(creature.Bodies.ContainsKey(variant), $"{id} missing variant {variant}"));
            Assert.All(requiredClips, clip => Assert.True(creature.Fits.ContainsKey(clip), $"{id} missing fit for {clip}"));
        }
    }

    [Fact]
    public void A_creature_draws_its_hybrid_body_or_without_one_its_gaussians_at_its_chosen_scale_and_fights_with_the_shared_clips()
    {
        DaggerfallSplatEnemies shipped = Art().SplatEnemies!;
        // The Nymph (mobile 10) ships a hybrid body (#11392); without one, the tuning's hybrid variant falls back to its gaussians.
        DaggerfallSplatEnemy withHybrid = shipped.Characters["creature-010"];
        Assert.True(withHybrid.Bodies.ContainsKey("hybrid"));
        DaggerfallSplatEnemies enemies = shipped with
        {
            Characters = new Dictionary<string, DaggerfallSplatEnemy>(shipped.Characters, StringComparer.Ordinal)
            {
                ["creature-010"] = withHybrid with { Bodies = withHybrid.Bodies.Where(body => body.Key != "hybrid").ToDictionary(StringComparer.Ordinal) },
            },
        };
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        // The Nymph draws larger than her bake, at the scale the art pack chose for it; a human enemy at its own size.
        EnemySplatDrawn nymph = Assert.NotNull(sw.Show(400, 40, 10, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        Assert.Equal(enemies.Characters["creature-010"].Scale, nymph.Scale);
        Assert.True(nymph.Scale > 1F);
        Assert.Equal(1F, Assert.NotNull(sw.Show(401, 41, 146, "Male", null, Doing(ActorActivityKind.Idle, 0), false, null, null)).Scale);
        sw.Publishing();
        sw.Settle();
        Assert.Equal(enemies.Characters["creature-010"].Bodies["gaussians"].Path, animation.OpenedPaths[0]);
        Assert.Equal("combat-idle", animation.Playbacks[^1].Clip);
        // Its strikes stay over its feet: a fitted strike keeps only its pelvis's rise and fall, while a move walks in place
        // and an idle keeps its sway (#11354).
        float k = enemies.Characters["creature-010"].Fits["attack-sword-2"].Scale;
        Assert.Equal(new Vector3(0F, k, 0F), animation.Fits.First(fit => fit.Clip == "attack-sword-2").Scale);
        Assert.Equal(0F, animation.Fits.First(fit => fit.Clip == "run").Scale.Z);
        Assert.NotEqual(0F, animation.Fits.First(fit => fit.Clip == "combat-idle").Scale.Z);

        Assert.NotNull(sw.Show(400, 40, 10, null, null, Doing(ActorActivityKind.Strike, 1), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.StartsWith("attack-sword", animation.Playbacks[^1].Clip, StringComparison.Ordinal);

        // As shipped, it draws its hybrid body.
        AnimationRecorder hybridAnimation = AnimationRecorder.Create();
        hybridAnimation.Clips = Clips(shipped);
        using DaggerfallEnemySplatSwitch hybridSwitch = Switch(shipped, hybridAnimation);
        Assert.NotNull(hybridSwitch.Show(402, 42, 10, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        Assert.Equal(withHybrid.Bodies["hybrid"].Path, hybridAnimation.OpenedPaths[0]);
    }

    /// <summary>
    /// An actor stands still while it strikes, so a strike clip may lunge and come back, yet not walk off: one that ended
    /// 2.8 m on drew the fighter past whoever it struck (#13015). A shared clip's way is taken out as it is fitted (#11354);
    /// a clip of the figure's own plays as made, so the clip itself has to stay.
    /// </summary>
    [AnimationsContainerFact]
    public void No_figure_s_own_strike_clip_carries_its_body_away()
    {
        List<string> strikes = [];
        foreach ((string id, DaggerfallSplatEnemy enemy) in Art().SplatEnemies!.Characters)
            foreach (string name in enemy.Strikes?.Keys ?? [])
            {
                (float most, float end) = WayOverTheGround(TestDataContainers.Read(TestDataContainers.Animations, enemy.Clips![name].Path));
                strikes.Add(id);
                Assert.True(end * enemy.Scale < .3F, $"{id} ({enemy.Name}) ends its {name} {end * enemy.Scale:0.00} m from where it began it.");
                Assert.True(most * enemy.Scale < 1F, $"{id} ({enemy.Name}) goes {most * enemy.Scale:0.00} m from its place in its {name}.");
            }
        Assert.Contains("npc-469", strikes);
        Assert.Contains("creature-004", strikes);
    }

    /// <summary>How far over the ground a clip pack's one clip takes the joint that carries the body: at the most, and at its end, in the clip's metres.</summary>
    private static (float Most, float End) WayOverTheGround(byte[] glb)
    {
        int json = BitConverter.ToInt32(glb, 12);
        JsonNode gltf = JsonNode.Parse(glb.AsSpan(20, json))!;
        ReadOnlySpan<byte> binary = glb.AsSpan(28 + json);
        JsonArray nodes = gltf["nodes"]!.AsArray();
        Dictionary<int, int> parents = nodes.SelectMany((node, at) => (node!["children"]?.AsArray() ?? []).Select(child => (Child: (int)child!, Parent: at)))
            .ToDictionary(link => link.Child, link => link.Parent);
        JsonNode clip = gltf["animations"]!.AsArray().Single()!;
        Dictionary<int, int> moved = clip["channels"]!.AsArray().Where(channel => (string?)channel!["target"]!["path"] == "translation")
            .ToDictionary(channel => (int)channel!["target"]!["node"]!, channel => (int)clip["samplers"]![(int)channel!["sampler"]!]!["output"]!);
        IEnumerable<int> Above(int node)
        {
            while (parents.TryGetValue(node, out int parent)) yield return node = parent;
        }
        // The highest joint the clip moves carries every other; the joints above it only stand, turned as they rest.
        int carrier = moved.Keys.Single(node => moved.Keys.All(other => other == node || Above(other).Contains(node)));
        Quaternion turn = Above(carrier).Select(node => nodes[node]!["rotation"] is JsonArray r ? new Quaternion((float)r[0]!, (float)r[1]!, (float)r[2]!, (float)r[3]!) : Quaternion.Identity)
            .Aggregate(Quaternion.Identity, (below, above) => above * below);
        JsonNode accessor = gltf["accessors"]![moved[carrier]]!, view = gltf["bufferViews"]![(int)accessor["bufferView"]!]!;
        ReadOnlySpan<Vector3> places = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Vector3>(
            binary.Slice((int?)view["byteOffset"] ?? 0, (int)view["byteLength"]!)[((int?)accessor["byteOffset"] ?? 0)..])[..(int)accessor["count"]!];
        float most = 0F, end = 0F;
        foreach (Vector3 place in places)
        {
            Vector3 way = Vector3.Transform(place - places[0], turn);
            end = new Vector2(way.X, way.Z).Length();
            most = MathF.Max(most, end);
        }
        return (most, end);
    }

    [Fact]
    public void A_creature_on_its_own_rig_plays_its_own_clips_unfitted_and_lies_as_its_classic_corpse_without_a_death_clip()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        // The Rat (mobile 0) is on its own skeleton with its own walk, idle, bite and flinch (#11342): no Mixamo pack binds to it
        // and nothing is fitted.
        DaggerfallSplatEnemy rat = enemies.Characters["creature-000"];
        Assert.Equal("creature-000", enemies.Resolve(0, null));
        Assert.Equal(["attack-melee", "hurt", "idle", "walk"], rat.Clips!.Keys.Order(StringComparer.Ordinal));
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = [.. rat.Clips.Keys.Select((clip, at) => new AnimationClipInfo(clip, clip, 2F, true, (uint)at + 1))];
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        Assert.NotNull(sw.Show(500, 50, 0, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.Equal(rat.Clips.Values.Select(clip => clip.Path).Order(StringComparer.Ordinal), animation.OpenedPackPaths.Order(StringComparer.Ordinal));
        Assert.Equal(rat.Clips.Count, animation.OwnBindings.Count);
        Assert.Empty(animation.JointNameBindings);
        Assert.Empty(animation.Fits);
        // It rests in its idle, moves in its walk, strikes in its bite and flinches in its own clips.
        Assert.Equal(("idle", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
        foreach ((ActorActivityKind kind, string clip) in new[] { (ActorActivityKind.Move, "walk"), (ActorActivityKind.Strike, "attack-melee"),
                     (ActorActivityKind.Flinch, "hurt") })
        {
            Assert.NotNull(sw.Show(500, 50, 0, null, null, Doing(kind, 1), false, null, null));
            sw.Publishing();
            sw.Settle();
            Assert.Equal(clip, animation.Playbacks[^1].Clip);
        }

        // Defeated, it has no death clip of its own, so it draws its classic corpse.
        Assert.Null(sw.Show(500, 50, 0, null, null, Doing(ActorActivityKind.Dead, 1), true, null, null));
    }

    /// <summary>
    /// Den #12934: an enemy strikes in the two blows its content names, one after the other, and rests in its section's idle
    /// between them; the orc, for whom none are named, takes turns between his two sword strokes.
    /// </summary>
    [Theory]
    [InlineData(null, null, "attack-sword-2", "attack-sword")]
    [InlineData("attack-melee", "attack-sword", "attack-sword", "attack-melee")]
    public void An_enemy_takes_turns_between_its_two_blows(string? one, string? two, string first, string second)
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        Assert.Null(enemies.Characters["creature-007"].Blows);
        if (one is not null) enemies = With(enemies, "creature-007", orc => orc with { Blows = [one, two!] });
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);
        List<string> played = [];
        foreach (ActorActivity doing in new[] { Doing(ActorActivityKind.Idle, 0), Doing(ActorActivityKind.Strike, 1), Doing(ActorActivityKind.Idle, 0), Doing(ActorActivityKind.Strike, 2) })
        {
            Assert.NotNull(sw.Show(500, 50, 7, null, null, doing, false, null, null));
            sw.Publishing();
            sw.Settle();
            played.Add(animation.Playbacks[^1].Clip);
        }
        Assert.Equal(["combat-idle", first, "combat-idle", second], played);
    }

    private static DaggerfallSplatEnemies With(DaggerfallSplatEnemies enemies, string id, Func<DaggerfallSplatEnemy, DaggerfallSplatEnemy> change) =>
        enemies with { Characters = new Dictionary<string, DaggerfallSplatEnemy>(enemies.Characters, StringComparer.Ordinal) { [id] = change(enemies.Characters[id]) } };

    /// <summary>
    /// Den #11473: every strike clip states where it coils and makes contact, and a strike carrying its beats plays its clip
    /// to them from those marks and the clip's bound length: the shared sword swing as the own-rig rat's bite.
    /// </summary>
    [Fact]
    public void A_strike_plays_its_clip_to_its_beats_from_the_clips_stated_marks()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        foreach (string clip in DaggerfallSplatEnemies.StrikeClips)
        {
            DaggerfallStrikeMarks marks = enemies.Strikes![clip];
            Assert.True(marks.Coil >= 0F && marks.Coil < marks.Contact && marks.Contact <= 1F, clip);
        }
        DaggerfallSplatEnemy rat = enemies.Characters["creature-000"];
        DaggerfallStrikeMarks bite = rat.Strikes!["attack-melee"];
        StrikeBeats beats = DaggerfallTuning.Defaults.Activity.Strikes.Beast;
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = [.. rat.Clips!.Keys.Select((clip, at) => new AnimationClipInfo(clip, clip, 2F, true, (uint)at + 1))];
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        Assert.NotNull(sw.Show(500, 50, 0, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.NotNull(sw.Show(500, 50, 0, null, null, Doing(ActorActivityKind.Strike, 2) with { Beats = beats }, false, null, null));
        sw.Publishing();
        sw.Settle();

        StrikePlayback played = new(beats, new StrikeClip(2F, bite.Coil, bite.Contact));
        Assert.Equal(("attack-melee", played.Speed(0)), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].Speed));
        Assert.Equal(bite.Coil * 2F / (float)beats.WindUpSeconds, played.Speed(0), 4);
    }

    [Fact]
    public void Each_domestic_animal_stands_in_for_its_classic_scenery_flats_resting_in_its_own_idle()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        // TEXTURE.201's records 0 to 10 are the horses, camel, cow, pig, cat and dog; record 11, the bird, has none.
        (string Id, int[] Records)[] animals = [("creature-202", [0]), ("creature-203", [1]), ("creature-204", [2]), ("creature-205", [3, 4]),
            ("creature-206", [5, 6]), ("creature-207", [7, 8]), ("creature-208", [9, 10])];
        foreach ((string id, int[] records) in animals)
        {
            Assert.All(records, record => Assert.Equal(id, enemies.ForScenery((201, record))));
            DaggerfallSplatEnemy animal = enemies.Characters[id];
            Assert.Empty(animal.Bindings);
            Assert.Equal(["idle", "walk"], animal.Clips!.Keys.Order(StringComparer.Ordinal));
        }
        Assert.Null(enemies.ForScenery((201, 11)));

        // Drawn by its look, a cow rests in her own idle, on her own joints, unfitted.
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = [new("idle", "idle", 8F, true, 1), new("walk", "walk", 2F, true, 1)];
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);
        Assert.NotNull(sw.Show(700, 0, null, null, "creature-205", Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.Empty(animation.Fits);
        Assert.Equal(("idle", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
    }

    [Fact]
    public void A_static_npc_draws_only_by_its_look_rests_in_its_own_idle_and_looks_round_when_noticing()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        // The Underking (cast look npc-024) binds no mobile: only the actor whose look names him draws him.
        DaggerfallSplatEnemy underking = enemies.Characters["npc-024"];
        Assert.Empty(underking.Bindings);
        Assert.Equal(["idle", "look"], underking.Clips!.Keys.Order(StringComparer.Ordinal));
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = [new("idle", "idle", 8F, true, 1), new("look", "look", 10F, false, 2)];
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        Assert.NotNull(sw.Show(600, 60, null, "Male", "npc-024", Doing(ActorActivityKind.Move, 0), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.Equal(underking.Clips.Values.Select(clip => clip.Path).Order(StringComparer.Ordinal), animation.OpenedPackPaths.Order(StringComparer.Ordinal));
        Assert.Empty(animation.Fits);
        // He has no walk, so even moving he plays his idle.
        Assert.Equal(("idle", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
        // Noticing the player come near, he looks round once (#11345).
        Assert.NotNull(sw.Show(600, 60, null, "Male", "npc-024", Doing(ActorActivityKind.Notice, 1), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.Equal(("look", AnimationLoopMode.Once), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
    }

    /// <summary>
    /// Den #12163: a finished card body draws whoever stood as one of its NPC's classic billboards, those of the records merged
    /// into it among them (npc-340's 357-4 is npc-172's), and has its hybrid body alone, whichever variant is chosen.
    /// </summary>
    [Fact]
    public void A_finished_body_stands_in_for_its_npcs_billboards_and_draws_its_one_body_in_any_variant()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        Assert.Equal("npc-172", enemies.ForScenery((182, 35)));
        Assert.Equal("npc-172", enemies.ForScenery((357, 4)));
        // The man crouching on his crate, the most placed person of all (#12169).
        Assert.Equal("npc-151", enemies.ForScenery((182, 14)));
        // Nobody has made a body for his neighbour, so nothing stands in for that one.
        Assert.Null(enemies.ForScenery((182, 13)));
        DaggerfallSplatEnemy body = enemies.Characters["npc-172"];
        Assert.Equal(["hybrid"], body.Bodies.Keys);
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = [new("idle", "idle", 8F, true, 1)];
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);
        foreach (string variant in new[] { "hybrid", "gaussians" })
        {
            Assert.True(sw.EnemiesSplatVariant(variant).Succeeded);
            Assert.NotNull(sw.Show(800, 80, null, "Male", "npc-172", Doing(ActorActivityKind.Idle, 0), false, null, null));
            sw.Publishing();
            sw.Settle();
        }

        Assert.Equal([body.Bodies["hybrid"].Path], animation.OpenedPaths);
        Assert.Equal(DaggerfallSplatPeopleTuning.Default.Light.Outdoors.Floor, animation.Splats[^1].LightFloor);
        // The mesh carries his face, so no card behind it is let through, near or far (#12164); a developer's bias holds for both.
        Assert.True(body.PaintedMesh);
        Assert.Equal((0F, 0F), (animation.Splats[^1].SurfaceBias, animation.Splats[^1].CloseBias));
        Assert.True(sw.EnemiesSplatFade(0, 0, .02).Succeeded);
        Assert.Equal((.02F, .02F), (animation.Splats[^1].SurfaceBias, animation.Splats[^1].CloseBias));
        Assert.False(enemies.Characters["npc-018"].PaintedMesh);
        Assert.Equal([body.Clips!["idle"].Path], animation.OpenedPackPaths);
        Assert.Single(animation.OwnBindings);
        Assert.Empty(animation.Fits);
    }

    /// <summary>
    /// The witch (npc-123, #11396) rests in the clip of her own the art pack names, her cast loop, not her idle; and while
    /// the player's modesty setting is on, the groups her body marks for it are tinted wholly to her skin as she is first
    /// drawn, cleared at the next snapshot once it is off and covered again once it is on, while her eyes' group is left alone.
    /// </summary>
    [Fact]
    public void A_static_npc_rests_in_the_clip_it_names_and_is_covered_while_the_modesty_setting_is_on()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        DaggerfallSplatEnemy witch = enemies.Characters["npc-123"];
        Assert.Equal("cast", witch.Rest);
        Assert.NotNull(witch.Modesty);
        SplatModesty modesty = witch.Modesty;
        Assert.Equal([2, 3], modesty.Groups);
        Assert.Equal(new Color(0xa1 / 255F, 0x7c / 255F, 0x5f / 255F, 1F), modesty.Skin);
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = [new("idle", "idle", 8F, true, 1), new("look", "look", 10F, false, 2), new("cast", "cast", 4F, true, 3)];
        bool modest = true;
        using DaggerfallEnemySplatSwitch sw = new(enemies, Shipped(enemies), new(() => animation.Service), () => new ContentFake([]), () => new AppearanceFake([]),
            DaggerfallSplatPeopleTuning.Default, 3F, () => true, _ => { }, modest: () => modest);
        void Draw(ActorActivityKind kind, uint sequence)
        {
            Assert.NotNull(sw.Show(700, 70, null, "Female", "npc-123", Doing(kind, sequence), false, null, null));
            sw.Publishing();
            sw.Settle();
        }

        Draw(ActorActivityKind.Idle, 0);
        Assert.Equal(("cast", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
        Assert.Equal([(2, 1F), (3, 1F)], animation.Tints.Select(tint => ((int)tint.Group, tint.Weight)));
        Assert.All(animation.Tints, tint => Assert.Equal(modesty.Skin, tint.Target));
        // Noticing the player, she looks round once, then rests in her cast again.
        Draw(ActorActivityKind.Notice, 1);
        Assert.Equal(("look", AnimationLoopMode.Once), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
        Draw(ActorActivityKind.Idle, 0);
        Assert.Equal(("cast", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
        Assert.Equal(2, animation.Tints.Count);

        modest = false;
        Draw(ActorActivityKind.Idle, 0);
        Assert.Equal([(2, 0F), (3, 0F)], animation.Tints.Skip(2).Select(tint => ((int)tint.Group, tint.Weight)));
        modest = true;
        Draw(ActorActivityKind.Idle, 0);
        Assert.Equal([(2, 1F), (3, 1F)], animation.Tints.Skip(4).Select(tint => ((int)tint.Group, tint.Weight)));
        Assert.DoesNotContain(animation.Tints, tint => tint.Group == 1);
    }

    /// <summary>
    /// A rest or move clip the figure does not play (none of an own-rig figure's own clips; none of the shared clips a fitted
    /// one is fitted to) is refused as the art pack is read, naming the figure and the clip.
    /// </summary>
    [Theory]
    [InlineData("npc-123", "rest")]
    [InlineData("npc-075", "rest")]
    [InlineData("npc-075", "move")]
    public void A_rest_or_move_clip_the_figure_does_not_play_is_refused_as_the_art_pack_is_read(string figure, string key)
    {
        JsonNode section = JsonNode.Parse(File.ReadAllBytes(Path.Combine(TestData.RepositoryRoot,
            "content/worldrpg/packs/daggerfall.art-replacements/payload.json")))!["artReplacements"]!["splatEnemies"]!;
        section["characters"]![figure]![key] = "dance";
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes(
            $"{{\"artReplacements\": {{\"images\": [], \"livingShader\": {LivingShader().ToJsonString()}, \"splatEnemies\": {section.ToJsonString()}}}}}"), "daggerfall.art-replacements"));
        Assert.Contains($"states splat enemy {figure}'s {key} clip dance", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Den #11505: a spectre's splat body (King Lysandus, mobile 43) draws in the tuning's spectral look, its colour cast cold
    /// and its paint kept bright in the dark; a foe that is no spectre draws as baked.
    /// </summary>
    [Fact]
    public void A_spectres_splat_body_draws_in_the_spectral_look()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        animation.Joints = Skirted(enemies);
        DaggerfallSplatSpectralTuning ghostly = DaggerfallSplatPeopleTuning.Default.Spectral!;
        using DaggerfallEnemySplatSwitch sw = new(enemies, Shipped(enemies), new(() => animation.Service), () => new ContentFake([]), () => new AppearanceFake([]),
            DaggerfallSplatPeopleTuning.Default, 3F, () => true, _ => { }, spectral: mobile => mobile == 43);

        Assert.NotNull(sw.Show(300, 30, 43, null, "npc-075", Doing(ActorActivityKind.Idle, 0), false, null, null));
        SplatAppearanceRequest spectre = animation.Splats[^1];
        Assert.Equal((ghostly.Tint, ghostly.LightFloor), (spectre.Multiplier, spectre.LightFloor));
        sw.Publishing();
        sw.Settle();

        // King Lysandus hovers in the clip he states to rest in, not his role's fighting idle, and drifts in his move clip,
        // not his walk (Patch 2026-12-09, #11505: "some spooky animations instead of a combat pose").
        Assert.Equal(("ghost-idle", "ghost-drift"), (enemies.Characters["npc-075"].Rest, enemies.Characters["npc-075"].Move));
        Assert.Equal(("ghost-idle", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
        Assert.NotNull(sw.Show(300, 30, 43, null, "npc-075", Doing(ActorActivityKind.Move, 0), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.Equal(("ghost-drift", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));

        Assert.NotNull(sw.Show(301, 31, 135, "Male", null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        SplatAppearanceRequest warrior = animation.Splats[^1];
        Assert.Equal((Vector3.One, DaggerfallSplatPeopleTuning.Default.Light.Outdoors.Floor), (warrior.Multiplier, warrior.LightFloor));
    }

    /// <summary>
    /// Den #12164: a splat figure takes the light of the place the player is in, a developer's floor holding from place to
    /// place, while a spectre keeps its own pale light everywhere.
    /// </summary>
    [Fact]
    public void Splat_figures_take_the_light_of_the_players_place_and_a_spectre_keeps_its_own()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        animation.Joints = Skirted(enemies);
        DaggerfallSplatPeopleTuning tuning = DaggerfallSplatPeopleTuning.Default with { Light = new(new(.6F, .15F), new(.75F, .12F), new(1F, .1F)) };
        using DaggerfallEnemySplatSwitch sw = new(enemies, Shipped(enemies), new(() => animation.Service), () => new ContentFake([]), () => new AppearanceFake([]),
            tuning, 3F, () => true, _ => { }, spectral: mobile => mobile == 43);
        Assert.NotNull(sw.Show(300, 30, 43, null, "npc-075", Doing(ActorActivityKind.Idle, 0), false, null, null));
        Appearance spectre = animation.Splats[^1].Appearance;
        Assert.NotNull(sw.Show(301, 31, 135, "Male", null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        Appearance warrior = animation.Splats[^1].Appearance;
        (Vector3, float) Lit(Appearance figure) => animation.Splats.Last(request => request.Appearance == figure) is var last ? (last.Multiplier, last.LightFloor) : default;
        Assert.Equal((Vector3.One, .1F), Lit(warrior));

        sw.LightFor(DaggerfallWorldProfileKind.Interior);
        Assert.Equal((new Vector3(.6F), .15F), Lit(warrior));
        Assert.Equal((tuning.Spectral!.Tint, tuning.Spectral.LightFloor), Lit(spectre));
        int finished = animation.Splats.Count;
        sw.LightFor(DaggerfallWorldProfileKind.Interior);
        Assert.Equal(finished, animation.Splats.Count);

        Assert.True(sw.EnemiesSplatFloor(.3).Succeeded);
        sw.LightFor(DaggerfallWorldProfileKind.Dungeon);
        Assert.Equal((new Vector3(.75F), .3F), Lit(warrior));

        Assert.Throws<ArgumentException>(() => (tuning with { Light = tuning.Light with { House = new(0F, .1F) } }).Validate());
        Assert.Throws<ArgumentException>(() => (tuning with { Light = tuning.Light with { Dungeon = new(1F, 1.1F) } }).Validate());
    }

    [Fact]
    public void Live_variant_switching_opens_each_body_and_off_releases_appearances_for_classic_sprites()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        // The nymph (mobile 10) draws her hybrid body by default, in the tuning's hybrid look: on a 2 px grid,
        // keeping 0.05 of her paint in the dark, casting as its base mesh, her splats drawing over it by the surface and close
        // bias, their material read, light wrapped.
        Appearance? hybrid = sw.Show(200, 10, 10, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null)?.Appearance;
        Assert.NotNull(hybrid);
        Assert.Equal([enemies.Characters["creature-010"].Bodies["hybrid"].Path], animation.OpenedPaths);
        SplatAppearanceRequest look = animation.Splats[^1];
        Assert.Equal((2U, .05F, SplatShadowCaster.None, .03F, .08F, true, .6F),
            (look.PixelGrid, look.LightFloor, look.ShadowCaster, look.SurfaceBias, look.CloseBias, look.Material, look.DiffuseWrap));
        sw.Publishing();
        sw.Settle();

        // Her gaussians draw in the plain look.
        Assert.True(sw.EnemiesSplatVariant("gaussians").Succeeded);
        Appearance? gaussians = sw.Show(200, 10, 10, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null)?.Appearance;
        Assert.NotSame(hybrid, gaussians);
        Assert.Equal(enemies.Characters["creature-010"].Bodies["gaussians"].Path, animation.OpenedPaths[^1]);
        look = animation.Splats[^1];
        Assert.Equal((3U, .05F, SplatShadowCaster.Ellipsoids, 0F, false, .6F),
            (look.PixelGrid, look.LightFloor, look.ShadowCaster, look.SurfaceBias, look.Material, look.DiffuseWrap));
        sw.Publishing();
        sw.Settle();
        Assert.Equal(1, animation.ReleasedAppearances);

        // Switching to core opens the core GLB and disposes of the superseded gaussians appearance after Settle.
        Assert.True(sw.EnemiesSplatVariant("core").Succeeded);
        Appearance? core = sw.Show(200, 10, 10, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null)?.Appearance;
        Assert.NotNull(core);
        Assert.NotSame(gaussians, core);
        Assert.Equal(enemies.Characters["creature-010"].Bodies["core"].Path, animation.OpenedPaths[^1]);
        sw.Publishing();
        sw.Settle();
        Assert.Equal(2, animation.ReleasedAppearances);

        // Invalid variant is refused without disturbing the active variant.
        Assert.False(sw.EnemiesSplatVariant("voxels").Succeeded);

        // enemies.splat off drops back to classic sprites (null) and releases the active instance (2 total including ReplaceInstance) & appearance.
        Assert.True(sw.EnemiesSplat("off").Succeeded);
        Assert.Null(sw.Show(200, 10, 10, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        Assert.Equal(3, animation.ReleasedInstances);
        sw.Settle();
        Assert.Equal(3, animation.ReleasedAppearances);
    }

    [Fact]
    public void TrimUnused_releases_only_undrawn_enemy_bodies_after_settle_and_reopens_on_return()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        // Open two distinct enemies (giant mobile 16 and rat mobile 0) in a dungeon.
        Assert.NotNull(sw.Show(200, 10, 16, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        Assert.NotNull(sw.Show(201, 11, 0, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.Equal(2, animation.OpenedPaths.Count);
        Assert.Equal(0, animation.ReleasedAppearances);

        // Site change to a place with only mobile 16 releases mobile 0 after Settle and keeps mobile 16 open.
        sw.TrimUnused();
        Assert.NotNull(sw.Show(200, 10, 16, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        Assert.Equal(0, animation.ReleasedAppearances);
        sw.Settle();
        Assert.Equal(1, animation.ReleasedAppearances);

        // Site change to a peaceful town/bank with no enemies releases mobile 16 as well.
        sw.TrimUnused();
        sw.Publishing();
        sw.Settle();
        Assert.Equal(2, animation.ReleasedAppearances);

        // Returning to a dungeon re-opens mobile 0 cleanly.
        Assert.NotNull(sw.Show(201, 11, 0, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.Equal(3, animation.OpenedPaths.Count);
    }

    [Fact]
    public void TrimUnused_keeps_visible_gaussian_fallback_when_declared_hybrid_cannot_open_and_releases_once_absent()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        DaggerfallSplatEnemy bear = enemies.Characters["creature-004"];
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        animation.Unopenable.Add(bear.Bodies["hybrid"].Path);
        List<string> warnings = [];
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation, warn: warnings.Add);

        // TrimUnused runs on site entry before the snapshot shows the bear via its gaussian fallback.
        sw.TrimUnused();
        Appearance? fallback = sw.Show(800, 80, 4, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null)?.Appearance;
        Assert.NotNull(fallback);
        Assert.Equal([bear.Bodies["gaussians"].Path], animation.OpenedPaths);
        sw.Publishing();
        sw.Settle();
        Assert.Equal(0, animation.ReleasedAppearances);
        Assert.Same(fallback, sw.Show(800, 80, 4, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null)?.Appearance);
        sw.Publishing();
        sw.Settle();

        // Once the bear is no longer drawn after a site change, its gaussian fallback is released.
        sw.TrimUnused();
        sw.Publishing();
        sw.Settle();
        Assert.Equal(1, animation.ReleasedAppearances);
    }

    /// <summary>
    /// An enemy whose content names a held arm (#11370: a staff painted in hand swung back over the shoulder in the shared run)
    /// holds that arm as painted while it rests: each joint from the shoulder to the hand at its rest turn within its parent,
    /// the shoulder part way. The orc shaman, whose own clips hold his staff, is posed by them alone.
    /// </summary>
    [Fact]
    public void An_enemy_with_a_staff_painted_in_hand_holds_that_arm_at_its_rest_turns()
    {
        DaggerfallSplatEnemies enemies = With(Art().SplatEnemies!, "creature-010", nymph => nymph with { HeldArm = "Right" });
        Assert.Null(enemies.Characters["creature-021"].HeldArm);
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        string[] names = ["Hips", "Spine2", "RightShoulder", "RightArm", "RightForeArm", "RightHand"];
        animation.Joints = [.. names.Select((name, at) => new AnimationJointInfo($"mixamorig:{name}", at == 0 ? uint.MaxValue : (uint)at - 1))];
        animation.RestTurns = [.. names.Select((_, at) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .1F * at))];
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        Assert.NotNull(sw.Show(500, 50, 21, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        Assert.NotNull(sw.Show(501, 51, 10, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        sw.Settle();

        JointOverride[] held = Assert.Single(animation.Poses).Overrides.ToArray();
        Assert.Equal([2U, 3U, 4U, 5U], held.Select(joint => joint.Joint));
        Assert.Equal([.6F, 1F, 1F, 1F], held.Select(joint => joint.Weight));
        Quaternion within = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .1F);
        Assert.All(held, joint => Assert.True(Quaternion.Dot(within, joint.Rotation) > .99999F, $"joint {joint.Joint} turned {joint.Rotation}"));
    }

    [Fact]
    public void Switching_variant_keeps_the_gaussians_drawn_by_an_enemy_without_that_body()
    {
        // Every shipped enemy has a hybrid body (#11392), so the rat's is taken away here.
        DaggerfallSplatEnemies shipped = Art().SplatEnemies!;
        DaggerfallSplatEnemy withHybrid = shipped.Characters["creature-000"];
        DaggerfallSplatEnemies enemies = shipped with
        {
            Characters = new Dictionary<string, DaggerfallSplatEnemy>(shipped.Characters, StringComparer.Ordinal)
            {
                ["creature-000"] = withHybrid with { Bodies = withHybrid.Bodies.Where(body => body.Key != "hybrid").ToDictionary(StringComparer.Ordinal) },
            },
        };
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);
        Assert.True(sw.EnemiesSplatVariant("gaussians").Succeeded);
        Appearance? rat = sw.Show(300, 30, 0, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null)?.Appearance;
        Assert.NotNull(sw.Show(301, 31, 10, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        sw.Settle();

        // Back on hybrid, the nymph's gaussians go once a snapshot drew her hybrid body; the rat, with no hybrid body,
        // still draws its gaussians, so they stay open.
        Assert.True(sw.EnemiesSplatVariant("hybrid").Succeeded);
        Assert.Same(rat, sw.Show(300, 30, 0, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null)?.Appearance);
        Assert.NotNull(sw.Show(301, 31, 10, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.Equal(1, animation.ReleasedAppearances);
        Assert.Same(rat, sw.Show(300, 30, 0, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null)?.Appearance);
    }

    /// <summary>A fighter runs in the shared run at the pace that keeps its planted feet on the ground: its chase over how far
    /// the clip carries legs like its own, at the size it draws at (#12343).</summary>
    [Theory]
    [InlineData(7, null)]
    [InlineData(8, null)]
    [InlineData(16, null)]
    [InlineData(146, "Male")]
    public void A_fighter_runs_at_the_pace_that_holds_its_feet_to_the_ground(int mobile, string? gender)
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        DaggerfallSplatEnemy enemy = enemies.Characters[enemies.Resolve(mobile, gender)!];
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        Assert.NotNull(sw.Show(400, 40, mobile, gender, null, Doing(ActorActivityKind.Move, 0), false, null, null));
        sw.Publishing();
        sw.Settle();

        Assert.Equal("run", animation.Playbacks[^1].Clip);
        Assert.Equal(3F, animation.Playbacks[^1].Speed * enemy.Fits["run"].Speed!.Value * enemy.Scale, 3);
    }

    /// <summary>
    /// A fitted body binds its clips under ids, not names: enemies.splat-clip plays the id it binds the named clip under,
    /// keeps the idle of one without that clip, and refuses a name no clip has, so the Engine never hears an unbound clip
    /// (#11356: the raw name faulted the runtime).
    /// </summary>
    [Fact]
    public void A_clip_forced_by_name_plays_the_id_a_fitted_body_binds_it_under()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = [.. Clips(enemies).Where(clip => clip.Name != "attack-cast").Select(clip => clip with { Id = $"fit/{clip.Name}" })];
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        Assert.False(sw.EnemiesSplatClip("backflip").Succeeded);
        Assert.True(sw.EnemiesSplatClip("attack-bow").Succeeded);
        Step(ActorActivityKind.Idle);
        Assert.Equal(("fit/attack-bow", AnimationLoopMode.Once), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
        Assert.True(sw.EnemiesSplatClip("run").Succeeded);
        Step(ActorActivityKind.Idle);
        Assert.Equal(("fit/run", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
        Assert.True(sw.EnemiesSplatClip("attack-cast").Succeeded);
        Step(ActorActivityKind.Idle);
        Assert.Equal(("fit/combat-idle", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
        Assert.All(animation.Playbacks, play => Assert.StartsWith("fit/", play.Clip));

        void Step(ActorActivityKind kind)
        {
            Assert.NotNull(sw.Show(200, 10, 135, "Male", null, Doing(kind, 0), false, null, null));
            sw.Publishing();
            sw.Settle();
        }
    }

    [Fact]
    public void Combat_states_and_clip_overrides_drive_expected_playback_and_one_shot_restarts()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        // The city guard (npc-399) starts in combat-idle, transitions through run, attack-sword / attack-sword-2, bow, cast, hurt, death.
        Step(200, 10, 146, ActorActivityKind.Idle, 0, false);
        Assert.Equal(("combat-idle", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));

        Step(200, 10, 146, ActorActivityKind.Move, 0, false);
        Assert.Equal(("run", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));

        Step(200, 10, 146, ActorActivityKind.Strike, 1, false);
        Assert.Equal(("attack-sword-2", AnimationLoopMode.Once), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));

        Step(200, 10, 146, ActorActivityKind.Strike, 2, false);
        Assert.Equal(("attack-sword", AnimationLoopMode.Once), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));

        // Staff caster (mobile 128 Female -> npc-467) uses mage-idle and 2H staff attack-melee.
        Assert.NotNull(sw.Show(201, 11, 128, "Female", null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing(); sw.Settle();
        Assert.Equal(("mage-idle", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
        Assert.NotNull(sw.Show(201, 11, 128, "Female", null, Doing(ActorActivityKind.Strike, 1), false, null, null));
        sw.Publishing(); sw.Settle();
        Assert.Equal(("attack-melee", AnimationLoopMode.Once), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));

        Step(200, 10, 146, ActorActivityKind.Shoot, 3, false);
        Assert.Equal(("attack-bow", AnimationLoopMode.Once), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));

        Step(200, 10, 146, ActorActivityKind.Cast, 4, false);
        Assert.Equal(("attack-cast", AnimationLoopMode.Once), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));

        Step(200, 10, 146, ActorActivityKind.Flinch, 5, false);
        Assert.Equal(("hurt", AnimationLoopMode.Once), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));

        Step(200, 10, 146, ActorActivityKind.Idle, 5, defeated: true);
        Assert.Equal(("death", AnimationLoopMode.Once), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));

        // Developer clip override forces a clip regardless of state, and auto restores live state playback.
        Assert.False(sw.EnemiesSplatClip("backflip").Succeeded);
        Assert.True(sw.EnemiesSplatClip("attack-bow").Succeeded);
        Step(200, 10, 146, ActorActivityKind.Idle, 0, false);
        Assert.Equal(("attack-bow", AnimationLoopMode.Once), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));
        Assert.True(sw.EnemiesSplatClip("auto").Succeeded);
        Step(200, 10, 146, ActorActivityKind.Idle, 0, false);
        Assert.Equal(("combat-idle", AnimationLoopMode.Repeat), (animation.Playbacks[^1].Clip, animation.Playbacks[^1].LoopMode));

        void Step(ulong id, long actor, int mobileId, ActorActivityKind kind, uint seq, bool defeated)
        {
            Assert.NotNull(sw.Show(id, actor, mobileId, "Male", null, Doing(kind, seq), defeated, null, null));
            sw.Publishing();
            sw.Settle();
        }
    }

    /// <summary>
    /// Den #11475: a struck body with a hit body rests through its flinch while springs push it away from the blow.
    /// </summary>
    [Fact]
    public void A_struck_body_rests_through_its_flinch_and_is_pushed_away_from_the_blow_by_springs()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        // Its hit boxes' joints, the first carrying the rest, from which the springs bend it.
        animation.Joints = [.. enemies.Characters["npc-466"].HitBody!.Select(box => box.Joint).Distinct()
            .Select((bone, at) => new AnimationJointInfo(bone, at == 0 ? uint.MaxValue : 0))];
        // Drawn facing +z at the origin: its root stands unturned there.
        Transform at = new(Vector3.Zero, Quaternion.Identity, Vector3.One);
        animation.Live = [new JointPose(at, at)];
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        Step(ActorActivityKind.Idle, 0);
        int posed = animation.Poses.Count;
        sw.Hurt(10, new Vector3(0F, 0F, 3F), null);
        sw.Advance(.05F);
        Step(ActorActivityKind.Flinch, 1);
        // It keeps its rest and its springs turn it away from the blow.
        Assert.Equal("combat-idle", animation.Playbacks[^1].Clip);
        Assert.True(animation.Poses.Count > posed);
        Assert.Contains(animation.Poses[^1].Overrides.ToArray(), joint => joint is { Space: PoseSpace.Model, Additive: true });

        void Step(ActorActivityKind kind, uint seq)
        {
            Assert.NotNull(sw.Show(200, 10, 135, "Male", null, Doing(kind, seq), false, null, null));
            sw.Publishing();
            sw.Settle();
        }
    }

    [Fact]
    public void Look_shadow_and_livery_tinting_apply_to_enemy_appearances()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        // City Watch (mobile 146 -> npc-399) with two distinct liege livery tints creates two distinct appearances.
        Color blue = new(.2F, .4F, .9F, 1F);
        Color red = new(.9F, .2F, .2F, 1F);
        Appearance? blueGuard = sw.Show(300, 20, 146, "Male", null, Doing(ActorActivityKind.Idle, 0), false, blue, "daggerfall")?.Appearance;
        Appearance? redGuard = sw.Show(301, 21, 146, "Male", null, Doing(ActorActivityKind.Idle, 0), false, red, "wayrest")?.Appearance;
        Assert.NotNull(blueGuard);
        Assert.NotNull(redGuard);
        Assert.NotSame(blueGuard, redGuard);
        Assert.Single(animation.OpenedPaths); // Same body GLB shared across liveries.
        Assert.Equal(new Vector3(blue.R, blue.G, blue.B), animation.Splats[0].Multiplier);
        Assert.Equal(new Vector3(red.R, red.G, red.B), animation.Splats[1].Multiplier);
        // He is a mesh, whose paint the splat look doesn't reach: each livery tints its slot on its own appearance.
        uint paint = enemies.Characters["npc-399"].PaintSlot!.Value;
        Assert.Equal([blueGuard, redGuard], animation.FactorUpdates.Select(update => update.Appearance));
        Assert.Equal([MeshMaterialFactors.Tint(paint, blue), MeshMaterialFactors.Tint(paint, red)], animation.FactorUpdates.Select(update => Assert.Single(update.Factors.ToArray())));

        // enemies.splat-shadow core, enemies.splat-look and enemies.splat-fade update active appearances.
        Assert.True(sw.EnemiesSplatShadow("core").Succeeded);
        Assert.Equal(SplatShadowCaster.Core, animation.Splats[^1].ShadowCaster);
        Assert.False(sw.EnemiesSplatShadow("blobs").Succeeded);
        Assert.True(sw.EnemiesSplatLook(0, .5, "none", 0).Succeeded);
        Assert.Equal(0U, animation.Splats[^1].PixelGrid);
        Assert.False(sw.EnemiesSplatLook(0, .5, "own", 0).Succeeded);
        Assert.True(sw.EnemiesSplatFloor(.1).Succeeded);
        Assert.Equal(.1F, animation.Splats[^1].LightFloor);
        Assert.False(sw.EnemiesSplatFloor(-.1).Succeeded);
        Vector3 livery = animation.Splats[^1].Multiplier;
        Assert.True(sw.EnemiesSplatLight(.5, .3).Succeeded);
        Assert.Equal((livery * .5F, .3F), (animation.Splats[^1].Multiplier, animation.Splats[^1].DiffuseWrap));
        Assert.False(sw.EnemiesSplatLight(5, .3).Succeeded);
        Assert.False(sw.EnemiesSplatLight(1, 1.1).Succeeded);
        Assert.True(sw.EnemiesSplatFade(4, 12, .02).Succeeded);
        Assert.Equal((4F, 12F, .02F), (animation.Splats[^1].FadeNear, animation.Splats[^1].FadeFar, animation.Splats[^1].SurfaceBias));
        Assert.False(sw.EnemiesSplatFade(12, 4, 0).Succeeded);
        Assert.False(sw.EnemiesSplatFade(0, 0, -.01).Succeeded);
    }

    /// <summary>
    /// Den #11224: an actor's look draws as that splat character, whatever classic sprite (or none) it has. A look the set
    /// has no fighting character for draws nothing here, never the one a mobile binds; only an actor without a look takes that.
    /// </summary>
    [Fact]
    public void A_look_draws_as_its_own_character_and_only_an_actor_without_one_takes_its_mobiles()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        using DaggerfallEnemySplatSwitch sw = Switch(enemies, animation);

        Assert.NotNull(sw.Show(400, 30, null, "female", "npc-469", Doing(ActorActivityKind.Idle, 0), false, null, null));
        Assert.NotNull(sw.Show(401, 31, 146, "male", "npc-470", Doing(ActorActivityKind.Strike, 1), false, null, null));
        Assert.Equal(2, animation.OpenedPaths.Count);
        Assert.All(animation.OpenedPaths, path => Assert.Matches("npc-4(69|70)", path));

        Assert.Null(sw.Show(402, 32, 146, "male", "npc-381", Doing(ActorActivityKind.Idle, 0), false, null, null));
        Assert.Null(sw.Show(403, 33, null, "male", null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        Assert.NotNull(sw.Show(404, 34, 146, "male", null, Doing(ActorActivityKind.Idle, 0), false, null, null));
    }

    [Fact]
    public void A_drawn_splat_enemy_is_hit_by_its_boxes_on_its_own_joints_where_it_was_drawn_and_a_sprite_by_its_box()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        // Every shipped character states the boxes it is hit by.
        Assert.All(enemies.Characters, pair => Assert.NotEmpty(pair.Value.HitBody ?? []));
        DaggerfallSplatEnemy bat = enemies.Characters["creature-003"];
        string[] bones = [.. bat.HitBody!.Select(box => box.Joint).Distinct()];
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = [new("walk", "walk", 2F, true, 1)];
        animation.Joints = [.. bones.Select((bone, at) => new AnimationJointInfo(bone, at == 0 ? uint.MaxValue : 0))];
        List<string> warnings = [];
        using DaggerfallEnemySplatSwitch sw = new(enemies, Shipped(enemies), new(() => animation.Service), () => new ContentFake([]), () => new AppearanceFake([]),
            DaggerfallSplatPeopleTuning.Default, 3F, () => true, warnings.Add);

        Assert.NotNull(sw.Show(300, 30, 3, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.Null(sw.Posed(30)); // Not yet drawn by the Engine.
        Assert.Null(sw.Posed(31)); // Not drawn as a splat at all.

        // The next update, drawn with every joint 2 m up: each box rides its own joint.
        Transform up = new(new Vector3(0f, 2f, 0f), Quaternion.Identity, Vector3.One);
        animation.Live = [.. bones.Select(_ => new JointPose(up, up))];
        Assert.NotNull(sw.Show(300, 30, 3, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        sw.Settle();
        PosedActorBody? body = sw.Posed(30);
        Assert.NotNull(body);
        Assert.Equal(bat.HitBody!.Select(box => box.Joint), body.Parts.Select(part => part.Bone));
        Assert.Equal(bat.HitBody![0].Centre + new Vector3(0f, 2f, 0f), body.Parts[0].Pose.Translation);
        Assert.Empty(warnings);

        sw.EnemiesSplat("off");
        Assert.Null(sw.Show(300, 30, 3, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        sw.Publishing();
        sw.Settle();
        Assert.Null(sw.Posed(30));
    }

    [Fact]
    public void Every_foe_each_spawn_path_names_draws_as_its_splat_character_in_its_hybrid_body()
    {
        DaggerfallDefinitions definitions = TestPayload.Definitions;
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        DaggerfallActorId ForMobile(int mobile) => DaggerfallEncounterActors.ActorFor(definitions.Mobiles.Mobiles[mobile]);
        JsonNode combatStart = JsonNode.Parse(File.ReadAllBytes(TestData.PackPayload("daggerfall.combat-start")))!;
        // The combat test names its foes; dungeon placements, the wilderness, town and dungeon encounter tables and quest foes
        // name a classic mobile, which spawns as the actor its spawner gives. Every one is made by CreateNonPlayerActor and drawn
        // as DefinitionVisual says.
        (string Path, DaggerfallActorId[] Foes)[] paths =
        [
            ("the combat test", [.. combatStart["foes"]!["actors"]!.AsArray().Select(actor => new DaggerfallActorId(actor!.GetValue<string>()))]),
            // A mobile with no actor (the classic horse) is refused where a site places it or a quest allocates it.
            ("dungeon placements", [.. definitions.Mobiles.Mobiles.Keys.Select(ForMobile).Where(definitions.Actors.ContainsKey)]),
            ("encounter tables", [.. definitions.Encounters.Tables.SelectMany(table => table).Distinct().Select(ForMobile)]),
            ("quest foes", [.. definitions.QuestSources.Tables.ActorItemTables.Foes.Rows.Where(row => row.Active).Select(row => row.Id).Distinct()
                .Select(ForMobile).Where(definitions.Actors.ContainsKey)]),
        ];
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        animation.Joints = Skirted(enemies);
        List<string> warnings = [];
        using DaggerfallEnemySplatSwitch sw = new(enemies, Shipped(enemies), new(() => animation.Service), () => new ContentFake([]), () => new AppearanceFake([]),
            DaggerfallSplatPeopleTuning.Default, 3F, () => true, warnings.Add);
        ulong drawn = 1000;
        foreach ((string path, DaggerfallActorId[] foes) in paths)
        {
            Assert.NotEmpty(foes);
            foreach (DaggerfallActorId foe in foes.Distinct())
                foreach (string gender in (string[])["male", "female"])
                {
                    Assert.True(definitions.Actors.TryGetValue(foe, out DaggerfallActorDefinition? definition), $"{path}: {foe.Value} has no actor");
                    ActorVisualSpec visual = DaggerfallActorFactory.DefinitionVisual(definition, gender);
                    Assert.True(sw.Show(++drawn, (long)drawn, visual.MobileId, visual.Gender, visual.LookId, Doing(ActorActivityKind.Idle, 0), false, null, null) is not null,
                        $"{path}: {foe.Value} ({gender}, mobile {visual.MobileId}) draws its classic sprite: {string.Join("; ", warnings)}");
                    string character = visual.LookId ?? enemies.Resolve(visual.MobileId!.Value, visual.Gender)!;
                    Assert.Contains(enemies.Characters[character].Bodies["hybrid"].Path, animation.OpenedPaths);
                }
        }
    }

    [Fact]
    public void A_body_that_will_not_open_draws_its_gaussians_and_without_them_the_classic_sprite()
    {
        DaggerfallSplatEnemies enemies = Art().SplatEnemies!;
        DaggerfallSplatEnemy bear = enemies.Characters["creature-004"];
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        animation.Unopenable.Add(bear.Bodies["hybrid"].Path);
        List<string> warnings = [];
        using DaggerfallEnemySplatSwitch sw = new(enemies, Shipped(enemies), new(() => animation.Service), () => new ContentFake([]), () => new AppearanceFake([]),
            DaggerfallSplatPeopleTuning.Default, 3F, () => true, warnings.Add);

        // The art this machine has lacks the bear's hybrid body, so it draws its gaussians, said once.
        Assert.NotNull(sw.Show(800, 80, 4, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        Assert.NotNull(sw.Show(801, 81, 4, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        Assert.Equal([bear.Bodies["gaussians"].Path], animation.OpenedPaths);
        Assert.Contains("creature-004 (hybrid) would not open, so enemies using it draw its gaussians",
            Assert.Single(warnings, warning => warning.Contains("would not open", StringComparison.Ordinal)), StringComparison.Ordinal);

        // Without its gaussians too, the rat draws its classic sprite.
        DaggerfallSplatEnemy rat = enemies.Characters["creature-000"];
        animation.Unopenable.UnionWith([rat.Bodies["hybrid"].Path, rat.Bodies["gaussians"].Path]);
        Assert.Null(sw.Show(802, 82, 0, null, null, Doing(ActorActivityKind.Idle, 0), false, null, null));
        Assert.Contains("creature-000 (gaussians) would not open, so enemies using it draw their classic sprites", warnings[^1], StringComparison.Ordinal);
    }

    /// <summary>The joints a skirted body hangs its skirt from and moves it by, under its hips, for a model every character opens on.</summary>
    internal static AnimationJointInfo[] Skirted(DaggerfallSplatEnemies enemies) =>
        [.. enemies.Characters.Values.Select(enemy => enemy.Skirt).OfType<SplatSkirt>().SelectMany(skirt => (IEnumerable<string>)
                [skirt.Hips, .. skirt.Legs.Names, .. skirt switch { SplatClothSkirt cloth => [.. cloth.Upper, .. cloth.Lower], SplatRingSkirt ring => ring.Joints, _ => [] }])
            .Distinct().Select((joint, at) => new AnimationJointInfo(joint, at == 0 ? uint.MaxValue : 0))];

    /// <summary>
    /// Den #13458: one whose skin lives wears a material of its own over its paint's slot, drawn by the set's living shader in
    /// the variant of its kind, which a livery's tint leaves alone; all drawn of it share that, and it goes when they do.
    /// </summary>
    [Fact]
    public void A_living_skin_is_worn_over_the_paint_of_its_character_and_let_go_with_it()
    {
        DaggerfallSplatEnemies enemies = Living(_ => { }).SplatEnemies!;
        List<string> releases = [], warnings = [];
        AppearanceFake graphics = new(releases);
        AnimationRecorder animation = AnimationRecorder.Create();
        animation.Clips = Clips(enemies);
        using (DaggerfallEnemySplatSwitch sw = Switch(enemies, animation, graphics, warnings.Add))
        {
            Appearance? plain = sw.Show(300, 20, 146, "Male", null, Doing(ActorActivityKind.Idle, 0), false, null, null)?.Appearance;
            Appearance? tinted = sw.Show(301, 21, 146, "Male", null, Doing(ActorActivityKind.Idle, 0), false, new Color(.2F, .4F, .9F, 1F), "daggerfall")?.Appearance;
            sw.Publishing();
            sw.Settle();

            Assert.DoesNotContain(warnings, warning => warning.Contains("would not open", StringComparison.Ordinal));
            Assert.NotSame(plain, tinted);
            Assert.Empty(animation.FactorUpdates);
            Assert.Equal([$"{Media}living.wgsl", $"{Media}paint.png"], graphics.OpenedResourcePaths);
            Assert.Equal("FIRE", graphics.OpenResourceContentRequests[0].ShaderKeywords);
            (Material worn, MaterialRequest request) = Assert.Single(graphics.MaterialRequests);
            Assert.True(request.Shader.Skinned);
            Assert.Equal(new Vector4(7, 7, 7, 7), request.Shader.Parameter7);
            Assert.Equal([plain, tinted], animation.MaterialUpdates.Select(update => update.Appearance));
            Assert.All(animation.MaterialUpdates, update =>
                Assert.Equal(new MeshMaterialBinding(enemies.Characters["npc-399"].PaintSlot!.Value, worn), Assert.Single(update.Bindings.ToArray())));
            Assert.Equal(2, animation.Parameters.Count);
            Assert.Empty(releases);
        }
        Assert.Equal(["material", "resource", "resource"], releases);
    }

    /// <summary>A living skin that could not draw is refused as the set is read.</summary>
    [Fact]
    public void A_living_skin_without_its_shader_its_paints_slot_or_all_its_values_is_refused()
    {
        Assert.Throws<InvalidOperationException>(() => Living(art => art.Remove("livingShader")));
        Assert.Throws<InvalidOperationException>(() => Living(art => art["splatEnemies"]!["characters"]!["npc-399"]!.AsObject().Remove("paintSlot")));
        Assert.Throws<InvalidOperationException>(() => Living(art => art["splatEnemies"]!["characters"]!["npc-399"]!["living"]!["values"]!.AsArray().RemoveAt(7)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Living(art => art["splatEnemies"]!["characters"]!["npc-399"]!["living"]!["pace"]![2] = 0));
    }

    private const string Media = "worldrpg/packs/daggerfall.art-replacements/media/";

    /// <summary>The shipped enemies, one of them in a living skin, after <paramref name="change"/>.</summary>
    private static DaggerfallArtReplacements Living(Action<JsonObject> change)
    {
        JsonObject splats = ShippedSection();
        splats["characters"]!["npc-399"]!["living"] = LivingSkin();
        JsonObject art = new() { ["images"] = new JsonArray(), ["livingShader"] = LivingShader(), ["splatEnemies"] = splats.DeepClone() };
        change(art);
        return DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes(new JsonObject { ["artReplacements"] = art }.ToJsonString()), "daggerfall.art-replacements");
    }

    internal static JsonObject LivingShader() => new() { ["path"] = $"{Media}living.wgsl", ["sha256"] = new string('a', 64) };

    internal static JsonObject LivingSkin() => new()
    {
        ["kind"] = "fire", ["paint"] = new JsonObject { ["path"] = $"{Media}paint.png", ["sha256"] = new string('a', 64) },
        ["pace"] = new JsonArray(.3, .6, 3), ["values"] = new JsonArray([.. Enumerable.Range(0, 8).Select(n => new JsonArray(n, n, n, n))]),
    };

    private static DaggerfallEnemySplatSwitch Switch(DaggerfallSplatEnemies enemies, AnimationRecorder animation, IGraphicsService? graphics = null, Action<string>? warn = null) =>
        new(enemies, Shipped(enemies), new(() => animation.Service), () => new ContentFake([]), () => graphics ?? new AppearanceFake([]),
            DaggerfallSplatPeopleTuning.Default, 3F, () => true, warn ?? (_ => { }));

    internal static DaggerfallAnimations Shipped(DaggerfallSplatEnemies enemies)
    {
        BundleContentFake service = new();
        service.Container(DaggerfallAnimations.ContainerName);
        foreach (DaggerfallArtFile clip in enemies.Clips.Values.Concat(enemies.Characters.Values.SelectMany(enemy => enemy.Clips?.Values ?? [])))
            service.AddEntry(DaggerfallAnimations.ContainerName, clip.Path, clip.Sha256, 1,
                () => throw new InvalidOperationException("The recording animation service reads no clip pack's bytes."));
        return new(new ProductContent(Array.Empty<ProductContentFile>(), service).OpenContainer(DaggerfallAnimations.ContainerName));
    }

    internal static AnimationClipInfo[] Clips(DaggerfallSplatEnemies enemies) =>
        [.. enemies.Clips.Keys.Select((clip, at) => new AnimationClipInfo(clip, clip, 2F, true, (uint)at + 1))];

    internal static DaggerfallArtReplacements Art() => Read(ShippedSection());

    private static JsonObject ShippedSection() => JsonNode.Parse(File.ReadAllBytes(Path.Combine(TestData.RepositoryRoot,
        "content/worldrpg/packs/daggerfall.art-replacements/payload.json")))!["artReplacements"]!["splatEnemies"]!.AsObject();

    private static DaggerfallArtReplacements Read(JsonObject splatEnemies) => DaggerfallArtReplacements.Read(Encoding.UTF8.GetBytes(
        $"{{\"artReplacements\": {{\"images\": [], \"livingShader\": {LivingShader().ToJsonString()}, \"splatEnemies\": {splatEnemies.ToJsonString()}}}}}"), "daggerfall.art-replacements");
}
