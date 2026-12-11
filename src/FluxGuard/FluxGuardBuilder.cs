using FluxGuard.Abstractions;
using FluxGuard.Configuration;
using FluxGuard.Core;
using FluxGuard.Hooks;
using FluxGuard.L1.Patterns;
using FluxGuard.Monitoring;
using FluxGuard.Presets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FluxGuard;

/// <summary>
/// FluxGuard builder
/// Configure FluxGuard instance with fluent API
/// </summary>
public sealed class FluxGuardBuilder
{
    private readonly FluxGuardOptions _options = new();
    private readonly List<IInputGuard> _inputGuards = [];
    private readonly List<IOutputGuard> _outputGuards = [];
    private readonly List<IRemoteGuard> _remoteGuards = [];
    private IFluxGuardHooks _hooks = new FluxGuardHooks();
    private ILoggerFactory _loggerFactory = NullLoggerFactory.Instance;
    private GuardPreset? _requestedPreset;
    private IPatternRegistry? _patternRegistry;
    private IGuardStatsCollector? _stats;
    private IInputPartTextExtractor? _partExtractor;

    /// <summary>
    /// Create new builder instance
    /// </summary>
    public static FluxGuardBuilder Create() => new();

    /// <summary>
    /// Creates a builder and applies <paramref name="configure"/> to it — the one-expression form of
    /// <see cref="Create()"/> followed by configuration calls: <c>FluxGuardBuilder.Create(b => b.WithPreset(...)).Build()</c>.
    /// </summary>
    /// <param name="configure">Configuration applied to the new builder.</param>
    /// <returns>The configured builder.</returns>
    public static FluxGuardBuilder Create(Action<FluxGuardBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new FluxGuardBuilder();
        configure(builder);
        return builder;
    }

    /// <summary>
    /// Set preset
    /// </summary>
    /// <param name="preset">Guard preset</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder WithPreset(GuardPreset preset)
    {
        RequestPreset(preset);
        return this;
    }

    /// <summary>
    /// Set fail mode
    /// </summary>
    /// <param name="failMode">Fail mode</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder WithFailMode(FailMode failMode)
    {
        _options.FailMode = failMode;
        return this;
    }

    /// <summary>
    /// Configure options
    /// </summary>
    /// <param name="configure">Options configuration action</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder Configure(Action<FluxGuardOptions> configure)
    {
        configure(_options);
        return this;
    }

    /// <summary>
    /// Configure input guard options
    /// </summary>
    /// <param name="configure">Input guard options configuration action</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder ConfigureInputGuards(Action<InputGuardOptions> configure)
    {
        configure(_options.InputGuards);
        return this;
    }

    /// <summary>
    /// Configure output guard options
    /// </summary>
    /// <param name="configure">Output guard options configuration action</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder ConfigureOutputGuards(Action<OutputGuardOptions> configure)
    {
        configure(_options.OutputGuards);
        return this;
    }

    /// <summary>
    /// Add input guard
    /// </summary>
    /// <param name="guard">Input guard</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder AddInputGuard(IInputGuard guard)
    {
        _inputGuards.Add(guard);
        return this;
    }

    /// <summary>
    /// Add output guard
    /// </summary>
    /// <param name="guard">Output guard</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder AddOutputGuard(IOutputGuard guard)
    {
        _outputGuards.Add(guard);
        return this;
    }

    /// <summary>
    /// Add L3 remote guard
    /// </summary>
    /// <param name="guard">Remote guard</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder AddRemoteGuard(IRemoteGuard guard)
    {
        _remoteGuards.Add(guard);
        return this;
    }

    /// <summary>
    /// Set hooks
    /// </summary>
    /// <param name="hooks">Hooks instance</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder WithHooks(IFluxGuardHooks hooks)
    {
        _hooks = hooks;
        return this;
    }

    /// <summary>
    /// Set hooks (lambda)
    /// </summary>
    /// <param name="configure">Hooks configuration action</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder WithHooks(Action<LambdaHooksBuilder> configure)
    {
        var builder = new LambdaHooksBuilder();
        configure(builder);
        _hooks = builder.Build();
        return this;
    }

