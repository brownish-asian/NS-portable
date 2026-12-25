using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using System.Linq;
using navigationshurely.normalmodels;
using System.IO;
using navigationshurely.persistence;

namespace navigationshurely.data;

public class BibleDatabase
{
    private const int VerseCacheCapacity = 512;

    private SqliteConnection _connection;
    private SqliteCommand _verseLookupCommand;
    private string _databasePath;
    private int translationNumber;
    private string? _translationNameCache;
    private static BibleDatabase? databaseInstance;

    private static string UserDatabasePath => Path.Combine(
        PersistencePaths.UserDataDirectory,
        "bible.db");

    // Exposed read-only for importer diagnostics and same-file protection.
    public string DatabasePath => _databasePath;
    public static string UserDatabasePathForDiagnostics => UserDatabasePath;

    // Verse content is immutable and shared. Verse is only a lightweight,
    // per-consumer wrapper because its Selected property is mutable UI state.
    private readonly Dictionary<VerseKey, LinkedListNode<VerseCacheEntry>> _verseCache = new();
    private readonly LinkedList<VerseCacheEntry> _verseCacheLru = new();

    // Bible structure is read-only for the lifetime of a translation. Load it
    // in one covering-index query and reuse it for navigation and clamping.
    private int _catalogTranslationNumber;
    private List<ChapterInfo>? _chapterCatalog;
    private List<(int BookId, int Chapter)>? _chapters;
    private List<int>? _bookIds;
    private Dictionary<(int BookId, int Chapter), int>? _chapterIndexes;
    private Dictionary<(int BookId, int Chapter), int>? _maxVerses;
    private Dictionary<int, int>? _maxChapters;
    private long _totalVerseCount;
    private long _cacheHits;
    private long _cacheMisses;
    private readonly Queue<string> _recentOperations = new();


    private readonly record struct VerseKey(int BookId, int Chapter, int VerseNumber);

    private sealed record VerseCacheEntry(VerseKey Key, VerseData Data);

    private sealed record ChapterInfo(
        int BookId,
        int Chapter,
        int MaxVerse,
        long FirstVerseIndex,
        int VerseCount);

    // Imported translations may have gaps in their verse numbering. Keep the
    // actual ordered locations so navigation advances over rows that exist,
    // rather than assuming every number from 1 through MAX(Verse) is present.
    private List<VerseKey>? _verseLocations;
    private Dictionary<VerseKey, int>? _verseOrdinals;


    private BibleDatabase(string databasePath)
    {
        _databasePath = Path.GetFullPath(databasePath);
        _connection = OpenConnection(_databasePath);
        _verseLookupCommand = CreatePreparedVerseLookupCommand();
    }

    private SqliteCommand CreatePreparedVerseLookupCommand()
    {
        SqliteCommand command = _connection.CreateCommand();
        command.CommandText = """
            SELECT TranslationId, Text
            FROM Verses
            WHERE TranslationId IN (1, 2, $activeTranslation)
              AND BookId = $bookId
              AND Chapter = $chapter
              AND Verse = $verse
            ORDER BY TranslationId;
            """;
        command.Parameters.Add("$activeTranslation", SqliteType.Integer);
        command.Parameters.Add("$bookId", SqliteType.Integer);
        command.Parameters.Add("$chapter", SqliteType.Integer);
        command.Parameters.Add("$verse", SqliteType.Integer);
        command.Prepare();
        return command;
    }

