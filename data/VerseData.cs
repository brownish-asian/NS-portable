using System.Collections.Generic;

namespace navigationshurely.data;

/// <summary>
/// Immutable biblical content for one verse. Instances are shared by the
/// database cache; mutable UI state belongs to the Verse wrapper instead.
/// The two built-in translations remain directly available for compatibility,
/// while TranslationTexts can carry any additional imported translation.
/// </summary>
public sealed record VerseData(
    int BookId,
    int Chapter,
    int VerseNumber,
    string TagalogText,
    string EnglishText)
{
    public IReadOnlyDictionary<int, string> TranslationTexts { get; init; } =
        new Dictionary<int, string>();
}
