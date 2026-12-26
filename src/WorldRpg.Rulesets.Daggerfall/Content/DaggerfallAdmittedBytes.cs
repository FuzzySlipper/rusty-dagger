using Rusty.Engine;

namespace WorldRpg.Rulesets.Daggerfall.Content;

/// <summary>Reads a whole admitted file through the Engine's content service.</summary>
internal static class DaggerfallAdmittedBytes
{
    /// <summary>The Engine serves an admitted read a mebibyte at a time, so a file larger than that is read in parts.</summary>
    private const uint PartBytes = 1024 * 1024;

    internal static byte[] Read(IContentService content, string path, ContentSha256 sha256)
    {
        using ContentReference reference = content.ResolveReference(new ContentResolveRequest(path, sha256));
        ulong length = content.ReadReferenceInfo(reference).Span[0].ByteLength;
        byte[] bytes = new byte[checked((int)length)];
        for (int at = 0; at < bytes.Length;)
        {
            ReadOnlyMemory<byte> part = content.ReadBytes(new ContentReadBytesRequest(reference, (ulong)at, PartBytes));
            if (part.IsEmpty) throw new InvalidDataException($"'{path}' ended at {at} of its {length} bytes.");
            part.CopyTo(bytes.AsMemory(at));
            at += part.Length;
        }
        return bytes;
    }
}