    /// <summary>
    /// Relaxes the input guards for text from one <paramref name="source"/> (<see cref="GuardContext.Source"/>): skip a guard,
    /// or ignore a pattern. Without a policy every source is judged as <see cref="GuardInputSource.Unspecified"/> is — which
    /// text to trust is the application's decision, not the guards'.
    /// </summary>
    /// <param name="source">The source to relax. <see cref="GuardInputSource.Unspecified"/> cannot be relaxed.</param>
    /// <param name="configure">Adds to the policy for that source (calls for the same source add up).</param>
    /// <returns>Builder instance</returns>
    /// <remarks><see cref="Build"/> throws <see cref="InvalidOperationException"/> when a policy names a guard the pipeline does
    /// not have, or (with only built-in input guards) a pattern none of them matches: a misspelled name would relax nothing.</remarks>
    /// <exception cref="ArgumentException"><paramref name="source"/> is <see cref="GuardInputSource.Unspecified"/> or not defined.</exception>
    public FluxGuardBuilder ForSource(GuardInputSource source, Action<SourcePolicy> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        if (source == GuardInputSource.Unspecified || !Enum.IsDefined(source))
            throw new ArgumentException("A policy needs a stated source; Unspecified input is always judged by every guard.", nameof(source));

        if (!_options.SourcePolicies.TryGetValue(source, out var policy))
        {
            policy = new SourcePolicy();
            _options.SourcePolicies[source] = policy;
        }

        configure(policy);
        return this;
    }

