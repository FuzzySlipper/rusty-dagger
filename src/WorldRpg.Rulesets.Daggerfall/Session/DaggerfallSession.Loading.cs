using RustyWorlds.Loading;
using WorldRpg.Kit;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Travel;

namespace WorldRpg.Rulesets.Daggerfall;

/// <summary>
/// Slow world changes the player asks for in play (a journey, an entrance into a building or a dungeon) are
/// acknowledged on the host's loading screen in the update that accepts them and run on the updates after, one
/// step each. A caller with no update to acknowledge in (a direct API, a developer command), or a host that
/// shows no loading screen, gets the same work at once.
/// </summary>
internal sealed partial class DaggerfallSession : ILoadingScreenSession, IArrivalSession
{
    private readonly LoadingScreen? _loading;
    private readonly FirstPicture _picture;
    private bool _inAdmittedUpdate;
    private bool _pictureStarted;
    private double _lastHostElapsedSeconds = 1d / 60d;

    /// <summary>
    /// Publishes the loading screen's change, which the snapshot carries. Inside this session's own update the
    /// update's own publication carries it; between updates (while the host runs staged work) this publishes.
    /// </summary>
    public void PublishLoading()
    {
        if (!_inAdmittedUpdate && !_disposed) PublishPresentation();
    }

    /// <summary>How far the ground around the player has come: its collider live, then the ground drawn over it.</summary>
    public LoadingShare AwaitArrivalGround()
    {
        SyncWeatherContext();
        LoadingShare collider = _exterior.AwaitGroundCollider();
        return collider.Done ? _horizon.GroundProgress() : collider;
    }

    /// <summary>
    /// The arrival's ground, then the first picture drawn: an arrival that lets play resume before the Engine has taken in what
    /// it opened shows an empty or half-drawn world while enemies placed beside the player already act. Once both are
    /// done under a loading screen, the world also waits out the update that clears it (<see cref="_arrivalUnseen"/>).
    /// </summary>
    public LoadingShare AwaitArrival(double elapsedSeconds)
    {
        LoadingShare ground = AwaitArrivalGround();
        if (!ground.Done) return ground;
        if (!_pictureStarted)
        {
            _picture.Begin();
            _pictureStarted = true;
        }
        if (_picture.Waits(elapsedSeconds))
            return LoadingShare.Unknown with { Trouble = _picture.Trouble };
        _pictureStarted = false;
        // Under a loading screen the arrival is first seen once the screen clears; at once, it is seen on the next update.
        _arrivalUnseen = _loading is { IsOpen: true };
        return LoadingShare.Over;
    }

    /// <summary>Leaves a stalled first-picture wait when the player chooses to continue anyway.</summary>
    public void LeaveArrival()
    {
        _picture.Leave();
        _pictureStarted = false;
    }

    /// <summary>Whether slow work accepted now is staged on the loading screen rather than run at once.</summary>
    private bool StagesSlowWork => _loading is { IsOpen: false } && _inAdmittedUpdate;

    private bool _arrivalStood;

    /// <summary>
    /// Stages slow work on the loading screen. Held movement is dropped as the screen goes up: the keys that
    /// were down belong to the place being left. A step that throws reports why; the player stays where they were.
    /// </summary>
    /// <remarks>
    /// Each step hands the terrain collision it admits to the Engine to bake off the update, and holds the screen,
    /// showing the bake's progress, until that collision is live; an arrival is stood on the ground only then, and
    /// the next step runs only then, so its own synchronous collision changes never wait on the bake. A refused
    /// bake fails the work as a throwing step does.
    /// </remarks>
    private void StageWorldChange(string title, IReadOnlyList<LoadingStep> steps, Func<Exception, string> failure)
    {
        _input.Neutralize(); _locomotion.Neutralize(); NeutralizeGuard();
        _ = _loading!.Open(title,
            [.. steps.Select((step, index) => new LoadingStep(step.Says, () => _exterior.DeferCollision(step.Do),
                index == steps.Count - 1 ? AwaitStagedArrival : _exterior.AwaitArrivalCollision))],
            // The arrival has happened by the time its ground is refused, so the work's own failure wording does not fit.
            failed => Presentation.SetOutcome(failed.Why is DaggerfallArrivalCollisionRefusedException ? failed.Why.Message : failure(failed.Why)));
    }

    /// <summary>The last step of a world change: its collision, then the arrival stood and drawn.</summary>
    private LoadingShare AwaitStagedArrival()
    {
        if (!_arrivalStood)
        {
            LoadingShare collision = _exterior.AwaitArrivalCollision();
            if (!collision.Done) return collision;
            _arrivalStood = true;
        }

        LoadingShare arrival = AwaitArrival(_lastHostElapsedSeconds);
        if (arrival.Done) _arrivalStood = false;
        return arrival;
    }

    /// <summary>
    /// Passes through a portal (a dungeon's entrance or its way out): the destination is read, then entered.
    /// True when the portal was taken or, staged, accepted; the staged entrance reports its own failure.
    /// </summary>
    private bool EnterPortal(DaggerfallWorldProfileKey destination, DaggerfallSitePortal portal)
    {
        if (!StagesSlowWork) return TryTransitionTo(destination, portal.ArrivalAnchor);
        string place = _site.DestinationName(destination);
        StageWorldChange($"Entering {place}", [
            new($"Reading {place}", () => _ = _sites.RequireProfiles().Require(destination)),
            new($"Entering {place}", () =>
            {
                if (!TryTransitionTo(destination, portal.ArrivalAnchor)) Presentation.SetOutcome("The entrance cannot be used.");
            }),
        ], error => error.Message);
        return true;
    }
}
