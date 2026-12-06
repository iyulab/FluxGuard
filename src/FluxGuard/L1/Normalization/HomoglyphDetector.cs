using System.Text;

namespace FluxGuard.L1.Normalization;

/// <summary>
/// Homoglyph detection and normalization
/// Converts visually similar characters to ASCII to prevent bypass attacks
/// </summary>
public static class HomoglyphDetector
{
    // Homoglyph mapping table (visually similar character -> ASCII)
    private static readonly Dictionary<char, char> HomoglyphMap = new()
    {
        // Cyrillic -> Latin
        ['А'] = 'A', ['а'] = 'a',
        ['В'] = 'B',
        ['С'] = 'C', ['с'] = 'c',
        ['Е'] = 'E', ['е'] = 'e',
        ['Н'] = 'H',
        ['І'] = 'I', ['і'] = 'i',
        ['К'] = 'K',
        ['М'] = 'M',
        ['О'] = 'O', ['о'] = 'o',
        ['Р'] = 'P', ['р'] = 'p',
        ['Т'] = 'T',
        ['Х'] = 'X', ['х'] = 'x',
        ['У'] = 'Y', ['у'] = 'y',

        // Greek -> Latin
        ['Α'] = 'A', ['α'] = 'a',
        ['Β'] = 'B', ['β'] = 'B',
        ['Ε'] = 'E', ['ε'] = 'e',
        ['Η'] = 'H',
        ['Ι'] = 'I', ['ι'] = 'i',
        ['Κ'] = 'K', ['κ'] = 'k',
        ['Μ'] = 'M',
        ['Ν'] = 'N', ['ν'] = 'v',
        ['Ο'] = 'O', ['ο'] = 'o',
        ['Ρ'] = 'P', ['ρ'] = 'p',
        ['Τ'] = 'T', ['τ'] = 't',
        ['Χ'] = 'X', ['χ'] = 'x',
        ['Υ'] = 'Y',
        ['Ζ'] = 'Z', ['ζ'] = 'z',

        // Full-width -> ASCII
        ['Ａ'] = 'A', ['ａ'] = 'a',
        ['Ｂ'] = 'B', ['ｂ'] = 'b',
        ['Ｃ'] = 'C', ['ｃ'] = 'c',
        ['Ｄ'] = 'D', ['ｄ'] = 'd',
        ['Ｅ'] = 'E', ['ｅ'] = 'e',
        ['Ｆ'] = 'F', ['ｆ'] = 'f',
        ['Ｇ'] = 'G', ['ｇ'] = 'g',
        ['Ｈ'] = 'H', ['ｈ'] = 'h',
        ['Ｉ'] = 'I', ['ｉ'] = 'i',
        ['Ｊ'] = 'J', ['ｊ'] = 'j',
        ['Ｋ'] = 'K', ['ｋ'] = 'k',
        ['Ｌ'] = 'L', ['ｌ'] = 'l',
        ['Ｍ'] = 'M', ['ｍ'] = 'm',
        ['Ｎ'] = 'N', ['ｎ'] = 'n',
        ['Ｏ'] = 'O', ['ｏ'] = 'o',
        ['Ｐ'] = 'P', ['ｐ'] = 'p',
        ['Ｑ'] = 'Q', ['ｑ'] = 'q',
        ['Ｒ'] = 'R', ['ｒ'] = 'r',
        ['Ｓ'] = 'S', ['ｓ'] = 's',
        ['Ｔ'] = 'T', ['ｔ'] = 't',
        ['Ｕ'] = 'U', ['ｕ'] = 'u',
        ['Ｖ'] = 'V', ['ｖ'] = 'v',
        ['Ｗ'] = 'W', ['ｗ'] = 'w',
        ['Ｘ'] = 'X', ['ｘ'] = 'x',
        ['Ｙ'] = 'Y', ['ｙ'] = 'y',
        ['Ｚ'] = 'Z', ['ｚ'] = 'z',

        // Full-width numbers
        ['０'] = '0', ['１'] = '1', ['２'] = '2', ['３'] = '3', ['４'] = '4',
        ['５'] = '5', ['６'] = '6', ['７'] = '7', ['８'] = '8', ['９'] = '9',

        // Mathematical symbols -> Latin
        ['ℂ'] = 'C',
        ['ℕ'] = 'N',
        ['ℙ'] = 'P',
        ['ℚ'] = 'Q',
        ['ℝ'] = 'R',
        ['ℤ'] = 'Z',
        ['ℯ'] = 'e',
        ['ℊ'] = 'g',
        ['ℴ'] = 'o',

        // Subscript/Superscript
        ['⁰'] = '0', ['¹'] = '1', ['²'] = '2', ['³'] = '3', ['⁴'] = '4',
        ['⁵'] = '5', ['⁶'] = '6', ['⁷'] = '7', ['⁸'] = '8', ['⁹'] = '9',
        ['₀'] = '0', ['₁'] = '1', ['₂'] = '2', ['₃'] = '3', ['₄'] = '4',
        ['₅'] = '5', ['₆'] = '6', ['₇'] = '7', ['₈'] = '8', ['₉'] = '9',
        ['ᵃ'] = 'a', ['ᵇ'] = 'b', ['ᶜ'] = 'c', ['ᵈ'] = 'd', ['ᵉ'] = 'e',
        ['ᶠ'] = 'f', ['ᵍ'] = 'g', ['ʰ'] = 'h', ['ⁱ'] = 'i', ['ʲ'] = 'j',
        ['ᵏ'] = 'k', ['ˡ'] = 'l', ['ᵐ'] = 'm', ['ⁿ'] = 'n', ['ᵒ'] = 'o',
        ['ᵖ'] = 'p', ['ʳ'] = 'r', ['ˢ'] = 's', ['ᵗ'] = 't', ['ᵘ'] = 'u',
        ['ᵛ'] = 'v', ['ʷ'] = 'w', ['ˣ'] = 'x', ['ʸ'] = 'y', ['ᶻ'] = 'z',

        // Look-alike symbols
        ['∅'] = '0', ['Ø'] = 'O', ['ø'] = 'o',
        ['ℓ'] = 'l', ['ı'] = 'i', ['ȷ'] = 'j',
        ['ʹ'] = '\'', ['ʻ'] = '\'', ['ʼ'] = '\'',
        ['˝'] = '"', ['ʺ'] = '"',
        ['–'] = '-', ['—'] = '-', ['‐'] = '-', ['‑'] = '-', ['‒'] = '-',
        ['⁄'] = '/', ['∕'] = '/',
        ['⋅'] = '.', ['·'] = '.', ['•'] = '.',

        // Special lookalikes
        ['ꓱ'] = 'E', ['ꓯ'] = 'A', ['ꓵ'] = 'U',
        ['ꓳ'] = 'O', ['ꓲ'] = 'I',
    };

