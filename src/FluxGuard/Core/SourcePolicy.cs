namespace FluxGuard.Core;

/// <summary>
/// What the application relaxes for one <see cref="GuardInputSource"/>; configured with
/// <see cref="FluxGuardBuilder.ForSource"/>. Everything not named here judges that source as it judges any other.
/// </summary>
public sealed class SourcePolicy
{
    private readonly HashSet<string> _skippedGuards = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ignoredPatterns = new(StringComparer.Ordinal);

    internal SourcePolicy()
    {
    }

    internal IReadOnlySet<string> SkippedGuards => _skippedGuards;

    internal IReadOnlySet<string> IgnoredPatterns => _ignoredPatterns;

    /// <summary>Does not run the guard named <paramref name="guardName"/> (its <c>Name</c>) on text from this source.</summary>
    /// <param name="guardName">The guard's name, as reported in <see cref="TriggeredGuard.GuardName"/>.</param>
    /// <returns>This policy.</returns>
    public SourcePolicy Skip(string guardName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(guardName);
        _skippedGuards.Add(guardName);
        return this;
    }

    /// <summary>
    /// Does not match the pattern named <paramref name="patternName"/> (or with that id) on text from this source. The pattern
    /// is left out before matching, so another pattern that matches the same text is still found.
    /// </summary>
    /// <param name="patternName">The pattern's name, as reported in <see cref="TriggeredGuard.Pattern"/>, or its id.</param>
    /// <returns>This policy.</returns>
    public SourcePolicy Ignore(string patternName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(patternName);
        _ignoredPatterns.Add(patternName);
        return this;
    }
}
