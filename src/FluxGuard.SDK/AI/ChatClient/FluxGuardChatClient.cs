using System.Runtime.CompilerServices;
using FluxGuard.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace FluxGuard.SDK.AI.ChatClient;

/// <summary>
/// FluxGuard-protected chat client wrapper
/// Wraps an IChatClient with input/output validation
/// </summary>
public sealed partial class FluxGuardChatClient : DelegatingChatClient
{
    private readonly IFluxGuard _guard;
    private readonly ILogger<FluxGuardChatClient> _logger;
    private readonly FluxGuardChatClientOptions _options;

    /// <summary>
    /// Create FluxGuard chat client
    /// </summary>
    public FluxGuardChatClient(
        IChatClient innerClient,
        IFluxGuard guard,
        ILogger<FluxGuardChatClient> logger,
        FluxGuardChatClientOptions? options = null)
        : base(innerClient)
    {
        _guard = guard;
        _logger = logger;
        _options = options ?? new FluxGuardChatClientOptions();
    }

    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        // Check input
        var (inputText, inputParts) = ExtractInput(messages);
        if (_options.ValidateInput && (!string.IsNullOrEmpty(inputText) || inputParts.Count > 0))
        {
            var inputResult = await _guard.CheckInputAsync(new GuardContext
            {
                OriginalInput = inputText ?? string.Empty,
                Parts = inputParts,
                Source = GuardInputSource.Person,
                CancellationToken = cancellationToken
            });

            if (inputResult.IsBlocked)
            {
                LogChatRequestBlocked(_logger, inputResult.BlockReason);

                throw new FluxGuardChatBlockedException(
                    "Request blocked by security guard",
                    inputResult);
            }
        }

        // Get response from inner client
        var response = await base.GetResponseAsync(messages, options, cancellationToken);

        // Check output
        if (_options.ValidateOutput)
        {
            var outputText = ExtractOutputText(response);
            if (!string.IsNullOrEmpty(outputText))
            {
                var outputResult = await _guard.CheckOutputAsync(
                    inputText ?? string.Empty,
                    outputText,
                    cancellationToken);

                if (outputResult.IsBlocked)
                {
                    LogChatResponseBlocked(_logger, outputResult.BlockReason);

                    throw new FluxGuardChatBlockedException(
                        "Response blocked by security guard",
                        outputResult);
                }
            }
        }

        return response;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Check input
        var (inputText, inputParts) = ExtractInput(messages);
        if (_options.ValidateInput && (!string.IsNullOrEmpty(inputText) || inputParts.Count > 0))
        {
            var inputResult = await _guard.CheckInputAsync(new GuardContext
            {
                OriginalInput = inputText ?? string.Empty,
                Parts = inputParts,
                Source = GuardInputSource.Person,
                CancellationToken = cancellationToken
            });

            if (inputResult.IsBlocked)
            {
                LogStreamingRequestBlocked(_logger, inputResult.BlockReason);

                throw new FluxGuardChatBlockedException(
                    "Request blocked by security guard",
                    inputResult);
            }
        }

