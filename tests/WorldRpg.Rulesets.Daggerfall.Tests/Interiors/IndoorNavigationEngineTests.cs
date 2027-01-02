using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Testing;
using RustyWorlds.Walking;
using WorldRpg.Kit.Actors;
using WorldRpg.Kit.Controls;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Modules.Behavior;
using WorldRpg.Rulesets.Daggerfall.World;
using Xunit;
using Xunit.Abstractions;
using static WorldRpg.Rulesets.Daggerfall.Tests.TestSessions;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// The indoor grid over the real Engine in Privateer's Hold, by the archer's room and the rats' room east of it, which a
/// door parts (#11460). The hold's composed grid links floors under its thin walls, so the rats walked through them; the
/// indoor grid is derived from collision, leads nobody through a shut door, and carries no sound through one, so a rat beyond
/// it neither senses the player nor walks through.
/// </summary>
[Collection(RealEnginePerformance.Name)]
public sealed class IndoorNavigationEngineTests(ITestOutputHelper output)
{
    private static readonly SharedFixture<AssembledWorld> Shared = new(() => new AssembledWorld());

    // West of the door into the rats' room, its doorway, and the floor east of it; the archer's floor; the rats' homes.
    private static readonly Vector3 West = new(24.3F, 12.85F, -9.6F), East = new(26.8F, 12.85F, -9.6F), Archer = new(19.2F, 12.8F, -5.7F);
    private const long RatByTheDoor = 98387746906487, RatInTheCorner = 99487258534698;
    private static readonly Vector3[] RatFloors = [new(32.675F, 12.8F, -3.775F), new(35.875F, 12.8F, -10.175F)];
    private const string DoorKey = ":109";

    [Fact]
    public void A_shut_door_refuses_its_doorway_to_walkers_and_sound_until_it_opens()
    {
        Run((host, run, spatial) =>
        {
            DaggerfallSession session = run.Session;
            NavigationStepResult shut = host.Call(_ => Step(spatial, session, West, East));
            Assert.Equal(NavigationPathOutcome.NoPath, shut.Outcome);
            Assert.True(shut.NearestPresent && Vector3.Distance(shut.Nearest, DoorFloor(session)) < 1.75F,
                $"A route the shut door stops should end by it, for a walker that opens doors; it ended at {shut.Nearest}.");
            Assert.False(host.Call(_ => session.IndoorNavigation.SoundReaches(West, East, 25.6)));
            foreach (Vector3 rat in RatFloors) Assert.False(host.Call(_ => session.IndoorNavigation.SoundReaches(rat, West, 25.6)));

            Open(host, run);
            NavigationStepResult open = host.Call(_ => Step(spatial, session, West, East));
            Assert.Equal(NavigationPathOutcome.Reached, open.Outcome);
            Assert.True(open.Path.Length <= 5, $"Through the open door is a few cells, not {open.Path.Length}.");
            Assert.True(host.Call(_ => session.IndoorNavigation.SoundReaches(West, East, 25.6)));
        });
    }

    [Fact]
    public void A_grid_installed_with_the_door_open_refuses_the_doorway_once_it_shuts()
    {
        Run((host, run, spatial) =>
        {
            DaggerfallSession session = run.Session;
            Open(host, run);
            // The grid is dropped, as it is when the player steps outdoors, and derived again with the door standing
            // open, so its doors are found while this one's leaf stands swung.
            host.Call(_ => session.IndoorNavigation.Update(null, indoors: false, 0));
            for (int step = 0; step < 600 && (session.IndoorNavigation.Installed is null || session.IndoorNavigation.Pending); step++)
                host.Call(_ => run.Step());
            Assert.True(session.IndoorNavigation.Installed is not null && !session.IndoorNavigation.Pending, "The indoor grid was not derived again.");
            Assert.Equal(DaggerfallDoorMotion.Open, Door(session).Motion);
            int othersShut = session.IndoorNavigation.DoorsShut;
            Assert.Equal(NavigationPathOutcome.Reached, host.Call(_ => Step(spatial, session, West, East)).Outcome);

            Close(host, run);
            Assert.Equal(othersShut + 1, session.IndoorNavigation.DoorsShut);
            Assert.Equal(NavigationPathOutcome.NoPath, host.Call(_ => Step(spatial, session, West, East)).Outcome);
            Assert.False(host.Call(_ => session.IndoorNavigation.SoundReaches(West, East, 25.6)));
        });
    }

    [Fact]
    public void The_rats_walk_to_the_archers_room_through_its_door_and_never_through_a_wall()
    {
        Run((host, run, spatial) =>
        {
            Open(host, run);
            host.Call(_ =>
            {
                foreach (Vector3 rat in RatFloors)
                {
                    Vector3 at = rat;
                    bool arrived = false;
                    for (int step = 0; step < 600 && !arrived; step++)
                    {
                        NavigationStepResult next = spatial.EvaluateNavigationStep(new NavigationStepRequest(run.Session.Spatial.Session, at, Archer, .4F,
                            65_536, DaggerfallIndoorNavigation.GridId));
                        Assert.Equal(NavigationPathOutcome.Reached, next.Outcome);
                        Assert.False(CrossesWall(run.Session.Spatial, at, next.NextWaypoint), $"The rat from {rat} stepped through a wall from {at} to {next.NextWaypoint}.");
                        arrived = Vector3.Distance(next.NextWaypoint, at) < 1e-3F;
                        at = next.NextWaypoint;
                    }
                    Assert.True(arrived && Vector2.Distance(new(at.X, at.Z), new(Archer.X, Archer.Z)) < .5F, $"The rat from {rat} stopped at {at}.");
                }
            });
        });
    }

