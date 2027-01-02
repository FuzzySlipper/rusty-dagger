using System.Numerics;
using System.Reflection;
using Rusty.Engine;
using WorldRpg.Tests.Shared;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

internal class EngineContextFake : DispatchProxy
{
    internal IEngineContext Context { get; private set; } = null!;
    internal int UiOpenCalls { get; private set; }
    internal int ClearedSkyBackgrounds => ((CameraServiceFake)(object)camera).ClearedSkyBackgrounds;
    /// <summary>The camera the Engine would render through, or null when no camera is active.</summary>
    internal ulong? ActiveCamera => ((CameraServiceFake)(object)camera).ActiveCamera;
    /// <summary>The diagnostics the product published, in order, as 'source/code' with their message.</summary>
    internal IReadOnlyList<string> PublishedDiagnostics => ((DiagnosticsServiceFake)(object)diagnostics).Published
        .Select(entry => $"{entry.Source}/{entry.Code}: {entry.Message}")
        .ToArray();
    /// <summary>The retained audio voices started so far, in order.</summary>
    internal IReadOnlyList<AudioEmitRequest> EmittedAudio => ((AudioServiceFake)(object)audio).Emits;
    internal IReadOnlyDictionary<AudioBus, float> BusVolumes => ((AudioServiceFake)(object)audio).BusVolumes;
    internal IReadOnlyList<string> StartedAudioVoices => ((AudioServiceFake)(object)audio).StartedVoices;
    /// <summary>How many of those voices the product released.</summary>
    internal int ReleasedAudioVoices => ((AudioServiceFake)(object)audio).ReleasedVoices;
    internal IReadOnlyList<AudioSignalHandle> RetiredAudioSignals => ((AudioServiceFake)(object)audio).RetiredSignals;
    /// <summary>How many clips the product opened from content, which is how a cue really resolved.</summary>
    internal int ReleasedContentClips => ((AudioServiceFake)(object)audio).ReleasedContentClips;
    internal int OpenedContentClips => ((AudioServiceFake)(object)audio).OpenedContentClips;
    /// <summary>How many score clips the product opened and released: the clips below the music root.</summary>
    internal int OpenedMusicClips => ((AudioServiceFake)(object)audio).OpenedMusicClips;
    internal int ReleasedMusicClips => ((AudioServiceFake)(object)audio).ReleasedMusicClips;
    internal IReadOnlyList<Color> BackgroundColors => ((CameraServiceFake)(object)camera).BackgroundColors;
    /// <summary>What the camera's background is left as: the last of its panorama, colour and clear calls.</summary>
    internal string? Background => ((CameraServiceFake)(object)camera).Background;

    /// <summary>Read one named field of the last published projection, or null when none was.</summary>
    internal string? PublishedField(string key) => ((UiServiceFake)(object)ui).Field(key);

    /// <summary>The whole published projection decoded into plain values, or null before one is published.</summary>
    internal object? Published() => ((UiServiceFake)(object)ui).Decoded();

    /// <summary>Every snapshot published so far, decoded in order: one admitted update can publish more than one.</summary>
    internal IReadOnlyList<object?> PublishedHistory() => ((UiServiceFake)(object)ui).History;

    /// <summary>
    /// Whether every published projection is decoded into <see cref="PublishedHistory"/>. A run measuring the product's
    /// own step cost and memory over hundreds of updates turns it off, keeping only the last projection.
    /// </summary>
    internal bool RecordsPublishedHistory { get; set; } = true;

    /// <summary>Read one named field of a nested object of the last published projection.</summary>
    internal string? PublishedNested(string parent, string key) => ((UiServiceFake)(object)ui).Nested(parent, key);

