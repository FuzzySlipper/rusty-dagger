using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace WorldRpg.Architecture.Tests;

public sealed class ArchitectureLawTests
{
    private static readonly string RepositoryRoot = TestData.RepositoryRoot;

    [Fact]
    public void Project_references_follow_the_worldrpg_dependency_graph()
    {
        AssertProjectReferences("Daggerfall.Import", []);
        // Rusty Worlds comes as a package; the project is for a build against a local checkout of it, and never without one.
        AssertProjectReferences("WorldRpg.Kit", ["RustyWorlds"]);
        AssertProjectReferences("WorldRpg.Rulesets.Daggerfall", ["RustyWorlds.Presentation", "WorldRpg.Kit", "WorldRpg.Politics"]);
        foreach (string project in new[] { "WorldRpg.Kit", "WorldRpg.Rulesets.Daggerfall" })
            Assert.Equal("'$(WorldsSource)' != ''", XDocument.Load(ProjectFile(project)).Descendants("ProjectReference")
                .Single(reference => ((string?)reference.Attribute("Include"))!.Contains("RustyWorlds", StringComparison.Ordinal)).Attribute("Condition")?.Value);
        AssertProjectReferences("WorldRpg.Host", ["WorldRpg.Kit", "WorldRpg.Rulesets.Daggerfall"]);

        foreach (string project in ActiveRuntimeProjects()) AssertPackageReference(project, "Rusty.Engine");

        // The political board game stands alone: it runs and is tested without the Engine, the Kit or the ruleset,
        // and its CLI reaches nothing else. The ruleset drives it.
        AssertProjectReferences("WorldRpg.Politics", []);
        Assert.Empty(XDocument.Load(ProjectFile("WorldRpg.Politics")).Descendants("PackageReference"));
        AssertProjectReferences("WorldRpg.Politics.Cli", ["WorldRpg.Politics"]);
        Assert.Empty(XDocument.Load(ProjectFile("WorldRpg.Politics.Cli")).Descendants("PackageReference"));
        // Each politics project has its own Directory.Build.props, which imports nothing, so MSBuild never reaches the
        // repository's props and their Engine pair requirement: the board restores and builds where the Engine is absent.
        foreach (string folder in new[] { "src/WorldRpg.Politics", "src/WorldRpg.Politics.Cli", "tests/WorldRpg.Politics.Tests" })
        {
            string props = Path.Combine(RepositoryRoot, folder, "Directory.Build.props");
            Assert.True(File.Exists(props), $"{folder} has no Directory.Build.props of its own and inherits the Engine pair requirement");
            Assert.Empty(XDocument.Load(props).Descendants("Import"));
        }
    }

