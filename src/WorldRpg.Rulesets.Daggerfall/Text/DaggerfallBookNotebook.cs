using RustyWorlds.Reading;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall.Presentation;

/// <summary>A normalized book retained by its classic book identity, independent of its source item.</summary>
internal sealed record DaggerfallReadableBook(int BookId, string Title, string Author, DaggerfallBookPage[] Pages)
{
    /// <summary>The page the book's words begin on, set with an initial; null when no page has words.</summary>
    internal int? FirstWordsPage => Array.FindIndex(Pages, page => page.Text.Any(char.IsLetterOrDigit)) is var index and >= 0 ? index : null;
}
/// <summary>A book page: the heading it opens with in the classic title face (empty when none) and its text.</summary>
internal sealed record DaggerfallBookPage(string Heading, string Text);
internal sealed record DaggerfallUserNote(string Id, string Text);
/// <summary>An open book page. Initial says it is the page the book's words begin on, which the reader sets with a drop cap.</summary>
internal sealed record DaggerfallBookReaderPresentation(int BookId, string Title, string Author, int Page, int PageCount, string Heading, string Text, bool Initial);
internal sealed record DaggerfallNotebookPresentation(string Revision, DaggerfallBookReaderPresentation? Book, DaggerfallUserNote[] Notes);
internal sealed record DaggerfallNotebookSave(DaggerfallReadableBook[] Books, DaggerfallUserNote[] Notes, int? ActiveBookId, int Page, ulong NextNoteId)
{
    /// <summary>Rejects malformed retained references before session reconstruction begins.</summary>
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Books);
        ArgumentNullException.ThrowIfNull(Notes);
        HashSet<int> bookIds = [];
        foreach (DaggerfallReadableBook book in Books)
        {
            ArgumentNullException.ThrowIfNull(book);
            // Empty pages are valid normalized BOK content: a few source pages carry layout tokens
            // without words, and that is still a readable page rather than a missing book.
            if (book.BookId < 0 || !bookIds.Add(book.BookId) || string.IsNullOrWhiteSpace(book.Title)
                || book.Pages is not { Length: > 0 } || book.Pages.Any(page => page?.Heading is null || page.Text is null))
                throw new ArgumentException("A retained book is malformed.");
        }
        HashSet<string> noteIds = new(StringComparer.Ordinal);
        foreach (DaggerfallUserNote note in Notes)
        {
            ArgumentNullException.ThrowIfNull(note);
            if (string.IsNullOrWhiteSpace(note.Id) || string.IsNullOrWhiteSpace(note.Text) || !noteIds.Add(note.Id))
                throw new ArgumentException("A notebook note is malformed.");
        }
        if (ActiveBookId is int active)
        {
            DaggerfallReadableBook? book = Books.SingleOrDefault(candidate => candidate.BookId == active);
            if (book is null || Page < 0 || Page >= book.Pages.Length)
                throw new ArgumentException("The retained book page is not available.");
        }
        else if (Page != 0) throw new ArgumentException("A closed reader cannot retain a page.");
    }

    /// <summary>Verifies each retained book against the selected catalog before it can be used.</summary>
    internal void Validate(DaggerfallDefinitions definitions, DaggerfallTextResolver text)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(text);
        Validate();
        foreach (DaggerfallReadableBook saved in Books)
        {
            if (!definitions.Books.Books.TryGetValue(saved.BookId, out DaggerfallBookDefinition? definition))
                throw new ArgumentException($"Retained book {saved.BookId} is not published by the selected catalog.");
            if (definition.Disposition != DaggerfallBookDisposition.Read)
                throw new ArgumentException($"Retained book {saved.BookId} is not readable in the selected catalog.");
            if (!string.Equals(saved.Title, definition.Title, StringComparison.Ordinal)
                || !string.Equals(saved.Author, definition.Author, StringComparison.Ordinal))
                throw new ArgumentException($"Retained book {saved.BookId} metadata does not match the selected catalog.");
            if (!saved.Pages.SequenceEqual(DaggerfallBookNotebook.Pages(definition, text)))
                throw new ArgumentException($"Retained book {saved.BookId} text does not match the selected catalog.");
        }
    }
}