    /// <summary>Read one named field of one element of a published array.</summary>
    internal string? PublishedArrayItem(string array, int index, string key) => ((UiServiceFake)(object)ui).ArrayItemField(array, index, key);
    /// <summary>The volumetric clouds the renderer draws, as its settings report them in effect.</summary>
    internal VolumetricCloudsQuality VolumetricClouds
    {
        get => ((RendererSettingsFake)(object)rendererSettings).VolumetricClouds;
        set => ((RendererSettingsFake)(object)rendererSettings).VolumetricClouds = value;
    }
    internal RendererSettingRefusal OceanRefusal
    {
        get => ((RendererSettingsFake)(object)rendererSettings).OceanRefusal;
        set => ((RendererSettingsFake)(object)rendererSettings).OceanRefusal = value;
    }
    internal bool OceanShown => ((OceanServiceFake)(object)ocean).Shown;
    internal int OceanCoastCalls => ((OceanServiceFake)(object)ocean).CoastCalls;
    internal int OceanOuterCoastCalls => ((OceanServiceFake)(object)ocean).OuterCoastCalls;
    /// <summary>The player's options and keys, which a test chooses through.</summary>
    internal readonly PlayerOptionsFake PlayerOptions = new();
    internal readonly GameplayTimeFake GameplayTime = new();
    private IContentService content = null!;
    private ISpatialService spatial = null!;
    private ICrowdService crowd = null!;
    private IGraphicsService appearance = null!;
    private IPerceptionService perception = null!;
    private ICameraViewService camera = null!;
    private readonly IRendererSettingsService rendererSettings = ServiceProxy<IRendererSettingsService, RendererSettingsFake>.Create();
    private IAudioService audio = null!;
    private IDiagnosticsService diagnostics = null!;
    private IVideoService video = null!;
    private IRandomService random = null!;
    private IUiService ui = null!;
    private IPersistenceService persistence = null!;
    /// <summary>The Engine's host: whether a quit can close the product's window (none, as when streamed, until a test says), and the exits asked.</summary>
    internal HostFake Host { get; } = HostFake.Create();
    internal PresentationRecorder Particles { get; } = PresentationRecorder.Create();
    internal AnimationRecorder Animation { get; } = AnimationRecorder.Create();
    internal TweenRecorder Tween { get; } = TweenRecorder.Create();
    internal IReadOnlyList<RenderResource> SkyBackgrounds => ((CameraServiceFake)(object)camera).SkyBackgrounds;
    internal IReadOnlyList<SkyBackgroundBlendRequest> SkyBlends => ((CameraServiceFake)(object)camera).SkyBlends;
    internal IReadOnlyList<FogRequest> Fogs => ((CameraServiceFake)(object)camera).Fogs;
    internal IReadOnlyList<PrecipitationRequest> Precipitation => ((CameraServiceFake)(object)camera).Precipitation;
    internal IReadOnlyList<WetnessRequest> Wetness => ((CameraServiceFake)(object)camera).Wetness;
    internal IReadOnlyList<SnowRequest> Snow => ((CameraServiceFake)(object)camera).Snow;
    internal IReadOnlyList<WindRequest> Wind => ((CameraServiceFake)(object)camera).Wind;
    /// <summary>Whether a backdrop link stands, as the last call left it.</summary>
    internal bool BackdropLinked => ((CameraServiceFake)(object)camera).BackdropLinked;
    internal IReadOnlyList<CloudsRequest> Clouds => ((CameraServiceFake)(object)camera).Clouds;
    internal IReadOnlyList<AtmosphereRequest> Atmospheres => ((CameraServiceFake)(object)camera).Atmospheres;
    internal IReadOnlyList<StarsRequest> Stars => ((CameraServiceFake)(object)camera).Stars;
    internal IReadOnlyList<MoonRequest> Moons => ((CameraServiceFake)(object)camera).Moons;
    /// <summary>The colour gradings set, in order.</summary>
    internal IReadOnlyList<ColorGradingRequest> Gradings => ((CameraServiceFake)(object)camera).Gradings;
    /// <summary>The page element each camera's views follow, as the last anchoring left them.</summary>
    internal IReadOnlyDictionary<ulong, string> CameraAnchors => ((CameraServiceFake)(object)camera).Anchors;
    /// <summary>Whether the travel map's land has been made and draws, as the last call left it.</summary>
    internal bool MapLandVisible => ((HeightfieldServiceFake)(object)heightfield).MapVisible;
    private readonly IHeightfieldService heightfield = ServiceProxy<IHeightfieldService, HeightfieldServiceFake>.Create();
    private readonly IOceanService ocean = ServiceProxy<IOceanService, OceanServiceFake>.Create();
    private readonly IVegetationService vegetation = ServiceProxy<IVegetationService, VegetationServiceFake>.Create();
    private readonly IWeatherService weather = ServiceProxy<IWeatherService, WeatherServiceFake>.Create();
    /// <summary>Whether refreshed flora's field has been made and draws, as the last call left it.</summary>
    internal bool FloraVisible => ((VegetationServiceFake)(object)vegetation).Visible;
    /// <summary>The flora layers set, in order.</summary>
    internal IReadOnlyList<VegetationLayerRequest> FloraLayers => ((VegetationServiceFake)(object)vegetation).Layers;
    /// <summary>The tiles flora's field asks to be sampled at its next reading, which a test lays out.</summary>
    internal Queue<VegetationTileRequest> FloraRequests => ((VegetationServiceFake)(object)vegetation).Requests;
    /// <summary>The flora tiles committed, in order.</summary>
    internal IReadOnlyList<VegetationTileCommit> FloraCommits => ((VegetationServiceFake)(object)vegetation).Commits;
    /// <summary>The flora rectangles sampled again, in order.</summary>
    internal IReadOnlyList<VegetationInvalidateRequest> FloraInvalidated => ((VegetationServiceFake)(object)vegetation).Invalidated;
    private IAuthoredContentService authored = ServiceProxy<IAuthoredContentService, AuthoredContentFake>.Create();
    // A content source that answers nothing: the held workbench's tunables page is built over it and never saves here.
    private readonly IContentSourceService contentSource = ServiceProxy<IContentSourceService, ServiceProxy<IContentSourceService, DispatchProxy>>.Create();
    /// <summary>Whether the far ground draws, as the last call left it.</summary>
    /// <summary>Serves the real Engine's authored content, for a fixture whose graphics are real and must read its catalogs.</summary>
    internal void UseAuthoredContent(IAuthoredContentService service) => authored = service;
    internal DynamicsRecorder Dynamics { get; } = DynamicsRecorder.Create();

    internal bool HeightfieldVisible => ((HeightfieldServiceFake)(object)heightfield).Visible;
    internal bool NearGroundVisible => ((HeightfieldServiceFake)(object)heightfield).NearVisible;
    /// <summary>Where far ground's rings centre, as it was made or last focused.</summary>
    internal HeightfieldFocus FarFocus => ((HeightfieldServiceFake)(object)heightfield).FarFocus;
    private IWorldOriginService worldOrigin = null!;
    internal IReadOnlyList<WorldOriginCommitReceipt> OriginCommits => ((WorldOriginFake)(object)worldOrigin).Commits;

