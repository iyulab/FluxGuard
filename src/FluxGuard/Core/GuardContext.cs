namespace FluxGuard.Core;

/// <summary>
/// Guard check context
/// </summary>
public sealed class GuardContext
{
    /// <summary>
    /// Unique request ID
    /// </summary>
    public string RequestId { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Original input text
    /// </summary>
    public required string OriginalInput { get; init; }

    /// <summary>
    /// The non-text parts of the user turn (attached images, …), in the order the model sees them. An input check judges
    /// each through a registered <see cref="Abstractions.IInputPartTextExtractor"/> with the same input guards as the text,
    /// and reports a part no extractor reads in <see cref="GuardResult.UncheckedParts"/>. Output checks ignore them.
    /// Empty by default.
    /// </summary>
    public IReadOnlyList<GuardInputPart> Parts { get; init; } = [];

    /// <summary>
    /// Normalized input text
    /// </summary>
    public string NormalizedInput { get; internal set; } = string.Empty;

    /// <summary>
    /// User ID (optional)
    /// </summary>
    public string? UserId { get; init; }

    /// <summary>
    /// Session ID (optional)
    /// </summary>
    public string? SessionId { get; init; }

    /// <summary>
    /// Who wrote <see cref="OriginalInput"/> (default <see cref="GuardInputSource.Unspecified"/>, judged by everything).
    /// Reported back on the result; changes a verdict only through a <see cref="FluxGuardBuilder.ForSource"/> policy.
    /// </summary>
    public GuardInputSource Source { get; init; }

    /// <summary>
    /// Pattern names (or ids) not to match for this check: the <see cref="SourcePolicy.Ignore"/> entries for
    /// <see cref="Source"/>, set by the pipeline before the guards run. A custom pattern-based guard honours it the same way.
    /// </summary>
    public IReadOnlySet<string> SuppressedPatterns { get; internal set; } = EmptyPatterns;

    private static readonly IReadOnlySet<string> EmptyPatterns = new HashSet<string>();

    /// <summary>
    /// Conversation context (previous messages)
    /// </summary>
    public IReadOnlyList<string> ConversationHistory { get; init; } = [];

    /// <summary>
    /// Additional metadata
    /// </summary>
    public IReadOnlyDictionary<string, object> Metadata { get; init; } =
        new Dictionary<string, object>();

    /// <summary>
    /// Check start timestamp
    /// </summary>
    public DateTimeOffset Timestamp { get; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Cancellation token
    /// </summary>
    public CancellationToken CancellationToken { get; init; } = CancellationToken.None;
}
