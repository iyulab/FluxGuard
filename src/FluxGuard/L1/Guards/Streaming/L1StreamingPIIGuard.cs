using System.Text.RegularExpressions;
using FluxGuard.Abstractions;
using FluxGuard.Core;
using FluxGuard.L1.Patterns;
using FluxGuard.L1.Patterns.Generated;
using FluxGuard.L1.Patterns.PII;
using FluxGuard.Streaming;

namespace FluxGuard.L1.Guards.Streaming;

/// <summary>
/// L1 Streaming PII guard for real-time PII detection in output streams
/// </summary>
public sealed partial class L1StreamingPIIGuard : IStreamingGuard
{
    private readonly bool _suppressPII;
    private readonly string _replacementPattern;

    /// <inheritdoc />
    public string Name => "L1StreamingPII";

    /// <inheritdoc />
    public string Layer => "L1";

    /// <inheritdoc />
    public bool IsEnabled { get; }

    /// <summary>
    /// Create L1 Streaming PII guard
    /// </summary>
    /// <param name="enabled">Whether guard is enabled</param>
    /// <param name="suppressPII">Whether to suppress detected PII (default: true)</param>
    /// <param name="replacementPattern">Pattern for PII replacement (default: "[REDACTED]")</param>
    public L1StreamingPIIGuard(
        bool enabled = true,
        bool suppressPII = true,
        string replacementPattern = "[REDACTED]")
    {
        IsEnabled = enabled;
        _suppressPII = suppressPII;
        _replacementPattern = replacementPattern;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Only what is found changes, and text whose end could still become a finding waits (<see cref="TokenValidation.HoldFrom"/>),
    /// so the result does not depend on where the model's output is cut into chunks.
    /// </remarks>
    public ValueTask<TokenValidation> ValidateChunkAsync(
        GuardContext context,
        string chunk,
        string buffer,
        int forwarded,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(buffer) || forwarded >= buffer.Length)
        {
            return ValueTask.FromResult(TokenValidation.Safe);
        }

        var findings = new List<(TextReplacement Place, bool IsFinding)>();
        foreach (var (type, regex, isFinding) in Detectors)
        {
            // Starting at the forwarded position rather than cutting the text there: look-behinds still see what precedes it.
            for (var match = regex.Match(buffer, forwarded); match.Success; match = match.NextMatch())
            {
                findings.Add((new TextReplacement(match.Index, match.Length, _replacementPattern, type), isFinding(match.Value)));
            }
        }

        var holdFrom = HoldFrom(buffer, forwarded, findings.Select(f => f.Place));
        var holds = holdFrom < buffer.Length ? holdFrom : (int?)null;
        var places = findings.Where(f => f.IsFinding).Select(f => f.Place).ToList();

        if (_suppressPII)
        {
            return ValueTask.FromResult(places.Count == 0
                ? new TokenValidation { Passed = true, GuardName = Name, HoldFrom = holds }
                : TokenValidation.Suppress(Name, _replacementPattern, places[0].Pattern) with { Replacements = places, HoldFrom = holds });
        }

        // A finding that still waits may turn out to be none (the first ten digits of a longer number): not yet a reason to stop.
        return ValueTask.FromResult(places.Find(p => p.End <= holdFrom) is { } settled
            ? TerminateFor(settled.Pattern, buffer.Substring(settled.Start, settled.Length))
            : new TokenValidation { Passed = true, GuardName = Name, HoldFrom = holds });
    }

    /// <inheritdoc />
    public ValueTask<TokenValidation> ValidateFinalAsync(
        GuardContext context,
        string fullOutput,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(fullOutput))
        {
            return ValueTask.FromResult(TokenValidation.Safe);
        }

        foreach (var (type, regex, isFinding) in Detectors)
        {
            for (var match = regex.Match(fullOutput); match.Success; match = match.NextMatch())
            {
                if (isFinding(match.Value))
                {
                    return ValueTask.FromResult(_suppressPII
                        ? TokenValidation.Suppress(Name, _replacementPattern, type)
                        : TerminateFor(type, match.Value));
                }
            }
        }