        // Stream response. With ValidateStreamingOutput the text is collected as it goes by and checked once the
        // stream ends: the updates have been forwarded by then, so a block arrives as an exception after the last
        // one - the caller's signal to retract what it showed.
        var validateOutput = _options.ValidateOutput && _options.ValidateStreamingOutput;
        var collected = validateOutput ? new System.Text.StringBuilder() : null;

        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            collected?.Append(update.Text);
            yield return update;
        }

        if (collected is { Length: > 0 })
        {
            var outputResult = await _guard.CheckOutputAsync(
                inputText ?? string.Empty,
                collected.ToString(),
                cancellationToken);

            if (outputResult.IsBlocked)
            {
                LogStreamingResponseBlocked(_logger, outputResult.BlockReason);

                throw new FluxGuardChatBlockedException(
                    "Response blocked by security guard",
                    outputResult);
            }
        }
    }

    /// <summary>
    /// The last user message: its text, and its inline non-text contents (<see cref="DataContent"/> — an attached image) as
    /// <see cref="GuardInputPart"/>s, which the guard judges through a registered part text extractor. A part referenced by
    /// URI only (<see cref="UriContent"/>) has no bytes here and is not passed.
    /// </summary>
    private static (string? Text, IReadOnlyList<GuardInputPart> Parts) ExtractInput(IEnumerable<ChatMessage> messages)
    {
        var lastUserMessage = messages.LastOrDefault(m => m.Role == ChatRole.User);
        if (lastUserMessage is null)
        {
            return (null, []);
        }

        var parts = lastUserMessage.Contents
            .OfType<DataContent>()
            .Where(d => !d.Data.IsEmpty)
            .Select(d => new GuardInputPart(d.MediaType, d.Data))
            .ToList();
        return (lastUserMessage.Text, parts);
    }

    private static string? ExtractOutputText(ChatResponse response)
    {
        return response.Messages.LastOrDefault()?.Text;
    }

    [LoggerMessage(LogLevel.Warning, "Chat request blocked: {Reason}")]
    private static partial void LogChatRequestBlocked(ILogger logger, string? reason);

    [LoggerMessage(LogLevel.Warning, "Chat response blocked: {Reason}")]
    private static partial void LogChatResponseBlocked(ILogger logger, string? reason);

    [LoggerMessage(LogLevel.Warning, "Streaming request blocked: {Reason}")]
    private static partial void LogStreamingRequestBlocked(ILogger logger, string? reason);

    [LoggerMessage(LogLevel.Warning, "Streaming response blocked after the stream ended: {Reason}")]
    private static partial void LogStreamingResponseBlocked(ILogger logger, string? reason);
}

/// <summary>
/// FluxGuard chat client options
/// </summary>
public sealed class FluxGuardChatClientOptions
{
    /// <summary>
    /// Whether to validate inputs (default: true)
    /// </summary>
    public bool ValidateInput { get; set; } = true;

    /// <summary>
    /// Whether to validate outputs (default: true)
    /// </summary>
    public bool ValidateOutput { get; set; } = true;

    /// <summary>
    /// Whether a streamed response is checked (default: false). The check runs once, on the whole text, when the
    /// stream ends - the updates have already been forwarded, so a blocked response surfaces as a
    /// <see cref="FluxGuardChatBlockedException"/> thrown after the last update. Requires <see cref="ValidateOutput"/>.
    /// </summary>
    public bool ValidateStreamingOutput { get; set; }
}

/// <summary>
/// Exception thrown when FluxGuard blocks a chat request/response
/// </summary>
public sealed class FluxGuardChatBlockedException : Exception
{
    /// <summary>
    /// Guard result
    /// </summary>
    public GuardResult Result { get; }

    /// <summary>
    /// Create blocked exception
    /// </summary>
    public FluxGuardChatBlockedException()
        : base("Request blocked by security guard")
    {
        Result = GuardResult.Block("unknown", "Blocked", 1.0, Severity.High, [], 0);
    }

    /// <summary>
    /// Create blocked exception with message
    /// </summary>
    public FluxGuardChatBlockedException(string message)
        : base(message)
    {
        Result = GuardResult.Block("unknown", message, 1.0, Severity.High, [], 0);
    }

    /// <summary>
    /// Create blocked exception with message and inner exception
    /// </summary>
    public FluxGuardChatBlockedException(string message, Exception innerException)
        : base(message, innerException)
    {
        Result = GuardResult.Block("unknown", message, 1.0, Severity.High, [], 0);
    }

    /// <summary>
    /// Create blocked exception with result
    /// </summary>
    public FluxGuardChatBlockedException(string message, GuardResult result)
        : base(message)
    {
        Result = result;
    }
}
