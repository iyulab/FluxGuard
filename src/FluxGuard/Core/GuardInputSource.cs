namespace FluxGuard.Core;

/// <summary>
/// Who wrote the text a guard judges. Set it on <see cref="GuardContext.Source"/>; it is reported back on
/// <see cref="GuardResult.Source"/> and <see cref="TriggeredGuard.Source"/>.
/// </summary>
/// <remarks>
/// The built-in guards judge every source the same way. A source only changes a verdict through a policy the application
/// sets with <see cref="FluxGuardBuilder.ForSource"/>: which text to trust is the application's decision (an agent's owner
/// typing a request and an anonymous visitor of a public chatbot are both <see cref="Person"/>).
/// </remarks>
public enum GuardInputSource
{
    /// <summary>Not stated. Judged by every guard and pattern; no policy can relax it.</summary>
    Unspecified = 0,

    /// <summary>A message the person using the application typed.</summary>
    Person = 1,

    /// <summary>The result of a tool call (a file's text, a fetched page, a search result) before the model reads it.</summary>
    ToolResult = 2,

    /// <summary>A document retrieved for the model (retrieval-augmented generation).</summary>
    Retrieved = 3,

    /// <summary>A message that arrived from outside the conversation (a channel, mail, another agent's hand-off).</summary>
    External = 4,
}
