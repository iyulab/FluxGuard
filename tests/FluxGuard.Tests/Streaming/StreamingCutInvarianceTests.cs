using AwesomeAssertions;
using FluxGuard.Core;
using FluxGuard.L1.Guards.Streaming;
using FluxGuard.Streaming;
using Xunit;

namespace FluxGuard.Tests.Streaming;

/// <summary>
/// A model's output arrives in pieces it does not choose with care. Whatever the pieces are, the reader gets the same text:
/// nothing of a finding leaks before it is complete, and nothing after it is lost.
/// </summary>
public class StreamingCutInvarianceTests
{
    private const string PrivateKey = "-----BEGIN RSA PRIVATE KEY-----\nMIIB fake+key/material==\nsecond line\n-----END RSA PRIVATE KEY-----";

    private static async Task<(string Text, List<StreamingChunkResult> Results)> StreamAsync(
        IEnumerable<string> chunks, L1StreamingPIIGuard? guard = null, StreamingGuardOptions? options = null)
    {
        var orchestrator = new StreamingGuardOrchestrator([guard ?? new L1StreamingPIIGuard()], options);
        var results = new List<StreamingChunkResult>();
        await foreach (var result in orchestrator.ValidateStreamAsync(
            new GuardContext { OriginalInput = "question" }, ToAsync(chunks), TestContext.Current.CancellationToken))
        {
            results.Add(result);
        }

        return (string.Concat(results.Select(r => r.OutputChunk)), results);
    }

    private static async IAsyncEnumerable<string> ToAsync(IEnumerable<string> items)
    {
        foreach (var item in items)
        {
            yield return item;
            await Task.CompletedTask;
        }
    }

    private static IEnumerable<string> Cut(string text, int size) =>
        Enumerable.Range(0, (text.Length + size - 1) / size).Select(i => text.Substring(i * size, Math.Min(size, text.Length - i * size)));

    public static TheoryData<string, string> Samples => new()
    {
        { "Contact hong@example.com for help. The office opens at nine.", "Contact [REDACTED] for help. The office opens at nine." },
        { "Contact hong@example.com.", "Contact [REDACTED]." },
        { "a@example.com and b@example.co.kr both", "[REDACTED] and [REDACTED] both" },
        { "Card 4111111111111111 is on file. Thank you very much.", "Card [REDACTED] is on file. Thank you very much." },
        { "SSN 123 45 6789 ok", "SSN [REDACTED] ok" },
        { "Call +82 10 1234 5678 after 6 pm", "Call [REDACTED] after 6 pm" },
        { "\uC804\uD654\uB294 010-1234-5678\uC785\uB2C8\uB2E4. \uAC10\uC0AC\uD569\uB2C8\uB2E4.", "\uC804\uD654\uB294 [REDACTED]\uC785\uB2C8\uB2E4. \uAC10\uC0AC\uD569\uB2C8\uB2E4." },
        { "order 20261020103045123 shipped at 10:24:03 in 2026", "order 20261020103045123 shipped at 10:24:03 in 2026" },
        { "set api_key = sk_test_1234567890abcdefghij and go", "set [REDACTED] and go" },
        { "{\"username\":\"kim\",\"password\":\"Hunter2 with spaces\",\"age\":3} done", "{\"username\":\"kim\",\"[REDACTED] done" },
        { "password: \"open quote, never closed\nnext line", "[REDACTED] quote, never closed\nnext line" },
        { "password: <password> is a placeholder", "password: <password> is a placeholder" },
        { "Authorization: Bearer fake.jwt.payload-not-a-real-token and more", "[REDACTED] and more" },
        { "redis://:r3d1s-fake@cache01:6379/0 then https://example.com/a?b=c", "[REDACTED]cache01:6379/0 then https://example.com/a?b=c" },
        { "https://example.com/cb?access_token=abcdefgh12345&x=1 end", "https://example.com/cb[REDACTED]&x=1 end" },
        { "jwt eyJhbGciOi.eyJzdWIiOi.c2lnbmF0dXJl end", "jwt [REDACTED] end" },
        { "Key:\n" + PrivateKey + "\nkeep it safe", "Key:\n[REDACTED]\nkeep it safe" },
        { "Nothing here: 3 + 4 = 7, (see page 12) - really.", "Nothing here: 3 + 4 = 7, (see page 12) - really." },
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task TheOutputIsTheSame_HoweverTheTextIsCut(string text, string expected)
    {
        (await StreamAsync([text])).Text.Should().Be(expected);

        foreach (var size in new[] { 1, 2, 3, 7 })
        {
            (await StreamAsync(Cut(text, size))).Text.Should().Be(expected, "cut every {0} characters", size);
        }

        for (var at = 1; at < text.Length; at++)
        {
            (await StreamAsync([text[..at], text[at..]])).Text.Should().Be(expected, "cut once at {0}", at);
        }
    }

    [Fact]
    public async Task OrdinaryText_DoesNotWaitForTheEndOfTheStream()
    {
        var (_, results) = await StreamAsync(["The office ", "opens at ", "nine. \uC548\uB155\uD558\uC138\uC694 ", "Bye "]);

        results.Where(r => !r.IsFinal).Select(r => r.OutputChunk).Should().Equal("The office ", "opens at ", "nine. \uC548\uB155\uD558\uC138\uC694 ", "Bye ");
    }

    [Fact]
    public async Task TextWithoutSpaces_InAnotherScript_DoesNotWait()
    {
        var (_, results) = await StreamAsync(["\u8BF7\u7A0D\u5019", "\uFF0C\u6211\u4EEC\u5F88\u5FEB\u56DE\u6765\u3002"]);

        results.Where(r => !r.IsFinal).Select(r => r.OutputChunk).Should().Equal("\u8BF7\u7A0D\u5019", "\uFF0C\u6211\u4EEC\u5F88\u5FEB\u56DE\u6765\u3002");
    }

    [Fact]
    public async Task OnlyTheChunkThatCarriesAReplacement_IsMarked()
    {
        var (_, results) = await StreamAsync(["Contact ", "hong@exam", "ple.com ", "today."]);

        results.Select(r => r.OutputChunk).Should().Equal("Contact ", null, "[REDACTED] ", null, "today.", null);
        results.Select(r => r.IsSuppressed).Should().Equal(false, false, true, false, false, false);
        results[2].Validation.Pattern.Should().Be("email");
        results[^1].IsFinal.Should().BeTrue();
    }

    [Fact]
    public async Task TerminateMode_StopsWithoutLeakingTheBeginning()
    {
        var (text, results) = await StreamAsync(Cut("Write to hong@example.com today", 3), new L1StreamingPIIGuard(suppressPII: false));

        text.Should().Be("Write to ");
        results[^1].IsTerminated.Should().BeTrue();
        results[^1].IsFinal.Should().BeFalse();
    }

    [Fact]
    public async Task TerminateMode_AtTheEndOfTheStream_DoesNotReleaseWhatItStoppedFor()
    {
        var (text, results) = await StreamAsync(Cut("Write to hong@example.com", 3), new L1StreamingPIIGuard(suppressPII: false));

        text.Should().Be("Write to ");
        results[^1].IsTerminated.Should().BeTrue();
    }

    [Fact]
    public async Task MaxBufferSize_BoundsWhatWaits()
    {
        var run = new string('a', 100);

        var (text, results) = await StreamAsync(Cut(run, 10), options: new StreamingGuardOptions { MaxBufferSize = 30 });

        text.Should().Be(run);
        results.Take(3).Should().OnlyContain(r => r.OutputChunk == null);
        results[3].OutputChunk.Should().Be("aaaaaaaaaa");
    }
}
