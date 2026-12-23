using System.Buffers;
using System.Collections.Concurrent;
using Rusty.Engine;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

/// <summary>
/// Content files the suite reads under the repository's <c>content/</c> path: a tracked file from the checkout,
/// and a file the import derived from the real data container, or, for the classic media it leaves out, the classic-art
/// container beside it, read through the shared Engine test host.
/// </summary>
/// <remarks>
/// The product sees the same union: its tracked content beside the opened container, at the same
/// content-root-relative paths. A fixture keeps naming <c>content/&lt;path&gt;</c> and never which of the two
/// holds it. JSON is kept once read, since many fixtures read the same large payloads. The content is gigabytes of
/// art, so a binary file is only shared while something uses it (<see cref="Body"/>), and content that admits whole
/// trees names each file and reads it when it is used (<see cref="Admitted"/>).
/// </remarks>
internal static class TestContentFiles
{
    private static readonly ConcurrentDictionary<string, byte[]> Bytes = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, FileBody> Bodies = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string[]> Listings = new(StringComparer.Ordinal);

    private static string ContentRoot { get; } = Path.Combine(TestData.RepositoryRoot, "content");

    /// <summary>A file's bytes; callers must not modify the shared array.</summary>
    internal static byte[] Read(string path) => Bytes.GetOrAdd(Path.GetFullPath(path), ReadFresh);

    /// <summary>A file's bytes for content that opens it: JSON kept as <see cref="Read"/> keeps it, anything else shared
    /// by everything that uses it at once and then let go. Callers must not modify the shared array.</summary>
    internal static byte[] Body(string path) => BodyOf(path).Bytes();

    /// <summary>A file admitted to product content under its content-root-relative path, its body read when used.</summary>
    internal static ProductContentFile Admitted(string path) =>
        new(System.Text.Encoding.UTF8.GetBytes(ContentRelative(Path.GetFullPath(path))
            ?? throw new ArgumentException($"'{path}' is not under the content root.", nameof(path))), BodyOf(path).Memory);

    private static FileBody BodyOf(string path) => Bodies.GetOrAdd(Path.GetFullPath(path), static path => new(path, Length(path)));

    /// <summary>A file's bytes read afresh into an array the caller may change, as <see cref="File.ReadAllBytes(string)"/> reads them.</summary>
    internal static byte[] ReadCopy(string path) => ReadFresh(Path.GetFullPath(path));

    /// <summary>A file's text read afresh, as <see cref="File.ReadAllText(string)"/> reads it.</summary>
    internal static string ReadText(string path) => File.Exists(path) ? File.ReadAllText(path) : System.Text.Encoding.UTF8.GetString(ReadFresh(Path.GetFullPath(path)));

    /// <summary>Whether a tracked or derived file exists at this path.</summary>
    internal static bool Exists(string path) => File.Exists(path) || DerivedPath(Path.GetFullPath(path)) is not null;

    /// <summary>Every file under a directory, recursively: the tracked ones in the order the file system lists them, then the derived ones in path order.</summary>
    internal static string[] AllFiles(string directory) =>
        Listings.GetOrAdd(Path.GetFullPath(directory), value =>
        {
            string[] tracked = Directory.Exists(value) ? Directory.GetFiles(value, "*", SearchOption.AllDirectories) : [];
            if (ContentRelative(value) is not { } relative || !TestDataContainers.Exists(TestDataContainers.Data)) return tracked;
            string prefix = relative.Length == 0 ? string.Empty : relative + "/";
            HashSet<string> seen = new(tracked, StringComparer.Ordinal);
            return [.. tracked, .. Derived.SelectMany(container => TestDataContainers.Entries(container).Keys)
                .Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(path => Path.Combine(ContentRoot, path.Replace('/', Path.DirectorySeparatorChar)))
                .Where(seen.Add)];
        });

    /// <summary>The containers derived files are read from: the data container, then the classic-art container where a real import packed one.</summary>
    private static IEnumerable<string> Derived => new[] { TestDataContainers.Data, TestDataContainers.ClassicArt }.Where(TestDataContainers.Exists);

    /// <summary>The content-root-relative path of a derived file a container carries, or null.</summary>
    internal static string? DerivedPath(string path) => Holder(path)?.Relative;

    private static (string Container, string Relative)? Holder(string path) =>
        ContentRelative(path) is { Length: > 0 } relative && Derived.FirstOrDefault(container => TestDataContainers.Contains(container, relative)) is { } held
            ? (held, relative) : null;

    private static int Length(string path) => checked((int)(File.Exists(path) ? new FileInfo(path).Length
        : Holder(path) is { } held ? (long)TestDataContainers.Entries(held.Container)[held.Relative].ByteLength
        : throw new FileNotFoundException($"'{path}' is neither tracked nor in the data or classic-art container.", path)));

    /// <summary>One file's bytes as memory that holds the file only while they are used.</summary>
    private sealed class FileBody(string path, int length) : MemoryManager<byte>
    {
        private readonly bool _kept = path.EndsWith(".json", StringComparison.Ordinal);
        private readonly WeakReference<byte[]?> _shared = new(null);

        public override Memory<byte> Memory => CreateMemory(length);

        internal byte[] Bytes()
        {
            if (_kept) return Read(path);
            lock (_shared)
            {
                if (_shared.TryGetTarget(out byte[]? bytes)) return bytes;
                _shared.SetTarget(bytes = ReadFresh(path));
                return bytes;
            }
        }

        public override Span<byte> GetSpan() => Bytes();

        public override MemoryHandle Pin(int elementIndex = 0) => Bytes().AsMemory(elementIndex).Pin();

        /// <summary>Nothing to do: each handle <see cref="Pin"/> returns releases its own array.</summary>
        public override void Unpin() { }

        protected override void Dispose(bool disposing) { }
    }

    private static byte[] ReadFresh(string path) =>
        File.Exists(path) ? File.ReadAllBytes(path)
        : Holder(path) is { } held ? TestDataContainers.Read(held.Container, held.Relative)
        : throw new FileNotFoundException($"'{path}' is neither tracked nor in the data or classic-art container.", path);

    private static string? ContentRelative(string path)
    {
        string relative = Path.GetRelativePath(ContentRoot, path);
        if (relative == ".") return string.Empty;
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? null : relative.Replace(Path.DirectorySeparatorChar, '/');
    }
}