internal sealed record DaggerfallNotebookActionResult(bool Applied, string Message);

/// <summary>Durable player reading references and ordered personal notes backed by Rusty Worlds <see cref="Journal"/> (DEC-14); quest journals remain quest-owned.</summary>
internal sealed class DaggerfallBookNotebook
{
    private sealed class BookJournalRules(DaggerfallBookNotebook owner) : IJournalRules
    {
        public int MostLetters => 2048;
        public IReadOnlyList<string> Headings { get; } = ["Active Quests", "Finished Quests", "Relations", "Books"];

        public Text? Find(string id)
        {
            if (owner._extraTexts.TryGetValue(id, out Text? extra))
                return extra;
            if (id.StartsWith("book:", StringComparison.Ordinal)
                && int.TryParse(id.AsSpan("book:".Length), out int bookId)
                && owner._books.TryGetValue(bookId, out DaggerfallReadableBook? book))
            {
                string words = string.Join("\f", book.Pages.Select(p =>
                    string.IsNullOrEmpty(p.Heading) ? p.Text : $"{p.Heading}\n\n{p.Text}"));
                return new Text(id, book.Title, words) { By = book.Author, Under = "Books" };
            }
            return null;
        }
    }

    private readonly DaggerfallDefinitions definitions;
    private readonly DaggerfallTextResolver text;
    private readonly Dictionary<int, DaggerfallReadableBook> _books = [];
    private readonly Dictionary<string, Text> _extraTexts = new(StringComparer.Ordinal);
    private readonly List<string> _extraTextOrder = [];
    private readonly List<DaggerfallUserNote> _notes = [];
    private readonly BookJournalRules _journalRules;
    private Journal _worldsJournal;
    private JournalView _worldsJournalView;
    private int? _activeBookId;
    private int _page;
    private ulong _nextNoteId;
    private ulong _revision;

    internal DaggerfallBookNotebook(DaggerfallDefinitions definitions, DaggerfallTextResolver text)
    {
        this.definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        this.text = text ?? throw new ArgumentNullException(nameof(text));
        _journalRules = new BookJournalRules(this);
        _worldsJournal = new Journal(_journalRules);
        _worldsJournalView = new JournalView(_worldsJournal);
    }

    /// <summary>Underlying Rusty Worlds <see cref="Journal"/> synchronized with opened books and personal notes.</summary>
    internal Journal WorldsJournal => _worldsJournal;

    /// <summary>Rusty Worlds <see cref="JournalView"/> driving <see cref="RustyWorlds.Presentation.JournalPage"/>.</summary>
    internal JournalView WorldsView => _worldsJournalView;

    internal IReadOnlyList<DaggerfallUserNote> Notes => _notes;