    [Fact]
    public void A_rat_beyond_a_shut_door_neither_senses_the_player_nor_walks_through()
    {
        Run((host, run, _) =>
        {
            DaggerfallSession session = run.Session;
            for (int step = 0; step < 900; step++)
            {
                host.Call(_ => run.Step());
                foreach (long rat in new[] { RatByTheDoor, RatInTheCorner })
                {
                    if (session.EnemyBehavior.LastPerception.TryGetValue(rat, out DaggerfallEnemyPerceptionDecision? decision))
                        Assert.False(decision.Detected, $"Rat {rat} sensed the player through the shut door at step {step}: {decision}.");
                    Assert.True(session.State.Actors.Get(rat).Position.X > 25.65F, $"Rat {rat} came through the shut door to {session.State.Actors.Get(rat).Position}.");
                }
            }
            output.WriteLine($"Rats after 900 steps: {session.State.Actors.Get(RatByTheDoor).Position}, {session.State.Actors.Get(RatInTheCorner).Position}.");
        });
    }

    /// <summary>
    /// Six rats want through the one door to the player, so some have to wait. One that waits is drawn standing, not walking on
    /// the spot, and one that goes on is drawn walking from its first step.
    /// </summary>
    [Fact]
    public void Rats_that_wait_at_the_door_are_drawn_standing_and_walk_as_soon_as_they_go_on()
    {
        Run((host, run, _) =>
        {
            DaggerfallSession session = run.Session;
            long[] pack = host.Call(_ =>
            {
                var health = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
                health.Maximum.BaseValue = 1_000_000;
                health.SetCurrent(health.Maximum.Value, clamp: true);
                long[] spawned = [.. new Vector3[] { new(30F, 12.8F, -4F), new(31F, 12.8F, -8F), new(34F, 12.8F, -6F), new(38F, 12.8F, -8F) }
                    .Select(at => session.SpawnActor("rat", new ActorPose(WorldPoint.From(at), 0F)))];
                long[] all = [RatByTheDoor, RatInTheCorner, .. spawned];
                foreach (long rat in all)
                {
                    session.EnemyBehavior.MakeHostile(rat);
                    session.EnemyBehavior.Provoke(rat, session.Calendar.MinuteNumber);
                }
                return all;
            });
            Open(host, run);

            Dictionary<long, int> stood = pack.ToDictionary(rat => rat, _ => 0);
            Dictionary<long, WorldPoint> before = pack.ToDictionary(rat => rat, rat => session.State.Actors.Get(rat).Position);
            int moment = (int)MathF.Ceiling(DaggerfallEnemyBehaviorModule.StandSeconds * 60F), longest = 0;
            for (int step = 0; step < 900; step++)
            {
                host.Call(_ => run.Step());
                foreach (long rat in pack)
                {
                    ActorState actor = session.State.Actors.Get(rat);
                    // Slower than this one stands, as the drawing has it: in a press they creep and are shoved.
                    const float limit = DaggerfallEnemyBehaviorModule.StandSpeed / 60F;
                    float went = actor.Position.HorizontalDistanceTo(before[rat]);
                    bool moved = went > limit * .98F;
                    before[rat] = actor.Position;
                    if (session.EnemyBehavior.LastEvidence[rat] is not { Navigation: not null, State: var state }
                        || DaggerfallEnemyBehaviorModule.RestFor(state) != ActorActivityKind.Move)
                    {
                        stood[rat] = 0;
                        continue;
                    }
                    stood[rat] = moved ? 0 : stood[rat] + 1;
                    longest = Math.Max(longest, stood[rat]);
                    // No strike or flinch belongs to generation 0, so this is the rest beneath them.
                    ActorActivityKind drawn = actor.Activity.At(0, 0).Kind;
                    if (went > limit * 1.02F) Assert.True(drawn == ActorActivityKind.Move, $"Rat {rat} walks at step {step}, drawn {drawn}.");
                    if (stood[rat] > moment) Assert.True(drawn == ActorActivityKind.Idle, $"Rat {rat} has stood for {stood[rat]} steps at step {step}, drawn {drawn}.");
                }
            }
            output.WriteLine($"The longest wait at the door: {longest} steps.");
            Assert.True(longest > 60, $"Nobody waited longer than {longest} steps: this proves nothing.");
        });
    }