    /// <summary>
    /// Set logger factory
    /// </summary>
    /// <param name="loggerFactory">Logger factory</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder WithLogging(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
        return this;
    }

    /// <summary>
    /// Set block threshold
    /// </summary>
    /// <param name="threshold">Threshold (0.0 ~ 1.0)</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder WithBlockThreshold(double threshold)
    {
        _options.BlockThreshold = threshold;
        return this;
    }

    /// <summary>
    /// Set flag threshold
    /// </summary>
    /// <param name="threshold">Threshold (0.0 ~ 1.0)</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder WithFlagThreshold(double threshold)
    {
        _options.FlagThreshold = threshold;
        return this;
    }

    /// <summary>
    /// Feeds a statistics collector (<see cref="InMemoryStatsCollector"/>, or <c>FluxGuardMetrics</c> for
    /// System.Diagnostics.Metrics instruments) from the pipeline: every check, every guard execution with its latency,
    /// and every guard error. Without it nothing is recorded.
    /// </summary>
    /// <param name="stats">Statistics collector</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder WithStats(IGuardStatsCollector stats)
    {
        _stats = stats ?? throw new ArgumentNullException(nameof(stats));
        return this;
    }

    /// <summary>
    /// Reads the non-text parts of an input (<see cref="GuardContext.Parts"/> — attached images) into text the input guards
    /// judge. Without one, such parts are not judged and <see cref="GuardResult.UncheckedParts"/> counts them.
    /// </summary>
    /// <param name="extractor">The consumer's extractor (OCR, or its own vision model with a transcribe-only prompt).</param>
    /// <returns>Builder instance</returns>
    public FluxGuardBuilder WithPartTextExtractor(IInputPartTextExtractor extractor)
    {
        _partExtractor = extractor ?? throw new ArgumentNullException(nameof(extractor));
        return this;
    }

    /// <summary>
    /// Build FluxGuard instance
    /// </summary>
    /// <returns>FluxGuard instance</returns>
    /// <remarks>
    /// A requested preset (<see cref="WithPreset"/> or one of the <c>Apply…Preset</c> extensions) is turned into guards
    /// here, from the options as they stand when the pipeline is built - so a switch configured before or after the
    /// preset was requested reaches its guard either way. A builder that was given no input or output guard and no
    /// preset gets the preset named by <see cref="FluxGuardOptions.Preset"/> (standard by default): the default is a
    /// guarded pipeline, never an empty one. A builder given guards and no preset gets exactly those guards.
    /// </remarks>
    public IFluxGuard Build()
    {
        var inputGuards = new List<IInputGuard>(_inputGuards);
        var outputGuards = new List<IOutputGuard>(_outputGuards);

        var preset = _requestedPreset
            ?? (_inputGuards.Count == 0 && _outputGuards.Count == 0 ? _options.Preset : (GuardPreset?)null);
        IPatternRegistry? registry = null;
        if (preset is { } requested)
        {
            registry = _patternRegistry ?? new PatternRegistry();
            inputGuards.AddRange(PresetGuards.InputGuards(requested, registry, _options));
            outputGuards.AddRange(PresetGuards.OutputGuards(requested, registry, _options));
        }

        ValidateSourcePolicies(inputGuards, registry ?? _patternRegistry);

        return new FluxGuardCore(_options, inputGuards, outputGuards, _remoteGuards, _hooks, _loggerFactory, _stats, _partExtractor);
    }

    /// <summary>
    /// A <see cref="SourcePolicy"/> that names a guard or a pattern this pipeline does not have would relax nothing, silently.
    /// Guard names are checked against the input and remote guards; pattern names against the pattern registry when every
    /// input guard is a built-in one (a custom guard may honour names of its own patterns).
    /// </summary>
    private void ValidateSourcePolicies(IReadOnlyList<IInputGuard> inputGuards, IPatternRegistry? registry)
    {
        if (_options.SourcePolicies.Count == 0)
            return;

        var guardNames = inputGuards.Select(g => g.Name).Concat(_remoteGuards.Select(g => g.Name)).ToHashSet(StringComparer.Ordinal);
        var builtInOnly = inputGuards.All(g => g.GetType().Assembly == typeof(FluxGuardBuilder).Assembly);
        var patternNames = builtInOnly && registry is not null
            ? registry.GetAllPatterns().Values.SelectMany(list => list).SelectMany(p => new[] { p.Name, p.Id }).ToHashSet(StringComparer.Ordinal)
            : null;

        foreach (var (source, policy) in _options.SourcePolicies)
        {
            if (policy.SkippedGuards.FirstOrDefault(name => !guardNames.Contains(name)) is { } unknownGuard)
                throw new InvalidOperationException($"The {source} policy skips guard '{unknownGuard}', which this pipeline does not have.");

            if (patternNames is not null && policy.IgnoredPatterns.FirstOrDefault(name => !patternNames.Contains(name)) is { } unknownPattern)
                throw new InvalidOperationException($"The {source} policy ignores pattern '{unknownPattern}', which no guard of this pipeline matches.");
        }
    }

    /// <summary>Asks for a preset's guards; they are created in <see cref="Build"/> from the final options.</summary>
    internal FluxGuardBuilder RequestPreset(GuardPreset preset)
    {
        _options.Preset = preset;
        _requestedPreset = preset;
        return this;
    }

    /// <summary>Uses a shared pattern registry (the dependency-injection path) instead of a private one.</summary>
    internal FluxGuardBuilder WithPatternRegistry(IPatternRegistry registry)
    {
        _patternRegistry = registry;
        return this;
    }

    internal FluxGuardOptions GetOptions() => _options;
    internal IReadOnlyList<IInputGuard> GetInputGuards() => _inputGuards;
    internal IReadOnlyList<IOutputGuard> GetOutputGuards() => _outputGuards;
    internal IReadOnlyList<IRemoteGuard> GetRemoteGuards() => _remoteGuards;
    internal IFluxGuardHooks GetHooks() => _hooks;
    internal ILoggerFactory GetLoggerFactory() => _loggerFactory;
}

/// <summary>
/// Lambda-based hooks builder
/// </summary>
public sealed class LambdaHooksBuilder
{
    private Func<GuardContext, ValueTask<bool>>? _onBeforeCheck;
    private Func<GuardContext, GuardResult, ValueTask>? _onAfterCheck;
    private Func<GuardContext, GuardResult, ValueTask>? _onBlocked;
    private Func<GuardContext, GuardResult, ValueTask>? _onPassed;
    private Func<GuardContext, GuardResult, ValueTask>? _onFlagged;
    private Func<GuardContext, GuardResult, ValueTask<FailDecision?>>? _onCustomDecision;
    private Func<GuardContext, string, Exception, ValueTask<FailDecision>>? _onGuardError;

