using System.Reflection;
using Rusty.Engine;
using WorldRpg.Kit;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.Presentation;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallCinematicPresentationTests
{
    [Fact]
    public void A_key_or_button_press_skips_a_cinematic_and_a_release_or_an_axis_does_not()
    {
        Assert.True(DaggerfallCinematicPresentation.SkipPressed([TestSessions.Input(InputEventKind.Key, InputEdge.Pressed)]));
        Assert.True(DaggerfallCinematicPresentation.SkipPressed([TestSessions.Input(InputEventKind.ControllerButton, InputEdge.Pressed)]));
        Assert.True(DaggerfallCinematicPresentation.SkipPressed([TestSessions.AttackDown]));
        Assert.False(DaggerfallCinematicPresentation.SkipPressed([TestSessions.Input(InputEventKind.Key, InputEdge.Released)]));
        Assert.False(DaggerfallCinematicPresentation.SkipPressed([TestSessions.Input(InputEventKind.ControllerAxis, InputEdge.Pressed)]));
        Assert.False(DaggerfallCinematicPresentation.SkipPressed([]));
    }

    [Fact]
    public void Normal_reference_is_released_after_play_and_completion_releases_playback()
    {
        Harness state = new();
        using DaggerfallCinematicPresentation presentation = state.Presentation;
        presentation.Play("ANIM0011.VID");
        Assert.Equal("anim0011.webm", Assert.Single(state.Paths));
        Assert.Equal(1, state.ReferencesReleased);
        // The data container stays open for the product's life; only the reference a play retained is released.
        Assert.Equal(0, state.BundlesReleased);
        Assert.Equal("ANIM0011.VID", presentation.ActiveSource);
        state.Facts.Add(new(VideoRealizationFactKind.Completed, 1, new(1), VideoFailureCode.None));
        presentation.Poll();
        Assert.Null(presentation.ActiveSource);
        Assert.Equal(VideoRealizationFactKind.Completed, presentation.LastResult!.Kind);
        Assert.Equal(VideoRealizationFactKind.Completed, presentation.TakeResult()!.Kind);
        Assert.Null(presentation.TakeResult());
        Assert.Equal(1, state.Stops);
    }

    [Fact]
    public void Replacement_ignores_old_completion_and_skip_and_disposal_clean_up_current_playback()
    {
        Harness state = new();
        DaggerfallCinematicPresentation presentation = state.Presentation;
        presentation.Play("ANIM0011.VID");
        presentation.Play("ANIM0011.VID");
        state.Facts.Add(new(VideoRealizationFactKind.Completed, 1, new(1), VideoFailureCode.None));
        presentation.Poll();
        Assert.NotNull(presentation.ActiveSource);
        presentation.Skip();
        Assert.Equal(1, state.Skips);
        Assert.Null(presentation.ActiveSource);
        Assert.Equal(VideoRealizationFactKind.Skipped, presentation.LastResult!.Kind);
        presentation.Play("ANIM0011.VID");
        presentation.Dispose();
        Assert.Equal(2, state.Stops);
    }

    [Fact]
    public void An_unconverted_cinematic_counts_as_skipped_and_native_failure_still_releases_the_content_lease()
    {
        Harness state = new();
        // An import without FFmpeg leaves the cinematic unconverted; playing it opens nothing and ends as skipped.
        state.Presentation.Play("AZURA.FLC");
        Assert.Empty(state.Paths);
        Assert.Null(state.Presentation.ActiveSource);
        Assert.Equal(new DaggerfallCinematicResult("AZURA.FLC", VideoRealizationFactKind.Skipped, null), state.Presentation.TakeResult());
        state.FailPlay = true;
        Assert.Throws<InvalidOperationException>(() => state.Presentation.Play("ANIM0011.VID"));
        Assert.Equal(1, state.ReferencesReleased);
        // The data container stays open for the product's life; only the reference a play retained is released.
        Assert.Equal(0, state.BundlesReleased);
        Assert.Null(state.Presentation.ActiveSource);
    }

    [Fact]
    public void Opening_plays_the_donor_order_and_each_terminal_result_advances_once()
    {
        Harness state = new();
        DaggerfallOpeningCinematics opening = new(state.Presentation, videosEnabled: true);

        Assert.Equal(EntryScreenStartupResult.Waiting, opening.Start());
        Assert.Equal(["anim0000.webm"], state.Paths);

        state.Facts.Add(new(VideoRealizationFactKind.Completed, 1, new(1), VideoFailureCode.None));
        state.Presentation.Poll();
        opening.Poll();
        Assert.Equal(["anim0000.webm", "anim0011.webm"], state.Paths);

        // Skip is a terminal completion of the second cinematic, not a second opening route.
        opening.Skip();
        opening.Poll();
        Assert.Equal(["anim0000.webm", "anim0011.webm", "dag2.webm"], state.Paths);

        state.Facts.Add(new(VideoRealizationFactKind.Completed, 2, new(3), VideoFailureCode.None));
        state.Presentation.Poll();
        opening.Poll();
        Assert.True(opening.TakeReady());
        Assert.False(opening.TakeReady());
        Assert.False(opening.IsActive);
        Assert.Equal(EntryScreenStartupResult.ReadyForPlay, opening.Start());

        // A replayed terminal fact cannot reactivate the sequence or start gameplay twice.
        opening.Poll();
        Assert.False(opening.TakeReady());
        Assert.Equal(3, state.Paths.Count);
    }

    [Fact]
    public void Opening_requires_admitted_media_unless_videos_are_explicitly_disabled()
    {
        DaggerfallOpeningCinematics missing = new(null, videosEnabled: true);
        Assert.Equal(EntryScreenStartupResult.Failed, missing.Start());
        Assert.Contains("unavailable", missing.Failure!.Failure, StringComparison.OrdinalIgnoreCase);

        DaggerfallOpeningCinematics disabled = new(null, videosEnabled: false);
        Assert.Equal(EntryScreenStartupResult.ReadyForPlay, disabled.Start());
        Assert.True(disabled.TakeReady());
        Assert.False(disabled.TakeReady());
    }

    internal sealed class Harness
    {
        internal readonly List<string> Paths = [];
        internal readonly List<VideoRealizationFact> Facts = [];
        internal int ReferencesReleased, BundlesReleased, Stops, Skips;
        internal bool FailPlay;
        private ulong nextHandle;
        internal DaggerfallCinematicPresentation Presentation { get; }
        internal IVideoService Video { get; }
        internal ProductContent Content { get; }
        internal DaggerfallCinematicSet Catalog { get; }

        internal Harness(bool infections = false)
        {
            IVideoService video = Proxy.Create<IVideoService>((method, args) => method switch
            {
                nameof(IVideoService.PlayFromContent) => FailPlay ? throw new InvalidOperationException("Rejected video") : new VideoPlaybackHandle(++nextHandle),
                nameof(IVideoService.ReadRealization) => new VideoRealizationResult(Facts.ToArray(), 0),
                nameof(IVideoService.Stop) => Stop(),
                nameof(IVideoService.Skip) => Skip(),
                _ => throw new NotSupportedException(method),
            });
            IContentService content = Proxy.Create<IContentService>((method, args) => method switch
            {
                nameof(IContentService.OpenContainer) => OpenContainer((ContentContainerOpenRequest)args![0]!),
                nameof(IContentService.ReadBundleIdentity) => TestSessions.Digest(System.Text.Encoding.UTF8.GetBytes("anim0000.webm\nanim0011.webm\ndag2.webm")),
                nameof(IContentService.ReadBundleFiles) => (ReadOnlyMemory<ContentReferenceInfo>)Enumerable.Range(0, 16)
                    .Select(index => new ContentReferenceInfo($"{DaggerfallCinematicPresentation.Root}/anim{index:0000}.webm", true, default, 1))
                    .Append(new($"{DaggerfallCinematicPresentation.Root}/dag2.webm", true, default, 1)).ToArray(),
                nameof(IContentService.OpenBundleReference) => OpenReference((ContentBundleReferenceRequest)args![0]!),
                _ => throw new NotSupportedException(method),
            });
            IEngineContext engine = Proxy.Create<IEngineContext>((method, _) => method == "get_Video" ? video : throw new NotSupportedException(method));
            DaggerfallCinematicDefinition Published(string source) => new(source, DaggerfallCinematicKind.Vid, 1, "source-digest", DaggerfallCinematicBinding.Bound, "new-game opening", null, "")
            { Artifact = new($"worldrpg/media/cinematics/{Path.GetFileNameWithoutExtension(source).ToLowerInvariant()}.webm", "video/webm", 1, "artifact-digest", 320, 200, 35, 5.562, true) };
            DaggerfallCinematicDefinition published = Published("ANIM0011.VID");
            Dictionary<string, DaggerfallCinematicDefinition> definitions = new()
            {
                ["ANIM0000.VID"] = Published("ANIM0000.VID"),
                [published.FileName] = published,
                ["DAG2.VID"] = Published("DAG2.VID"),
                ["AZURA.FLC"] = new("AZURA.FLC", DaggerfallCinematicKind.Flc, 1, "source-digest", DaggerfallCinematicBinding.Bound, "Daedric summons", 16, "T0C00Y00"),
            };
            if (infections)
                foreach (string source in new[] { "ANIM0002.VID", "ANIM0004.VID", "ANIM0012.VID" }) definitions.Add(source, Published(source));
            DaggerfallCinematicSet catalog = new(definitions);
            Video = video;
            // The published UI art sits beside the cinematics, as in the product, so a session composed over this
            // content also draws its art.
            Content = new ProductContent(TestSessions.PublishedUiArt(TestData.RepositoryRoot)
                .Select(file => new ProductContentFile(System.Text.Encoding.UTF8.GetBytes(file.Path), file.Bytes)).ToArray(), content);
            Catalog = catalog;
            Presentation = new(engine, TestSessions.Data(Content), Catalog);
        }

        /// <summary>The content installs the data container alone, as a player's does, so the classic-art one is refused.</summary>
        private ContentBundle OpenContainer(ContentContainerOpenRequest request)
        {
            if (request.Path != DaggerfallData.DataContainerName)
                throw new EngineCallException("content", "open_container", 1, new[] { new EngineDiagnostic("PRODUCT_SOURCE_IO", $"No container '{request.Path}'.", "test") });
            return new(new ContentBundleHandle(1), () => BundlesReleased++);
        }
        private ContentReference OpenReference(ContentBundleReferenceRequest request)
        {
            // Recorded below the cinematics root, as the presentation names them.
            Paths.Add(request.Path[(DaggerfallCinematicPresentation.Root.Length + 1)..]);
            return new(new ContentReferenceHandle(1), () => ReferencesReleased++);
        }
        private object? Stop() { Stops++; return null; }
        private object? Skip() { Skips++; return null; }
    }

    public class Proxy : DispatchProxy
    {
        private Func<string, object?[]?, object?> call = null!;
        internal static T Create<T>(Func<string, object?[]?, object?> callback) where T : class
        {
            T result = Create<T, Proxy>();
            ((Proxy)(object)result).call = callback;
            return result;
        }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => call(targetMethod!.Name, args);
    }
}