    /// <summary>
    /// Beside the open doorway a rat's front sticks through the wall and has the player in sight, and its blow, which goes
    /// from its middle, meets the wall. It stood there and bit the wall for good (#12778).
    /// </summary>
    [Fact]
    public void A_rat_beside_the_doorway_bites_nobody_through_its_wall_and_comes_to_where_it_can()
    {
        Run((host, run, _) =>
        {
            DaggerfallSession session = run.Session;
            Open(host, run);
            ActorState rat = host.Call(_ => Beside(session, new(26.046F, 12.8F, -8.722F)));
            Vector3 player = session.State.PlayerControl.Position!.Value.ToVector();
            Assert.True(CrossesWall(session.Spatial, rat.Position.ToVector(), player), "It isn't beside the doorway, so this proves nothing.");
            string? became = null;
            for (int step = 0; step < 1200 && became is null; step++)
            {
                host.Call(_ =>
                {
                    HoldOthers(session, rat.DurableId);
                    run.Step();
                });
                became = Blows(session).FirstOrDefault().Became;
                if (step > 60) Assert.True(session.EnemyBehavior.LastEvidence[rat.DurableId].State is not (EnemyBehaviorState.Search or EnemyBehaviorState.Idle), $"It lost the player at step {step}, from {rat.Position}.");
            }
            output.WriteLine($"Its first blow, from {rat.Position}: {became}.");
            Assert.True(became is not (null or "whiffed"), $"Its first blow, from {rat.Position}: {became ?? "none"}.");
        });
    }

    /// <summary>
    /// Pressed against the wall beside the open door one may stand where the indoor grid has no cell and the hold's composed grid
    /// has one, joined to the room behind the wall. Rats went that way through the wall (#12905). Whoever comes from such a
    /// place, or makes for someone who stands there, goes round by the door.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_rat_goes_round_by_the_door_from_and_to_a_place_by_the_wall_that_only_the_composed_grid_holds(bool from)
    {
        Run((host, run, _) =>
        {
            DaggerfallSession session = run.Session;
            Open(host, run);
            WalkGround ground = session.Steps.Ways.Ground;
            ulong composed = session.Sites.Projection.Inputs.Geometry.NavigationGridId;
            Vector3[] places = host.Call(_ => (from x in Enumerable.Range(0, 12) from z in Enumerable.Range(0, 24) select new Vector3(25.9F + (x * .05F), 12.8F, -12.6F + (z * .1F)))
                .Where(at => ground.Holds(composed, at) && !ground.Holds(DaggerfallIndoorNavigation.GridId, at) && !CrossesWall(session.Spatial, at, at with { X = 27F })).ToArray());
            Assert.True(places.Length > 0, "No place by the wall is on the composed grid alone, so this proves nothing.");
            ActorState rat = host.Call(_ => Beside(session, East));
            ulong count = 1_000_000;
            foreach (Vector3 place in places.Where((_, index) => index % Math.Max(1, places.Length / 6) == 0))
            {
                Vector3 goal = from ? West : place;
                host.Call(_ =>
                {
                    HoldOthers(session, rat.DurableId);
                    rat.ApplyPose(new ActorPose(WorldPoint.From(from ? place : West with { Z = place.Z }), 0F));
                    // With the open door leaf solid, coming from south of the leaf detours round both the open leaf and the player standing west of it.
                    for (int step = 0; step < 700; step++, count++)
                    {
                        Vector3 before = rat.Position.ToVector();
                        session.Steps.Step(rat, new ActorNavigationRequest(WorldPoint.From(goal), .05F, 65_536) { ToSomeone = !from }, count);
                        session.Steps.WalkOn(count, 1F / 60F, _ => false);
                        Assert.False(CrossesWall(session.Spatial, before, rat.Position.ToVector()), $"It went through the wall from {before} to {rat.Position}, {(from ? "from" : "to")} {place}.");
                    }
                });
                Assert.True(from ? rat.Position.X < 25F : rat.Position.X > 25.7F, $"It never came round by the door: {rat.Position}, {(from ? "from" : "to")} {place}.");
            }
            output.WriteLine($"{places.Length} places by the wall are on the composed grid alone.");
        });
    }

    /// <summary>
    /// Set down at spots half a centimetre apart past the edge of the doorway, a rat strikes from about each of them and none of
    /// its blows meets the wall (#12778). Beside a doorway it may first go a few centimetres to where a second finds room.
    /// </summary>
    [Fact]
    public void A_rat_at_the_edge_of_the_doorway_begins_no_blow_that_meets_the_wall()
    {
        Run((host, run, _) =>
        {
            DaggerfallSession session = run.Session;
            Open(host, run);
            ActorState rat = host.Call(_ => Beside(session, new(26.017F, 12.8F, -8.8F)));
            Vector3 player = session.State.PlayerControl.Position!.Value.ToVector();
            List<string> met = [], held = [];
            for (int spot = 0; spot < 14; spot++)
            {
                Vector3 at = new(26.017F, 12.8F, -8.89F - (.005F * spot));
                HashSet<ulong> before = [.. Blows(session).Select(blow => blow.Step)];
                host.Call(_ => rat.ApplyPose(new ActorPose(WorldPoint.From(at), ActorHeading.Yaw(player - at))));
                string[] became = [];
                for (int step = 0; step < 240 && became.Length == 0; step++)
                {
                    host.Call(_ =>
                    {
                        HoldOthers(session, rat.DurableId);
                        run.Step();
                    });
                    became = [.. Blows(session).Where(blow => !before.Contains(blow.Step)).Select(blow => blow.Became)];
                }
                output.WriteLine($"{at.Z:0.000}: {(became.Length == 0 ? "no blow" : string.Join(", ", became))} from {rat.Position}");
                if (became.Length == 0) held.Add($"{at.Z:0.000}");
                if (became.Contains("whiffed")) met.Add($"{at.Z:0.000}");
            }
            Assert.True(held.Count == 0, $"It never struck from {string.Join(", ", held)}.");
            Assert.True(met.Count == 0, $"Its blow met the wall from {string.Join(", ", met)}.");
        });
    }

