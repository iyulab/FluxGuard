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
    private static readonly string[] SecretPatterns = ["PrivateKey", "APIKey", "Password", "JWT"];

    private static readonly HashSet<string> KnownMisses = new(StringComparer.Ordinal)
    {
        "postgres://app:fake-pass-01@db01:5432/app",
        "AWS_SECRET_ACCESS_KEY=fakeSecret0000",
        "Authorization: Bearer fake.jwt.payload-not-a-real-token",
        "Proxy-Authorization: Basic ZmFrZTpmYWtl",
        "secret_access_key=fakeSecretAccessKey/0000+0000",
        "git clone https://fake-token-000@git.example.com/org/repo",
        "login request body {\"username\":\"kim\",\"password\":\"Hunter2-xx\"}",
        "GET https://api.example.com/v1/users?access_token=fake-token-0000&page=2",
        "client_secret=fake-client-secret-0000",
        "access_key_id=FAKEACCESSKEY0000000",
        "redis://:r3d1s-fake@cache01:6379/0",
    };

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
        var patterns = PIIPatterns.GetPatterns().Where(p => SecretPatterns.Contains(p.Name)).ToList();

        var found = patterns.Any(p => p.Regex.IsMatch(text));

        found.Should().Be(!KnownMisses.Contains(text), $"«{text}» is {(KnownMisses.Contains(text) ? "listed" : "not listed")} as a known miss");
    }
}
