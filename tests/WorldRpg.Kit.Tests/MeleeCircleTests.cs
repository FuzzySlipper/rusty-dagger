using System.Numerics;
using WorldRpg.Kit.Ai;
using Xunit;

namespace WorldRpg.Kit.Tests;

/// <summary>
/// The melee circle's rules on their own (#11470): who gets a slot, who waits and where, and each way a slot is given up.
/// The ground is open unless a test says otherwise.
/// </summary>
public sealed class MeleeCircleTests
{
    private static readonly MeleeCircleTuning Tuning = new(Slots: 4, Gap: .1f, WaitMargin: .5f, Approach: 2f, KeepPace: .75f, PatienceSeconds: 4f);
    private static readonly MeleeBody Target = new(1, Vector3.Zero, .25f);
    private const double Reach = 1.5;
    private const float Body = .4f;

    /// <summary>The circle's ring, the waiting ring, and how far off an attacker still claims a turn, for <see cref="Body"/>.</summary>
    private const float Ring = 1.35f, Waiting = Ring + 2 * Body + .1f + .5f, Claims = Waiting + 2f;

    private static MeleeBody At(long id, float angleDegrees, float distance) =>
        new(id, new Vector3(MathF.Cos(angleDegrees * MathF.PI / 180f), 0f, MathF.Sin(angleDegrees * MathF.PI / 180f)) * distance, Body);

    private static MeleeTurn Claim(MeleeCircle circle, MeleeBody attacker, ulong step, bool inReach = false, MeleeBody? target = null) =>
        circle.Claim(attacker, target ?? Target, Reach, inReach, step, 1f / 60f);

    [Fact]
    public void Four_attackers_get_slots_and_the_rest_wait_on_a_ring_outside_the_circle_facing_it()
    {
        MeleeCircle circle = new(Tuning, (_, _, _) => true);
        MeleeTurn[] turns = [.. Enumerable.Range(0, 7).Select(index => Claim(circle, At(100 + index, index * 51f, 4f), 1))];
        Assert.Equal(4, turns.Count(turn => turn.Kind == MeleeTurnKind.Slot));
        Assert.Equal(4, circle.HoldersOf(Target.Id).Count);
        foreach (MeleeTurn wait in turns.Where(turn => turn.Kind == MeleeTurnKind.Wait))
            Assert.Equal(Waiting, Planar(wait.Point), .001f);
        foreach (MeleeTurn slot in turns.Where(turn => turn.Kind == MeleeTurnKind.Slot))
            Assert.Equal(Ring, Planar(slot.Point), .001f);
    }

    [Fact]
    public void Slots_never_overlap_so_attackers_coming_from_one_side_are_spread_around_the_circle()
    {
        MeleeCircle circle = new(Tuning, (_, _, _) => true);
        MeleeTurn[] slots = [.. Enumerable.Range(0, 4).Select(index => Claim(circle, At(100 + index, 90f + index, 4f), 1))];
        Assert.All(slots, slot => Assert.Equal(MeleeTurnKind.Slot, slot.Kind));
        float halfWidth = MathF.Asin((Body + .05f) / Ring);
        for (int first = 0; first < slots.Length; first++)
            for (int second = first + 1; second < slots.Length; second++)
                Assert.True(Angle(slots[first].Point, slots[second].Point) >= 2 * halfWidth - 1e-3f, "Two slots overlap.");
    }

    [Fact]
    public void Bodies_too_wide_for_four_slots_get_fewer()
    {
        MeleeCircle circle = new(Tuning, (_, _, _) => true);
        // Each body spans about a hundred degrees of the circle at its reach: only three fit.
        MeleeBody Wide(long id, float angle) => At(id, angle, 4f) with { Radius = 1.1f };
        MeleeTurn[] turns = [.. Enumerable.Range(0, 4).Select(index => circle.Claim(Wide(100 + index, index * 90f), Target, Reach, false, 1, 1f / 60f))];
        Assert.Equal(3, turns.Count(turn => turn.Kind == MeleeTurnKind.Slot));
    }