    /// <summary>
    /// An orc's next blow is ready as its last one ends. Stopped 25 to 35 degrees off a player who stands still, it struck
    /// past them for good, as it turned for one step a blow (#12778).
    /// </summary>
    [Fact]
    public void An_orc_that_stopped_aside_of_a_player_who_stands_still_touches_them_with_its_next_blow()
    {
        Run((host, run, _) =>
        {
            DaggerfallSession session = run.Session;
            Vector3 player = session.State.PlayerControl.Position!.Value.ToVector();
            ActorState orc = host.Call(_ => Beside(session, new(player.X - 2.15F, 12.8F, player.Z), "orc"));
            SortedDictionary<ulong, string> blows = [];
            Next();
            List<float> missed = [];
            foreach (float off in new[] { 25F, 28F, 31F, 34F, -25F, -34F })
            {
                // Its last blow has just gone out, and it keeps this heading until that has played out.
                host.Call(_ => orc.ApplyPose(new ActorPose(orc.Position, ActorHeading.Yaw(player - orc.Position.ToVector()) + float.DegreesToRadians(off))));
                (string became, int waited) = Next();
                output.WriteLine($"{off} degrees off, {Vector3.Distance(orc.Position.ToVector() with { Y = 0F }, player with { Y = 0F }):0.00} m away: {became} after {waited} steps.");
                if (became == "whiffed") missed.Add(off);
            }
            Assert.True(missed.Count == 0, $"It struck past the player from {string.Join(", ", missed)} degrees off.");

            (string Became, int Waited) Next()
            {
                for (int step = 1; step <= 400; step++)
                {
                    host.Call(_ =>
                    {
                        HoldOthers(session, orc.DurableId);
                        run.Step();
                    });
                    (ulong at, string became) = Blows(session).LastOrDefault();
                    if (became is not null && blows.TryAdd(at, became)) return (became, step);
                }
                throw new Xunit.Sdk.XunitException("It struck no more.");
            }
        });
    }

    /// <summary>
    /// A player who steps back as an orc begins its blow is missed: it carries the blow through where it stands and only then
    /// comes on (#12878). One who does so again and again gets no blow and doesn't hold it up: it comes on between any two,
    /// and once they stand it hits them.
    /// </summary>
    [Fact]
    public void An_orc_whose_player_steps_out_of_its_blows_finishes_each_on_the_spot_and_comes_on()
    {
        const float PlayerSpeed = 4F / 60F;
        Run((host, run, _) =>
        {
            DaggerfallSession session = run.Session;
            Vector3 player = session.State.PlayerControl.Position!.Value.ToVector();
            ActorState orc = host.Call(_ => Beside(session, new(player.X + 2.15F, 12.8F, player.Z), "orc"));
            var health = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
            double unhurt = health.Current;
            List<string> wrong = [];
            int blows = 0, inBlow = 0, over = 0;
            (WorldPoint Stood, float Faced) began = default;
            bool struck = false;
            for (int step = 0; step < 1800; step++)
            {
                host.Call(_ =>
                {
                    HoldOthers(session, orc.DurableId);
                    // Out of reach while it strikes and back into it once it has, no faster than a player walks.
                    float off = session.State.PlayerControl.Position!.Value.HorizontalDistanceTo(orc.Position);
                    float goes = struck ? MathF.Min(PlayerSpeed, 4F - off) : -MathF.Min(PlayerSpeed, off - 2.1F);
                    session.State.PlayerControl.MoveTo(session.State.PlayerControl.Position!.Value.ToVector() - (Vector3.UnitX * goes));
                    run.Step();
                });
                bool strikes = run.Doing(orc).Kind == ActorActivityKind.Strike;
                if (strikes && !struck) (began, blows, inBlow) = ((orc.Position, orc.HeadingYawRadians), blows + 1, 0);
                if (strikes)
                {
                    inBlow++;
                    if ((orc.Position, orc.HeadingYawRadians) != began) wrong.Add($"moved in blow {blows}, {inBlow} steps in");
                }
                else if (struck) over = step;
                // Its way on: half a second after a blow it is under way, unless its next one has begun.
                else if (blows > 0 && step == over + 30 && orc.Position.HorizontalDistanceTo(began.Stood) < .3F) wrong.Add($"stood {step - over} steps after blow {blows}");
                struck = strikes;
            }
            string[] became = [.. Blows(session).Select(blow => blow.Became)];
            float cameOn = player.X + 2.15F - orc.Position.X;
            output.WriteLine($"{blows} blows ({string.Join(", ", became)}), {cameOn:0.0} m on, {unhurt - health.Current} health lost; {string.Join("; ", wrong.Take(5))}");
            Assert.True(wrong.Count == 0, string.Join("; ", wrong.Take(5)));
            Assert.True(blows >= 5, $"It struck {blows} times: this proves nothing.");
            Assert.Equal(unhurt, health.Current);
            Assert.All(became, one => Assert.Equal("whiffed", one));
            Assert.InRange(cameOn, 1.5F, 20F);

            for (int step = 0; step < 300 && health.Current == unhurt; step++)
                host.Call(_ => { HoldOthers(session, orc.DurableId); run.Step(); });
            Assert.True(health.Current < unhurt, "The player stood, and it didn't hit them.");
        });
    }

