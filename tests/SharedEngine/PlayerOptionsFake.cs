using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Rusty.Engine;

namespace WorldRpg.Tests.Shared;

/// <summary>
/// The Engine's options service for tests: it keeps what is declared and chosen by name, as the Engine does across the
/// sets of one session after another, and lets a test choose for the player.
/// </summary>
internal sealed partial class PlayerOptionsFake : IPlayerOptionsService
{
    private sealed record Option(PlayerOptionRequest Request, List<string> Choices);

    private sealed class Set
    {
        internal readonly List<Option> Options = [];
        internal readonly List<PlayerActionRequest> Actions = [];
    }

    private readonly SortedDictionary<ulong, Set> _sets = [];
    private readonly Dictionary<string, double> _chosen = [];
    private readonly Dictionary<string, List<ActionControl>> _bound = [];
    private ulong _next = 1, _revision = 1;

    /// <summary>What the player chose about looking.</summary>
    internal PlayerLookReadout Look { get; set; } = new(1, false, 1, false, false, -1, 0, 1);

    /// <summary>The Engine's own parts the game offers.</summary>
    internal List<PlayerOptionPart> Parts { get; } = [];

    /// <summary>Every option declared now, by name.</summary>
    internal IReadOnlyCollection<string> Declared => [.. _sets.Values.SelectMany(set => set.Options).Select(option => option.Request.Name).Distinct()];

    /// <summary>An engine that has only this service.</summary>
    internal IEngineContext Alone()
    {
        IEngineContext context = DispatchProxy.Create<IEngineContext, OnlyOptions>();
        ((OnlyOptions)(object)context).Options = this;
        return context;
    }

    /// <summary>Chooses for the player: a number, <c>on</c> or <c>off</c>, or a choice's name.</summary>
    internal void Choose(string name, string value)
    {
        Option option = _sets.Values.Reverse().SelectMany(set => set.Options).First(option => option.Request.Name == name);
        double chosen = option.Request.Kind switch
        {
            PlayerOptionKind.Toggle => value == "on" ? 1 : 0,
            PlayerOptionKind.Choice => option.Choices.IndexOf(value),
            _ => double.Parse(value, CultureInfo.InvariantCulture),
        };
        if (chosen < 0 || (option.Request.Kind == PlayerOptionKind.Range && (chosen < option.Request.Minimum || chosen > option.Request.Maximum)))
            throw new ArgumentOutOfRangeException(nameof(value), value, name);
        _chosen[name] = chosen;
        _revision++;
    }

    /// <summary>Gives an action these keys and buttons alone.</summary>
    internal void Bind(string action, params ActionControl[] controls)
    {
        _bound[action] = [.. controls];
        _revision++;
    }

    public PlayerOptionSet CreateSet(PlayerOptionSetRequest request)
    {
        ulong id = _next++;
        _sets.Add(id, new Set());
        return new PlayerOptionSet(new PlayerOptionSetHandle(id), () => { _sets.Remove(id); _revision++; });
    }

    public void Declare(PlayerOptionRequest request) { Of(request.Set).Options.Add(new Option(request, [])); _revision++; }
    public void DeclareChoice(PlayerOptionChoiceRequest request) => Of(request.Set).Options[^1].Choices.Add(request.Name);
    public void UsePart(PlayerOptionPartRequest request) => Parts.Add(request.Part);
    public PlayerOptionReadout ReadOption(PlayerOptionReadRequest request)
    {
        PlayerOptionRequest option = Of(request.Set).Options[(int)request.Option].Request;
        return _chosen.TryGetValue(option.Name, out double chosen) ? new(chosen, true) : new(option.Start, false);
    }
    public PlayerOptionsReadout Read() => new(_revision);
    public PlayerLookReadout ReadLook() => Look;
    public void DeclareAction(PlayerActionRequest request) { Of(request.Set).Actions.Add(request); _revision++; }

    public ReadOnlyMemory<PlayerBinding> ReadBindings(PlayerActionsReadRequest request) =>
        Of(request.Set).Actions.SelectMany((action, place) => Controls(action).Select(control => new PlayerBinding((uint)place, control, Label(control)))).ToArray();

    public ReadOnlyMemory<PlayerActionEntry> ReadActions() => _sets.Values.Reverse().SelectMany(set => set.Actions).DistinctBy(action => action.Name)
        .Select(action => new PlayerActionEntry(action.Name, action.Label, action.Group, action.Sets, string.Join('\n', Controls(action).Select(Name)),
            string.Join('\n', Controls(action).Select(Label)), action.FixedBecause, action.Switching, _bound.ContainsKey(action.Name))).ToArray();

    public ReadOnlyMemory<PlayerOptionEntry> ReadEntries() => throw new NotSupportedException();
    public void Change(PlayerOptionChangeRequest request) => throw new NotSupportedException();
    public void Forget(PlayerOptionForgetRequest request) => throw new NotSupportedException();
    public void Bind(PlayerBindRequest request) => throw new NotSupportedException();
    public void Unbind(PlayerUnbindRequest request) => throw new NotSupportedException();
    public void SwitchAction(PlayerActionSwitchRequest request) => throw new NotSupportedException();
    public void ForgetAction(PlayerActionForgetRequest request) => throw new NotSupportedException();

    private Set Of(PlayerOptionSet set) => _sets[set.Handle.Value];

    private IEnumerable<ActionControl> Controls(PlayerActionRequest action) => _bound.TryGetValue(action.Name, out List<ActionControl>? bound) ? bound
        : new[] { action.First, action.Second, (ActionControl)action.Button }.Where(control => control != default);

    private static string Name(ActionControl control) => control.Keyboard != KeyboardControl.None ? Kebab(control.Keyboard.ToString())
        : control.PointerButton != PointerButton.None ? $"mouse-{Kebab(control.PointerButton.ToString())}"
        : control.Wheel != WheelDirection.None ? $"wheel-{Kebab(control.Wheel.ToString())}" : Kebab(control.ControllerButton.ToString());

    private static string Label(ActionControl control) => Name(control) is var name && name.StartsWith("key-", StringComparison.Ordinal) ? name[4..].ToUpperInvariant() : name;

    private static string Kebab(string name) => Boundary().Replace(name, "$1-$2").ToLowerInvariant();

    [GeneratedRegex("([a-z])([A-Z0-9])")]
    private static partial Regex Boundary();

    internal class OnlyOptions : DispatchProxy
    {
        internal PlayerOptionsFake Options { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) =>
            method?.Name == "get_PlayerOptions" ? Options : throw new NotSupportedException(method?.Name);
    }
}
