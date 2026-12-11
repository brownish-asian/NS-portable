using navigationshurely.data;

namespace navigationshurely.list
{
    /// <summary>
    /// Lightweight presentation data for one bookmark. It does not retain a
    /// full Verse object or either translation's text.
    /// </summary>
    public class MarkEntry
    {
        public int KeyCode { get; set; }
        public int BookId { get; set; }
        public int Chapter { get; set; }
        public int VerseNumber { get; set; }

        public string KeyText => ((char)KeyCode).ToString();

        public string VerseText =>
            $"{Verse.GetBookTitle(BookId, BibleDatabase.Master().TranslationNumber())} {Chapter}:{VerseNumber}";
    }
}
