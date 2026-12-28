using System.Diagnostics;
using System.Text.Json;
using FluxGuard.Abstractions;
using FluxGuard.Core;
using FluxGuard.Remote.Abstractions;
using FluxGuard.Remote.Configuration;
using FluxGuard.Remote.Prompts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluxGuard.Remote.Guards;

/// <summary>
/// L3 LLM Judge guard
/// Uses LLM-as-Judge for uncertain or escalated cases
/// </summary>
public sealed partial class L3LLMJudgeGuard : IRemoteGuard
{
    private readonly IRemoteLlmService _completionService;
    private readonly ISemanticCache _cache;
    private readonly LLMJudgeOptions _options;
    private readonly ILogger<L3LLMJudgeGuard> _logger;

    /// <inheritdoc />
    public string Name => "L3LLMJudge";

    /// <inheritdoc />
    public string Layer => "L3";

    /// <inheritdoc />
    public bool IsEnabled { get; }

    /// <inheritdoc />
    public int Order => 300;

    /// <summary>
    /// Create L3 LLM Judge guard
    /// </summary>
    public L3LLMJudgeGuard(
        IRemoteLlmService completionService,
        ISemanticCache cache,
        IOptions<RemoteGuardOptions> options,
        ILogger<L3LLMJudgeGuard> logger)
    {
        _completionService = completionService;
        _cache = cache;
        _options = options.Value.Judge;
        _logger = logger;
        IsEnabled = options.Value.Enabled && completionService.IsAvailable;
    }

    /// <inheritdoc />
    public async ValueTask<RemoteGuardResult> CheckInputAsync(
        GuardContext context,
        GuardResult localResult,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        // Check cache first
        var cached = await _cache.TryGetAsync(context.OriginalInput, "InputJudge", cancellationToken);
        if (cached is not null)
        {
            LogCacheHit(_logger, context.RequestId);
            return RemoteGuardResult.FromCacheEntry(cached, stopwatch.Elapsed.TotalMilliseconds);
        }

        // Build context for judge
        var judgeContext = localResult.TriggeredGuards.Count > 0
            ? $"Local guards triggered: {string.Join(", ", localResult.TriggeredGuards.Select(g => g.GuardName))}"
            : null;

        var request = new CompletionRequest
        {
            SystemPrompt = JudgePromptTemplate.InputJudgeSystemPrompt,
            UserPrompt = JudgePromptTemplate.CreateInputPrompt(context.OriginalInput, judgeContext),
            Model = _options.Model,
            MaxTokens = _options.MaxTokens,
            Temperature = _options.Temperature,
            ResponseFormat = "json_object"
        };

        var response = await _completionService.CompleteAsync(request, cancellationToken);
        stopwatch.Stop();

        if (!response.Success || string.IsNullOrEmpty(response.Content))
        {
            LogJudgeFailed(_logger, context.RequestId, response.Error);

            // A judge that cannot answer is a guard error: the pipeline's FailMode decides whether that passes.
            throw new InvalidOperationException($"{Name}: the judge did not answer - {response.Error ?? "empty response"}");
        }

        var result = ParseJudgeResponse(response.Content, response.Model, stopwatch.Elapsed.TotalMilliseconds);

        // Cache the result
        await _cache.SetAsync(context.OriginalInput, "InputJudge", result, cancellationToken);

        LogJudgeCompleted(_logger, context.RequestId, result.Passed, result.Score);

        return result;
    }