    /// <summary>The scripted crowd everyone walks in, where no real Engine's is given.</summary>
    internal CrowdFake Crowd => (CrowdFake)(object)crowd;

    internal static EngineContextFake Create(IContentService content, ISpatialService spatial, IGraphicsService appearance,
        IPerceptionService? perception = null, IPersistenceService? persistence = null, IRandomService? random = null,
        IVideoService? video = null, IWorldOriginService? worldOrigin = null, IAudioService? audioService = null, ICrowdService? crowd = null)
    {
        IEngineContext context = DispatchProxy.Create<IEngineContext, EngineContextFake>();
        EngineContextFake fake = (EngineContextFake)(object)context;
        fake.Context = context;
        fake.content = content;
        fake.spatial = spatial;
        // Over a real Engine's ground its own crowd walks: the fake one knows of no walls.
        fake.crowd = crowd ?? CrowdFake.Create();
        fake.appearance = appearance;
        fake.perception = perception ?? PerceptionFake.Create().Service;
        fake.camera = ServiceProxy<ICameraViewService, CameraServiceFake>.Create();
        fake.audio = audioService ?? ServiceProxy<IAudioService, AudioServiceFake>.Create();
        fake.diagnostics = ServiceProxy<IDiagnosticsService, DiagnosticsServiceFake>.Create();
        fake.video = video ?? ServiceProxy<IVideoService, VideoServiceFake>.Create();
        // Minimum rolls keep gameplay deterministic, but a source quest Place retries random towns
        // until one has an eligible building; a constant draw would retry the same town 500 times.
        fake.random = ScopedStreamRandom.Wrap(random ?? SessionRandom.Create());
        fake.ui = UiServiceFake.Create(fake);
        fake.persistence = persistence ?? new InMemoryPersistenceService();
        fake.worldOrigin = worldOrigin ?? DispatchProxy.Create<IWorldOriginService, WorldOriginFake>();
        return fake;
    }

    internal void FailNextCameraUpdate() => ((CameraServiceFake)(object)camera).FailNextUpdate = true;

    protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
    {
        "get_PlayerOptions" => PlayerOptions,
        "get_GameplayTime" => GameplayTime,
        "get_Content" => content,
        "get_Spatial" => spatial,
        "get_Crowd" => crowd,
        "get_Graphics" => appearance,
        "get_Perception" => perception,
        "get_CameraView" => camera,
        "get_RendererSettings" => rendererSettings,
        "get_Audio" => audio,
        "get_Presentation" => Particles.Service,
        "get_Animation" => Animation.Service,
        "get_Tween" => Tween.Service,
        "get_Diagnostics" => diagnostics,
        "get_Video" => video,
        "get_Random" => random,
        "get_Ui" => ui,
        "get_Persistence" => persistence,
        "get_WorldOrigin" => worldOrigin,
        "get_Heightfield" => heightfield,
        "get_Ocean" => ocean,
        "get_Vegetation" => vegetation,
        "get_Weather" => weather,
        "get_AuthoredContent" => authored,
        "get_Dynamics" => Dynamics.Service,
        "get_ContentSource" => contentSource,
        "get_Host" => Host.Service,
        _ => throw new NotSupportedException(method?.Name),
    };

    internal class HostFake : DispatchProxy
    {
        internal IHostService Service { get; private set; } = null!;
        internal bool ExitAvailable { get; set; }
        internal int Exits { get; private set; }

        internal static HostFake Create()
        {
            IHostService service = Create<IHostService, HostFake>();
            HostFake fake = (HostFake)(object)service;
            fake.Service = service;
            return fake;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            switch (method?.Name)
            {
                case "Read": return new HostReadout(ExitAvailable);
                case "RequestExit":
                    if (!ExitAvailable) throw new InvalidOperationException("A product with no window of its own cannot exit.");
                    Exits++;
                    return null;
                default: throw new NotSupportedException(method?.Name);
            }
        }
    }

