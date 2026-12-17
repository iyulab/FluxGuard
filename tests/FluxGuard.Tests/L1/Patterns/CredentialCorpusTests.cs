using FluxGuard.L1.Patterns;
using FluxGuard.L1.Patterns.Generated;
using AwesomeAssertions;
using Xunit;

namespace FluxGuard.Tests.L1.Patterns;

/// <summary>
/// The secrets every secret detector in the ecosystem must find - <c>credential-samples.tsv</c>, kept byte for byte in
/// FluxCurator's tests too. <see cref="KnownMisses"/> lists the samples the gate's secret patterns do not find yet; it only
/// shrinks, and a sample that starts being found must leave it. <c>\n</c> in a sample stands for a line break.
/// </summary>
public class CredentialCorpusTests
{
    private static readonly HashSet<string> KnownMisses = new(StringComparer.Ordinal);

    public static TheoryData<string, string> Samples()
    {
        var data = new TheoryData<string, string>();
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "L1", "Patterns", "credential-samples.tsv")))
        {
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var parts = line.Split('\t', 2);
            data.Add(parts[0], parts[1].Replace("\\n", "\n", StringComparison.Ordinal));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Every_sample_is_found_by_a_secret_pattern_unless_it_is_a_known_miss(string kind, string text)
    {
        _ = kind;
        var patterns = PIIPatterns.GetSecretPatterns();

        var found = patterns.Any(p => PatternEngine.FirstValidMatch(p, text) is not null);

        found.Should().Be(!KnownMisses.Contains(text), $"«{text}» is {(KnownMisses.Contains(text) ? "listed" : "not listed")} as a known miss");
    }

    [Theory]
    [InlineData("Our token refresh runs every hour.")]
    [InlineData("Please read the password policy before you sign up.")]
    [InlineData("The cache key=user:123 holds the profile.")]
    [InlineData("Authorization: required for every call")]
    [InlineData("clone ssh://git@git.example.com/org/repo")]
    [InlineData("see https://user@example.com for details")]
    [InlineData("the API listens on https://api.example.com:8443/v1/users@me")]
    [InlineData("GET https://api.example.com/v1/search?q=token&page=2")]
    [InlineData("The client_secret field is required.")]
    public void Ordinary_text_about_secrets_is_not_a_secret(string text)
    {
        var hit = PIIPatterns.GetSecretPatterns().FirstOrDefault(p => PatternEngine.FirstValidMatch(p, text) is not null);

        hit.Should().BeNull($"«{text}» holds no secret, but {hit?.Name} matched it");
    }
}
