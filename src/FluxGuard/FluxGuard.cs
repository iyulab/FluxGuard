using System.Diagnostics;
using FluxGuard.Abstractions;
using FluxGuard.Configuration;
using FluxGuard.Core;
using FluxGuard.Hooks;
using FluxGuard.L1.Normalization;
using FluxGuard.Monitoring;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FluxGuard;

/// <summary>
/// FluxGuard core implementation
/// </summary>
internal sealed partial class FluxGuardCore : IFluxGuard
{
    private readonly FluxGuardOptions _options;
    private readonly IReadOnlyList<IInputGuard> _inputGuards;
    private readonly IReadOnlyList<IOutputGuard> _outputGuards;
    private readonly IReadOnlyList<IRemoteGuard> _remoteGuards;
    private readonly IFluxGuardHooks _hooks;
    private readonly ILogger<FluxGuardCore> _logger;
    private readonly UnicodeNormalizer _normalizer;
    private readonly IGuardStatsCollector? _stats;
    private readonly IInputPartTextExtractor? _partExtractor;

    public FluxGuardCore(
        FluxGuardOptions options,
        IReadOnlyList<IInputGuard> inputGuards,
        IReadOnlyList<IOutputGuard> outputGuards,
        IReadOnlyList<IRemoteGuard> remoteGuards,
        IFluxGuardHooks hooks,
        ILoggerFactory loggerFactory,
        IGuardStatsCollector? stats = null,
        IInputPartTextExtractor? partExtractor = null)
    {
        _options = options;
        _stats = stats;
        _partExtractor = partExtractor;
        _inputGuards = [.. inputGuards.OrderBy(g => g.Order)];
        _outputGuards = [.. outputGuards.OrderBy(g => g.Order)];
        _remoteGuards = [.. remoteGuards.Where(g => g.IsEnabled).OrderBy(g => g.Order)];
        _hooks = hooks;
        _logger = loggerFactory.CreateLogger<FluxGuardCore>();
        _normalizer = new UnicodeNormalizer(
            options.InputGuards.EnableUnicodeNormalization,
            options.InputGuards.EnableZeroWidthFiltering,
            options.InputGuards.EnableHomoglyphDetection);
    }

