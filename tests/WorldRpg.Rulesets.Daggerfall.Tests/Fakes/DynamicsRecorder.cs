using System.Numerics;
using System.Reflection;
using Rusty.Engine;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Records the Dynamics worlds, bodies, ragdolls and steps a presentation asks for, and which of them it releases. A cuboid
/// body reads back where it was made, still: nothing here simulates.
/// </summary>
internal class DynamicsRecorder : DispatchProxy
{
    internal IDynamicsService Service { get; private set; } = null!;
    internal int Worlds { get; private set; }
    internal int ReleasedWorlds { get; private set; }
    internal int CollisionBindings { get; private set; }
    internal List<DynamicsCreateCapsuleBodyRequest> Capsules { get; } = [];
    internal int ReleasedBodies { get; private set; }
    internal List<DynamicsBodyKinematicRequest> KinematicMoves { get; } = [];
    internal List<DynamicsRagdollRequest> Ragdolls { get; } = [];
    internal int ReleasedRagdolls { get; private set; }
    internal List<float> Blends { get; } = [];
    internal List<DynamicsStepRequest> Steps { get; } = [];
    internal List<DynamicsCreateCuboidBodyRequest> Cuboids { get; } = [];
    internal List<DynamicsStepAndReadRequest> StepReads { get; } = [];
    internal List<DynamicsResetRequest> Resets { get; } = [];

    internal static DynamicsRecorder Create()
    {
        var service = Create<IDynamicsService, DynamicsRecorder>();
        var recorder = (DynamicsRecorder)(object)service;
        recorder.Service = service;
        return recorder;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        nameof(IDynamicsService.CreateWorld) => new DynamicsWorld(new DynamicsWorldHandle((ulong)++Worlds), () => ReleasedWorlds++),
        nameof(IDynamicsService.BindWorldCollision) => Count(() => CollisionBindings++),
        nameof(IDynamicsService.CreateCapsuleBody) => Capsule((DynamicsCreateCapsuleBodyRequest)args![0]!),
        nameof(IDynamicsService.MoveBodyKinematic) => Count(() => KinematicMoves.Add((DynamicsBodyKinematicRequest)args![0]!)),
        nameof(IDynamicsService.CreateRagdoll) => Ragdoll((DynamicsRagdollRequest)args![0]!),
        nameof(IDynamicsService.ApplyRagdollImpulse) => null,
        nameof(IDynamicsService.SetRagdollDrive) => null,
        nameof(IDynamicsService.SetRagdollBlend) => Count(() => Blends.Add(((DynamicsRagdollBlendRequest)args![0]!).Blend)),
        nameof(IDynamicsService.Step) => Step((DynamicsStepRequest)args![0]!),
        nameof(IDynamicsService.CreateCuboidBody) => Cuboid((DynamicsCreateCuboidBodyRequest)args![0]!),
        nameof(IDynamicsService.StepAndRead) => StepAndRead((DynamicsStepAndReadRequest)args![0]!, args.Length > 1 ? (Memory<DynamicsBodyFact>)args[1]! : default),
        nameof(IDynamicsService.ReadWorld) => default(DynamicsWorldResult),
        nameof(IDynamicsService.Reset) => Count(() => Resets.Add((DynamicsResetRequest)args![0]!)),
        nameof(IDynamicsService.UpdateBody) => null,
        _ => throw new NotSupportedException(method?.Name),
    };

    private static object? Count(Action record)
    {
        record();
        return null;
    }

    private DynamicsBody Capsule(DynamicsCreateCapsuleBodyRequest request)
    {
        Capsules.Add(request);
        return new DynamicsBody(new DynamicsBodyHandle((ulong)Capsules.Count), () => ReleasedBodies++);
    }

    private DynamicsRagdoll Ragdoll(DynamicsRagdollRequest request)
    {
        Ragdolls.Add(request);
        return new DynamicsRagdoll(new DynamicsRagdollHandle((ulong)Ragdolls.Count), () => ReleasedRagdolls++);
    }

    private DynamicsBody Cuboid(DynamicsCreateCuboidBodyRequest request)
    {
        Cuboids.Add(request);
        // Its handle is its place in the list, past the capsules' range.
        return new DynamicsBody(new DynamicsBodyHandle(1000UL + (ulong)Cuboids.Count), () => ReleasedBodies++);
    }

    private DynamicsStepAndReadResult StepAndRead(DynamicsStepAndReadRequest request, Memory<DynamicsBodyFact> buffer)
    {
        StepReads.Add(request);
        DynamicsBodyFact[] facts = [.. request.Bodies.ToArray().Select(body =>
        {
            DynamicsCuboidBodyConfig made = Cuboids[(int)(body.Handle.Value - 1001UL)].Body;
            return new DynamicsBodyFact(new DynamicsBodyReference(body.Handle.Value),
                new DynamicsReadout(made.Transform, Vector3.Zero, Vector3.Zero, made.Properties.Sleeping, default, 0, default, default));
        })];
        if (!buffer.IsEmpty)
        {
            facts.AsSpan().CopyTo(buffer.Span);
            return new DynamicsStepAndReadResult(buffer[..facts.Length], (ulong)StepReads.Count, (uint)facts.Length, 0, default);
        }
        return new DynamicsStepAndReadResult(facts, (ulong)StepReads.Count, (uint)facts.Length, 0, default);
    }

    private DynamicsStepReceipt Step(DynamicsStepRequest request)
    {
        Steps.Add(request);
        return default;
    }
}