    [Fact]
    public void No_slot_is_handed_out_on_ground_the_grid_does_not_reach_so_a_corridor_fight_lines_up()
    {
        // A corridor along x: only slots within a few degrees of its line can be stood on.
        MeleeCircle circle = new(Tuning, (target, place, _) => MathF.Abs(place.Z - target.Feet.Z) < .3f);
        MeleeTurn[] turns = [.. Enumerable.Range(0, 5).Select(index => Claim(circle, At(100 + index, index % 2 == 0 ? 3f * index : 180f - 3f * index, 4f), 1))];
        Assert.Equal(2, turns.Count(turn => turn.Kind == MeleeTurnKind.Slot));
        Assert.All(turns.Where(turn => turn.Kind == MeleeTurnKind.Slot), slot => Assert.True(MathF.Abs(slot.Point.Z) < .3f, $"A slot at {slot.Point} is off the corridor."));
    }

    [Fact]
    public void One_attacker_alone_takes_a_slot_where_it_stands_but_none_where_the_ground_allows_none()
    {
        MeleeCircle open = new(Tuning, (_, _, _) => true);
        MeleeTurn first = Claim(open, At(100, 30f, 4f), 1);
        Assert.Equal(MeleeTurnKind.Slot, first.Kind);
        Assert.Equal(30f * MathF.PI / 180f, MathF.Atan2(first.Point.Z, first.Point.X), .001f);

        // A target on a ledge or behind a rail: nowhere round it the ground allows, so even a lone foe waits.
        MeleeCircle shut = new(Tuning, (_, _, _) => false);
        Assert.Equal(MeleeTurnKind.Wait, Claim(shut, At(100, 30f, 4f), 1).Kind);
        Assert.Equal(MeleeTurnKind.Wait, Claim(shut, At(100, 30f, 2f), 2).Kind);
        Assert.Empty(shut.HoldersOf(Target.Id));
    }

    [Fact]
    public void A_waiter_that_cannot_reach_any_free_slot_gives_way_to_the_next_so_a_free_slot_never_stands_empty()
    {
        // A wall south of the target: no slot there, and none a body standing there can walk round to.
        MeleeCircle circle = new(Tuning, (_, place, _) => place.Z > -.5f);
        for (int index = 0; index < 3; index++)
            Assert.Equal(MeleeTurnKind.Slot, Claim(circle, At(100 + index, index * 90f, 4f), 1).Kind);
        Assert.Equal(MeleeTurnKind.Wait, Claim(circle, At(200, 270f, 3.5f), 2).Kind);
        Assert.Equal(MeleeTurnKind.Slot, Claim(circle, At(201, 45f, 4.5f), 2).Kind);
    }

    [Fact]
    public void A_gap_between_held_slots_just_wide_enough_for_one_more_is_found()
    {
        MeleeCircle circle = new(Tuning, (_, _, _) => true);
        float halfWidth = MathF.Asin((Body + .05f) / Ring) * 180f / MathF.PI;
        // Two holders leave a gap a degree and a half wider than one more body needs, between the circle's search steps
        // from where the third stands: it takes that gap, beside its own bearing, not one round the far side.
        Assert.Equal(MeleeTurnKind.Slot, Claim(circle, At(100, 0f, 4f), 1).Kind);
        Assert.Equal(MeleeTurnKind.Slot, Claim(circle, At(101, 4f * halfWidth + 1.5f, Ring), 1).Kind);
        MeleeTurn third = Claim(circle, At(102, 2f * halfWidth + 4f, 4f), 1);
        Assert.Equal(MeleeTurnKind.Slot, third.Kind);
        Assert.InRange(MathF.Atan2(third.Point.Z, third.Point.X) * 180f / MathF.PI, 2f * halfWidth, 2f * halfWidth + 1.5f);
    }

    [Fact]
    public void An_attacker_far_off_is_on_its_way_and_takes_no_slot_until_near()
    {
        MeleeCircle circle = new(Tuning, (_, _, _) => true);
        Assert.Equal(MeleeTurnKind.OnItsWay, Claim(circle, At(100, 0f, Claims + 1f), 1).Kind);
        Assert.Empty(circle.HoldersOf(Target.Id));
        Assert.Equal(MeleeTurnKind.Slot, Claim(circle, At(100, 0f, Claims - .5f), 2).Kind);
    }