    /// <summary>
    /// Set before check hook
    /// </summary>
    public LambdaHooksBuilder OnBeforeCheck(Func<GuardContext, ValueTask<bool>> handler)
    {
        _onBeforeCheck = handler;
        return this;
    }

    /// <summary>
    /// Set after check hook
    /// </summary>
    public LambdaHooksBuilder OnAfterCheck(Func<GuardContext, GuardResult, ValueTask> handler)
    {
        _onAfterCheck = handler;
        return this;
    }

    /// <summary>
    /// Set blocked hook
    /// </summary>
    public LambdaHooksBuilder OnBlocked(Func<GuardContext, GuardResult, ValueTask> handler)
    {
        _onBlocked = handler;
        return this;
    }

    /// <summary>
    /// Set passed hook
    /// </summary>
    public LambdaHooksBuilder OnPassed(Func<GuardContext, GuardResult, ValueTask> handler)
    {
        _onPassed = handler;
        return this;
    }

    /// <summary>
    /// Set flagged hook
    /// </summary>
    public LambdaHooksBuilder OnFlagged(Func<GuardContext, GuardResult, ValueTask> handler)
    {
        _onFlagged = handler;
        return this;
    }

    /// <summary>
    /// Set custom decision hook
    /// </summary>
    public LambdaHooksBuilder OnCustomDecision(
        Func<GuardContext, GuardResult, ValueTask<FailDecision?>> handler)
    {
        _onCustomDecision = handler;
        return this;
    }

    /// <summary>
    /// Set guard error hook
    /// </summary>
    public LambdaHooksBuilder OnGuardError(
        Func<GuardContext, string, Exception, ValueTask<FailDecision>> handler)
    {
        _onGuardError = handler;
        return this;
    }

    internal IFluxGuardHooks Build() => new LambdaHooks(
        _onBeforeCheck,
        _onAfterCheck,
        _onBlocked,
        _onPassed,
        _onFlagged,
        _onCustomDecision,
        _onGuardError);
}

internal sealed class LambdaHooks(
    Func<GuardContext, ValueTask<bool>>? onBeforeCheck,
    Func<GuardContext, GuardResult, ValueTask>? onAfterCheck,
    Func<GuardContext, GuardResult, ValueTask>? onBlocked,
    Func<GuardContext, GuardResult, ValueTask>? onPassed,
    Func<GuardContext, GuardResult, ValueTask>? onFlagged,
    Func<GuardContext, GuardResult, ValueTask<FailDecision?>>? onCustomDecision,
    Func<GuardContext, string, Exception, ValueTask<FailDecision>>? onGuardError)
    : FluxGuardHooks
{
    public override ValueTask<bool> OnBeforeCheckAsync(GuardContext context)
        => onBeforeCheck?.Invoke(context) ?? base.OnBeforeCheckAsync(context);

    public override ValueTask OnAfterCheckAsync(GuardContext context, GuardResult result)
        => onAfterCheck?.Invoke(context, result) ?? base.OnAfterCheckAsync(context, result);

    public override ValueTask OnBlockedAsync(GuardContext context, GuardResult result)
        => onBlocked?.Invoke(context, result) ?? base.OnBlockedAsync(context, result);

    public override ValueTask OnPassedAsync(GuardContext context, GuardResult result)
        => onPassed?.Invoke(context, result) ?? base.OnPassedAsync(context, result);

    public override ValueTask OnFlaggedAsync(GuardContext context, GuardResult result)
        => onFlagged?.Invoke(context, result) ?? base.OnFlaggedAsync(context, result);

    public override ValueTask<FailDecision?> OnCustomDecisionAsync(
        GuardContext context, GuardResult result)
        => onCustomDecision?.Invoke(context, result) ?? base.OnCustomDecisionAsync(context, result);

    public override ValueTask<FailDecision> OnGuardErrorAsync(
        GuardContext context, string guardName, Exception exception)
        => onGuardError?.Invoke(context, guardName, exception)
            ?? base.OnGuardErrorAsync(context, guardName, exception);
}