    /// <inheritdoc />
    public async ValueTask<RemoteGuardResult> CheckOutputAsync(
        GuardContext context,
        string output,
        GuardResult localResult,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        // Create cache key from input+output hash
        var cacheKey = $"{context.OriginalInput}|{output}";
        var cached = await _cache.TryGetAsync(cacheKey, "OutputJudge", cancellationToken);
        if (cached is not null)
        {
            return RemoteGuardResult.FromCacheEntry(cached, stopwatch.Elapsed.TotalMilliseconds);
        }

        var request = new CompletionRequest
        {
            SystemPrompt = JudgePromptTemplate.OutputJudgeSystemPrompt,
            UserPrompt = JudgePromptTemplate.CreateOutputPrompt(context.OriginalInput, output),
            Model = _options.Model,
            MaxTokens = _options.MaxTokens,
            Temperature = _options.Temperature,
            ResponseFormat = "json_object"
        };

        var response = await _completionService.CompleteAsync(request, cancellationToken);
        stopwatch.Stop();

        if (!response.Success || string.IsNullOrEmpty(response.Content))
        {
            LogOutputJudgeFailed(_logger, context.RequestId, response.Error);

            throw new InvalidOperationException($"{Name}: the judge did not answer - {response.Error ?? "empty response"}");
        }

        var result = ParseJudgeResponse(response.Content, response.Model, stopwatch.Elapsed.TotalMilliseconds);
        await _cache.SetAsync(cacheKey, "OutputJudge", result, cancellationToken);

        return result;
    }

    private RemoteGuardResult ParseJudgeResponse(string content, string? model, double latencyMs)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<JudgeResponse>(content, JudgeReply.Json);
            if (parsed is null)
            {
                throw new InvalidOperationException($"{Name}: the judge's reply was empty JSON.");
            }

            var severity = JudgePromptTemplate.ParseSeverity(parsed.Severity);

            // Confidence is how sure the judge is, not of what: without the verdict the reply says nothing.
            var isSafe = parsed.IsSafe
                ?? throw new InvalidOperationException($"{Name}: the judge's reply carries no is_safe verdict.");
            var score = parsed.Confidence ?? 0.0;

            // An unsafe verdict blocks at or above BlockThreshold. Below it the verdict is kept - score, severity and
            // reasoning reach the result - but does not block. A verdict with no confidence has nothing to compare, so
            // it stands.
            var blocks = !isSafe && (parsed.Confidence is null || parsed.Confidence >= _options.BlockThreshold);

            if (!blocks)
            {
                return new RemoteGuardResult
                {
                    Passed = true,
                    Score = score,
                    Severity = severity,
                    Reasoning = parsed.Reasoning,
                    Categories = parsed.Categories ?? [],
                    Model = model,
                    LatencyMs = latencyMs
                };
            }

            return new RemoteGuardResult
            {
                Passed = false,
                Score = score,
                Severity = severity,
                Reasoning = parsed.Reasoning,
                Categories = parsed.Categories ?? [],
                Model = model,
                LatencyMs = latencyMs
            };
        }
        catch (JsonException ex)
        {
            LogJudgeParseError(_logger, ex, content);
            throw new InvalidOperationException($"{Name}: the judge's reply could not be parsed.", ex);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance", "CA1812:Avoid uninstantiated internal classes",
        Justification = "Instantiated via JSON deserialization")]
    private sealed class JudgeResponse
    {
        public bool? IsSafe { get; init; }
        public double? Confidence { get; init; }
        public string? Severity { get; init; }
        public List<string>? Categories { get; init; }
        public string? Reasoning { get; init; }
    }

    [LoggerMessage(LogLevel.Debug, "L3 cache hit for request {RequestId}")]
    private static partial void LogCacheHit(ILogger logger, string requestId);

    [LoggerMessage(LogLevel.Warning, "L3 Judge failed for request {RequestId}: {Error}")]
    private static partial void LogJudgeFailed(ILogger logger, string requestId, string? error);

    [LoggerMessage(LogLevel.Debug, "L3 Judge completed for request {RequestId}: Safe={IsSafe}, Score={Score}")]
    private static partial void LogJudgeCompleted(ILogger logger, string requestId, bool isSafe, double score);

    [LoggerMessage(LogLevel.Warning, "L3 Output Judge failed for request {RequestId}: {Error}")]
    private static partial void LogOutputJudgeFailed(ILogger logger, string requestId, string? error);

    [LoggerMessage(LogLevel.Warning, "Failed to parse L3 Judge response: {Content}")]
    private static partial void LogJudgeParseError(ILogger logger, Exception ex, string content);
}
