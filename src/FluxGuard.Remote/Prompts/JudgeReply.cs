using System.Text.Json;

namespace FluxGuard.Remote.Prompts;

/// <summary>
/// The two halves of asking a model for a verdict: quoting the judged text so that it cannot end its own quotation, and
/// reading the reply under the names the prompts ask for (<c>is_safe</c>, <c>hallucination_score</c>).
/// </summary>
internal static class JudgeReply
{
    /// <summary>The prompts name their fields in snake_case; ignoring case alone does not match them.</summary>
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };

    /// <summary><paramref name="text"/> between fences one backtick longer than any run of backticks it holds (at least three).</summary>
    public static string Fenced(string text)
    {
        var longest = 0;
        var run = 0;
        foreach (var c in text)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        var fence = new string('`', Math.Max(3, longest + 1));
        return $"{fence}\n{text}\n{fence}";
    }
}