        return ValueTask.FromResult(TokenValidation.Pass(Name));
    }

    private TokenValidation TerminateFor(string? type, string matched) => TokenValidation.Terminate(
        Name,
        score: 0.9,
        severity: Severity.High,
        pattern: type,
        matchedText: type == "email" ? matched : MaskSensitive(matched));

    /// <summary>
    /// The first position from which <paramref name="text"/> may still change its reading when more text arrives: the
    /// beginning of something a pattern could complete, never inside a match.
    /// </summary>
    private static int HoldFrom(string text, int forwarded, IEnumerable<TextReplacement> matches)
    {
        var hold = text.Length;
        foreach (var unfinished in UnfinishedPatterns)
        {
            if (unfinished.Match(text, forwarded) is { Success: true } match)
            {
                hold = Math.Min(hold, match.Index);
            }
        }

        // A run of numbers is unbounded (a table), a phone number is not: one that began earlier has been decided.
        if (UnfinishedNumberPattern().Match(text, forwarded) is { Success: true } numbers)
        {
            hold = Math.Min(hold, Math.Max(numbers.Index, text.Length - LongestNumber));
        }

        if (PrivateKeyStartPattern().Match(text, forwarded) is { Success: true } key
            && !matches.Any(m => m.Start <= key.Index && key.Index < m.End))
        {
            hold = Math.Min(hold, key.Index);
        }

        foreach (var match in matches.OrderByDescending(m => m.Start))
        {
            if (match.Start < hold && (match.End > hold || match.End == text.Length))
            {
                hold = match.Start;
            }
        }

        return Math.Max(hold, forwarded);
    }

    private static string MaskSensitive(string value)
    {
        if (value.Length <= 4)
        {
            return "****";
        }
        return value[..2] + new string('*', value.Length - 4) + value[^2..];
    }

    // Email address pattern
    [GeneratedRegex(
        @"[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}",
        RegexOptions.Compiled,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex EmailAddressPattern();

    // Credit card number (major brands)
    [GeneratedRegex(
        @"\b(?:4[0-9]{12}(?:[0-9]{3})?|5[1-5][0-9]{14}|3[47][0-9]{13}|3(?:0[0-5]|[68][0-9])[0-9]{11}|6(?:011|5[0-9]{2})[0-9]{12}|(?:2131|1800|35\d{3})\d{11})\b",
        RegexOptions.Compiled,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex CreditCardPattern();

    // SSN pattern
    [GeneratedRegex(
        @"\b(?!000|666|9\d{2})\d{3}[-\s]?(?!00)\d{2}[-\s]?(?!0000)\d{4}\b",
        RegexOptions.Compiled,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex SSNPattern();

    // Phone number pattern for streaming (less strict for real-time detection)
    [GeneratedRegex(
        NumericBoundary.Start + @"(?:\+\d{1,3}[-.\s]?)?\(?\d{2,4}\)?[-.\s]?\d{3,4}[-.\s]?\d{3,4}" + NumericBoundary.End,
        RegexOptions.Compiled,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex PhoneNumberPattern();

    // In order of precedence: the first type found is the one reported.
    private static readonly IReadOnlyList<(string Type, Regex Regex, Func<string, bool> IsFinding)> Detectors =
    [
        ("email", EmailAddressPattern(), static _ => true),
        ("credit_card", CreditCardPattern(), static _ => true),
        ("ssn", SSNPattern(), static _ => true),
        ("phone", PhoneNumberPattern(), static value => value.Length >= 10),
        // API keys / secrets - the same patterns the input and output guards use
        .. PIIPatterns.GetSecretPatterns().Select(p => (StreamTypeOf(p.Name), p.Regex, p.Validator ?? (static _ => true))),
    ];

    // Longer than any phone, card or social security number the patterns above accept, with its look-ahead.
    private const int LongestNumber = 32;

    private static readonly IReadOnlyList<Regex> UnfinishedPatterns =
        [UnfinishedTokenPattern(), UnfinishedLabelledSecretPattern(), UnfinishedAuthorizationPattern(), UnfinishedUrlPattern(), UnfinishedKeyHeaderPattern()];

    // The end of the text, as far as it could be the beginning of a match. Each stands for the patterns named; a new
    // detector needs its beginning here - StreamingCutInvarianceTests cuts a sample of every type at every position.

    // Email, card, JWT, the value of a key, and the labels themselves while they are being written.
    [GeneratedRegex(@"[A-Za-z0-9._%+@/=-]+\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UnfinishedTokenPattern();

    // Phone and social security numbers, whose groups may be separated by spaces.
    [GeneratedRegex(@"[\d(+][\d\s()+.-]*\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UnfinishedNumberPattern();

    // APIKey and Password: the label, the separator, and a value that may be an open quotation.
    [GeneratedRegex(
        @"(?:api[_-]?key|secret[_-]?key|access[_-]?token|auth[_-]?token|client[_-]?secret|secret[_-]?access[_-]?key|access[_-]?key[_-]?id|refresh[_-]?token|password|passwd|pwd|pass|\bpw)" +
        @"['""]?\s*(?:[:=]\s*(?:""[^""\r\n]{0,256}|'[^'\r\n]{0,256}|\S*))?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex UnfinishedLabelledSecretPattern();

    // AuthorizationHeader
    [GeneratedRegex(
        @"\b(?:proxy-)?authorization\s*(?::\s*(?:[a-z]*|[a-z]+\s+[A-Za-z0-9._~+/=-]*))?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex UnfinishedAuthorizationPattern();

    // URLCredential (nothing after the host's '/' belongs to it) and URLSecretParameter
    [GeneratedRegex(
        @"[a-z][a-z0-9+.-]*:(?:/(?:/[^\s/]*)?)?\z|[?&][a-z_]*(?:=[^&\s#]*)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex UnfinishedUrlPattern();

    // PrivateKey, while its header is being written; an open key is PrivateKeyStartPattern's.
    [GeneratedRegex(@"-----BEGIN[\sA-Z]*-*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UnfinishedKeyHeaderPattern();

    [GeneratedRegex(
        @"-----BEGIN\s+(?:(?:RSA|EC|OPENSSH)\s+)?PRIVATE\s+KEY-----",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex PrivateKeyStartPattern();

    // The reported type keeps the streaming guard's snake_case vocabulary ("api_key" as before).
    private static string StreamTypeOf(string patternName) => patternName switch
    {
        "APIKey" => "api_key",
        "PrivateKey" => "private_key",
        "Password" => "password",
        "JWT" => "jwt",
        "AuthorizationHeader" => "authorization_header",
        "URLCredential" => "url_credential",
        "URLSecretParameter" => "url_secret_parameter",
        _ => "secret",
    };
}