    /// <summary>
    /// An open dungeon door leaf is solid to both walkers and rays (#13017): a rat standing right where the door opens onto
    /// it steps cleanly out onto open floor without getting trapped, and a rat approaching the doorway keeps out of the open
    /// leaf while still passing through the doorway.
    /// </summary>
    [Fact]
    public void An_open_dungeon_door_leaf_blocks_rays_and_frees_a_rat_the_door_opens_onto()
    {
        Run((host, run, _) =>
        {
            DaggerfallSession session = run.Session;
            DaggerfallDoorView closed = Door(session);
            // Put the player further west in the archer's room so a rat caught by the opening door must walk out of the leaf,
            // rather than already standing within melee reach of the player.
            host.Call(_ => session.State.PlayerControl.MoveTo(new Vector3(21.0F, 12.8F + .92F, -9.6F)));
            Vector3 openSpot = new(25.05F, 12.8F, -10.28F);
            ActorState rat = host.Call(_ => Beside(session, openSpot));

            Open(host, run);
            // Put the rat right into the open leaf's footprint after the swing settles, as if it stepped there just as the leaf latched.
            host.Call(_ => rat.ApplyPose(new ActorPose(WorldPoint.From(openSpot), 0F)));
            DaggerfallDoorView open = Door(session);
            Assert.True(open.CollisionEnabled, "Open dungeon door leaf should be solid to body/ray queries.");
            Assert.True(session.IndoorNavigation.OpenLeavesSolid >= 1);

            // Ray from north to south across the open leaf strikes the door entity; ray through the doorway stays clear.
            Vector3 leafMid = (open.Bounds.Min + open.Bounds.Max) * .5F;
            SpatialHit hitLeaf = host.Call(_ => session.Spatial.CastRay(leafMid + new Vector3(0F, 0F, .8F), -Vector3.UnitZ, 2F,
                session.Sites.Exterior.CharacterEnvironment(session.State.PlayerControl.Motion)));
            Assert.True(hitLeaf.Present && hitLeaf.Entity == open.Entity.Value, $"Expected ray to hit open leaf entity {open.Entity.Value}, got {hitLeaf}.");

            Vector3 doorwayMid = ((closed.ClosedBounds.Min + closed.ClosedBounds.Max) * .5F) with { Y = leafMid.Y };
            SpatialHit throughDoorway = host.Call(_ => session.Spatial.CastRay(doorwayMid - Vector3.UnitX * .8F, Vector3.UnitX, 1.6F,
                session.Sites.Exterior.CharacterEnvironment(session.State.PlayerControl.Motion)));
            Assert.False(throughDoorway.Present, $"Open doorway should stay clear to rays, hit {throughDoorway}.");

            // Enemy sight (Perception.QueryVisibility with ShutOccluders) agrees: blocked across the open leaf, clear through the doorway.
            PerceptionPairKind seeAcrossLeaf = host.Call(engine => engine.Perception.QueryVisibility(new PerceptionQueryRequest(
                session.Spatial.Session,
                new PerceptionObserver[] { new(901, leafMid + new Vector3(0F, 0F, .8F), -Vector3.UnitZ, 4F, .5F, 1d) },
                new PerceptionTarget[] { new(902, leafMid - new Vector3(0F, 0F, .8F)) },
                session.Sites.Projection.Doors.ShutOccluders(), 0, 8)).Pairs.Span[0].Kind);
            Assert.Equal(PerceptionPairKind.Occluded, seeAcrossLeaf);

            PerceptionPairKind seeThroughDoorway = host.Call(engine => engine.Perception.QueryVisibility(new PerceptionQueryRequest(
                session.Spatial.Session,
                new PerceptionObserver[] { new(901, doorwayMid - Vector3.UnitX * .8F, Vector3.UnitX, 4F, .5F, 1d) },
                new PerceptionTarget[] { new(902, doorwayMid + Vector3.UnitX * .8F) },
                session.Sites.Projection.Doors.ShutOccluders(), 0, 8)).Pairs.Span[0].Kind);
            Assert.Equal(PerceptionPairKind.Visible, seeThroughDoorway);

            // A rat starting outside on the south side of the open leaf whose straight line to East crosses the open leaf
            // walks round the open leaf without ever stepping into its footprint, and still passes cleanly through the doorway.
            Vector3 southOfLeaf = new(25.05F, 12.8F, -11.6F);
            host.Call(_ => rat.ApplyPose(new ActorPose(WorldPoint.From(southOfLeaf), 0F)));
            ulong walkStep = 2_000_000;
            for (int step = 0; step < 480; step++, walkStep++)
            {
                host.Call(_ =>
                {
                    HoldOthers(session, rat.DurableId);
                    session.Steps.Step(rat, new ActorNavigationRequest(WorldPoint.From(East), .05F, 65_536), walkStep);
                    session.Steps.WalkOn(walkStep, 1F / 60F, _ => false);
                });
                Vector3 at = rat.Position.ToVector();
                bool insideLeaf = at.X >= open.Bounds.Min.X && at.X <= open.Bounds.Max.X
                    && at.Z >= open.Bounds.Min.Z && at.Z <= open.Bounds.Max.Z;
                Assert.False(insideLeaf, $"Walker stepped inside open door leaf at step {step}: {at} (leaf {open.Bounds}).");
            }
            Assert.True(rat.Position.X > 26.0F, $"Walker approaching from south of the open leaf never reached East: {rat.Position}.");

            // The rat placed inside the open leaf steps cleanly out onto open floor and reaches the player in the archer's room.
            host.Call(_ => rat.ApplyPose(new ActorPose(WorldPoint.From(openSpot), 0F)));
            bool freed = false;
            for (int step = 0; step < 540; step++)
            {
                host.Call(_ => { HoldOthers(session, rat.DurableId); run.Step(); });
                Vector3 at = rat.Position.ToVector();
                if (at.Z > open.Bounds.Max.Z + .2F || at.Z < open.Bounds.Min.Z - .2F || at.X < open.Bounds.Min.X - .2F)
                    freed = true;
            }
            Assert.True(freed, $"Rat remained trapped in the open leaf at {rat.Position} (leaf {open.Bounds}).");
            Assert.True(rat.Position.HorizontalDistanceTo(session.State.PlayerControl.Position!.Value) < 3.0F,
                $"Rat never closed to melee reach on the player after leaving the open leaf: {rat.Position}.");

            // Closing the door while a rat stands right in the doorway does not trap it or let it pass through the shut door.
            host.Call(_ => rat.ApplyPose(new ActorPose(WorldPoint.From(doorwayMid with { Y = 12.8F }), 0F)));
            Close(host, run);
            for (int step = 0; step < 120; step++)
                host.Call(_ => { HoldOthers(session, rat.DurableId); run.Step(); });
            Vector3 afterClose = rat.Position.ToVector();
            Assert.True(afterClose.X < closed.ClosedBounds.Min.X || afterClose.X > closed.ClosedBounds.Max.X,
                $"Rat stayed lodged inside the shut door leaf at {afterClose} (closed {closed.ClosedBounds}).");
        });
    }