    [Fact]
    public void A_holder_lets_its_slot_go_when_it_changes_target_and_the_nearest_waiter_takes_it()
    {
        MeleeCircle circle = new(Tuning, (_, _, _) => true);
        Fill(circle, 1);
        Assert.Equal(MeleeTurnKind.Wait, Claim(circle, At(200, 10f, 4.5f), 1).Kind);
        Assert.Equal(MeleeTurnKind.Wait, Claim(circle, At(201, 200f, 3.5f), 1).Kind);
        MeleeBody other = new(2, new Vector3(30, 0, 0), .25f);
        Claim(circle, At(100, 0f, 4f), 2, target: other);
        Assert.False(circle.Holds(100, Target.Id));
        // The farther waiter claims first, but the nearer one is still waiting: the slot is the nearer one's.
        Assert.Equal(MeleeTurnKind.Wait, Claim(circle, At(200, 10f, 4.5f), 2).Kind);
        Assert.Equal(MeleeTurnKind.Slot, Claim(circle, At(201, 200f, 3.5f), 2).Kind);
    }

    [Fact]
    public void A_holder_that_dies_or_flees_releases_its_slot_and_one_that_stops_claiming_is_let_go()
    {
        MeleeCircle circle = new(Tuning, (_, _, _) => true);
        Fill(circle, 1);
        circle.Release(100);
        Assert.False(circle.Holds(100, Target.Id));
        Assert.Equal(MeleeTurnKind.Slot, Claim(circle, At(200, 0f, 4f), 2).Kind);

        // 101 stops claiming without a release (removed from the scene): it is let go once it is stale.
        for (ulong step = 3; step < 40; step++)
            foreach (long id in new long[] { 102, 103, 200 }) Claim(circle, At(id, (id - 100) * 90f, 4f), step, inReach: true);
        Assert.False(circle.Holds(101, Target.Id));
        Assert.Equal(MeleeTurnKind.Slot, Claim(circle, At(300, 90f, 4f), 40).Kind);
    }

    [Fact]
    public void A_holder_knocked_or_left_further_off_than_the_waiting_ring_loses_its_slot()
    {
        MeleeCircle circle = new(Tuning, (_, _, _) => true);
        Fill(circle, 1);
        Assert.Equal(MeleeTurnKind.OnItsWay, Claim(circle, At(100, 0f, Claims + .5f), 2).Kind);
        Assert.False(circle.Holds(100, Target.Id));
    }

    [Fact]
    public void A_holder_that_cannot_reach_its_target_gives_its_slot_to_one_waiting_once_its_patience_runs_out()
    {
        MeleeCircle circle = new(Tuning, (_, _, _) => true);
        Fill(circle, 1);
        ulong step = 2;
        // 100 is stuck short of its target; the others strike. 200 waits.
        for (; step < 2 + 60 * 4 + 5; step++)
        {
            Claim(circle, At(100, 0f, 4f), step);
            foreach (long id in new long[] { 101, 102, 103 }) Claim(circle, At(id, (id - 100) * 90f, 4f), step, inReach: true);
            Claim(circle, At(200, 45f, 3.5f), step);
        }
        Assert.False(circle.Holds(100, Target.Id));
        Assert.True(circle.Holds(200, Target.Id));
    }

    [Fact]
    public void A_stuck_holder_nearer_the_target_than_the_waiter_does_not_take_its_slot_back_once_its_patience_runs_out()
    {
        MeleeCircle circle = new(Tuning with { Slots = 1 }, (_, _, _) => true);
        MeleeBody stuck = At(100, 0f, 2f), waiter = At(200, 180f, 3f);
        Assert.Equal(MeleeTurnKind.Slot, Claim(circle, stuck, 1).Kind);
        ulong step = 2;
        // Either order each update: the stuck holder never reaches its target; the waiter waits.
        for (; step < 2 + 60 * 4 + 5; step++)
        {
            if (step % 2 == 0) { Claim(circle, stuck, step); Claim(circle, waiter, step); }
            else { Claim(circle, waiter, step); Claim(circle, stuck, step); }
        }
        Assert.True(circle.Holds(200, Target.Id));
        // And it keeps it: the one that gave up waits while the other holds.
        for (ulong end = step + 120; step < end; step++)
        {
            Assert.Equal(MeleeTurnKind.Wait, Claim(circle, stuck, step).Kind);
            Assert.Equal(MeleeTurnKind.Slot, Claim(circle, waiter, step, inReach: true).Kind);
        }
    }

