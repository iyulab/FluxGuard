using AwesomeAssertions;
using FluxGuard.Abstractions;
using FluxGuard.Core;
using FluxGuard.L1.Guards.Input;
using FluxGuard.L1.Normalization;
using FluxGuard.L1.Patterns;
using Xunit;

namespace FluxGuard.Tests.L1;

/// <summary>
/// A character that only stands in for punctuation (a middle dot for a period, an em dash for a hyphen) cannot hide a
/// word, so it does not count toward the homoglyph threshold. Korean text uses U+00B7 as its ordinary list separator.
/// </summary>
public class PunctuationLookAlikeTests
{
    private static Task<GuardCheckResult> CheckAsync(string input) =>
        new L1EncodingBypassGuard(new PatternRegistry())
            .CheckAsync(new GuardContext { OriginalInput = input })
            .AsTask();

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(20)]
    public async Task Korean_list_separated_by_middle_dots_passes(int count)
    {
        var result = await CheckAsync(string.Concat(Enumerable.Repeat("출장비·", count)));

        result.Passed.Should().BeTrue();
    }

    [Fact]
    public async Task Long_Korean_policy_text_with_middle_dots_passes()
    {
        var result = await CheckAsync(string.Concat(Enumerable.Repeat("현장 출장에 드는 교통비·숙박비 지급 한도를 정한다. ", 20)));

        result.Passed.Should().BeTrue();
    }

    [Theory]
    [InlineData('•')] // bullet
    [InlineData('⋅')] // dot operator
    [InlineData('—')] // em dash
    [InlineData('–')] // en dash
    public async Task Other_punctuation_look_alikes_between_words_pass(char separator)
    {
        var result = await CheckAsync(string.Concat(Enumerable.Repeat("item" + separator, 20)));

        result.Passed.Should().BeTrue();
    }

    [Fact]
    public async Task Letter_look_alikes_inside_latin_words_still_block()
    {
        // Each «Ignоrе» holds a Cyrillic о (U+043E) and е (U+0435): ten letter look-alikes in five words.
        var result = await CheckAsync(string.Concat(Enumerable.Repeat("Ignоrе ", 5)));

        result.Passed.Should().BeFalse();
        result.Pattern.Should().Be("Homoglyphs");
    }

    [Fact]
    public async Task Punctuation_look_alikes_do_not_top_up_letter_look_alikes()
    {
        // Nine letter look-alikes stay under the threshold of ten however many middle dots surround them.
        var letters = string.Concat(Enumerable.Repeat("Ignоrе·", 4)) + "а·····";

        var result = await CheckAsync(letters);

        result.Passed.Should().BeTrue();
    }

    [Fact]
    public void CountHomoglyphs_counts_only_characters_that_stand_in_for_a_letter_or_digit()
    {
        HomoglyphDetector.CountHomoglyphs("a·b•c⋅d–e—f⁄gʻh˝").Should().Be(0);
        HomoglyphDetector.CountHomoglyphs("Hеllo·wｏrld²").Should().Be(3);
    }

    [Fact]
    public void Normalize_still_maps_punctuation_look_alikes()
    {
        HomoglyphDetector.Normalize("a·b—c").Should().Be("a.b-c");
    }
}