    /// <summary>
    /// Privateer's Hold contains a 45-degree rotated dungeon door (S0000999.RDB, 135 degrees). While shut, its thin turned leaf
    /// blocks body obstacles, raycasts, sight occluders, and indoor walking, while the empty air corners of its upright AABB stay
    /// open and every segmented obstacle maps back to that single door entity (#13017).
    /// </summary>
    [Fact]
    public void A_45_degree_shut_dungeon_door_in_Privateers_Hold_blocks_its_thin_leaf_and_leaves_its_air_corners_open()
    {
        Run((host, run, spatial) =>
        {
            DaggerfallSession session = run.Session;
            DaggerfallDoorView angled = session.Sites.Projection.Doors.All.First(door =>
                door.Motion == DaggerfallDoorMotion.Closed
                && MathF.Abs(MathF.IEEERemainder(door.ClosedLeaf.Turn, MathF.PI / 2F)) > .3F);

            // Segmented obstacles and sight occluders all map to the single door entity.
            CharacterStepEnvironment env = host.Call(_ => session.Sites.Exterior.CharacterEnvironment(session.State.PlayerControl.Motion));
            CharacterObstacle[] pieces = env.Obstacles.ToArray().Where(o => o.Entity == angled.Entity.Value).ToArray();
            Assert.True(pieces.Length >= 6, $"Expected segmented obstacles for 45-degree door {angled.Id}, got {pieces.Length}.");
            Assert.Equal(pieces.Length, session.Sites.Projection.Doors.ShutOccluders().ToArray().Count(c => c.Entity == angled.Entity.Value));

            // Compute leaf centre, along-leaf axis, and perpendicular normal from ClosedLeaf.Turn.
            Vector3 mid = (angled.ClosedLeaf.Min + angled.ClosedLeaf.Max) * .5F;
            (float sin, float cos) = MathF.SinCos(angled.ClosedLeaf.Turn);
            Vector3 along = new(cos, 0F, sin);
            Vector3 normal = new(-sin, 0F, cos);

            // A ray straight through the leaf's centre hits this door entity.
            SpatialHit leafHit = host.Call(_ => session.Spatial.CastRay(mid - normal * .7F, normal, 1.4F, env));
            Assert.True(leafHit.Present && leafHit.Entity == angled.Entity.Value, $"Expected ray through 45-degree leaf to hit {angled.Entity.Value}, got {leafHit}.");

            // A ray across the empty AABB corner (offset along the leaf and off to the side of the thin leaf, still inside the old upright AABB)
            // does NOT hit this door entity.
            Vector3 cornerPoint = mid + along * .35F + normal * .32F;
            Assert.True(cornerPoint.X >= angled.ClosedBounds.Min.X && cornerPoint.X <= angled.ClosedBounds.Max.X
                && cornerPoint.Z >= angled.ClosedBounds.Min.Z && cornerPoint.Z <= angled.ClosedBounds.Max.Z,
                "Test point should lie inside the old upright AABB to prove the corner was freed.");
            SpatialHit cornerHit = host.Call(_ => session.Spatial.CastRay(cornerPoint - along * .15F, along, .3F, env));
            Assert.False(cornerHit.Present && cornerHit.Entity == angled.Entity.Value,
                $"Air corner of 45-degree door {angled.Id} should not be blocked by the door, hit {cornerHit}.");

            // Perception sight agrees: occluded across the turned shut leaf, visible across its freed air corner.
            PerceptionPairKind sightAcrossLeaf = host.Call(engine => engine.Perception.QueryVisibility(new PerceptionQueryRequest(
                session.Spatial.Session,
                new PerceptionObserver[] { new(903, mid - normal * .7F, normal, 3F, .5F, 1d) },
                new PerceptionTarget[] { new(904, mid + normal * .7F) },
                session.Sites.Projection.Doors.ShutOccluders(), 0, 8)).Pairs.Span[0].Kind);
            Assert.Equal(PerceptionPairKind.Occluded, sightAcrossLeaf);

            PerceptionPairKind sightAcrossCorner = host.Call(engine => engine.Perception.QueryVisibility(new PerceptionQueryRequest(
                session.Spatial.Session,
                new PerceptionObserver[] { new(903, cornerPoint - along * .15F, along, 2F, .5F, 1d) },
                new PerceptionTarget[] { new(904, cornerPoint + along * .15F) },
                session.Sites.Projection.Doors.ShutOccluders(), 0, 8)).Pairs.Span[0].Kind);
            Assert.Equal(PerceptionPairKind.Visible, sightAcrossCorner);

            // Derive the indoor navigation grid around this 45-degree door and verify walking:
            // (a) the shut leaf blocks routes across the doorway, and
            // (b) the old upright AABB's freed air corner holds usable walkable cells reachable on the indoor grid.
            DaggerfallWorldProfileKey hold = DaggerfallWorldProfileIds.Dungeon(PrivateersHold);
            Vector3 floorSideA = mid with { Y = angled.ClosedLeaf.Min.Y } + normal * 1.4F;
            Vector3 floorSideB = mid with { Y = angled.ClosedLeaf.Min.Y } - normal * 1.4F;
            Assert.True(host.Call(_ => session.Sites.TryRelocatePlayer(hold,
                new DaggerfallSiteAnchor("by 45-degree door", WorldPoint.From(floorSideA), 0F, 0F))));
            for (int step = 0; step < 600 && (session.IndoorNavigation.Installed is null || session.IndoorNavigation.Pending || !session.IndoorNavigation.Grid.Covers(floorSideA)); step++)
                host.Call(_ => run.Step());
            Assert.True(session.IndoorNavigation.Grid.Covers(floorSideA), $"Indoor grid did not cover 45-degree door at {floorSideA}.");

            NavigationStepResult acrossShut = host.Call(_ => Step(spatial, session, floorSideA, floorSideB));
            Assert.NotEqual(NavigationPathOutcome.Reached, acrossShut.Outcome);

            // Sample floor points inside the zone the old upright AABB closed on the grid (ClosedBounds inflated by a walker's
            // 0.35 m body radius) that lie clear of the real thin turned leaf (> 0.45 m off the leaf plane), and assert the
            // indoor grid admits walkable ground there reachable from floorSideA/floorSideB.
            WalkGround ground = session.Steps.Ways.Ground;
            const float bodyRadius = .35F;
            List<Vector3> freedWalkable = [];
            for (int ix = 0; ix <= 10; ix++)
            for (int iz = 0; iz <= 10; iz++)
            {
                Vector3 probe = new(
                    float.Lerp(angled.ClosedBounds.Min.X - bodyRadius, angled.ClosedBounds.Max.X + bodyRadius, ix / 10F),
                    angled.ClosedLeaf.Min.Y,
                    float.Lerp(angled.ClosedBounds.Min.Z - bodyRadius, angled.ClosedBounds.Max.Z + bodyRadius, iz / 10F));
                float offLeaf = MathF.Abs(Vector3.Dot((probe - mid) with { Y = 0F }, normal));
                if (offLeaf < .45F) continue;
                if (host.Call(_ => ground.Admits(DaggerfallIndoorNavigation.GridId, probe)))
                    freedWalkable.Add(probe);
            }
            Assert.NotEmpty(freedWalkable);
            bool reachedFreed = freedWalkable.Any(p =>
                host.Call(_ => Step(spatial, session, floorSideA, p)).Outcome == NavigationPathOutcome.Reached
                || host.Call(_ => Step(spatial, session, floorSideB, p)).Outcome == NavigationPathOutcome.Reached);
            Assert.True(reachedFreed, $"Expected a walkable route into freed 45-degree door AABB corner space ({freedWalkable.Count} admitted points).");
        });
    }