    [Fact]
    public void A_holder_that_gave_up_its_slot_takes_it_back_when_the_only_waiter_can_reach_no_slot()
    {
        // A wall south of the target: the waiter standing there reaches no slot, and none round the wall.
        MeleeCircle circle = new(Tuning with { Slots = 1 }, (_, place, _) => place.Z > -.5f);
        MeleeBody holder = At(100, 90f, 2f), waiter = At(200, 270f, 3f);
        Assert.Equal(MeleeTurnKind.Slot, Claim(circle, holder, 1).Kind);
        ulong step = 2;
        // Its patience runs out with a waiter there, so it gives its slot up.
        for (; step < 2 + 60 * 4 + 5; step++)
        {
            Claim(circle, holder, step);
            Claim(circle, waiter, step);
        }
        // The waiter can take no slot, so the one that gave its slot up takes it back and, now striking, keeps it.
        for (ulong settle = step + 3; step < settle; step++)
        {
            Claim(circle, holder, step, inReach: true);
            Claim(circle, waiter, step);
        }
        for (ulong end = step + 120; step < end; step++)
        {
            Assert.Equal(MeleeTurnKind.Slot, Claim(circle, holder, step, inReach: true).Kind);
            Assert.Equal(MeleeTurnKind.Wait, Claim(circle, waiter, step).Kind);
        }
    }

    [Fact]
    public void Slots_stand_where_the_strike_as_measured_is_within_reach_so_four_wide_bodies_fit_round_one_target()
    {
        // Bodies as wide as an orc's sprite, from four sides of one target, each striking 2 m.
        MeleeTurn[] Claims(float measuredShort)
        {
            MeleeCircle circle = new(Tuning, (_, _, _) => true);
            return [.. Enumerable.Range(0, 4).Select(index =>
                circle.Claim(At(100 + index, index * 90f, 4f) with { Radius = 1.3f }, Target, 2d, false, 1, 1f / 60f, measuredShort))];
        }
        // Measured between the feet: a ring at 1.8 m leaves room for three such bodies from these sides.
        Assert.Equal(3, Claims(0f).Count(turn => turn.Kind == MeleeTurnKind.Slot));
        // Measured half a metre short of the feet (from one body's front to the other's side): the ring stands where that
        // measure is 1.8 m, 2.3 m between the feet, and all four fit.
        MeleeTurn[] turns = Claims(.5f);
        Assert.All(turns, turn => Assert.Equal(MeleeTurnKind.Slot, turn.Kind));
        Assert.All(turns, turn => Assert.Equal(2.3f, Planar(turn.Point), .01f));
    }

    [Fact]
    public void A_standing_waiter_keeps_its_place_until_the_fight_moves_off_by_more_than_its_pace()
    {
        MeleeCircle circle = new(Tuning, (_, _, _) => true);
        Fill(circle, 1);
        MeleeBody waiter = At(200, 0f, Waiting);
        Assert.True(Claim(circle, waiter, 2).Standing);
        MeleeBody shifted = Target with { Feet = new Vector3(0, 0, .5f) };
        Assert.True(Claim(circle, waiter, 3, target: shifted).Standing);
        MeleeBody moved = Target with { Feet = new Vector3(-1.5f, 0, 0) };
        MeleeTurn after = Claim(circle, waiter, 4, target: moved);
        Assert.Equal(MeleeTurnKind.Wait, after.Kind);
        Assert.False(after.Standing);
    }

    /// <summary>Four holders, 100 to 103, at a quarter turn apart, four metres off.</summary>
    private static void Fill(MeleeCircle circle, ulong step)
    {
        for (int index = 0; index < 4; index++)
            Assert.Equal(MeleeTurnKind.Slot, Claim(circle, At(100 + index, index * 90f, 4f), step).Kind);
    }

    private static float Planar(Vector3 point) => new Vector2(point.X, point.Z).Length();

    private static float Angle(Vector3 first, Vector3 second) =>
        MathF.Acos(Math.Clamp(Vector2.Dot(Vector2.Normalize(new(first.X, first.Z)), Vector2.Normalize(new(second.X, second.Z))), -1f, 1f));
}
