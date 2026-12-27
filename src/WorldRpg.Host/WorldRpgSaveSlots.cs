using System.Text.Json;
using System.Text.Json.Serialization;
using Rusty.Engine;
using Rusty.Engine.Persistence;
using WorldRpg.Kit;

namespace WorldRpg.Host;

/// <summary>One save slot's metadata: what the slot list shows without opening the save.</summary>
/// <param name="Key">The slot key.</param>
/// <param name="Label">The player-visible label.</param>
/// <param name="SavedAtUtc">When the slot was written.</param>
/// <param name="Ruleset">The ruleset the save belongs to.</param>
/// <param name="Revision">The slot's monotonic revision.</param>
/// <param name="Description">What the ruleset said about the game when it was saved.</param>
public sealed record WorldRpgSaveSlotEntry(string Key, string Label, DateTime SavedAtUtc, string Ruleset, ulong Revision, SaveDescription? Description = null);

/// <summary>Why a slot load did not produce a session.</summary>
/// <param name="Kind">missing, incompatible, corrupt or selection.</param>
/// <param name="Message">What the slot shows instead.</param>
public sealed record WorldRpgSlotLoadDiagnostic(string Kind, string Message);

/// <summary>How a begun save ended.</summary>
/// <param name="Saved">The slot as it was written, or null when it could not be.</param>
/// <param name="Failure">Why it could not be written, for the log.</param>
public sealed record WorldRpgSlotWriteResult(WorldRpgSaveSlotEntry? Saved, string? Failure);

/// <summary>
/// The Host's one save layout: a catalog value holding every slot's metadata, and each slot's payload
/// under its own key (<c>slots/&lt;key&gt;/&lt;revision&gt;</c>) in the same Engine scope. Listing
/// reads only the catalog; a load reads one payload. A save writes the new revision's payload before
/// the catalog names it, and a delete removes the catalog entry before its payload, so a fault at any
/// write leaves the complete old or new slot set and at most an unreachable payload. Loading admits
/// before any session is touched, so a rejected load keeps the current session.
/// </summary>
/// <remarks>
/// A write to the disk takes the update tens of milliseconds, so a save made in play is begun
/// (<see cref="Begin"/>) and followed (<see cref="Advance"/>): the Engine writes the payload off the
/// update, and once it reports that written, the catalog the same way. One save is written at a time.
/// The payloads they replace are removed where nobody plays (<see cref="Tidy"/>), since that is a write too.
/// </remarks>
public sealed class WorldRpgSaveSlots : IDisposable
{
    /// <summary>The reserved key holding the complete current save-slot catalog.</summary>
    public const string IndexKey = "slots/index";

    private const string PayloadKeyPrefix = "slots/";

    private readonly ProductStateStore<List<WorldRpgPersistedSaveSlot>> _catalog;
    private readonly ProductStateStore<byte[]> _payloads;
    // The same scope once more for the writes the Engine queues, whose tickets it counts by store.
    private readonly IPersistenceService _persistence;
    private readonly PersistenceStore _queue;
    private SlotWrite? _write;
    // The payloads the catalog no longer names, still to be removed.
    private readonly List<(string Key, ulong Revision)> _replaced = [];
    private bool _disposed;