    private static SqliteConnection OpenConnection(string databasePath)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = string.Equals(
                    Path.GetFullPath(databasePath),
                    Path.GetFullPath(UserDatabasePath),
                    StringComparison.OrdinalIgnoreCase)
                    ? SqliteOpenMode.ReadWrite
                    : SqliteOpenMode.ReadOnly
            }.ToString());
        connection.Open();
        return connection;
    }

    private static string ResolveDatabasePath()
    {
        // Once an administrator imports a translation, the mutable catalogue
        // lives under LocalAppData rather than beside the installed executable.
        if (File.Exists(UserDatabasePath))
            return UserDatabasePath;

        string packagedPath = Path.Combine(
            AppContext.BaseDirectory, "data", "bible.db");
        if (!File.Exists(packagedPath))
            throw new FileNotFoundException(
                "The built-in Bible database could not be found.", packagedPath);

        return packagedPath;
    }

    public static BibleDatabase Master(int translationNumber)
    {
        if (databaseInstance == null)
            databaseInstance = new BibleDatabase(ResolveDatabasePath());

        int requestedTranslation = databaseInstance.HasTranslation(translationNumber)
            ? translationNumber
            : 1;

        if (databaseInstance.translationNumber != requestedTranslation)
        {
            databaseInstance.InvalidateChapterCatalog();
            databaseInstance.InvalidateTranslationNameCache();
        }

        databaseInstance.translationNumber = requestedTranslation;
        return databaseInstance;
    }

    public static BibleDatabase Master()
    {
        if (databaseInstance == null)
        {
            databaseInstance = new BibleDatabase(ResolveDatabasePath());
            databaseInstance.translationNumber = 1;
        }

        return databaseInstance;
    }

    /// <summary>
    /// Switches to an app-writable copy of the bundled database on the first
    /// import. The original packaged database remains untouched and can still
    /// be used as the seed for a clean installation.
    /// </summary>
    private void EnsurePersistentWritableDatabase()
    {
        string userPath = Path.GetFullPath(UserDatabasePath);
        if (string.Equals(_databasePath, userPath, StringComparison.OrdinalIgnoreCase))
            return;

        string? directory = Path.GetDirectoryName(userPath);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("The user database directory could not be resolved.");

        Directory.CreateDirectory(directory);

        if (!File.Exists(userPath))
        {
            string temporaryPath = userPath + ".import.tmp";
            try
            {
                File.Copy(_databasePath, temporaryPath, overwrite: true);
                File.Move(temporaryPath, userPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }

        SqliteConnection replacement = OpenConnection(userPath);
        _verseLookupCommand.Dispose();
        _connection.Dispose();
        _connection = replacement;
        _verseLookupCommand = CreatePreparedVerseLookupCommand();
        _databasePath = userPath;
    }

    /// <summary>Reads only already-maintained database state; it performs no SQL.</summary>
    public string DiagnosticsSnapshot()
    {
        string connectionState = _connection.State.ToString();
        string catalogue = _chapterCatalog == null
            ? "not loaded"
            : $"loaded for translation {_catalogTranslationNumber}, {_chapterCatalog.Count} chapters / {_totalVerseCount:N0} verses";
        string recent = _recentOperations.Count == 0
            ? "<none>"
            : string.Join(" | ", _recentOperations);

        return $"Translation={translationNumber} ({TranslationName()}); Connection={connectionState}; " +
            $"VerseCache={_verseCache.Count}/{VerseCacheCapacity}; Hits={_cacheHits}; Misses={_cacheMisses}; " +
            $"ChapterCatalogue={catalogue}; RecentOperations={recent}";
    }


    public string TranslationName()
    {
        if (_translationNameCache != null)
            return _translationNameCache;

        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT Name FROM Translations WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", translationNumber);
        _translationNameCache = command.ExecuteScalar()?.ToString() ?? "UNKNOWN TRANSLATION";
        return _translationNameCache;
    }

    private void InvalidateTranslationNameCache() => _translationNameCache = null;

    public int TranslationNumber()
    {
        return translationNumber;
    }

    public void ChangeTranslation()
    {
        // ;x deliberately remains the fast Tagalog <-> English toggle.
        // Imported translations are selected explicitly with `translate use`.
        int oldTranslation = translationNumber;
        translationNumber = translationNumber == 1 ? 2 : 1;
        InvalidateChapterCatalog();
        InvalidateTranslationNameCache();
    }

    public void UseTranslation(int translationId)
    {
        if (!HasTranslation(translationId))
            throw new ArgumentOutOfRangeException(
                nameof(translationId), translationId,
                "That translation is not installed in NavigationShurely.");

        if (translationNumber == translationId)
            return;

        int oldTranslation = translationNumber;
        translationNumber = translationId;
        InvalidateChapterCatalog();
        InvalidateTranslationNameCache();
        ClearVerseCache();
    }

    public bool HasTranslation(int translationId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM Translations WHERE Id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", translationId);
        return command.ExecuteScalar() != null;
    }

    public bool IsBuiltInTranslation(int translationId) =>
        translationId == 1 || translationId == 2;

    public (int VerseCount, int BookCount, int ChapterCount) GetTranslationCoverage(int translationId)
    {
        if (!HasTranslation(translationId))
            throw new ArgumentOutOfRangeException(nameof(translationId), "That translation is not installed.");

        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT
                COUNT(*),
                COUNT(DISTINCT BookId),
                COUNT(DISTINCT BookId * 1000 + Chapter)
            FROM Verses
            WHERE TranslationId = $translationId;
            """;
        command.Parameters.AddWithValue("$translationId", translationId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return (0, 0, 0);

        return (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    private void ClearVerseCache()
    {
        _verseCache.Clear();
        _verseCacheLru.Clear();
    }

    // ---------------------------------------------------------
    // TRANSLATIONS
    // ---------------------------------------------------------

    public List<(int Id, string Name, string Language)> GetTranslations()
    {
        using var command = _connection.CreateCommand();

        command.CommandText = """
            SELECT Id, Name, Language
            FROM Translations
            ORDER BY Id;
            """;

        using var reader = command.ExecuteReader();

        var translations = new List<(int Id, string Name, string Language)>();

        while (reader.Read())
        {
            translations.Add((
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2)
            ));
        }

        return translations;
    }

    // ---------------------------------------------------------
    // VERSE
    // ---------------------------------------------------------

    public Verse? GetVerse(int bookId, int chapter, int verseNumber)
    {
        VerseData? data = GetVerseData(bookId, chapter, verseNumber);
        return data is null ? null : new Verse(data);
    }

    private VerseData? GetVerseData(int bookId, int chapter, int verseNumber)
    {
        var key = new VerseKey(bookId, chapter, verseNumber);

        if (_verseCache.TryGetValue(key, out LinkedListNode<VerseCacheEntry>? cached) &&
            cached != null &&
            cached.Value.Data.TranslationTexts.ContainsKey(translationNumber))
        {
            _verseCacheLru.Remove(cached);
            _verseCacheLru.AddFirst(cached);
            _cacheHits++;
            return cached.Value.Data;
        }

        // The cache always carries both primary translations plus the active
        // translation. It does not eagerly load all 117 potential versions.
        if (cached != null)
        {
            _verseCacheLru.Remove(cached);
            _verseCache.Remove(key);
        }

        _cacheMisses++;

        // The connection is owned by the UI-thread navigation/database path.
        // Reuse one prepared statement instead of allocating a command and
        // four parameters for every previously unseen verse.
        _verseLookupCommand.Parameters["$activeTranslation"].Value = translationNumber;
        _verseLookupCommand.Parameters["$bookId"].Value = bookId;
        _verseLookupCommand.Parameters["$chapter"].Value = chapter;
        _verseLookupCommand.Parameters["$verse"].Value = verseNumber;

        var texts = new Dictionary<int, string>(3);
        using (var reader = _verseLookupCommand.ExecuteReader())
        {
            while (reader.Read())
                texts[reader.GetInt32(0)] = reader.GetString(1);
        }

        // The requested translation must actually contain the verse. This is
        // important for partial translations (for example, New Testament-only).
        if (!texts.ContainsKey(translationNumber))
            return null;

        var data = new VerseData(
            bookId,
            chapter,
            verseNumber,
            texts.GetValueOrDefault(1, string.Empty),
            texts.GetValueOrDefault(2, string.Empty))
        {
            TranslationTexts = texts
        };

        AddVerseToCache(key, data);
        return data;
    }

    private void AddVerseToCache(VerseKey key, VerseData data)
    {
        var node = new LinkedListNode<VerseCacheEntry>(
            new VerseCacheEntry(key, data));

        _verseCacheLru.AddFirst(node);
        _verseCache[key] = node;

        if (_verseCache.Count <= VerseCacheCapacity)
            return;

        LinkedListNode<VerseCacheEntry>? leastRecentlyUsed = _verseCacheLru.Last;
        if (leastRecentlyUsed == null)
            return;

        _verseCacheLru.RemoveLast();
        _verseCache.Remove(leastRecentlyUsed.Value.Key);
    }

    // ---------------------------------------------------------
    // IMPORTED TRANSLATIONS
    // ---------------------------------------------------------

    private void EnsureImportedSourceTable()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS ImportedTranslationSources (
                TranslationId INTEGER PRIMARY KEY,
                SourceFileName TEXT NOT NULL,
                SourceHash TEXT NOT NULL,
                SourceKey TEXT NOT NULL,
                SourceFormat TEXT NOT NULL,
                ImportedUtc TEXT NOT NULL,
                FOREIGN KEY (TranslationId) REFERENCES Translations(Id)
            );
            CREATE INDEX IF NOT EXISTS IX_ImportedTranslationSources_Hash
                ON ImportedTranslationSources(SourceHash, SourceKey);
            """;
        command.ExecuteNonQuery();
    }

    public int? FindImportedSource(string sourceHash, string sourceKey)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT TranslationId
            FROM ImportedTranslationSources
            WHERE SourceHash = $hash AND SourceKey = $sourceKey
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$hash", sourceHash);
        command.Parameters.AddWithValue("$sourceKey", sourceKey);

        try
        {
            object? result = command.ExecuteScalar();
            return result == null || result == DBNull.Value
                ? null
                : Convert.ToInt32(result);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
        {
            // The packaged seed does not get an import-metadata table until an
            // admin performs the first import into the persistent user copy.
            return null;
        }
    }

    public (int TranslationId, int VerseCount, int BookCount, int ChapterCount)
        ImportTranslation(
            string name,
            string language,
            string sourceFileName,
            string sourceHash,
            string sourceKey,
            string sourceFormat,
            IEnumerable<ImportedVerse> verses)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(verses);

        EnsurePersistentWritableDatabase();
        EnsureImportedSourceTable();

        using var transaction = _connection.BeginTransaction();

        using (var duplicateCommand = _connection.CreateCommand())
        {
            duplicateCommand.Transaction = transaction;
            duplicateCommand.CommandText = """
                SELECT TranslationId
                FROM ImportedTranslationSources
                WHERE SourceHash = $hash AND SourceKey = $sourceKey
                LIMIT 1;
                """;
            duplicateCommand.Parameters.AddWithValue("$hash", sourceHash);
            duplicateCommand.Parameters.AddWithValue("$sourceKey", sourceKey);
            object? existing = duplicateCommand.ExecuteScalar();
            if (existing != null && existing != DBNull.Value)
            {
                transaction.Rollback();
                throw new InvalidOperationException(
                    $"This source has already been imported as translation {Convert.ToInt32(existing)}.");
            }
        }

        int translationId;
        using (var idCommand = _connection.CreateCommand())
        {
            idCommand.Transaction = transaction;
            idCommand.CommandText = "SELECT COALESCE(MAX(Id), 0) + 1 FROM Translations;";
            translationId = Convert.ToInt32(idCommand.ExecuteScalar());
        }

        using (var addTranslation = _connection.CreateCommand())
        {
            addTranslation.Transaction = transaction;
            addTranslation.CommandText = """
                INSERT INTO Translations (Id, Name, Language)
                VALUES ($id, $name, $language);
                """;
            addTranslation.Parameters.AddWithValue("$id", translationId);
            addTranslation.Parameters.AddWithValue("$name", name.Trim());
            addTranslation.Parameters.AddWithValue(
                "$language", string.IsNullOrWhiteSpace(language) ? "Unknown" : language.Trim());
            addTranslation.ExecuteNonQuery();
        }

        using var addVerse = _connection.CreateCommand();
        addVerse.Transaction = transaction;
        addVerse.CommandText = """
            INSERT INTO Verses (TranslationId, BookId, Chapter, Verse, Text)
            VALUES ($translationId, $bookId, $chapter, $verse, $text);
            """;
        addVerse.Parameters.AddWithValue("$translationId", translationId);
        addVerse.Parameters.Add("$bookId", SqliteType.Integer);
        addVerse.Parameters.Add("$chapter", SqliteType.Integer);
        addVerse.Parameters.Add("$verse", SqliteType.Integer);
        addVerse.Parameters.Add("$text", SqliteType.Text);
        addVerse.Prepare();

        var books = new HashSet<int>();
        var chapters = new HashSet<(int BookId, int Chapter)>();
        int verseCount = 0;

        try
        {
            foreach (ImportedVerse verse in verses)
            {
                if (verse.BookId is < 1 or > 66 ||
                    verse.Chapter is < 1 or > 999 ||
                    verse.VerseNumber is < 1 or > 999 ||
                    string.IsNullOrWhiteSpace(verse.Text))
                {
                    continue;
                }

                addVerse.Parameters["$bookId"].Value = verse.BookId;
                addVerse.Parameters["$chapter"].Value = verse.Chapter;
                addVerse.Parameters["$verse"].Value = verse.VerseNumber;
                addVerse.Parameters["$text"].Value = verse.Text;
                addVerse.ExecuteNonQuery();

                books.Add(verse.BookId);
                chapters.Add((verse.BookId, verse.Chapter));
                verseCount++;
            }

            if (verseCount == 0)
                throw new InvalidDataException("No usable Bible verses were found in the source database.");

            using var sourceCommand = _connection.CreateCommand();
            sourceCommand.Transaction = transaction;
            sourceCommand.CommandText = """
                INSERT INTO ImportedTranslationSources
                    (TranslationId, SourceFileName, SourceHash, SourceKey, SourceFormat, ImportedUtc)
                VALUES
                    ($translationId, $fileName, $hash, $sourceKey, $format, $importedUtc);
                """;
            sourceCommand.Parameters.AddWithValue("$translationId", translationId);
            sourceCommand.Parameters.AddWithValue("$fileName", sourceFileName);
            sourceCommand.Parameters.AddWithValue("$hash", sourceHash);
            sourceCommand.Parameters.AddWithValue("$sourceKey", sourceKey);
            sourceCommand.Parameters.AddWithValue("$format", sourceFormat);
            sourceCommand.Parameters.AddWithValue("$importedUtc", DateTimeOffset.UtcNow.ToString("O"));
            sourceCommand.ExecuteNonQuery();

            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }

        InvalidateChapterCatalog();
        ClearVerseCache();
        return (translationId, verseCount, books.Count, chapters.Count);
    }

    public void RemoveImportedTranslation(int translationId)
    {
        if (IsBuiltInTranslation(translationId))
            throw new InvalidOperationException("The built-in Tagalog and English translations cannot be removed.");

        if (!HasTranslation(translationId))
            throw new ArgumentOutOfRangeException(nameof(translationId), "That translation is not installed.");

        EnsurePersistentWritableDatabase();
        EnsureImportedSourceTable();

        using var transaction = _connection.BeginTransaction();
        foreach ((string Table, string KeyColumn) item in new[]
        {
            ("Verses", "TranslationId"),
            ("ImportedTranslationSources", "TranslationId"),
            ("Translations", "Id")
        })
        {
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM {item.Table} WHERE {item.KeyColumn} = $id;";
            command.Parameters.AddWithValue("$id", translationId);
            command.ExecuteNonQuery();
        }
        transaction.Commit();

        if (translationNumber == translationId)
        {
            translationNumber = 1;
            InvalidateTranslationNameCache();
        }

        InvalidateChapterCatalog();
        ClearVerseCache();
    }

    public (int BookId, int Chapter, int VerseNumber) GetFirstVerseLocation()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT BookId, Chapter, Verse
            FROM Verses
            WHERE TranslationId = $translationId
            ORDER BY BookId, Chapter, Verse
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$translationId", translationNumber);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException("The active translation contains no verses.");

        return (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    // ---------------------------------------------------------
    // BOOKS
    // ---------------------------------------------------------

    public IReadOnlyList<int> GetBookIds()
    {
        EnsureChapterCatalog();
        return _bookIds!;
    }

    // ---------------------------------------------------------
    // CHAPTERS
    // ---------------------------------------------------------

    public IReadOnlyList<(int BookId, int Chapter)> GetChapters()
    {
        EnsureChapterCatalog();
        return _chapters!;
    }

    public int GetChapterIndex(int bookId, int chapter)
    {
        EnsureChapterCatalog();
        return _chapterIndexes!.TryGetValue((bookId, chapter), out int index)
            ? index
            : -1;
    }

    public int GetBookIndex(int bookId)
    {
        EnsureChapterCatalog();
        return _bookIds!.IndexOf(bookId);
    }

    // ---------------------------------------------------------
    // VERSE COUNTS / DESTINATION COORDINATES
    // ---------------------------------------------------------

    public int GetMaxVerse(int bookId, int chapter)
    {
        EnsureChapterCatalog();
        return _maxVerses!.TryGetValue((bookId, chapter), out int maxVerse)
            ? maxVerse
            : 0;
    }

    public int GetMaxChapter(int bookId)
    {
        EnsureChapterCatalog();
        return _maxChapters!.TryGetValue(bookId, out int maxChapter)
            ? maxChapter
            : 0;
    }

    /// <summary>
    /// Resolves a requested book/chapter/verse to the nearest location that
    /// actually exists in the active translation. This keeps absolute jumps
    /// and book changes safe for partial translations with missing chapters.
    /// Ties prefer the earlier chapter and verse.
    /// </summary>
    public (int BookId, int Chapter, int VerseNumber) ResolveClosestLocation(
        int bookId,
        int requestedChapter,
        int requestedVerse)
    {
        EnsureChapterCatalog();

        // Some imported translations are testament-only or otherwise partial.
        // If the requested book is absent, resolve to the nearest book that is
        // actually present; ties prefer the lower canonical book ID.
        int resolvedBookId = FindClosestBookId(bookId);

        if (resolvedBookId == 0)
            throw new InvalidOperationException("The active translation contains no books.");

        // The catalogue is ordered by (BookId, Chapter). Find the insertion
        // point for this destination, then compare only the adjacent chapters
        // belonging to the resolved book. A full-catalogue scan is unnecessary.
        int low = 0;
        int high = _chapterCatalog!.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            ChapterInfo candidate = _chapterCatalog[middle];

            if (candidate.BookId < resolvedBookId ||
                (candidate.BookId == resolvedBookId && candidate.Chapter < requestedChapter))
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        ChapterInfo? lowerChapter = low > 0 &&
            _chapterCatalog[low - 1].BookId == resolvedBookId
                ? _chapterCatalog[low - 1]
                : null;
        ChapterInfo? upperChapter = low < _chapterCatalog.Count &&
            _chapterCatalog[low].BookId == resolvedBookId
                ? _chapterCatalog[low]
                : null;

        ChapterInfo? closestChapter;
        if (lowerChapter is null)
        {
            closestChapter = upperChapter;
        }
        else if (upperChapter is null)
        {
            closestChapter = lowerChapter;
        }
        else
        {
            long lowerDistance = Math.Abs((long)lowerChapter.Chapter - requestedChapter);
            long upperDistance = Math.Abs((long)upperChapter.Chapter - requestedChapter);
            // Preserve the existing tie-break: the earlier chapter wins.
            closestChapter = lowerDistance <= upperDistance ? lowerChapter : upperChapter;
        }

        if (closestChapter == null)
            throw new InvalidOperationException("The active translation contains no navigable chapters.");

        return FindClosestVerseInChapter(closestChapter, requestedVerse);
    }

    private int FindClosestBookId(int requestedBookId)
    {
        IReadOnlyList<int> books = _bookIds!;
        if (books.Count == 0)
            return 0;

        int low = 0;
        int high = books.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (books[middle] < requestedBookId)
                low = middle + 1;
            else
                high = middle;
        }

        if (low == 0)
            return books[0];
        if (low == books.Count)
            return books[books.Count - 1];

        int lowerBook = books[low - 1];
        int upperBook = books[low];
        long lowerDistance = Math.Abs((long)lowerBook - requestedBookId);
        long upperDistance = Math.Abs((long)upperBook - requestedBookId);

        // The original ordering preferred the lower canonical ID on ties.
        return lowerDistance <= upperDistance ? lowerBook : upperBook;
    }

    /// <summary>Resolves a verse number within a chapter that is present.</summary>
    public (int BookId, int Chapter, int VerseNumber) GetClosestVerseInChapter(
        int bookId,
        int chapter,
        int requestedVerse)
    {
        EnsureChapterCatalog();
        int index = GetChapterIndex(bookId, chapter);
        if (index < 0)
            throw new ArgumentException(
                $"Chapter {chapter} of book {bookId} does not exist in the active translation.");

        return FindClosestVerseInChapter(_chapterCatalog![index], requestedVerse);
    }

    private (int BookId, int Chapter, int VerseNumber) FindClosestVerseInChapter(
        ChapterInfo chapter,
        int requestedVerse)
    {
        int start = checked((int)chapter.FirstVerseIndex);
        int low = 0;
        int high = chapter.VerseCount;

        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            int candidateVerse = _verseLocations![start + middle].VerseNumber;
            if (candidateVerse < requestedVerse)
                low = middle + 1;
            else
                high = middle;
        }

        int bestOrdinal;
        if (low == 0)
        {
            bestOrdinal = start;
        }
        else if (low == chapter.VerseCount)
        {
            bestOrdinal = start + chapter.VerseCount - 1;
        }
        else
        {
            int lowerOrdinal = start + low - 1;
            int upperOrdinal = start + low;
            int lowerVerse = _verseLocations![lowerOrdinal].VerseNumber;
            int upperVerse = _verseLocations[upperOrdinal].VerseNumber;
            long lowerDistance = Math.Abs((long)lowerVerse - requestedVerse);
            long upperDistance = Math.Abs((long)upperVerse - requestedVerse);

            // Preserve the existing tie-break: the lower verse wins.
            bestOrdinal = lowerDistance <= upperDistance ? lowerOrdinal : upperOrdinal;
        }

        VerseKey location = _verseLocations![bestOrdinal];
        return (location.BookId, location.Chapter, location.VerseNumber);
    }

    /// <summary>
    /// Calculates a verse destination by ordinal position in the active
    /// translation. The index contains actual verse rows, so incomplete
    /// translations and numbering gaps are traversed safely.
    /// </summary>
    public (int BookId, int Chapter, int VerseNumber) MoveVerse(
        int bookId,
        int chapter,
        int verseNumber,
        long offset)
    {
        EnsureChapterCatalog();

        if (_totalVerseCount == 0)
            throw new InvalidOperationException("The Bible database contains no verses.");

        int chapterIndex = GetChapterIndex(bookId, chapter);
        if (chapterIndex < 0)
            throw new InvalidOperationException(
                "Current chapter does not exist in the database.");

        ChapterInfo currentChapter = _chapterCatalog![chapterIndex];
        VerseKey currentKey = new(bookId, chapter, verseNumber);
        long currentOrdinal;

        if (_verseOrdinals!.TryGetValue(currentKey, out int exactOrdinal))
        {
            currentOrdinal = exactOrdinal;
        }
        else
        {
            // Callers normally pass a verse already present in this
            // translation. If settings or an older history entry do not, use
            // the closest existing verse in the same chapter.
            (int fallbackBook, int fallbackChapter, int fallbackVerse) =
                FindClosestVerseInChapter(currentChapter, verseNumber);
            currentOrdinal = _verseOrdinals![
                new VerseKey(fallbackBook, fallbackChapter, fallbackVerse)];
        }

        long normalizedOffset = offset % _totalVerseCount;
        long destinationOrdinal = ((currentOrdinal + normalizedOffset) % _totalVerseCount
            + _totalVerseCount) % _totalVerseCount;
        VerseKey destination = _verseLocations![(int)destinationOrdinal];
        return (destination.BookId, destination.Chapter, destination.VerseNumber);
    }

    private void EnsureChapterCatalog()
    {
        if (_chapterCatalog != null &&
            _catalogTranslationNumber == translationNumber)
        {
            return;
        }

        var chapterCatalog = new List<ChapterInfo>(1200);
        var chapters = new List<(int BookId, int Chapter)>(1200);
        var books = new List<int>(66);
        var chapterIndexes = new Dictionary<(int BookId, int Chapter), int>(1200);
        var maxVerses = new Dictionary<(int BookId, int Chapter), int>(1200);
        var maxChapters = new Dictionary<int, int>(66);

        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT BookId, Chapter, MAX(Verse), COUNT(*)
            FROM Verses
            WHERE TranslationId = $translationId
            GROUP BY BookId, Chapter
            ORDER BY BookId, Chapter;
            """;
        command.Parameters.AddWithValue("$translationId", translationNumber);

        long firstVerseIndex = 0;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                int bookId = reader.GetInt32(0);
                int chapter = reader.GetInt32(1);
                int maxVerse = reader.GetInt32(2);
                int verseCount = reader.GetInt32(3);
                int index = chapterCatalog.Count;

                if (!maxChapters.ContainsKey(bookId))
                    books.Add(bookId);

                chapters.Add((bookId, chapter));
                chapterIndexes[(bookId, chapter)] = index;
                maxVerses[(bookId, chapter)] = maxVerse;
                maxChapters[bookId] = chapter;
                chapterCatalog.Add(new ChapterInfo(
                    bookId,
                    chapter,
                    maxVerse,
                    firstVerseIndex,
                    verseCount));

                firstVerseIndex += verseCount;
            }
        }

        var verseLocations = new List<VerseKey>(checked((int)firstVerseIndex));
        var verseOrdinals = new Dictionary<VerseKey, int>(checked((int)firstVerseIndex));
        using (var verseCommand = _connection.CreateCommand())
        {
            verseCommand.CommandText = """
                SELECT BookId, Chapter, Verse
                FROM Verses
                WHERE TranslationId = $translationId
                ORDER BY BookId, Chapter, Verse;
                """;
            verseCommand.Parameters.AddWithValue("$translationId", translationNumber);
            using var verseReader = verseCommand.ExecuteReader();
            while (verseReader.Read())
            {
                var location = new VerseKey(
                    verseReader.GetInt32(0),
                    verseReader.GetInt32(1),
                    verseReader.GetInt32(2));
                verseOrdinals[location] = verseLocations.Count;
                verseLocations.Add(location);
            }
        }

        if (verseLocations.Count != firstVerseIndex)
        {
            throw new InvalidDataException(
                "The verse catalogue count does not match the grouped chapter counts. The translation database may have changed during loading.");
        }

        _chapterCatalog = chapterCatalog;
        _verseLocations = verseLocations;
        _verseOrdinals = verseOrdinals;
        _chapters = chapters;
        _bookIds = books;
        _chapterIndexes = chapterIndexes;
        _maxVerses = maxVerses;
        _maxChapters = maxChapters;
        _totalVerseCount = verseLocations.Count;
        _catalogTranslationNumber = translationNumber;
    }

    private void InvalidateChapterCatalog()
    {
        _catalogTranslationNumber = 0;
        _chapterCatalog = null;
        _chapters = null;
        _bookIds = null;
        _chapterIndexes = null;
        _maxVerses = null;
        _maxChapters = null;
        _verseLocations = null;
        _verseOrdinals = null;
        _totalVerseCount = 0;
    }

    // ---------------------------------------------------------
    // SEARCHING
    // ---------------------------------------------------------

    private static Verse CreateSearchLocation(
        int bookId,
        int chapter,
        int verseNumber)
    {
        // Search results only need a location and their own selection state.
        // Full bilingual content is loaded when a result becomes CurrentVerse.
        return new Verse
        {
            BookId = bookId,
            Chapter = chapter,
            VerseNumber = verseNumber
        };
    }

    private static string[] GetSearchWords(string searchText)
    {
        // Split on all whitespace, not just ordinary spaces.
        return (searchText ?? "").Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries
        );
    }

    private int GetSearchTranslationId(SearchRequest request)
    {
        // Preserve the historical default (Tagalog) when no language filter
        // was supplied. `lc` is the explicit opt-in to the active translation.
        int searchTranslationId = request.UseCurrentTranslation
            ? translationNumber
            : request.LanguageSpecified
                ? request.TranslationId
                : 1;

        if (!HasTranslation(searchTranslationId))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.TranslationId),
                searchTranslationId,
                "The selected search translation is not installed."
            );
        }

        return searchTranslationId;
    }

    private SqliteCommand CreateSearchCommand(
        SearchRequest request,
        string[] words,
        int searchTranslationId,
        bool includeText)
    {
        var command = _connection.CreateCommand();

        var conditions = new List<string>
        {
            "searchVerse.TranslationId = $translationId"
        };

        command.Parameters.AddWithValue("$translationId", searchTranslationId);

        // If search text comes from a different translation than the one
        // currently displayed, only return coordinates that the displayed
        // translation actually contains. This keeps result navigation valid
        // for partial translations. In the normal full-Bible case this
        // intersection contains every hit, so existing behavior is preserved.
        if (searchTranslationId != translationNumber)
        {
            conditions.Add("""
                EXISTS (
                    SELECT 1
                    FROM Verses AS displayVerse
                    WHERE displayVerse.TranslationId = $displayTranslationId
                      AND displayVerse.BookId = searchVerse.BookId
                      AND displayVerse.Chapter = searchVerse.Chapter
                      AND displayVerse.Verse = searchVerse.Verse
                )
                """);
            command.Parameters.AddWithValue("$displayTranslationId", translationNumber);
        }

        // Search only the requested translation. Every word must occur
        // somewhere in the selected verse text.
        for (int i = 0; i < words.Length; i++)
        {
            string parameterName = $"$word{i}";

            if (request.CaseSensitive)
            {
                conditions.Add($"instr(searchVerse.Text, {parameterName}) > 0");
            }
            else
            {
                conditions.Add(
                    $"instr(LOWER(searchVerse.Text), LOWER({parameterName})) > 0");
            }

            command.Parameters.AddWithValue(parameterName, words[i]);
        }

        AddLocationConditions(command, conditions, request);

        // Search returns only coordinates unless strict ordering needs the
        // matching text for its in-memory positional check.
        string selectedColumns = includeText
            ? "searchVerse.BookId, searchVerse.Chapter, searchVerse.Verse, searchVerse.Text"
            : "searchVerse.BookId, searchVerse.Chapter, searchVerse.Verse";

        command.CommandText = $"""
            SELECT {selectedColumns}
            FROM Verses AS searchVerse
            WHERE {string.Join(" AND ", conditions)}
            ORDER BY searchVerse.BookId, searchVerse.Chapter, searchVerse.Verse;
            """;

        return command;
    }

    private List<Verse> SearchAnyOrder(
        SearchRequest request,
        string[] words,
        int searchTranslationId)
    {
        using var command = CreateSearchCommand(
            request,
            words,
            searchTranslationId,
            includeText: false);
        using var reader = command.ExecuteReader();

        var results = new List<Verse>();
        while (reader.Read())
        {
            results.Add(CreateSearchLocation(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2)));
        }

        return results;
    }

    private List<Verse> SearchStrictOrder(
        SearchRequest request,
        string[] words,
        int searchTranslationId)
    {
        // SQL narrows the result to verses containing every word. Only the
        // selected translation's text is read, one row at a time, for the
        // ordering check. It is not retained in the returned search results.
        using var command = CreateSearchCommand(
            request,
            words,
            searchTranslationId,
            includeText: true);
        using var reader = command.ExecuteReader();

        var results = new List<Verse>();
        while (reader.Read())
        {
            string searchText = reader.GetString(3);
            if (!WordsAppearInOrder(
                searchText,
                words,
                request.CaseSensitive))
            {
                continue;
            }

            results.Add(CreateSearchLocation(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2)));
        }

        return results;
    }

    private static bool WordsAppearInOrder(string text, string[] words, bool caseSensitive)
    {
        int position = 0;

        StringComparison comparison = caseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        foreach (string word in words)
        {
            position = text.IndexOf(word, position, comparison);

            if (position < 0)
                return false;

            position += word.Length;
        }

        return true;
    }

    private static void AddLocationConditions(SqliteCommand command, List<string> conditions, SearchRequest request)
    {
        if (request.BookId.HasValue)
        {
            conditions.Add("searchVerse.BookId = $bookId");
            command.Parameters.AddWithValue("$bookId", request.BookId.Value);
        }

        if (request.Chapter.HasValue)
        {
            conditions.Add("searchVerse.Chapter = $chapter");
            command.Parameters.AddWithValue("$chapter", request.Chapter.Value);
        }

        if (request.Verse.HasValue)
        {
            conditions.Add("searchVerse.Verse = $verse");
            command.Parameters.AddWithValue("$verse", request.Verse.Value);
        }

        if (request.Testament.HasValue)
        {
            string comparison = request.Testament.Value == Testament.Old
                ? "<= 39"
                : "> 39";

            conditions.Add($"searchVerse.BookId {comparison}");
        }
    }

    public List<Verse> Search(SearchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string[] words = GetSearchWords(request.SearchText);

        if (words.Length == 0)
            return new List<Verse>();

        int searchTranslationId = GetSearchTranslationId(request);

        List<Verse> results = request.SearchMode switch
        {
            SearchMode.AnyOrder => SearchAnyOrder(request, words, searchTranslationId),
            SearchMode.StrictOrder => SearchStrictOrder(request, words, searchTranslationId),
            _ => throw new ArgumentException("Invalid search mode.", nameof(request))
        };
        return results;
    }
}
