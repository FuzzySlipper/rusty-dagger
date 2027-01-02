using System.Reflection;
using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall.Modules.Combat;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

internal class RandomMaximum : DispatchProxy
{
    private ulong _nextSeed;
    internal static IRandomService Create() => DispatchProxy.Create<IRandomService, RandomMaximum>();
    protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
    {
        nameof(IRandomService.DrawKeyed) => new KeyedRngReceipt(((KeyedRngRequest)arguments![0]!).Maximum),
        nameof(IRandomService.NewSeed) => new RngValue(System.Threading.Interlocked.Increment(ref _nextSeed)),
        _ => throw new NotSupportedException(method?.Name),
    };
}

internal class RandomMinimum : DispatchProxy
{
    private ulong _nextSeed;
    internal IRandomService Service { get; private set; } = null!;

    internal static IRandomService Create()
    {
        IRandomService service = DispatchProxy.Create<IRandomService, RandomMinimum>();
        ((RandomMinimum)(object)service).Service = service;
        return service;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? arguments)
    {
        if (method?.Name == nameof(IRandomService.DrawKeyed))
            return new KeyedRngReceipt(((KeyedRngRequest)arguments![0]!).Minimum);
        if (method?.Name == nameof(IRandomService.NewSeed))
            return new RngValue(System.Threading.Interlocked.Increment(ref _nextSeed));
        if (method?.Name == nameof(IRandomService.DrawLcg15))
        {
            Lcg15Request request = (Lcg15Request)arguments![0]!;
            uint state = unchecked(request.State * 1103515245u + 12345u);
            return new Lcg15Receipt(state, ((state >> 16) & 0x7fffu) % request.UpperExclusive);
        }
        throw new NotSupportedException(method?.Name);
    }
}

/// <summary>Keep deterministic minimum gameplay rolls while allowing source Place retries to explore the catalog.</summary>
internal class QuestPlaceRandomMinimum : RandomMinimum
{
    private readonly IRandomService _places = SummonRandom.Create();
    internal new static IRandomService Create() => DispatchProxy.Create<IRandomService, QuestPlaceRandomMinimum>();
    protected override object? Invoke(MethodInfo? method, object?[]? arguments) =>
        method?.Name == nameof(IRandomService.DrawKeyed) && arguments![0] is KeyedRngRequest request
            && request.ToString().Contains("daggerfall.quest.place", StringComparison.Ordinal)
            ? _places.DrawKeyed(request) : base.Invoke(method, arguments);
}

/// <summary>
/// The session default: minimum rolls, whose lowest percentile would deflect every full-channel blow, so the
/// deflection draw alone answers its maximum and a blow lands unless a fact asks otherwise.
/// </summary>
internal class SessionRandom : QuestPlaceRandomMinimum
{
    internal new static IRandomService Create() => DispatchProxy.Create<IRandomService, SessionRandom>();
    protected override object? Invoke(MethodInfo? method, object?[]? arguments) =>
        method?.Name == nameof(IRandomService.DrawKeyed) && arguments![0] is KeyedRngRequest request
            && request.Key.EndsWith($":salt:{DaggerfallContactMitigation.DeflectionSalt}", StringComparison.Ordinal)
            ? new KeyedRngReceipt(request.Maximum) : base.Invoke(method, arguments);
}

/// <summary>
/// Every keyed draw a fixed hash of its whole request, the game's seed in it: rolls spread over their range, alike in every
/// run of one seed and different in another's.
/// </summary>
internal class SeededRandom : RandomMinimum
{
    internal new static IRandomService Create() => DispatchProxy.Create<IRandomService, SeededRandom>();
    protected override object? Invoke(MethodInfo? method, object?[]? arguments)
    {
        if (method?.Name != nameof(IRandomService.DrawKeyed) || arguments![0] is not KeyedRngRequest request) return base.Invoke(method, arguments);
        ulong hash = 14695981039346656037UL;
        foreach (char value in request.ToString()) hash = unchecked((hash ^ value) * 1099511628211UL);
        // Without this the lowest bits only count the odd characters, and a two-way roll would alternate from step to step.
        hash = unchecked((hash ^ (hash >> 30)) * 0xBF58476D1CE4E5B9UL);
        hash = unchecked((hash ^ (hash >> 27)) * 0x94D049BB133111EBUL);
        hash ^= hash >> 31;
        return new KeyedRngReceipt(request.Minimum + (long)(hash % (ulong)((long)request.Maximum - request.Minimum + 1)));
    }
}

