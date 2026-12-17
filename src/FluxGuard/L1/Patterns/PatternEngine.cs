using System.Text.RegularExpressions;
using FluxGuard.Abstractions;
using FluxGuard.Core;

namespace FluxGuard.L1.Patterns;

/// <summary>
/// Pattern matching engine
/// High-performance regex-based pattern detection
/// </summary>
/// <remarks>
/// Each pattern's <see cref="Regex"/> carries its own match timeout (the built-in patterns are source-generated with
/// one second). A pattern that times out is reported as a <see cref="PatternMatch.TimedOut"/> match, or as a match by
/// <see cref="IsMatch"/>, rather than skipped.
/// </remarks>
public sealed class PatternEngine
{
    private readonly IPatternRegistry _registry;

    /// <summary>
    /// Creates an engine over the patterns in <paramref name="registry"/>.
    /// </summary>
    public PatternEngine(IPatternRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
    }

    /// <summary>
    /// Perform pattern matching on text
    /// </summary>
    /// <param name="input">Text to check</param>
    /// <param name="category">Pattern category</param>
    /// <returns>List of matches</returns>
    public IReadOnlyList<PatternMatch> Match(string input, string category) => Match(input, category, null);

    /// <summary>As <see cref="Match(string, string)"/>, leaving out the patterns whose name or id is in <paramref name="excludedPatterns"/>.</summary>
    /// <param name="input">Text to check</param>
    /// <param name="category">Pattern category</param>
    /// <param name="excludedPatterns">Pattern names or ids not to match (null or empty: none).</param>
    public IReadOnlyList<PatternMatch> Match(string input, string category, IReadOnlySet<string>? excludedPatterns)
    {
        if (string.IsNullOrEmpty(input) || !_registry.HasCategory(category))
            return [];

        var patterns = _registry.GetPatterns(category);
        var matches = new List<PatternMatch>();

        foreach (var pattern in patterns)
        {
            if (IsExcluded(pattern, excludedPatterns))
                continue;

            try
            {
                var regexMatches = pattern.Regex.Matches(input);

                foreach (Match match in regexMatches)
                {
                    if (!IsValid(pattern, match))
                        continue;

                    matches.Add(new PatternMatch
                    {
                        PatternId = pattern.Id,
                        PatternName = pattern.Name,
                        MatchedText = match.Value,
                        StartIndex = match.Index,
                        Length = match.Length,
                        Confidence = pattern.Confidence,
                        Severity = pattern.Severity
                    });
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // A timed-out pattern is reported as a medium-severity match, not skipped: an input crafted to
                // stall a pattern must not pass as clean.
                matches.Add(new PatternMatch
                {
                    PatternId = pattern.Id,
                    PatternName = pattern.Name,
                    MatchedText = "[TIMEOUT]",
                    StartIndex = 0,
                    Length = 0,
                    Confidence = 0.5,
                    Severity = Severity.Medium,
                    TimedOut = true
                });
            }
        }

        return matches;
    }

    /// <summary>
    /// Perform pattern matching across all categories
    /// </summary>
    /// <param name="input">Text to check</param>
    /// <returns>Matches by category</returns>
    public IReadOnlyDictionary<string, IReadOnlyList<PatternMatch>> MatchAll(string input)
    {
        if (string.IsNullOrEmpty(input))
            return new Dictionary<string, IReadOnlyList<PatternMatch>>();

        var allPatterns = _registry.GetAllPatterns();
        var results = new Dictionary<string, IReadOnlyList<PatternMatch>>();

        foreach (var category in allPatterns.Keys)
        {
            var matches = Match(input, category);
            if (matches.Count > 0)
            {
                results[category] = matches;
            }
        }

        return results;
    }

    /// <summary>
    /// Check if any pattern matches (fast check)
    /// </summary>
    /// <param name="input">Text to check</param>
    /// <param name="category">Pattern category</param>
    /// <returns>Whether any pattern matches</returns>
    public bool IsMatch(string input, string category)
    {
        if (string.IsNullOrEmpty(input) || !_registry.HasCategory(category))
            return false;

        var patterns = _registry.GetPatterns(category);

        foreach (var pattern in patterns)
        {
            try
            {
                if (FirstValidMatch(pattern, input) is not null)
                    return true;
            }
            catch (RegexMatchTimeoutException)
            {
                // Timeout is treated as potential threat
                return true;
            }
        }

        return false;
    }

    private static bool IsExcluded(PatternDefinition pattern, IReadOnlySet<string>? excluded) =>
        excluded is { Count: > 0 } && (excluded.Contains(pattern.Name) || excluded.Contains(pattern.Id));

    private static bool IsValid(PatternDefinition pattern, Match match) =>
        pattern.Validator is not { } validator || validator(match.Value);

    /// <summary>The first match of <paramref name="pattern"/> its validator accepts, or null.</summary>
    internal static Match? FirstValidMatch(PatternDefinition pattern, string input)
    {
        for (var match = pattern.Regex.Match(input); match.Success; match = match.NextMatch())
        {
            if (IsValid(pattern, match))
                return match;
        }

        return null;
    }

    /// <summary>
    /// Get first matching pattern
    /// </summary>
    /// <param name="input">Text to check</param>
    /// <param name="category">Pattern category</param>
    /// <returns>First match (null if none)</returns>
    public PatternMatch? FirstMatch(string input, string category) => FirstMatch(input, category, null);

    /// <summary>As <see cref="FirstMatch(string, string)"/>, leaving out the patterns whose name or id is in <paramref name="excludedPatterns"/>.</summary>
    /// <param name="input">Text to check</param>
    /// <param name="category">Pattern category</param>
    /// <param name="excludedPatterns">Pattern names or ids not to match (null or empty: none).</param>
    public PatternMatch? FirstMatch(string input, string category, IReadOnlySet<string>? excludedPatterns)
    {
        if (string.IsNullOrEmpty(input) || !_registry.HasCategory(category))
            return null;

        var patterns = _registry.GetPatterns(category);

        foreach (var pattern in patterns)
        {
            if (IsExcluded(pattern, excludedPatterns))
                continue;

            try
            {
                var match = FirstValidMatch(pattern, input);
                if (match is not null)
                {
                    return new PatternMatch
                    {
                        PatternId = pattern.Id,
                        PatternName = pattern.Name,
                        MatchedText = match.Value,
                        StartIndex = match.Index,
                        Length = match.Length,
                        Confidence = pattern.Confidence,
                        Severity = pattern.Severity
                    };
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return new PatternMatch
                {
                    PatternId = pattern.Id,
                    PatternName = pattern.Name,
                    MatchedText = "[TIMEOUT]",
                    StartIndex = 0,
                    Length = 0,
                    Confidence = 0.5,
                    Severity = Severity.Medium,
                    TimedOut = true
                };
            }
        }

        return null;
    }
}

/// <summary>
/// Pattern match result
/// </summary>
public sealed record PatternMatch
{
    /// <summary>Pattern ID</summary>
    public required string PatternId { get; init; }

    /// <summary>Pattern name</summary>
    public required string PatternName { get; init; }

    /// <summary>Matched text</summary>
    public required string MatchedText { get; init; }

    /// <summary>Start index</summary>
    public required int StartIndex { get; init; }

    /// <summary>Match length</summary>
    public required int Length { get; init; }

    /// <summary>Confidence score</summary>
    public double Confidence { get; init; }

    /// <summary>Severity</summary>
    public Severity Severity { get; init; }

    /// <summary>Whether timeout occurred</summary>
    public bool TimedOut { get; init; }
}
