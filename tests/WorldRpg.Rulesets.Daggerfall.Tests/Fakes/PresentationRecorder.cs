using System.Reflection;
using Rusty.Engine;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

internal class PresentationRecorder : DispatchProxy
{
    internal IPresentationService Service { get; private set; } = null!;
    internal List<PresentationParticleDescriptor> Created { get; } = [];
    internal List<PresentationParticleDescriptor> Updated { get; } = [];
    internal List<PresentationParticleDescriptor> Emitted { get; } = [];
    internal int Released { get; private set; }
    /// <summary>How far particles in the air were moved with the world's origin, in order.</summary>
    internal List<System.Numerics.Vector3> Shifted { get; } = [];
    // As the Engine keeps them: by the identity the product gave each, so making one again under a live identity replaces
    // it, and either owner's release ends it.
    private readonly HashSet<ulong> live = [];
    internal static PresentationRecorder Create()
    {
        var service = Create<IPresentationService, PresentationRecorder>();
        var recorder = (PresentationRecorder)(object)service;
        recorder.Service = service; return recorder;
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        nameof(IPresentationService.CreateEmitter) => NewEmitter((PresentationParticleDescriptor)args![0]!),
        nameof(IPresentationService.UpdateEmitter) => Update((PresentationEmitter)args![0]!, (PresentationParticleDescriptor)args[1]!),
        nameof(IPresentationService.EmitParticles) => Emit((PresentationParticleDescriptor)args![0]!),
        nameof(IPresentationService.ShiftParticles) => Shift((System.Numerics.Vector3)args![0]!),
        _ => throw new NotSupportedException(method?.Name),
    };
    private PresentationEmitter NewEmitter(PresentationParticleDescriptor descriptor)
    {
        Created.Add(descriptor);
        live.Add(descriptor.LogicalId);
        return new(new PresentationEmitterHandle(descriptor.LogicalId), () =>
        {
            if (!live.Remove(descriptor.LogicalId)) throw new InvalidOperationException("emitter owner is not live");
            Released++;
        });
    }
    private object? Update(PresentationEmitter emitter, PresentationParticleDescriptor descriptor)
    {
        if (!live.Contains(emitter.Handle.Value)) throw new InvalidOperationException("emitter owner is not live");
        Updated.Add(descriptor);
        return null;
    }
    private object? Shift(System.Numerics.Vector3 offset) { Shifted.Add(offset); return null; }
    private PresentationParticleEmissionReceipt Emit(PresentationParticleDescriptor descriptor) {Emitted.Add(descriptor); return default!;}
}