    /// <summary>A creature that is after the player, at a place, and followed by the decision trace.</summary>
    private static ActorState Beside(DaggerfallSession session, Vector3 place, string kind = "rat")
    {
        var health = session.State.Actors.Player.Stats.GetTrack(TrackId.Parse("health"));
        health.Maximum.BaseValue = 1_000_000;
        health.SetCurrent(health.Maximum.Value, clamp: true);
        ActorState creature = session.State.Actors.Get(session.SpawnActor(kind, new ActorPose(WorldPoint.From(place), MathF.PI * 1.25F)));
        session.EnemyBehavior.MakeHostile(creature.DurableId);
        session.EnemyBehavior.Provoke(creature.DurableId, session.Calendar.MinuteNumber);
        session.EnemyBehavior.Trace.Follow(creature.DurableId);
        return creature;
    }

    /// <summary>What became of the followed creature's latest blows, by the step each began: one that touched nobody whiffed.</summary>
    private static IEnumerable<(ulong Step, string Became)> Blows(DaggerfallSession session) =>
        session.EnemyBehavior.Trace.Recent.Where(record => record.Gates[0] is { Policy: "delivery", Gate: "strike" }).Select(record => (record.FirstStep, record.Gates[0].Reason));

    /// <summary>
    /// The hold over the real Engine, its sight the Engine's own, the player west of the rats' door, and the indoor grid
    /// derived about the player.
    /// </summary>
    private void Run(Action<EngineTestHost, AssembledWorldRun, ISpatialService> act)
    {
        AssembledWorld world = Shared.Value;
        DaggerfallWorldProfileKey hold = DaggerfallWorldProfileIds.Dungeon(PrivateersHold);
        Dictionary<string, ReadOnlyMemory<byte>> files = AssembledWorldRun.EngineContent(world, PrivateersHold);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        ISpatialService spatial = null!;
        AssembledWorldRun run = host.Call(engine =>
        {
            spatial = engine.Spatial;
            AssembledWorldRun started = world.StartInHold(engine, files);
            started.SeeThrough(engine.Perception);
            return started;
        });
        try
        {
            Assert.True(host.Call(_ => run.Session.Sites.TryRelocatePlayer(hold,
                new DaggerfallSiteAnchor("west of the rats' door", new WorldPoint(23.5F, 12.8F, -9.6F), MathF.PI / 2F, 0F))));
            for (int step = 0; step < 600 && (run.Session.IndoorNavigation.Installed is null || run.Session.IndoorNavigation.DoorsShut == 0); step++)
                host.Call(_ => run.Step());
            Assert.NotNull(run.Session.IndoorNavigation.Installed);
            Assert.Equal(DaggerfallDoorMotion.Closed, Door(run.Session).Motion);
            output.WriteLine($"Indoor grid: {run.Session.IndoorNavigation.Installed}; {run.Session.IndoorNavigation.DoorsShut} doors shut.");
            act(host, run, spatial);
        }
        finally
        {
            host.Call(_ => run.Dispose());
        }
    }

