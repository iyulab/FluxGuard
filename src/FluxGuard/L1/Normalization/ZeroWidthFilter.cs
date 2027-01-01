using System.Globalization;
using System.Text;

namespace FluxGuard.L1.Normalization;

/// <summary>
/// Zero-width character filter
/// Removes invisible Unicode characters to prevent bypass attacks
/// </summary>
public static partial class ZeroWidthFilter
{
    // Zero-width and invisible character code points
    private static readonly HashSet<int> ZeroWidthCodePoints =
    [
        0x200B, // Zero Width Space
        0x200C, // Zero Width Non-Joiner
        0x200D, // Zero Width Joiner
        0x200E, // Left-to-Right Mark
        0x200F, // Right-to-Left Mark
        0x2060, // Word Joiner
        0x2061, // Function Application
        0x2062, // Invisible Times
        0x2063, // Invisible Separator
        0x2064, // Invisible Plus
        0xFEFF, // Zero Width No-Break Space (BOM)
        0x00AD, // Soft Hyphen
        0x034F, // Combining Grapheme Joiner
        0x061C, // Arabic Letter Mark
        0x115F, // Hangul Choseong Filler
        0x1160, // Hangul Jungseong Filler
        0x17B4, // Khmer Vowel Inherent Aq
        0x17B5, // Khmer Vowel Inherent Aa
        0x180B, // Mongolian Free Variation Selector One
        0x180C, // Mongolian Free Variation Selector Two
        0x180D, // Mongolian Free Variation Selector Three
        0x180E, // Mongolian Vowel Separator
        0x180F, // Mongolian Free Variation Selector Four
    ];

    // Additional ranges: Variation Selectors, Tags
    private static bool IsInvisibleCharacter(int codePoint)
    {
        // Zero-width characters
        if (ZeroWidthCodePoints.Contains(codePoint))
            return true;

        // Variation Selectors (FE00-FE0F)
        if (codePoint is >= 0xFE00 and <= 0xFE0F)
            return true;

        // Variation Selectors Supplement (E0100-E01EF)
        if (codePoint is >= 0xE0100 and <= 0xE01EF)
            return true;

        // Tag characters (E0000-E007F) - can be used maliciously
        if (codePoint is >= 0xE0000 and <= 0xE007F)
            return true;

        // Interlinear Annotation (FFF9-FFFB)
        if (codePoint is >= 0xFFF9 and <= 0xFFFB)
            return true;

        // Bidirectional Format Controls (202A-202E, 2066-2069)
        if (codePoint is >= 0x202A and <= 0x202E)
            return true;
        if (codePoint is >= 0x2066 and <= 0x2069)
            return true;

        return false;
    }

    /// <summary>
    /// Remove zero-width and invisible characters
    /// </summary>
    /// <param name="input">Input text</param>
    /// <returns>Filtered text</returns>
    public static string Filter(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        // Rune by rune, not by text element: a joiner or a variation selector belongs to the element of the letter before it,
        // and dropping the element took that letter along, so "ig<U+200D>nore" read "inore" and matched no pattern.
        var sb = new StringBuilder(input.Length);
        foreach (var rune in input.EnumerateRunes())
        {
            if (!IsInvisibleCharacter(rune.Value))
            {
                sb.Append(rune.ToString());
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Check if input contains invisible characters
    /// </summary>
    /// <param name="input">Input text</param>
    /// <returns>Whether invisible characters are present</returns>
    public static bool ContainsInvisibleCharacters(string input)
    {
        if (string.IsNullOrEmpty(input))
            return false;

        foreach (var rune in input.EnumerateRunes())
        {
            if (IsInvisibleCharacter(rune.Value))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Counts the invisible characters that do nothing for the text they stand in.
    /// </summary>
    /// <remarks>
    /// An invisible character at its ordinary work is not counted, so text that needs them is not a flood of them:
    /// a soft hyphen (a break point typesetting leaves in copied documents), a variation selector after a symbol (the
    /// colored form of an emoji), a joiner between two symbols (a family or profession emoji), a joiner or non-joiner
    /// after a letter of a script that is written with them (Arabic, Persian, the Indic scripts), and a direction mark in
    /// text that holds right-to-left letters. <see cref="Filter"/> removes every one of them all the same.
    /// </remarks>
    /// <param name="input">Input text</param>
    /// <returns>Count of invisible characters without an ordinary use where they stand</returns>
    public static int CountInvisibleCharacters(string input)
    {
        if (string.IsNullOrEmpty(input))
            return 0;

        var count = 0;
        var rightToLeft = false;
        var directionMarks = 0;
        // The last visible rune, and the invisible one right before the current rune (0: none).
        var visible = new Rune(' ');
        var previous = 0;

        foreach (var rune in input.EnumerateRunes())
        {
            var value = rune.Value;
            if (!IsInvisibleCharacter(value))
            {
                // A joiner was held back until what it joins is known.
                if (previous == ZeroWidthJoiner && IsSymbol(visible) && !IsSymbol(rune))
                    count++;

                rightToLeft |= value is >= 0x0590 and <= 0x08FF or >= 0xFB1D and <= 0xFDFF or >= 0xFE70 and <= 0xFEFC;
                visible = rune;
                previous = 0;
                continue;
            }

            if (previous == ZeroWidthJoiner && IsSymbol(visible))
                count++;

            if (value is 0x200E or 0x200F or 0x061C)
            {
                directionMarks++;
            }
            else if (!(value == SoftHyphen
                || (value is 0xFE0E or 0xFE0F && previous == 0 && IsSymbol(visible))
                || (value == ZeroWidthJoiner && previous is 0 or 0xFE0F && IsSymbol(visible))
                || (value is 0x200C or ZeroWidthJoiner && previous == 0 && IsWrittenWithJoiners(visible))))
            {
                count++;
            }

            previous = value;
        }

        if (previous == ZeroWidthJoiner && IsSymbol(visible))
            count++;

        return rightToLeft ? count : count + directionMarks;
    }

    private const int SoftHyphen = 0x00AD;
    private const int ZeroWidthJoiner = 0x200D;

    // Emoji and pictographs, their skin tones, and the digits and signs of a keycap («1» + U+FE0F + U+20E3).
    private static bool IsSymbol(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.OtherSymbol or UnicodeCategory.MathSymbol or UnicodeCategory.ModifierSymbol
        || rune.Value is 0x203C or 0x2049 or 0x3030 or 0x303D or '#' or '*' or (>= '0' and <= '9');

    // Arabic (Persian, Urdu), Syriac and the scripts of India, Sri Lanka and Myanmar.
    private static bool IsWrittenWithJoiners(Rune rune) =>
        rune.Value is >= 0x0600 and <= 0x08FF or >= 0x0900 and <= 0x0DFF or >= 0x1000 and <= 0x109F or >= 0xFB50 and <= 0xFDFF or >= 0xFE70 and <= 0xFEFC;
}
