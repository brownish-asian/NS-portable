using navigationshurely.data;

namespace navigationshurely.security;

/// <summary>
/// Validates the Bible-context half of the one-time terminal unlock. The
/// parser independently requires the exact submitted query `sudo -i`.
/// Keeping this policy here prevents admin concerns from entering Navigator.
/// </summary>
public static class AdminUnlockContextValidator
{
    private const int RequiredBookId = 2;       // Exodus
    private const int RequiredChapter = 28;
    private const int RequiredVerse = 17;
    private const int RequiredTranslationId = 2; // English King James Version

    public static bool IsValid(Verse currentVerse, int translationId) =>
        currentVerse.BookId == RequiredBookId &&
        currentVerse.Chapter == RequiredChapter &&
        currentVerse.VerseNumber == RequiredVerse &&
        translationId == RequiredTranslationId;
}