    /// <summary>Synchronizes read-only quest and social texts into the shared Rusty Worlds <see cref="Journal"/>.</summary>
    internal void SyncEntries(IReadOnlyList<Text> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        bool shapeChanged = entries.Count != _extraTextOrder.Count;
        if (!shapeChanged)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (!string.Equals(_extraTextOrder[i], entries[i].Id, StringComparison.Ordinal))
                {
                    shapeChanged = true;
                    break;
                }
            }
        }
        _extraTexts.Clear();
        _extraTextOrder.Clear();
        foreach (Text entry in entries)
        {
            _extraTexts[entry.Id] = entry;
            _extraTextOrder.Add(entry.Id);
        }
        if (shapeChanged)
            RebuildWorldsJournal();
    }

    private void RebuildWorldsJournal()
    {
        bool wasOpen = _worldsJournalView.IsOpen;
        List<WasRead> read =
        [
            .. _extraTextOrder.Select(id => new WasRead(id, 0)),
            .. _books.Keys.Order().Select(id => new WasRead($"book:{id}", 0)),
        ];
        List<Note> notes = [];
        int last = 0;
        for (int i = 0; i < _notes.Count; i++)
        {
            int num = i + 1;
            notes.Add(new Note(num, _notes[i].Text));
            last = num;
        }
        _worldsJournal = new Journal(_journalRules, new JournalState(read, notes, last));
        _worldsJournalView = new JournalView(_worldsJournal);
        if (wasOpen) _worldsJournalView.Open();
    }

    /// <summary>Applies note mutations made through Rusty Worlds <see cref="JournalView"/> back to the durable notebook.</summary>
    internal void SyncFromWorldsJournal()
    {
        List<DaggerfallUserNote> updated = [];
        foreach (Note note in _worldsJournal.Notes)
        {
            string id = $"note:{note.Number}";
            if ((ulong)note.Number > _nextNoteId) _nextNoteId = (ulong)note.Number;
            updated.Add(new DaggerfallUserNote(id, note.Words));
        }
        if (updated.Count == _notes.Count && updated.Zip(_notes).All(pair => pair.First == pair.Second))
            return;
        _notes.Clear();
        _notes.AddRange(updated);
        _revision++;
    }

    /// <summary>A readable book's pages as the catalog's text renders them.</summary>
    internal static DaggerfallBookPage[] Pages(DaggerfallBookDefinition book, DaggerfallTextResolver text) => book.PageKeys.Select(key =>
    {
        DaggerfallBookPageRenderResult page = text.ResolveBookPage(new DaggerfallTextKey(DaggerfallTextKind.Book, key), DaggerfallTextContexts.Book(book));
        return new DaggerfallBookPage(page.Heading, page.Body.Text);
    }).ToArray();

    internal DaggerfallReadableBook Open(int bookId)
    {
        DaggerfallBookDefinition definition = definitions.Books.ResolveMessage(bookId);
        if (_books.TryGetValue(definition.BookId, out DaggerfallReadableBook? retained))
        {
            Select(retained.BookId);
            return retained;
        }
        DaggerfallBookDefinition book = definition;
        if (book.Disposition != DaggerfallBookDisposition.Read) throw new InvalidOperationException("This book's text is not supplied.");
        retained = new(book.BookId, book.Title, book.Author, Pages(book, text));
        _books.Add(book.BookId, retained);
        _worldsJournal.Reads($"book:{book.BookId}", 0);
        Select(retained.BookId);
        return retained;
    }

    internal DaggerfallNotebookPresentation Read()
    {
        DaggerfallBookReaderPresentation? book = _activeBookId is int id && _books.TryGetValue(id, out DaggerfallReadableBook? retained)
            ? new(retained.BookId, retained.Title, retained.Author, _page, retained.Pages.Length, retained.Pages[_page].Heading,
                retained.Pages[_page].Text, retained.FirstWordsPage == _page)
            : null;
        return new(_revision.ToString(System.Globalization.CultureInfo.InvariantCulture), book, [.. _notes]);
    }

    /// <summary>Turns the open book to a page, when the reader is at this revision.</summary>
    internal DaggerfallNotebookActionResult TurnPage(string? revision, int page) =>
        Change(revision, () => { SetPage(page); return "Book page turned."; });

    /// <summary>Adds a personal note at the end, when the notebook is at this revision.</summary>
    internal DaggerfallNotebookActionResult AddNote(string? revision, string text) =>
        Change(revision, () => { Add(text); return "Note added."; });

    internal DaggerfallNotebookActionResult EditNote(string? revision, string note, string text) =>
        Change(revision, () => { Edit(note, text); return "Note updated."; });

    internal DaggerfallNotebookActionResult RemoveNote(string? revision, string note) =>
        Change(revision, () => { Remove(note); return "Note removed."; });

    /// <summary>Moves a note to a final zero-based position, when the notebook is at this revision.</summary>
    internal DaggerfallNotebookActionResult MoveNote(string? revision, string note, int destination) =>
        Change(revision, () => { Move(note, destination); return "Note reordered."; });

    /// <summary>One revision-guarded change: a stale revision changes nothing, and a refusal is said in the game's words.</summary>
    private DaggerfallNotebookActionResult Change(string? revision, Func<string> change)
    {
        if (!MatchesRevision(revision)) return new(false, "Notebook changed. Choose the page or note again.");
        try
        {
            return new(true, change());
        }
        catch (ArgumentException error)
        {
            return new(false, DaggerfallRejectionText.For(error));
        }
    }

    internal void Add(string text)
    {
        string id = $"note:{checked(++_nextNoteId)}";
        Add(id, text);
    }

    /// <summary>A compiled quest action appends one ordinary durable personal note.</summary>
    internal void AddQuestNote(string id, string text) => Add(id, text);

    /// <summary>Whether the notebook already holds a note with <paramref name="id"/>.</summary>
    internal bool HasNote(string id) =>
        !string.IsNullOrWhiteSpace(id) && _notes.Any(note => string.Equals(note.Id, id, StringComparison.Ordinal));

    /// <summary>Idempotently records a personal note under <paramref name="id"/> (returning false if already recorded).</summary>
    internal bool TryAddNote(string id, string text)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(text) || HasNote(id))
            return false;
        Add(id, text);
        return true;
    }

    private void Add(string id, string text)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(text)) throw new ArgumentException("A note needs an identity and text.");
        if (_notes.Any(note => note.Id == id)) throw new ArgumentException("That note already exists.");
        _notes.Add(new(id, text));
        RebuildWorldsJournal();
        _revision++;
    }
    private void Edit(string id, string text)
    {
        int index = _notes.FindIndex(note => note.Id == id);
        if (index < 0 || string.IsNullOrWhiteSpace(text)) throw new ArgumentException("That note is not available.");
        _notes[index] = _notes[index] with { Text = text };
        RebuildWorldsJournal();
        _revision++;
    }
    private void Remove(string id)
    {
        _notes.RemoveAt(_notes.FindIndex(note => note.Id == id) is int index and >= 0 ? index : throw new ArgumentException("That note is not available."));
        RebuildWorldsJournal();
        _revision++;
    }
    private void Move(string id, int destination)
    {
        int source = _notes.FindIndex(note => note.Id == id);
        if (source < 0 || destination < 0 || destination >= _notes.Count) throw new ArgumentException("That note position is not available.");
        // The DOM sends the desired final zero-based position. The donor's pixel-line destinations
        // are adapted here to that direct semantic value rather than copying its window hit testing.
        DaggerfallUserNote note = _notes[source]; _notes.RemoveAt(source); _notes.Insert(destination, note);
        RebuildWorldsJournal();
        _revision++;
    }

    internal DaggerfallNotebookSave Capture() => new([.. _books.Values.OrderBy(book => book.BookId)], [.. _notes], _activeBookId, _page, _nextNoteId);
    internal void Restore(DaggerfallNotebookSave saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        saved.Validate(definitions, text);
        _books.Clear(); _notes.Clear(); _activeBookId = null; _page = 0; _nextNoteId = 0;
        foreach (DaggerfallReadableBook book in saved.Books)
        {
            _books.Add(book.BookId, new(book.BookId, book.Title, book.Author ?? string.Empty, [.. book.Pages]));
        }
        foreach (DaggerfallUserNote note in saved.Notes)
        {
            _notes.Add(note);
            if (note.Id.StartsWith("note:", StringComparison.Ordinal) && ulong.TryParse(note.Id.AsSpan("note:".Length), out ulong ordinal))
                _nextNoteId = Math.Max(_nextNoteId, ordinal);
        }
        _nextNoteId = Math.Max(_nextNoteId, saved.NextNoteId);
        if (saved.ActiveBookId is int active)
        {
            _activeBookId = active;
            _page = saved.Page;
        }
        RebuildWorldsJournal();
        _revision++;
    }

    private bool MatchesRevision(string? revision) => ulong.TryParse(revision, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out ulong value) && value == _revision;

    private void Select(int bookId)
    {
        _activeBookId = bookId;
        _page = 0;
        _revision++;
    }

    private void SetPage(int page)
    {
        if (_activeBookId is not int active || !_books.TryGetValue(active, out DaggerfallReadableBook? book)
            || page < 0 || page >= book.Pages.Length) throw new ArgumentException("That book page is not available.");
        _page = page;
        _revision++;
    }
}