internal class KeyedRandomFake : DispatchProxy
{
    internal IRandomService Service { get; private set; } = null!;
    internal List<KeyedRngRequest> Requests { get; } = [];
    private long value;

    internal static KeyedRandomFake Create(long returnedValue)
    {
        IRandomService service = DispatchProxy.Create<IRandomService, KeyedRandomFake>();
        KeyedRandomFake fake = (KeyedRandomFake)(object)service;
        fake.Service = service;
        fake.value = returnedValue;
        return fake;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? arguments)
    {
        if (method?.Name != nameof(IRandomService.DrawKeyed)) throw new NotSupportedException(method?.Name);
        KeyedRngRequest request = (KeyedRngRequest)arguments![0]!;
        Requests.Add(request);
        return new KeyedRngReceipt(Math.Clamp(value, request.Minimum, request.Maximum));
    }
}

/// <summary>
/// Gives any test random the Engine's scoped streams. The Engine owns real streams; a test needs only
/// a stable sequence per seed and scope, so streams here are a managed SplitMix64 and every other
/// draw goes to the wrapped fake unchanged.
/// </summary>
internal class ScopedStreamRandom : DispatchProxy
{
    private IRandomService _inner = null!;
    private readonly Dictionary<ulong, ulong> _states = [];
    private ulong _nextHandle;
    private ulong _nextSeed;

    internal static IRandomService Wrap(IRandomService inner)
    {
        if ((object)inner is ScopedStreamRandom) return inner;
        IRandomService service = DispatchProxy.Create<IRandomService, ScopedStreamRandom>();
        ((ScopedStreamRandom)(object)service)._inner = inner;
        return service;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? arguments)
    {
        switch (method?.Name)
        {
            case nameof(IRandomService.CreateScoped):
            {
                ScopedRngCreateRequest request = (ScopedRngCreateRequest)arguments![0]!;
                ulong handle = ++_nextHandle;
                ulong scope = 14695981039346656037UL;
                foreach (char value in request.Scope) scope = unchecked((scope ^ value) * 1099511628211UL);
                _states[handle] = request.Seed ^ scope;
                return new Rng(new RngHandle(handle), () => _states.Remove(handle));
            }
            case nameof(IRandomService.NextU64):
                return new RngValue(Next(((Rng)arguments![0]!).Handle.Value));
            case nameof(IRandomService.NextBoundedU32):
            {
                ScopedRngBoundedRequest request = (ScopedRngBoundedRequest)arguments![0]!;
                return new RngValue(Next(request.Stream.Handle.Value) % request.Upper);
            }
            case nameof(IRandomService.NextBool):
                return new RngValue(Next(((Rng)arguments![0]!).Handle.Value) & 1UL);
            case nameof(IRandomService.NewSeed):
                try { return _inner.NewSeed(); }
                catch (NotSupportedException) { return new RngValue(System.Threading.Interlocked.Increment(ref _nextSeed)); }
            default:
                try { return method!.Invoke(_inner, arguments); }
                catch (TargetInvocationException failure) when (failure.InnerException is not null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure.InnerException);
                    throw;
                }
        }
    }

    private ulong Next(ulong handle)
    {
        ulong state = unchecked(_states[handle] + 0x9E3779B97F4A7C15UL);
        _states[handle] = state;
        ulong value = state;
        value = unchecked((value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL);
        value = unchecked((value ^ (value >> 27)) * 0x94D049BB133111EBUL);
        return value ^ (value >> 31);
    }
}
