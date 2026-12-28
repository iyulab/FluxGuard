using FluxGuard.Core;

namespace FluxGuard.Streaming;

/// <summary>
/// Streaming guard interface for real-time token validation
/// </summary>
public interface IStreamingGuard
{
    /// <summary>
    /// Guard name
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Layer label reported in results, logs and statistics. Built-in guards report <c>"L1"</c> (in-process
    /// pattern and string work) or <c>"L3"</c> (a call to a model provider); a custom guard may report any label.
    /// There is no L2 since 0.19.0, when the local ML guards were removed.
    /// </summary>
    string Layer { get; }

    /// <summary>
    /// Whether guard is enabled
    /// </summary>
    bool IsEnabled { get; }

    /// <summary>
    /// Validate a streaming chunk
    /// </summary>
    /// <param name="context">Guard context</param>
    /// <param name="chunk">Current chunk to validate</param>
    /// <param name="buffer">Everything the model has written so far, <paramref name="chunk"/> included</param>
    /// <param name="forwarded">
    /// How many characters of <paramref name="buffer"/> have already gone to the reader. The rest is still held, so a guard
    /// can change it: report <see cref="TokenValidation.Replacements"/> for what it finds from here on, and
    /// <see cref="TokenValidation.HoldFrom"/> when the end of the text could still become a finding.
    /// </param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Token validation result</returns>
    ValueTask<TokenValidation> ValidateChunkAsync(
        GuardContext context,
        string chunk,
        string buffer,
        int forwarded,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validate final accumulated output
    /// </summary>
    /// <param name="context">Guard context</param>
    /// <param name="fullOutput">Complete accumulated output</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Final validation result</returns>
    ValueTask<TokenValidation> ValidateFinalAsync(
        GuardContext context,
        string fullOutput,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// One place to replace in a streamed text
/// </summary>
/// <param name="Start">Position of the first character</param>
/// <param name="Length">Number of characters</param>
/// <param name="Text">What the reader gets instead (empty: nothing)</param>
/// <param name="Pattern">What was found there</param>
public sealed record TextReplacement(int Start, int Length, string Text, string? Pattern = null)
{
    /// <summary>Position after the last character</summary>
    public int End => Start + Length;
}

/// <summary>
/// Token validation result for streaming
/// </summary>
public sealed record TokenValidation
{
    /// <summary>
    /// Whether validation passed
    /// </summary>
    public bool Passed { get; init; }

    /// <summary>
    /// Whether to immediately terminate the stream
    /// </summary>
    public bool ShouldTerminate { get; init; }

    /// <summary>
    /// Whether text should be suppressed/filtered: the places in <see cref="Replacements"/>, or the whole chunk when
    /// that is null
    /// </summary>
    public bool ShouldSuppress { get; init; }

    /// <summary>
    /// Replacement text (if suppression replaces content)
    /// </summary>
    public string? ReplacementText { get; init; }

    /// <summary>
    /// The places to replace, in positions of the <c>buffer</c> the guard was given. Only these change; the text around
    /// them is forwarded as it is. Null: <see cref="ShouldSuppress"/> means the whole chunk. A guard reports its places
    /// again on every call until they are forwarded.
    /// </summary>
    public IReadOnlyList<TextReplacement>? Replacements { get; init; }

    /// <summary>
    /// Position in the <c>buffer</c> from which the text must wait for more, because what follows could turn it into a
    /// finding (the first half of an address). Null: nothing has to wait. Held text goes out with a later chunk, or when
    /// the stream ends.
    /// </summary>
    public int? HoldFrom { get; init; }

    /// <summary>
    /// Risk score (0.0 ~ 1.0)
    /// </summary>
    public double Score { get; init; }

    /// <summary>
    /// Severity level
    /// </summary>
    public Severity Severity { get; init; } = Severity.None;

    /// <summary>
    /// Detected pattern/reason
    /// </summary>
    public string? Pattern { get; init; }

    /// <summary>
    /// Matched text
    /// </summary>
    public string? MatchedText { get; init; }

    /// <summary>
    /// Guard that produced this result
    /// </summary>
    public string? GuardName { get; init; }

    /// <summary>
    /// Create a safe pass result
    /// </summary>
    public static TokenValidation Safe { get; } = new() { Passed = true };

    /// <summary>
    /// Create a pass result
    /// </summary>
    public static TokenValidation Pass(string? guardName = null) => new()
    {
        Passed = true,
        GuardName = guardName
    };

    /// <summary>
    /// Create a suppress result (filter out the content)
    /// </summary>
    public static TokenValidation Suppress(
        string guardName,
        string? replacement = null,
        string? pattern = null) => new()
    {
        Passed = false,
        ShouldSuppress = true,
        ReplacementText = replacement,
        Pattern = pattern,
        GuardName = guardName
    };

    /// <summary>
    /// Create a terminate result (stop the stream)
    /// </summary>
    public static TokenValidation Terminate(
        string guardName,
        double score,
        Severity severity,
        string? pattern = null,
        string? matchedText = null) => new()
    {
        Passed = false,
        ShouldTerminate = true,
        Score = score,
        Severity = severity,
        Pattern = pattern,
        MatchedText = matchedText,
        GuardName = guardName
    };
}