    [Fact]
    public void The_kit_uses_nothing_of_rusty_worlds_presentation()
    {
        // The package brings both of its libraries to whoever refers to it, so the compiler wouldn't say.
        foreach (string file in Directory.GetFiles(Path.Combine(RepositoryRoot, "src", "WorldRpg.Kit"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")))
            Assert.DoesNotContain("RustyWorlds.Presentation", File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void Offline_importer_is_not_a_runtime_dependency()
    {
        // The importer library carries no packages, so it never reaches the Engine.
        Assert.Empty(XDocument.Load(ProjectFile("Daggerfall.Import")).Descendants("PackageReference"));

        // A release ships the import tool beside the product (RustyEngineProductTool) without linking it; any
        // other item that names the importer would compile or load it into the product.
        foreach (string project in ActiveRuntimeProjects())
        {
            string[] uses = [.. XDocument.Load(ProjectFile(project)).Descendants()
                .Where(item => item.Name.LocalName != "RustyEngineProductTool"
                    && ((string?)item.Attribute("Include") ?? "").Contains("Daggerfall.Import", StringComparison.Ordinal))
                .Select(item => $"{item.Name.LocalName} {item.Attribute("Include")!.Value}")];
            Assert.True(uses.Length == 0, $"{project} uses the offline importer: {string.Join(", ", uses)}");
        }
    }

    [Fact]
    public void Verification_script_runs_every_test_project()
    {
        // A suite the gate never runs rots unseen: nothing reports whether it still holds.
        string script = File.ReadAllText(Path.Combine(RepositoryRoot, "scripts", "verify.sh"));
        string[] tested = Regex.Matches(script, @"^\s*dotnet test\s+(\S+\.csproj)", RegexOptions.Multiline | RegexOptions.CultureInvariant)
            .Select(match => match.Groups[1].Value.Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] projects = Directory.GetFiles(Path.Combine(RepositoryRoot, "tests"), "*.csproj", SearchOption.AllDirectories)
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Select(file => Path.GetRelativePath(RepositoryRoot, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(projects, tested);
    }

    [Fact]
    public void Every_file_under_content_is_tracked_but_the_art_kept_in_the_NAS_store()
    {
        // The product's content/ tree holds only tracked, authored files; everything derived from the player's
        // Daggerfall files lives in the data containers under local/data/. A file there that Git does not track (an
        // untracked one) is derived content that would be staged with the product, or authored content that is not
        // committed. The one exception is the art pack's binaries, which ship but live in the den NAS store
        // (AGENTS.md, scripts/data-sync.sh): the files .gitignore names there, which Git must not track either.
        if (!Directory.Exists(Path.Combine(RepositoryRoot, ".git")) && !File.Exists(Path.Combine(RepositoryRoot, ".git"))) return;
        const string ArtPack = "content/worldrpg/packs/daggerfall.art-replacements";
        string[] untracked = GitFiles("ls-files", "--others", "--", "content");
        HashSet<string> art = [.. GitFiles("ls-files", "--others", "--ignored", "--exclude-standard", "--", ArtPack)];
        string[] stray = [.. untracked.Where(path => !art.Contains(path))];
        Assert.True(stray.Length == 0, $"content/ holds files Git does not track:{Environment.NewLine}{string.Join(Environment.NewLine, stray.Take(20))}");
        string[] trackedArt = GitFiles("ls-files", "--cached", "--ignored", "--exclude-standard", "--", ArtPack);
        Assert.True(trackedArt.Length == 0, $"Git tracks art the NAS store keeps:{Environment.NewLine}{string.Join(Environment.NewLine, trackedArt.Take(20))}");
    }

    private static string[] GitFiles(params string[] arguments)
    {
        using System.Diagnostics.Process git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", ["-C", RepositoryRoot, .. arguments])
            { RedirectStandardOutput = true, UseShellExecute = false })!;
        string output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void No_tracked_file_sits_where_converted_game_files_were_removed_from_history()
    {
        // Files converted from the player's Daggerfall data, and captures that reproduce them, were once committed
        // at these places and have been removed from every commit. content/ tracks only content/worldrpg, whose
        // layout the next test fixes; the generated pack is written into the data container, never into the tree.
        if (!Directory.Exists(Path.Combine(RepositoryRoot, ".git")) && !File.Exists(Path.Combine(RepositoryRoot, ".git"))) return;
        using System.Diagnostics.Process git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git",
            ["-C", RepositoryRoot, "ls-files", "--", "content", "authoring-content", "engine-render-check", "render-check", "docs/evidence"])
            { RedirectStandardOutput = true, UseShellExecute = false })!;
        string[] tracked = git.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
        string[] returned = [.. tracked.Where(path => !path.StartsWith("content/worldrpg/", StringComparison.Ordinal)
            || path.StartsWith("content/worldrpg/packs/daggerfall.imported/", StringComparison.Ordinal))];
        Assert.True(returned.Length == 0, $"Git tracks files where converted game files were removed:{Environment.NewLine}{string.Join(Environment.NewLine, returned.Take(20))}");
    }

    [Fact]
    public void A_content_pack_or_tuning_profile_is_one_folder()
    {
        // Each pack's descriptor, payload and media sit in packs/<id>/ and each tuning profile in tuning/<id>/, so a
        // pack is one unit; bundles are single files. A file anywhere else (a promote run from before the layout) is
        // content no pack owns.
        string root = Path.Combine(RepositoryRoot, "content", "worldrpg");
        string[] stray = [.. Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(path => !(path.StartsWith("bundles/", StringComparison.Ordinal) && path.Count(c => c == '/') == 1 && path.EndsWith(".bundle.json", StringComparison.Ordinal))
                && !((path.StartsWith("packs/", StringComparison.Ordinal) || path.StartsWith("tuning/", StringComparison.Ordinal)) && path.Count(c => c == '/') >= 2))
            .Order(StringComparer.Ordinal)];
        Assert.True(stray.Length == 0, $"content/worldrpg/ holds files outside a bundle, pack or tuning folder:{Environment.NewLine}{string.Join(Environment.NewLine, stray.Take(20))}");
        foreach (string folder in Directory.GetDirectories(Path.Combine(root, "packs")))
        {
            string descriptor = Path.Combine(folder, "pack.json");
            Assert.True(File.Exists(descriptor), $"{Path.GetRelativePath(RepositoryRoot, folder)} has no pack.json");
            using System.Text.Json.JsonDocument pack = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(descriptor));
            Assert.Equal(Path.GetFileName(folder), pack.RootElement.GetProperty("id").GetString());
            Assert.Equal($"worldrpg/packs/{Path.GetFileName(folder)}/payload.json", pack.RootElement.GetProperty("payload").GetString());
        }
        foreach (string folder in Directory.GetDirectories(Path.Combine(root, "tuning")))
        {
            using System.Text.Json.JsonDocument tuning = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "tuning.json")));
            Assert.Equal(Path.GetFileName(folder), tuning.RootElement.GetProperty("id").GetString());
            Assert.Equal($"worldrpg/tuning/{Path.GetFileName(folder)}/payload.json", tuning.RootElement.GetProperty("payload").GetString());
        }
    }

    [Fact]
    public void Host_concrete_ruleset_references_stay_at_builtin_composition_seams()
    {
        string host = SourceDirectory("WorldRpg.Host");
        string[] concreteReferences = SourceFiles(host)
            .Where(path => File.ReadAllText(path).Contains("WorldRpg.Rulesets.Daggerfall", StringComparison.Ordinal))
            .Select(path => Path.GetFileName(path)!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        // The boundary is that concrete Daggerfall references live only in the Host's ruleset composition
        // seam, which the seam's own file name declares. Renaming that file is not a violation; naming a
        // concrete ruleset anywhere else is.
        Assert.NotEmpty(concreteReferences);
        Assert.All(concreteReferences, name => Assert.EndsWith("Rulesets.cs", name, StringComparison.Ordinal));
    }

    /// <summary>
    /// The Daggerfall ruleset reaches the content the import tool derives without naming where it is kept: a
    /// reader goes through <c>DaggerfallData</c>, the one owner of the data container, and a renderer or audio
    /// owner hands the Engine a reference it resolved by path and digest. The path-based Engine opens see only
    /// the product's own content, so a call to one would not find what the container carries.
    /// </summary>
    [Fact]
    public void Daggerfall_ruleset_opens_derived_content_by_reference_and_through_one_owner()
    {
        (string Label, string Pattern)[] pathOpens =
        [
            ("path-based static mesh", @"\b(Create|Replace)StaticMeshFromContent\s*\("),
            ("path-based render resource", @"\bRenderResourceRequest\b"),
            ("path-based audio clip", @"\bAudioClipRequest\b"),
            ("path-based video", @"\bPlayVideoRequest\b"),
        ];
        (string Label, string Pattern, string Owner)[] ownedOpens =
        [
            ("bundle opened outside DaggerfallData", @"\.OpenBundle\s*\(", "DaggerfallData.cs"),
            ("content opened by bare path", @"\bContentOpenRequest\b", "DaggerfallData.cs"),
        ];

        foreach (string file in SourceFiles(SourceDirectory("WorldRpg.Rulesets.Daggerfall")))
        {
            string source = ExecutableText(File.ReadAllText(file));
            AssertNoForbiddenPatterns(file, source, pathOpens);
            AssertNoForbiddenPatterns(file, source, ownedOpens
                .Where(open => !string.Equals(Path.GetFileName(file), open.Owner, StringComparison.Ordinal))
                .Select(open => (open.Label, open.Pattern)));
        }
    }

    [Fact]
    public void Active_runtime_projects_reject_implicit_runtime_authorities()
    {
        (string Label, string Pattern)[] projectAndSourceForbidden =
        [
            ("reflection discovery", @"\b(System\.Reflection|Assembly\.(Load|GetAssemblies)|Type\.GetType|\.GetTypes\s*\()"),
            ("service locator", @"\b(IServiceProvider|ServiceProvider|GetRequiredService\s*\(|GetService\s*\()"),
            ("generic command dispatch", @"\b(ICommandBus|CommandBus|CommandDispatcher|DispatchCommand\s*\(|GenericCommand)"),
            ("runtime C# compilation", @"\b(CSharpCompilation|CodeDom|Microsoft\.CodeAnalysis|Roslyn)"),
            ("parallel update loop", @"\b(new\s+Thread\s*\(|PeriodicTimer\s*\(|System\.Threading\.Timer|System\.Timers\.Timer|while\s*\(\s*true\s*\))"),
        ];
        // Pure computation may run on the thread pool from inputs nothing changes, its results taken back on the update
        // (the Engine's call-affinity contract). Only the owners named here do, each for one stated computation.
        (string Label, string Pattern) threadPool = ("thread pool work", @"\bTask\.Run\s*\(");
        string[] threadPoolOwners =
        [
            // Exterior cells' ground, built ahead of the window from terrain and location definitions.
            Path.Combine("Exterior", "DaggerfallExteriorCellGrounds.cs"),
        ];
        (string Label, string Pattern)[] safeCodeBoundaryEscapes =
        [
            ("unsafe code", @"\bunsafe\b"),
            ("handwritten native interop", @"\b(DllImport|LibraryImport|GCHandle|Native[A-Z]\w*)"),
        ];

        foreach (string project in ActiveRuntimeProjects())
        {
            foreach (string file in SourceFiles(SourceDirectory(project)))
            {
                string source = ExecutableText(File.ReadAllText(file));
                AssertNoForbiddenPatterns(file, source, projectAndSourceForbidden);
                AssertNoForbiddenPatterns(file, source, safeCodeBoundaryEscapes);
                if (!threadPoolOwners.Any(owner => file.EndsWith(Path.DirectorySeparatorChar + owner, StringComparison.Ordinal)))
                    AssertNoForbiddenPatterns(file, source, [threadPool]);
            }

            string projectFile = ProjectFile(project);
            AssertNoForbiddenPatterns(projectFile, File.ReadAllText(projectFile), projectAndSourceForbidden);
        }
    }

    /// <summary>
    /// A source file's executable text: comments and literals removed, so these scans flag a construct the
    /// code uses rather than one a comment or a user-facing message merely mentions. Text inside an
    /// interpolation hole is kept, because that text still runs.
    /// </summary>
    internal static string ExecutableText(string source)
    {
        System.Text.StringBuilder text = new(source.Length);
        for (int index = 0; index < source.Length; index++)
        {
            char value = source[index];
            if (value == '/' && index + 1 < source.Length && source[index + 1] == '/')
            {
                while (index < source.Length && source[index] != '\n') index++;
                text.Append('\n');
            }
            else if (value == '/' && index + 1 < source.Length && source[index + 1] == '*')
            {
                index += 2;
                while (index + 1 < source.Length && !(source[index] == '*' && source[index + 1] == '/')) index++;
                index++;
            }
            else if (value is '"' or '\'' || (value == '$' && index + 1 < source.Length && source[index + 1] == '"'))
            {
                bool interpolated = value == '$';
                if (interpolated) index++;
                char quote = source[index];
                index++;
                while (index < source.Length && source[index] != quote)
                {
                    if (source[index] == '\\') index++;
                    else if (interpolated && source[index] == '{' && index + 1 < source.Length && source[index + 1] != '{')
                    {
                        int depth = 0;
                        while (index < source.Length)
                        {
                            if (source[index] == '{') depth++;
                            else if (source[index] == '}')
                            {
                                depth--;
                                if (depth == 0) { text.Append(' '); break; }
                            }
                            else text.Append(source[index]);
                            index++;
                        }
                    }
                    index++;
                }
            }
            else text.Append(value);
        }
        return text.ToString();
    }

    [Fact]
    public void Forbidden_construct_scans_read_code_rather_than_prose_or_messages()
    {
        const string source = "// Assembly.Load( named in prose\nvar message = \"while (true) loops\";\n/* DllImport mention */\nvar real = Assembly.Load();\nvar hole = $\"x {Assembly.Load()}\";\n";

        string text = ExecutableText(source);

        Assert.DoesNotContain("named in prose", text, StringComparison.Ordinal);
        Assert.DoesNotContain("while (true)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("DllImport mention", text, StringComparison.Ordinal);
        Assert.Equal(2, text.Split("Assembly.Load(").Length - 1);
    }

    /// <summary>Every Engine product assembly.</summary>
    private static IEnumerable<string> ActiveRuntimeProjects() =>
    ["WorldRpg.Kit", "WorldRpg.Rulesets.Daggerfall", "WorldRpg.Host"];

    private static string WithoutXmlComments(string project) => Regex.Replace(project, "<!--.*?-->", string.Empty, RegexOptions.Singleline);

    private static void AssertProjectReferences(string project, IReadOnlyList<string> expected)
    {
        XDocument document = XDocument.Load(ProjectFile(project));
        string[] actual = document.Descendants("ProjectReference")
            .Select(reference => (string?)reference.Attribute("Include"))
            .OfType<string>()
            .Where(include => !string.IsNullOrWhiteSpace(include))
            .Select(include => ProjectReferenceName(include))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected.OrderBy(name => name, StringComparer.Ordinal), actual);
    }

    private static string ProjectReferenceName(string include)
    {
        string fileName = Path.GetFileNameWithoutExtension(include);
        return fileName;
    }

    private static void AssertPackageReference(string project, string expected)
    {
        XDocument document = XDocument.Load(ProjectFile(project));
        string[] actual = document.Descendants("PackageReference")
            .Select(reference => (string?)reference.Attribute("Include"))
            .OfType<string>()
            .Where(include => !string.IsNullOrWhiteSpace(include))
            .OrderBy(include => include, StringComparer.Ordinal)
            .ToArray();

        Assert.Contains(expected, actual);
        Assert.DoesNotContain(document.Descendants("ProjectReference"), reference =>
            ((string?)reference.Attribute("Include"))?.Contains("rusty-engine", StringComparison.OrdinalIgnoreCase) == true);

        Assert.Equal(
            "[$(RustyEnginePackageVersion)]",
            document.Descendants("PackageReference")
                .Single(reference => (string?)reference.Attribute("Include") == expected)
                .Attribute("Version")?.Value);
    }

    private static string ProjectFile(string project) => Path.Combine(RepositoryRoot, "src", project, $"{project}.csproj");

    private static string SourceDirectory(string project) => Path.Combine(RepositoryRoot, "src", project);

    private static void AssertNoForbiddenPatterns(string file, string source, IEnumerable<(string Label, string Pattern)> patterns)
    {
        foreach ((string label, string pattern) in patterns)
        {
            Assert.False(
                Regex.IsMatch(source, pattern, RegexOptions.CultureInvariant),
                $"{file}: contains forbidden {label} pattern.");
        }
    }

    private static IEnumerable<string> SourceFiles(string path) => Directory.GetFiles(path, "*.cs", SearchOption.AllDirectories)
        .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"));
}