    /// <summary>Creates slot workflows over a save scope.</summary>
    public WorldRpgSaveSlots(IEngineContext engine, string scope)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        _catalog = new ProductStateStore<List<WorldRpgPersistedSaveSlot>>(
            engine.Persistence,
            scope + "/slots",
            new JsonProductStateCodec<List<WorldRpgPersistedSaveSlot>>(WorldRpgSaveJsonContext.Default.ListWorldRpgPersistedSaveSlot));
        _payloads = new ProductStateStore<byte[]>(
            engine.Persistence,
            scope + "/slots",
            new JsonProductStateCodec<byte[]>(WorldRpgSaveJsonContext.Default.ByteArray));
        _persistence = engine.Persistence;
        _queue = _persistence.OpenStore(new PersistenceOpenRequest(scope + "/slots"));
    }

    /// <summary>Whether a begun save is still being written.</summary>
    public bool IsWriting => _write is not null;

    /// <summary>The storage key one revision of a slot's payload lives under.</summary>
    public static string PayloadKey(string key, ulong revision) => $"{PayloadKeyPrefix}{key}/{revision}";

    /// <summary>Every indexed slot, newest first.</summary>
    public IReadOnlyList<WorldRpgSaveSlotEntry> List()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ReadCatalog().Entries
            .Select(entry => entry.ToEntry())
            .OrderByDescending(entry => entry.SavedAtUtc)
            .ToList();
    }

    /// <summary>
    /// Saves into a named slot in the call, for a caller nobody is playing under. The public guard applies to that
    /// slot's monotonic revision while the catalog's Engine revision protects unrelated slots from a lost concurrent update.
    /// </summary>
    public WorldRpgSaveSlotEntry SaveSlot(string key, string label, RulesetSavePayload value, PersistenceRevisionGuard guard = PersistenceRevisionGuard.Any, ulong expectedRevision = 0,
        SaveDescription? description = null)
    {
        Begin(key, label, value, guard, expectedRevision, description);
        WorldRpgSaveSlotEntry saved = Finish()!;
        Tidy();
        return saved;
    }

    /// <summary>Begins a save into a named slot, which <see cref="Advance"/> writes off the update and <see cref="Finish"/> in the call.</summary>
    public void Begin(string key, string label, RulesetSavePayload value, PersistenceRevisionGuard guard = PersistenceRevisionGuard.Any, ulong expectedRevision = 0,
        SaveDescription? description = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (string.Equals(key, IndexKey, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Slot key '{key}' is reserved for the slot index.", nameof(key));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(value);
        if (_write is not null) throw new InvalidOperationException($"Save slot '{_write.Saved.Key}' is still being written.");

        WorldRpgPersistedSaveSlot? existing = ReadCatalog().Entries.SingleOrDefault(entry => string.Equals(entry.Key, key, StringComparison.Ordinal));
        EnsureSlotGuard(key, existing, guard, expectedRevision);
        ulong revision = existing is null ? 1 : checked(existing.Revision + 1);
        // A slot deleted and made again counts from one, so this payload may take the place of one still to be removed.
        _replaced.Remove((key, revision));
        _write = new(new(key, label, DateTime.UtcNow, value.Ruleset.Value, revision, description), value.Bytes.ToArray(), existing?.Revision);
    }

    /// <summary>
    /// Follows a begun save: queues its payload with the Engine, then the catalog once the payload is written. Null while
    /// there is nothing to say; a save that could not be written leaves every slot as it was.
    /// </summary>
    public WorldRpgSlotWriteResult? Advance()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_write is not { } write) return null;
        try
        {
            while (IsWritten(write.Ticket))
            {
                if (write.Step == SlotWriteStep.Catalog) return new(Written(write), null);
                write.Step++;
                if (write.Step == SlotWriteStep.Payload)
                {
                    write.Ticket = Queue(PayloadKey(write.Saved.Key, write.Saved.Revision),
                        JsonSerializer.SerializeToUtf8Bytes(write.Payload, WorldRpgSaveJsonContext.Default.ByteArray), PersistenceRevisionGuard.Any, 0);
                    continue;
                }
                CatalogSnapshot snapshot = CatalogWith(write.Saved);
                write.Ticket = Queue(IndexKey, JsonSerializer.SerializeToUtf8Bytes(snapshot.Entries, WorldRpgSaveJsonContext.Default.ListWorldRpgPersistedSaveSlot),
                    snapshot.Present ? PersistenceRevisionGuard.Exact : PersistenceRevisionGuard.Absent, snapshot.Revision);
            }
            return null;
        }
        catch (Exception error) when (error is InvalidOperationException or PersistenceStorageException or EngineCallException)
        {
            _write = null;
            return new(null, error.Message);
        }
    }

    /// <summary>Whether the Engine is done with this queued write; nothing queued yet counts as done, and a failed one throws.</summary>
    private bool IsWritten(ulong ticket)
    {
        if (ticket == 0) return true;
        PersistenceSaveReadout written = _persistence.ReadSaves(_queue);
        if (written.Finished < ticket) return false;
        return written.LastFailed != ticket ? true : throw new InvalidOperationException(_persistence.ReadSaveFailureText(_queue));
    }

    /// <summary>
    /// Ends a begun save in the call, whatever of it the Engine still has queued: the Engine writes that first. Null when
    /// none was begun.
    /// </summary>
    public WorldRpgSaveSlotEntry? Finish()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_write is not { } write) return null;
        try
        {
            WritePayload(write.Saved.Key, write.Saved.Revision, write.Payload);
            WriteCatalog(CatalogWith(write.Saved));
            return Written(write);
        }
        finally { _write = null; }
    }

    /// <summary>
    /// Removes the payloads the catalog no longer names. The slot set is already complete without them, so a removal that
    /// does not happen leaves only an unreachable value, never a wrong slot.
    /// </summary>
    public void Tidy()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach ((string key, ulong revision) in _replaced) DeletePayload(key, revision);
        _replaced.Clear();
    }

    private WorldRpgSaveSlotEntry Written(SlotWrite write)
    {
        _write = null;
        if (write.Replaced is { } replaced) _replaced.Add((write.Saved.Key, replaced));
        return write.Saved.ToEntry();
    }

    private CatalogSnapshot CatalogWith(WorldRpgPersistedSaveSlot saved)
    {
        CatalogSnapshot snapshot = ReadCatalog();
        snapshot.Entries.RemoveAll(entry => string.Equals(entry.Key, saved.Key, StringComparison.Ordinal));
        snapshot.Entries.Add(saved);
        return snapshot;
    }

    /// <summary>Queues one write and returns its ticket, or zero where the host wrote it at once.</summary>
    private ulong Queue(string key, byte[] bytes, PersistenceRevisionGuard guard, ulong expectedRevision)
    {
        PersistenceSaveReceipt receipt = _persistence.Save(new PersistenceSaveRequest(_queue, key, guard, expectedRevision, bytes, Deferred: true));
        return receipt.Outcome is PersistenceSaveOutcome.Queued or PersistenceSaveOutcome.Saved
            ? receipt.Ticket
            : throw new InvalidOperationException($"Persistence returned {receipt.Outcome} for '{key}' at revision {receipt.Revision}.");
    }

    /// <summary>
    /// Loads a slot's payload without touching any session: missing, corrupt and ruleset-mismatch
    /// outcomes arrive named, and the current session is never mutated by a rejected load.
    /// </summary>
    public (RulesetSavePayload? Payload, WorldRpgSlotLoadDiagnostic? Diagnostic) LoadSlot(string key, string ruleset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleset);

        CatalogSnapshot snapshot;
        try
        {
            snapshot = ReadCatalog();
        }
        catch (WorldRpgSaveFormatException error)
        {
            return (null, new("corrupt", error.Message));
        }

        WorldRpgPersistedSaveSlot? entry = snapshot.Entries.SingleOrDefault(entry => string.Equals(entry.Key, key, StringComparison.Ordinal));
        if (entry is null)
        {
            return (null, new("missing", $"No save is indexed under '{key}'."));
        }

        if (!string.Equals(entry.Ruleset, ruleset, StringComparison.Ordinal))
        {
            return (null, new("incompatible", $"Slot '{key}' belongs to ruleset '{entry.Ruleset}', not '{ruleset}'."));
        }

        try
        {
            return (new RulesetSavePayload(new RulesetId(entry.Ruleset), ReadPayload(key, entry.Revision)), null);
        }
        catch (WorldRpgSaveFormatException error)
        {
            return (null, new("corrupt", error.Message));
        }
    }

    /// <summary>
    /// Deletes a slot: the catalog entry first, then its payload. If storage reports an I/O failure,
    /// callers reload the catalog to observe the documented old-or-new complete result.
    /// </summary>
    public bool DeleteSlot(string key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        CatalogSnapshot snapshot = ReadCatalog();
        WorldRpgPersistedSaveSlot? existing = snapshot.Entries.SingleOrDefault(entry => string.Equals(entry.Key, key, StringComparison.Ordinal));
        if (existing is null) return false;

        snapshot.Entries.Remove(existing);
        WriteCatalog(snapshot);
        DeletePayload(key, existing.Revision);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _catalog.Dispose();
        _payloads.Dispose();
        _queue.Dispose();
    }

    private enum SlotWriteStep { Begun, Payload, Catalog }

    /// <summary>The save being written: what the catalog will say of it, its bytes, the revision it replaces, and how far it is.</summary>
    private sealed class SlotWrite(WorldRpgPersistedSaveSlot saved, byte[] payload, ulong? replaced)
    {
        internal WorldRpgPersistedSaveSlot Saved { get; } = saved;
        internal byte[] Payload { get; } = payload;
        internal ulong? Replaced { get; } = replaced;
        internal SlotWriteStep Step { get; set; }
        internal ulong Ticket { get; set; }
    }

    private void WritePayload(string key, ulong revision, byte[] payload)
    {
        PersistenceSaveReceipt receipt;
        try
        {
            receipt = _payloads.Save(PayloadKey(key, revision), payload, PersistenceRevisionGuard.Any);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException(
                $"The payload write for save slot '{key}' did not report a result and the catalog was not changed. Reload the catalog to see the complete slot set.",
                error);
        }

        if (receipt.Outcome != PersistenceSaveOutcome.Saved)
        {
            throw new InvalidOperationException(
                $"Save slot '{key}' payload persistence returned {receipt.Outcome} at revision {receipt.Revision}; the catalog was not changed.");
        }
    }

    private void DeletePayload(string key, ulong revision) =>
        _ = _payloads.Delete(PayloadKey(key, revision), PersistenceRevisionGuard.Any, 0);

    private byte[] ReadPayload(string key, ulong revision)
    {
        ProductStateLoad<byte[]> loaded;
        try
        {
            loaded = _payloads.Load(PayloadKey(key, revision));
        }
        catch (System.Text.Json.JsonException error)
        {
            throw new WorldRpgSaveFormatException($"Save slot '{key}' payload cannot be decoded.", error);
        }
        catch (InvalidOperationException error) when (error is not WorldRpgSaveFormatException)
        {
            throw new WorldRpgSaveFormatException($"Save slot '{key}' payload is null.", error);
        }
        catch (PersistenceStorageException error)
        {
            throw new WorldRpgSaveFormatException($"Save slot '{key}' payload cannot be read ({error.Failure}).", error);
        }

        if (!loaded.Present || loaded.State is null || loaded.State.Length == 0)
        {
            throw new WorldRpgSaveFormatException($"Save slot '{key}' has no current-state payload.");
        }

        return loaded.State;
    }

    private CatalogSnapshot ReadCatalog()
    {
        ProductStateLoad<List<WorldRpgPersistedSaveSlot>> loaded;
        try
        {
            loaded = _catalog.Load(IndexKey);
        }
        catch (System.Text.Json.JsonException error)
        {
            throw MalformedCatalog("its stored JSON cannot be decoded", error);
        }
        catch (InvalidOperationException error) when (error is not WorldRpgSaveFormatException)
        {
            throw MalformedCatalog("its stored value is null", error);
        }
        catch (PersistenceStorageException error)
        {
            throw MalformedCatalog($"its stored file cannot be read ({error.Failure})", error);
        }

        if (!loaded.Present) return new([], false, 0);
        if (loaded.State is null) throw MalformedCatalog("it contains null instead of a slot list");
        ValidateCatalog(loaded.State);
        return new(loaded.State, true, loaded.Revision);
    }

    private void WriteCatalog(CatalogSnapshot snapshot)
    {
        PersistenceSaveReceipt receipt;
        try
        {
            receipt = _catalog.Save(
                IndexKey,
                snapshot.Entries,
                snapshot.Present ? PersistenceRevisionGuard.Exact : PersistenceRevisionGuard.Absent,
                snapshot.Revision);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException(
                "The save-slot catalog write did not report a result. Reload the catalog to determine whether the previous or updated complete slot set is durable.",
                error);
        }

        if (receipt.Outcome != PersistenceSaveOutcome.Saved)
        {
            throw new InvalidOperationException(
                $"Save-slot catalog persistence returned {receipt.Outcome} at revision {receipt.Revision}; reload the catalog before retrying.");
        }
    }

    private static void EnsureSlotGuard(string key, WorldRpgPersistedSaveSlot? existing, PersistenceRevisionGuard guard, ulong expectedRevision)
    {
        bool conflict = guard switch
        {
            PersistenceRevisionGuard.Any => false,
            PersistenceRevisionGuard.Absent => existing is not null,
            PersistenceRevisionGuard.Exact => existing is null || existing.Revision != expectedRevision,
            _ => throw new ArgumentOutOfRangeException(nameof(guard), guard, "Unknown persistence revision guard."),
        };
        if (conflict)
        {
            ulong actual = existing?.Revision ?? 0;
            throw new InvalidOperationException($"Save slot '{key}' was not written because persistence returned RevisionConflict at revision {actual}.");
        }
    }

    private static void ValidateCatalog(List<WorldRpgPersistedSaveSlot> entries)
    {
        HashSet<string> keys = new(StringComparer.Ordinal);
        for (int entryIndex = 0; entryIndex < entries.Count; entryIndex++)
        {
            WorldRpgPersistedSaveSlot? entry = entries[entryIndex];
            string location = $"entry {entryIndex + 1}";
            if (entry is null) throw MalformedCatalog($"{location} is null");
            if (string.IsNullOrWhiteSpace(entry.Key)) throw MalformedCatalog($"{location} has no key");
            if (string.Equals(entry.Key, IndexKey, StringComparison.Ordinal)) throw MalformedCatalog($"{location} uses the reserved index key");
            if (!keys.Add(entry.Key)) throw MalformedCatalog($"{location} duplicates key '{entry.Key}'");
            if (string.IsNullOrWhiteSpace(entry.Label)) throw MalformedCatalog($"{location} has no label");
            if (entry.SavedAtUtc == default) throw MalformedCatalog($"{location} has no save timestamp");
            if (string.IsNullOrWhiteSpace(entry.Ruleset)) throw MalformedCatalog($"{location} has no ruleset");
            if (entry.Revision == 0) throw MalformedCatalog($"{location} has no save revision");
        }
    }

    private static WorldRpgSaveFormatException MalformedCatalog(string detail, Exception? inner = null) =>
        inner is null
            ? new WorldRpgSaveFormatException($"The saved slot catalog is malformed: {detail}.")
            : new WorldRpgSaveFormatException($"The saved slot catalog is malformed: {detail}.", inner);

    private sealed record CatalogSnapshot(List<WorldRpgPersistedSaveSlot> Entries, bool Present, ulong Revision);
}

/// <summary>
/// Durable catalog metadata for one named Host-owned save slot; its payload is stored separately.
/// </summary>
internal sealed record WorldRpgPersistedSaveSlot(string Key, string Label, DateTime SavedAtUtc, string Ruleset, ulong Revision,
    SaveDescription? Description = null)
{
    internal WorldRpgSaveSlotEntry ToEntry() => new(Key, Label, SavedAtUtc, Ruleset, Revision, Description);
}

/// <summary>Corrupt current-state product save data rejected before a session is created.</summary>
public sealed class WorldRpgSaveFormatException : InvalidOperationException
{
    public WorldRpgSaveFormatException(string message) : base(message) { }
    public WorldRpgSaveFormatException(string message, Exception innerException) : base(message, innerException) { }
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(byte[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(List<WorldRpgPersistedSaveSlot>))]
internal partial class WorldRpgSaveJsonContext : JsonSerializerContext;
