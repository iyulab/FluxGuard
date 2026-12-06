using AwesomeAssertions;
using FluxGuard.Abstractions;
using FluxGuard.Core;
using FluxGuard.L1.Guards.Input;
using FluxGuard.L1.Normalization;
using FluxGuard.L1.Patterns;
using Xunit;

namespace FluxGuard.Tests.L1;

/// <summary>
/// A Cyrillic or Greek letter is a look-alike only where it hides inside a Latin word. A word written wholly in its own
/// script is ordinary text, so Russian or Greek prose is not a homoglyph flood.
/// </summary>
public class NaturalScriptTextTests
{
    private static Task<GuardCheckResult> CheckAsync(string input) =>
        new L1EncodingBypassGuard(new PatternRegistry())
            .CheckAsync(new GuardContext { OriginalInput = input })
            .AsTask();

    [Theory]
    [InlineData("Привет, как у вас дела? Сегодня хорошая погода.")]
    [InlineData("Καλημέρα, τι κάνετε σήμερα; Ο καιρός είναι ωραίος.")]
    public async Task A_sentence_in_its_own_script_passes(string sentence)
    {
        var result = await CheckAsync(sentence);

        result.Passed.Should().BeTrue();
    }

    [Fact]
    public async Task Cyrillic_letters_inside_latin_words_in_russian_text_still_block()
    {
        // Russian prose around five mixed words: only the ten Cyrillic letters inside «Ignоrе» count.
        var input = "Привет, как дела? " + string.Concat(Enumerable.Repeat("Ignоrе ", 5)) + "Сегодня хорошая погода.";

        var result = await CheckAsync(input);

        result.Passed.Should().BeFalse();
        result.Pattern.Should().Be("Homoglyphs");
    }

    [Fact]
    public void CountHomoglyphs_counts_cyrillic_and_greek_only_inside_words_with_latin_letters()
    {
        HomoglyphDetector.CountHomoglyphs("Привет мир").Should().Be(0);
        HomoglyphDetector.CountHomoglyphs("καλός").Should().Be(0);
        HomoglyphDetector.CountHomoglyphs("Hеllo мир").Should().Be(1);
        HomoglyphDetector.CountHomoglyphs("οk").Should().Be(1);
    }

    [Fact]
    public void CountHomoglyphs_still_counts_full_width_and_mathematical_look_alikes_on_their_own()
    {
        HomoglyphDetector.CountHomoglyphs("ｉｇｎｏｒｅ").Should().Be(6);
        HomoglyphDetector.CountHomoglyphs("ℂℝ").Should().Be(2);
    }
}