    /// <summary>A weather service fake recording SetFronts / DrawAtOnce and returning clear air on Ask.</summary>
    private class WeatherServiceFake : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            if (method?.Name == nameof(IWeatherService.Ask))
            {
                WeatherAskRequest request = (WeatherAskRequest)arguments![0]!;
                if (arguments.Length == 2 && arguments[1] is Memory<WeatherAir> buffer)
                {
                    buffer.Span[..request.Places.Length].Clear();
                    return (ReadOnlyMemory<WeatherAir>)buffer[..request.Places.Length];
                }
                return new WeatherAir[request.Places.Length];
            }
            return null;
        }
    }

    /// <summary>A heightfield that asks for no tiles: nothing here draws, and every readout is empty.</summary>
    private class HeightfieldServiceFake : DispatchProxy
    {
        private const ulong Near = 1, Far = 2, Map = 3;

        /// <summary>Whether the travel map's land, in the backdrop beside far ground, has been made and stands.</summary>
        internal bool MapVisible { get; private set; }

        /// <summary>Whether far ground, in the backdrop, stands.</summary>
        internal bool Visible { get; private set; } = true;
        /// <summary>Whether near ground has been made and stands.</summary>
        internal bool NearVisible { get; private set; }
        internal HeightfieldFocus FarFocus { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            if (method?.Name == nameof(IHeightfieldService.SetFocus) && arguments![0] is HeightfieldFocusRequest { Heightfield.Handle.Value: Far } focus) FarFocus = focus.Focus;
            if (method?.Name == nameof(IHeightfieldService.SetVisible))
            {
                HeightfieldVisibilityRequest request = (HeightfieldVisibilityRequest)arguments![0]!;
                if (request.Heightfield.Handle.Value == Near) NearVisible = request.Visible;
                else if (request.Heightfield.Handle.Value == Map) MapVisible = request.Visible;
                else Visible = request.Visible;
            }
            if (method?.Name == nameof(IHeightfieldService.Create))
            {
                HeightfieldCreateRequest request = (HeightfieldCreateRequest)arguments![0]!;
                if (request.Rings.Span[0].Reach == WorldRpg.Rulesets.Daggerfall.Presentation.DaggerfallOverlandTerrain.Rings[0].Reach)
                {
                    MapVisible = true;
                    return new Heightfield(new HeightfieldHandle(Map), () => { });
                }
                if (request.Layer == RenderLayer.Scene) NearVisible = true;
                else FarFocus = request.Focus;
                return new Heightfield(new HeightfieldHandle(request.Layer == RenderLayer.Scene ? Near : Far), () => { });
            }
            if (method?.Name == nameof(IHeightfieldService.Read)) return new HeightfieldReadout(true, 0, 0, 0, 0, 0, true, true, 0, 0, 0, 0, 0, 0, 0);
            return method!.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
        }
    }

    /// <summary>A vegetation field that asks for no tiles unless told to: it records what is made, set, shown, committed and sampled again.</summary>
    private class VegetationServiceFake : DispatchProxy
    {
        internal bool Visible { get; private set; }
        internal List<VegetationLayerRequest> Layers { get; } = [];
        internal Queue<VegetationTileRequest> Requests { get; } = [];
        internal List<VegetationTileCommit> Commits { get; } = [];
        internal List<VegetationInvalidateRequest> Invalidated { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            switch (method?.Name)
            {
                case nameof(IVegetationService.Create):
                    Visible = true;
                    return new VegetationField(new VegetationFieldHandle(1), () => Visible = false);
                case nameof(IVegetationService.SetVisible):
                    Visible = ((VegetationVisibilityRequest)arguments![0]!).Visible;
                    break;
                case nameof(IVegetationService.SetLayer):
                    Layers.Add((VegetationLayerRequest)arguments![0]!);
                    break;
                case nameof(IVegetationService.ReadRequests):
                    VegetationTileRequest[] asked = [.. Requests];
                    Requests.Clear();
                    return new ReadOnlyMemory<VegetationTileRequest>(asked);
                case nameof(IVegetationService.CommitTile):
                    Commits.Add((VegetationTileCommit)arguments![0]!);
                    return new VegetationCommitReceipt(true);
                case nameof(IVegetationService.Invalidate):
                    Invalidated.Add((VegetationInvalidateRequest)arguments![0]!);
                    break;
            }
            return method!.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
        }
    }

    private class WorldOriginFake : DispatchProxy
    {
        private WorldOriginReadout origin = new(0, 0, 0, 0, 8192f, 0, 0);
        private readonly Dictionary<ulong, WorldOriginPrepareRequest> prepared = [];
        private ulong next;
        internal List<WorldOriginCommitReceipt> Commits { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            nameof(IWorldOriginService.Read) => origin,
            nameof(IWorldOriginService.Prepare) => Prepare((WorldOriginPrepareRequest)arguments![0]!),
            nameof(IWorldOriginService.ReadPrepared) => ReadPrepared((WorldOriginPreparedReadRequest)arguments![0]!),
            nameof(IWorldOriginService.Commit) => Commit((WorldOriginCommitRequest)arguments![0]!),
            _ => throw new NotSupportedException(method?.Name),
        };

        private WorldOriginPrepared Prepare(WorldOriginPrepareRequest request)
        {
            ulong id = ++next;
            prepared.Add(id, request);
            return new(new WorldOriginPreparedHandle(id), () => prepared.Remove(id));
        }

        // Like Engine prepare: each root's local translation in the target frame comes only from its
        // global position; rotation and scale pass through. A request that opts in leaves out the rows
        // whose local position would fall outside the envelope and names them; one that does not refuses.
        private WorldOriginPreparedResult ReadPrepared(WorldOriginPreparedReadRequest request)
        {
            (WorldOriginAffectedTransform[] affected, WorldOriginExcludedEntity[] excluded) = Rebased(prepared[request.Prepared.Handle.Value]);
            WorldOriginPrepareRequest candidate = prepared[request.Prepared.Handle.Value];
            return new(affected, excluded, candidate.TargetCellX, candidate.TargetCellY, candidate.TargetCellZ, origin.LocalEnvelope);
        }

        private (WorldOriginAffectedTransform[] Affected, WorldOriginExcludedEntity[] Excluded) Rebased(WorldOriginPrepareRequest candidate)
        {
            List<WorldOriginAffectedTransform> affected = [];
            List<WorldOriginExcludedEntity> excluded = [];
            foreach (var row in candidate.Entities.ToArray())
            {
                System.Numerics.Vector3 local = new(
                    (float)(row.GlobalPosition.CellX - candidate.TargetCellX) + (float)row.GlobalPosition.OffsetX,
                    (float)(row.GlobalPosition.CellY - candidate.TargetCellY) + (float)row.GlobalPosition.OffsetY,
                    (float)(row.GlobalPosition.CellZ - candidate.TargetCellZ) + (float)row.GlobalPosition.OffsetZ);
                bool outside = MathF.Abs(local.X) > origin.LocalEnvelope || MathF.Abs(local.Y) > origin.LocalEnvelope
                    || MathF.Abs(local.Z) > origin.LocalEnvelope;
                if (outside && candidate.ExcludeOutsideEnvelope) { excluded.Add(new WorldOriginExcludedEntity(row.EntityId)); continue; }
                if (outside) throw new InvalidOperationException($"Entity {row.EntityId} would fall outside the local coordinate envelope.");
                affected.Add(new WorldOriginAffectedTransform(row.EntityId, row.LocalTransform with { Translation = local }));
            }
            return ([.. affected], [.. excluded]);
        }

        private WorldOriginCommitReceipt Commit(WorldOriginCommitRequest request)
        {
            WorldOriginPrepareRequest candidate = prepared[request.Prepared.Handle.Value];
            (WorldOriginAffectedTransform[] affected, WorldOriginExcludedEntity[] excluded) = Rebased(candidate);
            prepared.Remove(request.Prepared.Handle.Value);
            WorldOriginCommitReceipt receipt = new(origin.Revision, origin.Revision + 1,
                origin.CellX, origin.CellY, origin.CellZ, candidate.TargetCellX, candidate.TargetCellY, candidate.TargetCellZ,
                0, 0, checked((uint)affected.Length), checked((uint)excluded.Length), origin.LocalEnvelope);
            origin = origin with { CellX = candidate.TargetCellX, CellY = candidate.TargetCellY,
                CellZ = candidate.TargetCellZ, Revision = receipt.RevisionAfter };
            Commits.Add(receipt);
            return receipt;
        }
    }

    private class CameraServiceFake : DispatchProxy
    {
        internal bool FailNextUpdate { get; set; }
        internal int ClearedSkyBackgrounds { get; private set; }
        internal List<Color> BackgroundColors { get; } = [];
        internal string? Background { get; private set; }
        internal List<FogRequest> Fogs { get; } = [];
        internal List<RenderResource> SkyBackgrounds { get; } = [];
        internal List<SkyBackgroundBlendRequest> SkyBlends { get; } = [];
        internal bool BackdropLinked { get; private set; }
        internal List<CloudsRequest> Clouds { get; } = [];
        internal List<MoonRequest> Moons { get; } = [];
        internal List<StarsRequest> Stars { get; } = [];
        internal List<PrecipitationRequest> Precipitation { get; } = [];
        internal List<WetnessRequest> Wetness { get; } = [];
        internal List<SnowRequest> Snow { get; } = [];
        internal List<WindRequest> Wind { get; } = [];
        internal List<AtmosphereRequest> Atmospheres { get; } = [];
        internal ulong? ActiveCamera { get; private set; }
        private ulong nextCamera = 1;

        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            if (method?.Name == nameof(ICameraViewService.UpdateCamera) && FailNextUpdate)
            {
                FailNextUpdate = false;
                throw new InvalidOperationException("Rejected camera pose update.");
            }
            return method?.Name switch
            {
                nameof(ICameraViewService.CreateCamera) => NewCamera(),
                nameof(ICameraViewService.SetActiveCamera) => SetActive(((Camera)arguments![0]!).Handle.Value),
                nameof(ICameraViewService.ClearActiveCamera) => SetActive(null),
                nameof(ICameraViewService.ClearSkyBackground) => Left("cleared", ClearSkyBackground()),
                nameof(ICameraViewService.SetBackgroundColor) => Left("colour", SetBackgroundColor(arguments)),
                nameof(ICameraViewService.UpdateCamera) => null,
                nameof(ICameraViewService.SetToneMapping) => null,
                nameof(ICameraViewService.SetBloom) => null,
                nameof(ICameraViewService.SetAutoExposure) => null,
                nameof(ICameraViewService.SetVolumetricFog) => null,
                nameof(ICameraViewService.SetIndirectLight) => null,
                nameof(ICameraViewService.SetImageEffect) => null,
                nameof(ICameraViewService.SetPrecipitation) => Record(Precipitation, arguments),
                nameof(ICameraViewService.SetWetness) => Record(Wetness, arguments),
                nameof(ICameraViewService.SetSnow) => Record(Snow, arguments),
                nameof(ICameraViewService.SetWind) => Record(Wind, arguments),
                nameof(ICameraViewService.SetSkyBackground) => Left("panorama", SetSky((RenderResource)arguments![0]!)),
                nameof(ICameraViewService.SetSkyBackgroundBlend) => Left("panorama", SetBlend((SkyBackgroundBlendRequest)arguments![0]!)),
                nameof(ICameraViewService.SetFog) => SetFog((FogRequest)arguments![0]!),
                nameof(ICameraViewService.SetBackdrop) => LinkBackdrop(true),
                nameof(ICameraViewService.ClearBackdrop) => LinkBackdrop(false),
                nameof(ICameraViewService.SetClouds) => SetClouds((CloudsRequest)arguments![0]!),
                nameof(ICameraViewService.SetAtmosphere) => Record(Atmospheres, arguments),
                nameof(ICameraViewService.SetStars) => SetStars((StarsRequest)arguments![0]!),
                nameof(ICameraViewService.SetMoon) => SetMoon((MoonRequest)arguments![0]!),
                nameof(ICameraViewService.ReplaceCamera) => ReplaceCamera(((CameraUpdateRequest)arguments![0]!).Camera.Handle.Value),
                nameof(ICameraViewService.SetViewportAnchor) => Anchor((CameraViewportAnchorRequest)arguments![0]!),
                nameof(ICameraViewService.SetColorGrading) => Record(Gradings, arguments),
                nameof(ICameraViewService.ReadViewportAnchor) => default(CameraViewportAnchorReadout),
                nameof(ICameraViewService.ReadSurface) => default(CameraSurfaceReadout),
                _ => throw new NotSupportedException(method?.Name),
            };
        }

        private object? SetSky(RenderResource resource) {SkyBackgrounds.Add(resource); return null;}
        private object? SetBlend(SkyBackgroundBlendRequest request) {SkyBlends.Add(request); return null;}
        private object? SetFog(FogRequest request) { Fogs.Add(request); return null; }
        private object? LinkBackdrop(bool linked) { BackdropLinked = linked; return null; }
        internal List<ColorGradingRequest> Gradings { get; } = [];
        /// <summary>Each camera's views and the page element they follow, as the last anchoring left them.</summary>
        internal Dictionary<ulong, string> Anchors { get; } = [];
        private object? Anchor(CameraViewportAnchorRequest request) { Anchors[request.Camera.Handle.Value] = request.Anchor; return null; }
        private object? SetClouds(CloudsRequest request) { Clouds.Add(request); return null; }
        private object? SetStars(StarsRequest request) { Stars.Add(request); return null; }
        private object? SetMoon(MoonRequest request) { Moons.Add(request); return null; }

        // Like the Engine, destroying the active camera clears it, and replacing it keeps the replacement active.
        private Camera NewCamera()
        {
            ulong handle = nextCamera++;
            return new Camera(new CameraHandle(handle), () => { if (ActiveCamera == handle) ActiveCamera = null; });
        }

        private Camera ReplaceCamera(ulong replaced)
        {
            Camera replacement = NewCamera();
            if (ActiveCamera == replaced) ActiveCamera = replacement.Handle.Value;
            return replacement;
        }

        private object? SetActive(ulong? camera)
        {
            ActiveCamera = camera;
            return null;
        }

        private object? ClearSkyBackground()
        {
            ClearedSkyBackgrounds++;
            return null;
        }

        private object? Left(string background, object? result)
        {
            Background = background;
            return result;
        }

        private static object? Record<T>(List<T> requests, object?[]? arguments)
        {
            requests.Add((T)arguments![0]!);
            return null;
        }

        private object? SetBackgroundColor(object?[]? arguments)
        {
            BackgroundColors.Add(((SetBackgroundColorRequest)arguments![0]!).Color);
            return null;
        }
    }

    /// <summary>
    /// Answers clips, emitted signals and retained voices, recording the voices a session starts.
    /// </summary>
    /// <remarks>
    /// A looping cue is a retained voice, so a session that starts music is visible here as a
    /// created voice and as a release when the loop ends. Emitted one-shots stay answered because
    /// ordinary presentation audio uses them.
    /// </remarks>
    private class AudioServiceFake : DispatchProxy
    {
        internal List<string> StartedVoices { get; } = [];
        internal List<AudioEmitRequest> Emits { get; } = [];
        internal List<AudioSignalHandle> RetiredSignals { get; } = [];
        internal List<AudioRealizationFact> RealizationFacts { get; } = [];
        internal int ReleasedVoices { get; private set; }
        /// <summary>How many clips the product opened from content, which is how a cue really resolves.</summary>
        internal int OpenedContentClips { get; private set; }
        internal int ReleasedContentClips { get; private set; }
        internal int OpenedMusicClips { get; private set; }
        internal int ReleasedMusicClips { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            nameof(IAudioService.OpenClip) => OpenClip(),
            nameof(IAudioService.OpenClipFromContent) => OpenClipFromContent((AudioClipFromContentRequest)arguments![0]!),
            nameof(IAudioService.Emit) => Emit((AudioEmitRequest)arguments![0]!),
            nameof(IAudioService.RetireOneShot) => Retire((AudioSignalHandle)arguments![0]!),
            nameof(IAudioService.ReadRealization) => new AudioRealizationResult(RealizationFacts.ToArray(), 0),
            nameof(IAudioService.CreateVoice) => CreateVoice(),
            nameof(IAudioService.ControlVoice) => null,
            nameof(IAudioService.UpdateVoice) => null,
            nameof(IAudioService.SetBusVolume) => SetBusVolume((AudioBusVolumeRequest)arguments![0]!),
            _ => throw new NotSupportedException(method?.Name),
        };

        internal Dictionary<AudioBus, float> BusVolumes { get; } = [];
        private object? SetBusVolume(AudioBusVolumeRequest request) { BusVolumes[request.Bus] = request.Volume; return null; }

        private AudioSignalHandle Emit(AudioEmitRequest request)
        {
            Emits.Add(request);
            return new AudioSignalHandle(checked((ulong)Emits.Count));
        }

        private object? Retire(AudioSignalHandle signal) { RetiredSignals.Add(signal); return null; }

        private AudioClip OpenClip() => new(new AudioClipHandle(1), static () => { });

        private AudioClip OpenClipFromContent(AudioClipFromContentRequest request)
        {
            // A score track sits at the music container's root; every derived artifact sits below worldrpg/.
            bool music = TestContentReferences.PathOf(request.Content) is { } path && !path.Contains('/', StringComparison.Ordinal);
            OpenedContentClips++;
            if (music) OpenedMusicClips++;
            return new AudioClip(new AudioClipHandle(1), () =>
            {
                ReleasedContentClips++;
                if (music) ReleasedMusicClips++;
            });
        }

        private AudioVoice CreateVoice()
        {
            StartedVoices.Add($"voice-{StartedVoices.Count + 1}");
            return new AudioVoice(new AudioVoiceHandle(checked((ulong)StartedVoices.Count)), () => ReleasedVoices++);
        }
    }

    /// <summary>
    /// Records the diagnostics the product publishes, so a fact can read the change timeline it keeps.
    /// </summary>
    /// <summary>Renderer settings whose readout holds only the volumetric clouds in effect.</summary>
    private class RendererSettingsFake : DispatchProxy
    {
        private RendererSettingsRequest _requested;
        internal VolumetricCloudsQuality VolumetricClouds
        {
            get => _requested.VolumetricClouds;
            set => _requested = _requested with { VolumetricClouds = value };
        }
        internal RendererSettingRefusal OceanRefusal { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            nameof(IRendererSettingsService.Read) => Readout(_requested, OceanRefusal),
            nameof(IRendererSettingsService.Set) => Apply((RendererSettingsRequest)arguments![0]!),
            _ => throw new NotSupportedException(method?.Name),
        };

        private RendererSettingsReadout Apply(RendererSettingsRequest request)
        {
            _requested = request;
            return Readout(_requested, OceanRefusal);
        }

        private static RendererSettingsReadout Readout(RendererSettingsRequest settings, RendererSettingRefusal oceanRefusal) =>
            new RendererSettingsReadout(settings, settings, default, default, default, default, default, default, default, default, default, default, default, default, default, default, default, default, default, default)
                with { OceanRefusal = oceanRefusal };
    }

    private class OceanServiceFake : DispatchProxy
    {
        private ulong _nextHandle = 1;
        internal bool Shown { get; private set; }
        internal int CoastCalls { get; private set; }
        internal int OuterCoastCalls { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            nameof(IOceanService.PresetConditions) => new OceanConditions(0, new Vector2(5, 0), 40_000, 0.5f, 8f, Vector2.UnitX, 0.8f),
            nameof(IOceanService.PresetLook) => new OceanLook(new Color(0.05f, 0.15f, 0.25f, 1), new Color(0.4f, 0.1f, 0.05f, 1), new Color(0.2f, 0.5f, 0.5f, 1), new Color(0.9f, 0.95f, 1f, 1), 1f),
            nameof(IOceanService.Create) => new Ocean(new OceanHandle(_nextHandle++), () => { }),
            nameof(IOceanService.SetCoast) => RecordCoast(outer: false),
            nameof(IOceanService.SetOuterCoast) => RecordCoast(outer: true),
            nameof(IOceanService.SetConditions) => EmptyReadout(),
            nameof(IOceanService.Show) => SetShown(true),
            nameof(IOceanService.Hide) => SetShown(false),
            nameof(IOceanService.Read) => EmptyReadout(),
            nameof(IOceanService.Sample) => Sample(arguments!),
            _ => throw new NotSupportedException(method?.Name),
        };

        private static OceanReadout EmptyReadout() => new(Vector3.Zero, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        private OceanReadout RecordCoast(bool outer)
        {
            if (outer) OuterCoastCalls++; else CoastCalls++;
            return EmptyReadout();
        }

        private object? SetShown(bool shown) { Shown = shown; return null; }

        private static ReadOnlyMemory<OceanSample> Sample(object?[] arguments)
        {
            OceanSampleRequest request = (OceanSampleRequest)arguments[0]!;
            OceanSample[] result = new OceanSample[request.Points.Length];
            for (int i = 0; i < result.Length; i++)
                result[i] = new OceanSample(false, true, false, true, 1f, 0f, -10f, 10f, Vector3.UnitY, Vector3.Zero, 1f, 0f, 0d);
            return result;
        }
    }

    private class DiagnosticsServiceFake : DispatchProxy
    {
        internal List<(string Source, string Code, string Message)> Published { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            nameof(IDiagnosticsService.Publish) => Publish((DiagnosticsPublishRequest)arguments![0]!),
            nameof(IDiagnosticsService.ReadRenderer) => ReadOnlyMemory<byte>.Empty,
            _ => throw new NotSupportedException(method?.Name),
        };

        private object? Publish(DiagnosticsPublishRequest request)
        {
            Published.Add((request.Source, request.Code, request.Message));
            return null;
        }
    }

    /// <summary>Safe terminal-free video stub for non-media session fixtures.</summary>
    private class VideoServiceFake : DispatchProxy
    {
        private ulong _nextHandle;

        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            nameof(IVideoService.PlayFromContent) => new VideoPlaybackHandle(++_nextHandle),
            nameof(IVideoService.ReadRealization) => new VideoRealizationResult(ReadOnlyMemory<VideoRealizationFact>.Empty, 0),
            nameof(IVideoService.Stop) or nameof(IVideoService.Skip) => null,
            _ => throw new NotSupportedException(method?.Name),
        };
    }

    internal class UiServiceFake : DispatchProxy
    {
        private EngineContextFake owner = null!;
        internal UiProjection? LastProjection { get; private set; }
        internal static IUiService Create(EngineContextFake parent)
        {
            IUiService service = DispatchProxy.Create<IUiService, UiServiceFake>();
            ((UiServiceFake)(object)service).owner = parent;
            return service;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
        {
            nameof(IUiService.OpenStream) => Open(),
            nameof(IUiService.PublishProjection) => Publish(arguments),
            _ => throw new NotSupportedException(method?.Name),
        };
        private UiStream Open() { owner.UiOpenCalls++; return new UiStream(new UiStreamHandle(1), () => { }); }

        private object? Publish(object?[]? arguments)
        {
            LastProjection = arguments is [UiProjection projection, ..] ? projection : null;
            if (owner.RecordsPublishedHistory) History.Add(LastProjection is { } published ? Decode(published.Value, published.Value.Root) : null);
            return null;
        }

        /// <summary>Every snapshot this session published, decoded in order.</summary>
        internal List<object?> History { get; } = [];

        /// <summary>The string one named field of the published object carries, or null.</summary>
        internal string? Field(string key)
        {
            if (LastProjection is not { } projection) return null;
            foreach (uint edge in Edges(projection.Value, projection.Value.Root))
            {
                StructuredValueNode node = projection.Value.Nodes.Span[checked((int)edge)];
                if (Key(projection.Value, node) != key) continue;
                return node.Kind == StructuredValueKind.String ? Text(projection.Value, node) : null;
            }

            return null;
        }

        /// <summary>The node index of one named field of the published object, or null.</summary>
        internal uint? Object(string key)
        {
            if (LastProjection is not { } projection) return null;
            foreach (uint edge in Edges(projection.Value, projection.Value.Root))
            {
                if (Key(projection.Value, projection.Value.Nodes.Span[checked((int)edge)]) == key) return edge;
            }

            return null;
        }

        /// <summary>The string one named field of one published array element carries, or null.</summary>
        internal string? ArrayItemField(string array, int index, string key)
        {
            if (LastProjection is not { } projection || Object(array) is not { } arrayIndex) return null;
            List<uint> items = [.. Edges(projection.Value, arrayIndex)];
            if (index >= items.Count) return null;
            foreach (uint edge in Edges(projection.Value, items[index]))
            {
                StructuredValueNode node = projection.Value.Nodes.Span[checked((int)edge)];
                if (Key(projection.Value, node) == key && node.Kind == StructuredValueKind.String) return Text(projection.Value, node);
            }

            return null;
        }

        /// <summary>The string one named field of one nested object carries, or null.</summary>
        internal string? Nested(string parent, string key)
        {
            if (LastProjection is not { } projection || Object(parent) is not { } parentIndex) return null;
            foreach (uint edge in Edges(projection.Value, parentIndex))
            {
                StructuredValueNode node = projection.Value.Nodes.Span[checked((int)edge)];
                if (Key(projection.Value, node) == key && node.Kind == StructuredValueKind.String) return Text(projection.Value, node);
            }

            return null;
        }

        /// <summary>The whole published value decoded into objects, arrays, strings and numbers.</summary>
        internal object? Decoded() => LastProjection is { } projection ? Decode(projection.Value, projection.Value.Root) : null;

        /// <summary>A built value decoded the same way, for tests of one projection section.</summary>
        internal static object? Decode(UiValue value) => Decode(value, value.Root);

        private static object? Decode(UiValue projection, uint index)
        {
            StructuredValueNode node = projection.Nodes.Span[checked((int)index)];
            return node.Kind switch
            {
                StructuredValueKind.Null => null,
                StructuredValueKind.String => Text(projection, node),
                StructuredValueKind.Number => node.NumberValue,
                StructuredValueKind.Bool => node.BoolValue != 0,
                StructuredValueKind.Array => Edges(projection, index).Select(edge => Decode(projection, edge)).ToArray(),
                StructuredValueKind.Object => Edges(projection, index).ToDictionary(
                    edge => Key(projection, projection.Nodes.Span[checked((int)edge)]),
                    edge => Decode(projection, edge),
                    StringComparer.Ordinal),
                _ => (object?)node.Kind,
            };
        }

        private static IEnumerable<uint> Edges(UiValue projection, uint index)
        {
            StructuredValueNode node = projection.Nodes.Span[checked((int)index)];
            for (uint offset = 0; offset < node.ChildCount; offset++) yield return projection.Edges.Span[checked((int)(node.FirstEdge + offset))];
        }

        private static string Key(UiValue projection, StructuredValueNode node) =>
            System.Text.Encoding.UTF8.GetString(projection.Utf8.Span[checked((int)node.KeyOffset)..checked((int)(node.KeyOffset + node.KeyLen))]);

        private static string Text(UiValue projection, StructuredValueNode node) =>
            System.Text.Encoding.UTF8.GetString(projection.Utf8.Span[checked((int)node.TextOffset)..checked((int)(node.TextOffset + node.TextLen))]);
    }
}

/// <summary>Admits every catalog: nothing here reads one back.</summary>
internal class AuthoredContentFake : DispatchProxy
{
    private ulong _next = 1;

    protected override object? Invoke(MethodInfo? method, object?[]? arguments) => method?.Name switch
    {
        nameof(IAuthoredContentService.AdmitCatalogPayload) => new AuthoredCatalog(new AuthoredCatalogHandle(_next++), () => { }),
        _ => throw new NotSupportedException(method?.Name),
    };
}

internal class ServiceProxy<TService, TProxy> : DispatchProxy where TService : class where TProxy : DispatchProxy
{
    internal static TService Create()
    {
        return DispatchProxy.Create<TService, TProxy>();
    }
    protected override object? Invoke(MethodInfo? method, object?[]? arguments) => throw new NotSupportedException(method?.Name);
}