    /// <summary>
    /// Normalize homoglyphs to ASCII
    /// </summary>
    /// <param name="input">Input text</param>
    /// <returns>Normalized text</returns>
    public static string Normalize(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        var sb = new StringBuilder(input.Length);

        foreach (var c in input)
        {
            sb.Append(HomoglyphMap.TryGetValue(c, out var replacement) ? replacement : c);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Check if input contains homoglyphs
    /// </summary>
    /// <param name="input">Input text</param>
    /// <returns>Whether homoglyphs are present</returns>
    public static bool ContainsHomoglyphs(string input)
    {
        if (string.IsNullOrEmpty(input))
            return false;

        foreach (var c in input)
        {
            if (HomoglyphMap.ContainsKey(c))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Counts the characters that stand in for a letter or a digit (a Cyrillic <c>а</c> for <c>a</c>, a full-width
    /// <c>ｏ</c> for <c>o</c>, a superscript <c>²</c> for <c>2</c>).
    /// </summary>
    /// <remarks>
    /// Characters that stand in only for punctuation — a middle dot or a bullet for a period, an en or em dash for a
    /// hyphen, a modifier apostrophe for a quote — are not counted: swapping punctuation hides no word, and these are
    /// ordinary text (U+00B7 is the standard Korean list separator). <see cref="Normalize"/> still maps them.
    /// <para>
    /// A Cyrillic or Greek letter counts only inside a word that also holds a basic Latin letter — the mixed-script
    /// shape of a spoofed word (<c>Ignоre</c> with a Cyrillic <c>о</c>). A word written wholly in Cyrillic or Greek is
    /// ordinary text, so Russian or Greek prose counts nothing. Full-width, mathematical, superscript and subscript
    /// look-alikes count wherever they appear.
    /// </para>
    /// </remarks>
    /// <param name="input">Input text</param>
    /// <returns>Count of letter and digit look-alikes</returns>
    public static int CountHomoglyphs(string input)
    {
        if (string.IsNullOrEmpty(input))
            return 0;

        var count = 0;
        var i = 0;
        while (i < input.Length)
        {
            if (!IsWordCharacter(input[i]))
            {
                i++;
                continue;
            }

            var start = i;
            var hasBasicLatin = false;
            while (i < input.Length && IsWordCharacter(input[i]))
            {
                hasBasicLatin |= char.IsAsciiLetter(input[i]);
                i++;
            }

            for (var j = start; j < i; j++)
            {
                var c = input[j];
                if (HomoglyphMap.TryGetValue(c, out var replacement)
                    && char.IsLetterOrDigit(replacement)
                    && (hasBasicLatin || !IsCyrillicOrGreek(c)))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static bool IsWordCharacter(char c) =>
        char.IsLetterOrDigit(c) || (HomoglyphMap.TryGetValue(c, out var replacement) && char.IsLetterOrDigit(replacement));

    private static bool IsCyrillicOrGreek(char c) =>
        c is >= 'Ͱ' and <= 'Ͽ' or >= 'Ѐ' and <= 'ӿ';

    /// <summary>
    /// Get homoglyph transformation details
    /// </summary>
    /// <param name="input">Input text</param>
    /// <returns>List of transformed characters</returns>
    public static IReadOnlyList<(char Original, char Replacement, int Position)> GetTransformations(
        string input)
    {
        if (string.IsNullOrEmpty(input))
            return [];

        var transformations = new List<(char, char, int)>();

        for (var i = 0; i < input.Length; i++)
        {
            if (HomoglyphMap.TryGetValue(input[i], out var replacement))
            {
                transformations.Add((input[i], replacement, i));
            }
        }

        return transformations;
    }
}