    private static DaggerfallDoorView Door(DaggerfallSession session) =>
        session.Sites.Projection.Doors.All.Single(view => view.Id.ToString().EndsWith(DoorKey, StringComparison.Ordinal));

    private static Vector3 DoorFloor(DaggerfallSession session)
    {
        (Vector3 min, Vector3 max) = Door(session).Bounds;
        return ((min + max) * .5F) with { Y = min.Y };
    }

    private static void Open(EngineTestHost host, AssembledWorldRun run)
    {
        host.Call(_ => run.Session.Sites.Projection.Doors.Open(Door(run.Session).Id, DaggerfallDoorOperationSource.Player));
        for (int step = 0; step < 240 && Door(run.Session).Motion != DaggerfallDoorMotion.Open; step++) host.Call(_ => run.Step());
        host.Call(_ => run.Step());
        Assert.Equal(DaggerfallDoorMotion.Open, Door(run.Session).Motion);
    }

    private static void Close(EngineTestHost host, AssembledWorldRun run)
    {
        host.Call(_ => run.Session.Sites.Projection.Doors.Close(Door(run.Session).Id, DaggerfallDoorOperationSource.Player));
        for (int step = 0; step < 240 && Door(run.Session).Motion != DaggerfallDoorMotion.Closed; step++) host.Call(_ => run.Step());
        host.Call(_ => run.Step());
        Assert.Equal(DaggerfallDoorMotion.Closed, Door(run.Session).Motion);
    }

    private static NavigationStepResult Step(ISpatialService spatial, DaggerfallSession session, Vector3 start, Vector3 goal) =>
        spatial.EvaluateNavigationStep(new NavigationStepRequest(session.Spatial.Session, start, goal, 2F, 65_536, DaggerfallIndoorNavigation.GridId));

    /// <summary>Holds everyone but the player and one creature in the rats' room, out of the player's sight, so that only that creature can hurt them.</summary>
    private static void HoldOthers(DaggerfallSession session, long one)
    {
        foreach (ActorState other in session.State.Actors.Live())
            if (other.DurableId != one && other.DurableId != session.State.Actors.Player.DurableId) other.ApplyPose(new ActorPose(WorldPoint.From(RatFloors[0]), 0F));
    }

    /// <summary>Whether static collision stands between two floors at a rat's back or a standing body's chest.</summary>
    private static bool CrossesWall(SpatialMovementSystem spatial, Vector3 first, Vector3 second)
    {
        foreach (float height in new[] { .3F, 1.2F })
        {
            Vector3 start = first with { Y = MathF.Max(first.Y, second.Y) + height }, way = (second with { Y = start.Y }) - start;
            if (way.Length() > 1e-4F && spatial.CastRay(start, Vector3.Normalize(way), way.Length()).Present) return true;
        }
        return false;
    }
}