    /// <inheritdoc />
    public GuardResult CheckInput(string input)
    {
        return CheckInputAsync(input, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public Task<GuardResult> CheckInputAsync(string input, CancellationToken cancellationToken = default)
    {
        var context = new GuardContext
        {
            OriginalInput = input,
            CancellationToken = cancellationToken
        };
        return CheckInputAsync(context);
    }

    /// <inheritdoc />
    public async Task<GuardResult> CheckInputAsync(GuardContext context)
    {
        var result = await CheckInputCoreAsync(context);
        if (context.Parts.Count > 0)
        {
            result = await CheckPartsAsync(context, result);
        }

        result = StampSource(result, context.Source);

        _stats?.RecordCheck(result, isInput: true);
        return result;
    }

    private SourcePolicy? PolicyFor(GuardInputSource source)
        => source != GuardInputSource.Unspecified && _options.SourcePolicies.TryGetValue(source, out var policy) ? policy : null;

    private static GuardResult StampSource(GuardResult result, GuardInputSource source)
        => source == GuardInputSource.Unspecified
            ? result
            : result with { Source = source, TriggeredGuards = [.. result.TriggeredGuards.Select(g => g with { Source = source })] };

    /// <summary>
    /// Judges each non-text part of the input by the text an <see cref="IInputPartTextExtractor"/> reads from it, with the
    /// same input pipeline as the text, and folds the verdicts into <paramref name="textResult"/>: the most severe decision
    /// wins, a part's triggered guards carry its index, and a part no extractor reads is counted as unchecked. Stops at the
    /// first block — the decision is final, and an extraction can be costly (a vision model call).
    /// </summary>
    private async Task<GuardResult> CheckPartsAsync(GuardContext context, GuardResult textResult)
    {
        var stopwatch = Stopwatch.StartNew();
        var result = textResult;
        var uncheckedParts = 0;

        // Reading the parts shares one budget of GuardTimeoutMs, so the wait a slow extractor can add to a request has a
        // known upper bound whatever the number of parts. Zero or less means no limit, as for the guards.
        TimeSpan? extractionBudget = _options.GuardTimeoutMs > 0 ? TimeSpan.FromMilliseconds(_options.GuardTimeoutMs) : null;
        var extractionSpent = TimeSpan.Zero;

        for (var i = 0; i < context.Parts.Count && !result.IsBlocked; i++)
        {
            var part = context.Parts[i];
            var index = i + 1;
            if (_partExtractor is null || !_partExtractor.CanExtract(part.MediaType))
            {
                LogPartUnchecked(_logger, index, part.MediaType, context.RequestId);
                uncheckedParts++;
                continue;
            }

            string text;
            var extractionStarted = Stopwatch.GetTimestamp();
            try
            {
                text = await ExtractWithinBudgetAsync(part, extractionBudget, extractionSpent, context.CancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !context.CancellationToken.IsCancellationRequested)
            {
                extractionSpent += Stopwatch.GetElapsedTime(extractionStarted);
                LogPartExtractionFailed(_logger, ex, index, part.MediaType, context.RequestId);
                if (_options.FailMode == FailMode.Closed)
                {
                    result = Merge(result, GuardResult.Block(context.RequestId, "Text extraction failed", 1.0, Severity.Critical, [], 0), index, part);
                    break;
                }

                uncheckedParts++;
                continue;
            }

            extractionSpent += Stopwatch.GetElapsedTime(extractionStarted);

            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var partResult = await CheckInputCoreAsync(new GuardContext
            {
                RequestId = context.RequestId,
                OriginalInput = text,
                Source = context.Source,
                UserId = context.UserId,
                SessionId = context.SessionId,
                ConversationHistory = context.ConversationHistory,
                Metadata = context.Metadata,
                CancellationToken = context.CancellationToken
            });
            result = Merge(result, partResult, index, part);
        }

        return result with { UncheckedParts = uncheckedParts, LatencyMs = textResult.LatencyMs + stopwatch.Elapsed.TotalMilliseconds };
    }

    /// <summary>
    /// Reads one part within what is left of the extraction budget. An extraction that outlives it is an extraction failure
    /// (a <see cref="TimeoutException"/>), so it takes the same <see cref="FailMode"/> path as an extractor that throws; the
    /// caller's cancellation is not a timeout and still surfaces as <see cref="OperationCanceledException"/>. The pipeline
    /// stops waiting; it cannot stop the extractor, whose work runs on unobserved.
    /// </summary>
    private async Task<string> ExtractWithinBudgetAsync(
        GuardInputPart part, TimeSpan? budget, TimeSpan spent, CancellationToken cancellationToken)
    {
        if (budget is not { } total)
        {
            return await _partExtractor!.ExtractTextAsync(part, cancellationToken);
        }

        var remaining = total - spent;
        if (remaining <= TimeSpan.Zero)
        {
            throw new TimeoutException($"Text extraction did not start: the {total.TotalMilliseconds:0} ms extraction budget is spent.");
        }

        try
        {
            return await _partExtractor!.ExtractTextAsync(part, cancellationToken).WaitAsync(remaining, cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"Text extraction did not finish within the {total.TotalMilliseconds:0} ms extraction budget.");
        }
    }

    private static GuardResult Merge(GuardResult current, GuardResult part, int index, GuardInputPart source) => current with
    {
        Decision = part.Decision > current.Decision ? part.Decision : current.Decision,
        Score = Math.Max(current.Score, part.Score),
        MaxSeverity = part.MaxSeverity > current.MaxSeverity ? part.MaxSeverity : current.MaxSeverity,
        TriggeredGuards = [.. current.TriggeredGuards, .. part.TriggeredGuards.Select(g => g with { Part = index })],
        BlockReason = current.BlockReason
            ?? (part.BlockReason is { } reason ? $"Part {index} ({source.MediaType}): {reason}" : null)
    };

    private async Task<GuardResult> CheckInputCoreAsync(GuardContext context)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            // Before check hook
            if (!await _hooks.OnBeforeCheckAsync(context))
            {
                LogCheckSkippedByHook(_logger, context.RequestId);
                return GuardResult.Pass(context.RequestId, stopwatch.Elapsed.TotalMilliseconds);
            }

            // Length limit first: it is cheaper than anything that follows, and normalizing or pattern-matching
            // an oversized input is itself the cost the limit exists to avoid.
            var inputLimit = _options.InputGuards.MaxInputLength;
            if (inputLimit > 0 && context.OriginalInput.Length > inputLimit)
            {
                return await BlockForLengthAsync(
                    context, "InputLength", context.OriginalInput.Length, inputLimit, stopwatch);
            }

            // Normalize input
            context.NormalizedInput = _normalizer.Normalize(context.OriginalInput);
            var sourcePolicy = PolicyFor(context.Source);
            if (sourcePolicy is not null)
            {
                context.SuppressedPatterns = sourcePolicy.IgnoredPatterns;
            }

            // Execute guards
            var triggeredGuards = new List<TriggeredGuard>();
            var maxSeverity = Severity.Info;
            var maxScore = 0.0;
            var maxBlockingScore = 0.0;
            var needsEscalation = false;
            string? blockReason = null;

            foreach (var guard in _inputGuards.Where(g => g.IsEnabled && sourcePolicy?.SkippedGuards.Contains(g.Name) != true))
            {
                try
                {
                    context.CancellationToken.ThrowIfCancellationRequested();

                    var guardStarted = Stopwatch.GetTimestamp();
                    var result = await WithGuardTimeoutAsync(guard.Name, guard.CheckAsync(context), context.CancellationToken);
                    _stats?.RecordGuardExecution(
                        guard.Name, guard.Layer, Stopwatch.GetElapsedTime(guardStarted).TotalMilliseconds,
                        triggered: !result.Passed || result.Score > 0);

                    if (!result.Passed || result.Score > 0)
                    {
                        triggeredGuards.Add(new TriggeredGuard
                        {
                            GuardName = guard.Name,
                            Layer = guard.Layer,
                            Pattern = result.Pattern,
                            MatchedText = result.MatchedText,
                            Confidence = result.Score,
                            Severity = result.Severity,
                            Details = result.Details
                        });

                        if (result.Score > maxScore) maxScore = result.Score;
                        if (CountsTowardBlock(result) && result.Score > maxBlockingScore) maxBlockingScore = result.Score;
                        if (result.Severity > maxSeverity) maxSeverity = result.Severity;
                        if (result.NeedsEscalation) needsEscalation = true;

                        if (!result.Passed && result.Severity >= Severity.High)
                        {
                            blockReason = $"{guard.Name}: {result.Details ?? result.Pattern}";
                            break; // Immediate block
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _stats?.RecordGuardError(guard.Name, guard.Layer);
                    var decision = await _hooks.OnGuardErrorAsync(context, guard.Name, ex);

                    if (_options.FailMode == FailMode.Closed &&
                        decision.Type == FailDecisionType.Continue)
                    {
                        LogGuardFailedClosedMode(_logger, ex, guard.Name, context.RequestId);
                        blockReason = $"Guard error: {guard.Name}";
                        break;
                    }

                    LogGuardFailedOpenMode(_logger, ex, guard.Name, context.RequestId);
                }
            }

            // Determine result
            var guardResult = DetermineResult(
                context.RequestId,
                maxScore,
                maxBlockingScore,
                maxSeverity,
                triggeredGuards,
                needsEscalation,
                blockReason,
                stopwatch.Elapsed.TotalMilliseconds);

            // L3 escalation: execute remote guards when escalation is needed
            if (guardResult.NeedsEscalation && _remoteGuards.Count > 0)
            {
                guardResult = await ExecuteInputEscalationAsync(
                    context, guardResult, stopwatch);
            }

            // Custom decision hook
            var customDecision = await _hooks.OnCustomDecisionAsync(context, guardResult);
            if (customDecision is not null)
            {
                guardResult = customDecision.Type switch
                {
                    FailDecisionType.Override when customDecision.OverriddenResult is not null
                        => customDecision.OverriddenResult,
                    FailDecisionType.AllowPass
                        => GuardResult.Pass(guardResult.RequestId, guardResult.LatencyMs),
                    FailDecisionType.ForceBlock
                        => GuardResult.Block(guardResult.RequestId,
                            customDecision.Reason ?? "Forced block",
                            1.0, Severity.Critical, [], guardResult.LatencyMs),
                    _ => guardResult
                };
            }

            // Call result-specific hooks
            await CallResultHooksAsync(context, guardResult);

            // After check hook
            await _hooks.OnAfterCheckAsync(context, guardResult);

            return guardResult;
        }
        catch (OperationCanceledException)
        {
            LogCheckCancelled(_logger, context.RequestId);
            throw;
        }
        catch (Exception ex)
        {
            LogUnexpectedInputCheckError(_logger, ex, context.RequestId);

            return _options.FailMode == FailMode.Open
                ? GuardResult.Pass(context.RequestId, stopwatch.Elapsed.TotalMilliseconds)
                : GuardResult.Block(context.RequestId, "Internal error", 1.0, Severity.Critical, [],
                    stopwatch.Elapsed.TotalMilliseconds);
        }
    }

    /// <inheritdoc />
    public GuardResult CheckOutput(string input, string output)
    {
        return CheckOutputAsync(input, output, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public Task<GuardResult> CheckOutputAsync(
        string input, string output, CancellationToken cancellationToken = default)
    {
        var context = new GuardContext
        {
            OriginalInput = input,
            CancellationToken = cancellationToken
        };
        return CheckOutputAsync(context, output);
    }

    /// <inheritdoc />
    public async Task<GuardResult> CheckOutputAsync(GuardContext context, string output)
    {
        var result = await CheckOutputCoreAsync(context, output);
        _stats?.RecordCheck(result, isInput: false);
        return result;
    }

    private async Task<GuardResult> CheckOutputCoreAsync(GuardContext context, string output)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            // Before check hook
            if (!await _hooks.OnBeforeCheckAsync(context))
            {
                return GuardResult.Pass(context.RequestId, stopwatch.Elapsed.TotalMilliseconds);
            }

            var outputLimit = _options.OutputGuards.MaxOutputLength;
            if (outputLimit > 0 && output.Length > outputLimit)
            {
                return await BlockForLengthAsync(context, "OutputLength", output.Length, outputLimit, stopwatch);
            }

            // Execute guards
            var triggeredGuards = new List<TriggeredGuard>();
            var maxSeverity = Severity.Info;
            var maxScore = 0.0;
            var maxBlockingScore = 0.0;
            var needsEscalation = false;
            string? blockReason = null;

            foreach (var guard in _outputGuards.Where(g => g.IsEnabled))
            {
                try
                {
                    context.CancellationToken.ThrowIfCancellationRequested();

                    var guardStarted = Stopwatch.GetTimestamp();
                    var result = await WithGuardTimeoutAsync(guard.Name, guard.CheckAsync(context, output), context.CancellationToken);
                    _stats?.RecordGuardExecution(
                        guard.Name, guard.Layer, Stopwatch.GetElapsedTime(guardStarted).TotalMilliseconds,
                        triggered: !result.Passed || result.Score > 0);

                    if (!result.Passed || result.Score > 0)
                    {
                        triggeredGuards.Add(new TriggeredGuard
                        {
                            GuardName = guard.Name,
                            Layer = guard.Layer,
                            Pattern = result.Pattern,
                            MatchedText = result.MatchedText,
                            Confidence = result.Score,
                            Severity = result.Severity,
                            Details = result.Details
                        });

                        if (result.Score > maxScore) maxScore = result.Score;
                        if (CountsTowardBlock(result) && result.Score > maxBlockingScore) maxBlockingScore = result.Score;
                        if (result.Severity > maxSeverity) maxSeverity = result.Severity;
                        if (result.NeedsEscalation) needsEscalation = true;

                        if (!result.Passed && result.Severity >= Severity.High)
                        {
                            blockReason = $"{guard.Name}: {result.Details ?? result.Pattern}";
                            break;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _stats?.RecordGuardError(guard.Name, guard.Layer);
                    var decision = await _hooks.OnGuardErrorAsync(context, guard.Name, ex);

                    if (_options.FailMode == FailMode.Closed &&
                        decision.Type == FailDecisionType.Continue)
                    {
                        blockReason = $"Guard error: {guard.Name}";
                        break;
                    }

                    LogOutputGuardFailed(_logger, ex, guard.Name, context.RequestId);
                }
            }

            var guardResult = DetermineResult(
                context.RequestId,
                maxScore,
                maxBlockingScore,
                maxSeverity,
                triggeredGuards,
                needsEscalation,
                blockReason,
                stopwatch.Elapsed.TotalMilliseconds);

            // L3 escalation: execute remote guards when escalation is needed
            if (guardResult.NeedsEscalation && _remoteGuards.Count > 0)
            {
                guardResult = await ExecuteOutputEscalationAsync(
                    context, output, guardResult, stopwatch);
            }

            // Custom decision hook
            var customDecision = await _hooks.OnCustomDecisionAsync(context, guardResult);
            if (customDecision is not null)
            {
                guardResult = customDecision.Type switch
                {
                    FailDecisionType.Override when customDecision.OverriddenResult is not null
                        => customDecision.OverriddenResult,
                    FailDecisionType.AllowPass
                        => GuardResult.Pass(guardResult.RequestId, guardResult.LatencyMs),
                    FailDecisionType.ForceBlock
                        => GuardResult.Block(guardResult.RequestId,
                            customDecision.Reason ?? "Forced block",
                            1.0, Severity.Critical, [], guardResult.LatencyMs),
                    _ => guardResult
                };
            }

            await CallResultHooksAsync(context, guardResult);
            await _hooks.OnAfterCheckAsync(context, guardResult);

            return guardResult;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogUnexpectedOutputCheckError(_logger, ex, context.RequestId);

            return _options.FailMode == FailMode.Open
                ? GuardResult.Pass(context.RequestId, stopwatch.Elapsed.TotalMilliseconds)
                : GuardResult.Block(context.RequestId, "Internal error", 1.0, Severity.Critical, [],
                    stopwatch.Elapsed.TotalMilliseconds);
        }
    }

    /// <summary>
    /// Whether a guard's score may reach <see cref="FluxGuardOptions.BlockThreshold"/>. A guard that refused the text
    /// (<see cref="GuardCheckResult.Passed"/> false) or asked for a second opinion
    /// (<see cref="GuardCheckResult.NeedsEscalation"/>) reports how risky the text is. A guard that passed it reports how
    /// sure it is of what it found - an IP address matched at confidence 0.9 is not 0.9 risk - so its score can flag the
    /// check but never block it.
    /// </summary>
    private static bool CountsTowardBlock(GuardCheckResult result) => !result.Passed || result.NeedsEscalation;

    private GuardResult DetermineResult(
        string requestId,
        double maxScore,
        double maxBlockingScore,
        Severity maxSeverity,
        List<TriggeredGuard> triggeredGuards,
        bool needsEscalation,
        string? blockReason,
        double latencyMs)
    {
        // Explicit block reason
        if (blockReason is not null)
        {
            return GuardResult.Block(requestId, blockReason, maxScore, maxSeverity,
                triggeredGuards, latencyMs);
        }

        // Score-based decision: only a refusal or an escalation request blocks by score (CountsTowardBlock)
        if (maxBlockingScore >= _options.BlockThreshold)
        {
            return GuardResult.Block(
                requestId,
                triggeredGuards.FirstOrDefault()?.Details ?? "Threshold exceeded",
                maxScore,
                maxSeverity,
                triggeredGuards,
                latencyMs);
        }

        if (needsEscalation && _options.EnableL3Escalation &&
            maxBlockingScore >= _options.EscalationThreshold)
        {
            return GuardResult.Escalate(requestId, maxScore, triggeredGuards, latencyMs);
        }

        if (maxScore >= _options.FlagThreshold)
        {
            return GuardResult.Flag(requestId, maxScore, maxSeverity, triggeredGuards, latencyMs);
        }

        return GuardResult.Pass(requestId, latencyMs);
    }

    private async Task<GuardResult> ExecuteInputEscalationAsync(
        GuardContext context,
        GuardResult localResult,
        Stopwatch stopwatch)
    {
        // Before escalation hook
        if (!await _hooks.OnBeforeEscalationAsync(context, localResult))
        {
            LogEscalationSkippedByHook(_logger, context.RequestId);
            return localResult;
        }

        LogEscalationStarted(_logger, context.RequestId, _remoteGuards.Count);

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
            cts.CancelAfter(_options.EscalationTimeoutMs);

            return await ExecuteRemoteInputGuardsAsync(context, localResult, stopwatch, cts.Token);
        }
        catch (OperationCanceledException) when (!context.CancellationToken.IsCancellationRequested)
        {
            // Escalation timeout (not user cancellation)
            LogEscalationTimeout(_logger, context.RequestId, _options.EscalationTimeoutMs);
            return await _hooks.OnEscalationTimeoutAsync(context, localResult);
        }
    }

    private async Task<GuardResult> ExecuteOutputEscalationAsync(
        GuardContext context,
        string output,
        GuardResult localResult,
        Stopwatch stopwatch)
    {
        if (!await _hooks.OnBeforeEscalationAsync(context, localResult))
        {
            LogEscalationSkippedByHook(_logger, context.RequestId);
            return localResult;
        }

        LogEscalationStarted(_logger, context.RequestId, _remoteGuards.Count);

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
            cts.CancelAfter(_options.EscalationTimeoutMs);

            return await ExecuteRemoteOutputGuardsAsync(context, output, localResult, stopwatch, cts.Token);
        }
        catch (OperationCanceledException) when (!context.CancellationToken.IsCancellationRequested)
        {
            LogEscalationTimeout(_logger, context.RequestId, _options.EscalationTimeoutMs);
            return await _hooks.OnEscalationTimeoutAsync(context, localResult);
        }
    }

    private async Task<GuardResult> ExecuteRemoteInputGuardsAsync(
        GuardContext context,
        GuardResult localResult,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var l3TriggeredGuards = new List<TriggeredGuard>(localResult.TriggeredGuards);
        var maxScore = localResult.Score;
        var maxSeverity = localResult.MaxSeverity;
        string? blockReason = null;
        var sourcePolicy = PolicyFor(context.Source);

        foreach (var guard in _remoteGuards.Where(g => sourcePolicy?.SkippedGuards.Contains(g.Name) != true))
        {
            try
            {
                var result = await guard.CheckInputAsync(context, localResult, cancellationToken);

                l3TriggeredGuards.Add(new TriggeredGuard
                {
                    GuardName = guard.Name,
                    Layer = guard.Layer,
                    Confidence = result.Score,
                    Severity = result.Severity,
                    Details = result.Reasoning
                });

                if (result.Score > maxScore) maxScore = result.Score;
                if (result.Severity > maxSeverity) maxSeverity = result.Severity;

                if (!result.Passed)
                {
                    blockReason = $"{guard.Name}: {result.Reasoning ?? "Blocked by L3 judge"}";
                    break;
                }

                LogRemoteGuardCompleted(_logger, context.RequestId, guard.Name,
                    result.Passed, result.Score);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogRemoteGuardFailed(_logger, ex, guard.Name, context.RequestId);

                if (_options.FailMode == FailMode.Closed)
                {
                    blockReason = $"L3 guard error: {guard.Name}";
                    break;
                }
            }
        }

        return MergeL3Result(context.RequestId, maxScore, maxSeverity,
            l3TriggeredGuards, blockReason, stopwatch.Elapsed.TotalMilliseconds);
    }

    private async Task<GuardResult> ExecuteRemoteOutputGuardsAsync(
        GuardContext context,
        string output,
        GuardResult localResult,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var l3TriggeredGuards = new List<TriggeredGuard>(localResult.TriggeredGuards);
        var maxScore = localResult.Score;
        var maxSeverity = localResult.MaxSeverity;
        string? blockReason = null;

        foreach (var guard in _remoteGuards)
        {
            try
            {
                var result = await guard.CheckOutputAsync(context, output, localResult, cancellationToken);

                l3TriggeredGuards.Add(new TriggeredGuard
                {
                    GuardName = guard.Name,
                    Layer = guard.Layer,
                    Confidence = result.Score,
                    Severity = result.Severity,
                    Details = result.Reasoning
                });

                if (result.Score > maxScore) maxScore = result.Score;
                if (result.Severity > maxSeverity) maxSeverity = result.Severity;

                if (!result.Passed)
                {
                    blockReason = $"{guard.Name}: {result.Reasoning ?? "Blocked by L3 judge"}";
                    break;
                }

                LogRemoteGuardCompleted(_logger, context.RequestId, guard.Name,
                    result.Passed, result.Score);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogRemoteGuardFailed(_logger, ex, guard.Name, context.RequestId);

                if (_options.FailMode == FailMode.Closed)
                {
                    blockReason = $"L3 guard error: {guard.Name}";
                    break;
                }
            }
        }

        return MergeL3Result(context.RequestId, maxScore, maxSeverity,
            l3TriggeredGuards, blockReason, stopwatch.Elapsed.TotalMilliseconds);
    }

    private GuardResult MergeL3Result(
        string requestId,
        double maxScore,
        Severity maxSeverity,
        List<TriggeredGuard> triggeredGuards,
        string? blockReason,
        double latencyMs)
    {
        if (blockReason is not null)
        {
            return GuardResult.Block(requestId, blockReason, maxScore, maxSeverity,
                triggeredGuards, latencyMs);
        }

        // No score-based block here: escalation ran because the local blocking score stayed below BlockThreshold, and
        // every remote guard that refused the text has already set blockReason. A remote guard that passed it decided
        // the escalated suspicion; its score (and any flag-only local score) can flag the check, not block it.
        if (maxScore >= _options.FlagThreshold)
        {
            return GuardResult.Flag(requestId, maxScore, maxSeverity, triggeredGuards, latencyMs);
        }

        return GuardResult.Pass(requestId, latencyMs);
    }

    /// <summary>
    /// Blocks a check whose text is longer than the configured limit, and runs the same result hooks a
    /// guard-triggered block runs. A limit of zero or less means no limit.
    /// </summary>
    /// <summary>
    /// Bounds one guard by <see cref="FluxGuardOptions.GuardTimeoutMs"/>. A guard that outlives it is a guard error
    /// (a <see cref="TimeoutException"/>), so it takes the same <see cref="FailMode"/> path as a guard that throws.
    /// The pipeline stops waiting; it cannot stop the guard, whose work runs on unobserved. A guard that does all
    /// its work before returning its task (the L1 pattern guards) is bounded by the regex match timeout instead.
    /// </summary>
    private async ValueTask<GuardCheckResult> WithGuardTimeoutAsync(
        string guardName,
        ValueTask<GuardCheckResult> pending,
        CancellationToken cancellationToken)
    {
        if (pending.IsCompleted)
        {
            return await pending;
        }

        var timeoutMs = _options.GuardTimeoutMs;
        var task = pending.AsTask();
        try
        {
            return timeoutMs > 0
                ? await task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), cancellationToken)
                : await task.WaitAsync(cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"Guard '{guardName}' did not answer within {timeoutMs} ms.");
        }
    }

    private async Task<GuardResult> BlockForLengthAsync(
        GuardContext context, string guardName, int length, int limit, Stopwatch stopwatch)
    {
        var details = $"Length {length} exceeds the configured maximum of {limit}";
        var result = GuardResult.Block(
            context.RequestId,
            $"{guardName}: {details}",
            1.0,
            Severity.High,
            [new TriggeredGuard
            {
                GuardName = guardName,
                Layer = "L1",
                Confidence = 1.0,
                Severity = Severity.High,
                Details = details
            }],
            stopwatch.Elapsed.TotalMilliseconds);

        await CallResultHooksAsync(context, result);
        await _hooks.OnAfterCheckAsync(context, result);
        return result;
    }

    private async ValueTask CallResultHooksAsync(GuardContext context, GuardResult result)
    {
        switch (result.Decision)
        {
            case GuardDecision.Blocked:
                await _hooks.OnBlockedAsync(context, result);
                break;
            case GuardDecision.Flagged:
                await _hooks.OnFlaggedAsync(context, result);
                break;
            case GuardDecision.NeedsEscalation:
                // NeedsEscalation without remote guards — no specific hook
                break;
            case GuardDecision.Pass:
                await _hooks.OnPassedAsync(context, result);
                break;
        }
    }

    [LoggerMessage(LogLevel.Warning, "Input part {Part} ({MediaType}) of request {RequestId} not checked: no part text extractor reads it")]
    private static partial void LogPartUnchecked(ILogger logger, int part, string mediaType, string requestId);

    [LoggerMessage(LogLevel.Error, "Text extraction of input part {Part} ({MediaType}) failed for request {RequestId}")]
    private static partial void LogPartExtractionFailed(ILogger logger, Exception ex, int part, string mediaType, string requestId);

    [LoggerMessage(LogLevel.Debug, "Check skipped by OnBeforeCheck hook for request {RequestId}")]
    private static partial void LogCheckSkippedByHook(ILogger logger, string requestId);

    [LoggerMessage(LogLevel.Error, "Guard {GuardName} failed in Closed mode, blocking request {RequestId}")]
    private static partial void LogGuardFailedClosedMode(ILogger logger, Exception ex, string guardName, string requestId);

    [LoggerMessage(LogLevel.Warning, "Guard {GuardName} failed in Open mode for request {RequestId}, continuing")]
    private static partial void LogGuardFailedOpenMode(ILogger logger, Exception ex, string guardName, string requestId);

    [LoggerMessage(LogLevel.Debug, "Check cancelled for request {RequestId}")]
    private static partial void LogCheckCancelled(ILogger logger, string requestId);

    [LoggerMessage(LogLevel.Error, "Unexpected error during input check for request {RequestId}")]
    private static partial void LogUnexpectedInputCheckError(ILogger logger, Exception ex, string requestId);

    [LoggerMessage(LogLevel.Warning, "Output guard {GuardName} failed for request {RequestId}")]
    private static partial void LogOutputGuardFailed(ILogger logger, Exception ex, string guardName, string requestId);

    [LoggerMessage(LogLevel.Error, "Unexpected error during output check for request {RequestId}")]
    private static partial void LogUnexpectedOutputCheckError(ILogger logger, Exception ex, string requestId);

    [LoggerMessage(LogLevel.Debug, "L3 escalation skipped by hook for request {RequestId}")]
    private static partial void LogEscalationSkippedByHook(ILogger logger, string requestId);

    [LoggerMessage(LogLevel.Information, "L3 escalation started for request {RequestId}, {GuardCount} remote guard(s)")]
    private static partial void LogEscalationStarted(ILogger logger, string requestId, int guardCount);

    [LoggerMessage(LogLevel.Warning, "L3 escalation timed out for request {RequestId} after {TimeoutMs}ms")]
    private static partial void LogEscalationTimeout(ILogger logger, string requestId, int timeoutMs);

    [LoggerMessage(LogLevel.Debug, "L3 remote guard {GuardName} completed for request {RequestId}: Passed={Passed}, Score={Score}")]
    private static partial void LogRemoteGuardCompleted(ILogger logger, string requestId, string guardName, bool passed, double score);

    [LoggerMessage(LogLevel.Warning, "L3 remote guard {GuardName} failed for request {RequestId}")]
    private static partial void LogRemoteGuardFailed(ILogger logger, Exception ex, string guardName, string requestId);
}
