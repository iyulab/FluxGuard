using System.Text;

namespace FluxGuard.Streaming;

/// <summary>
/// What of a stream has gone to the reader and what still waits: takes the places the guards want replaced, and releases the
/// text up to a position with those places changed.
/// </summary>
internal sealed class HeldOutput(int maxHeld)
{
    // A guard that names places reports them again on every call; a guard that suppresses a chunk says so once.
    private readonly List<(TextReplacement Place, TokenValidation Verdict)> _places = [];
    private readonly List<(TextReplacement Place, TokenValidation Verdict)> _chunks = [];

    /// <summary>Characters of the stream the reader has been given (or was given a replacement for).</summary>
    public int Forwarded { get; private set; }

    /// <summary>Forget the places of the previous round: they are reported anew.</summary>
    public void BeginRound() => _places.Clear();

    public void Replace(TokenValidation verdict, IReadOnlyList<TextReplacement> places)
    {
        foreach (var place in places)
        {
            if (place.Length > 0 && place.End > Forwarded)
            {
                _places.Add((place, verdict));
            }
        }
    }

    public void ReplaceChunk(TokenValidation verdict, int start, int length)
    {
        if (length > 0)
        {
            _chunks.Add((new TextReplacement(start, length, verdict.ReplacementText ?? string.Empty, verdict.Pattern), verdict));
        }
    }

    /// <summary>
    /// The text from <see cref="Forwarded"/> up to <paramref name="upTo"/> with the places in it replaced, or null when
    /// there is nothing to forward, and the verdict on the first place it replaced. A place is never cut: one that reaches past <paramref name="upTo"/> waits as a whole.
    /// </summary>
    public (string? Text, TokenValidation? Replaced) Release(string buffer, int upTo)
    {
        var places = _places.Concat(_chunks).OrderBy(p => p.Place.Start).ThenByDescending(p => p.Place.Length).ToList();

        // The limit wins over a guard that wants to wait longer; a place across the limit then goes out whole.
        var limit = buffer.Length - maxHeld;
        upTo = Math.Clamp(upTo, Forwarded, buffer.Length);
        for (var i = places.Count - 1; i >= 0; i--)
        {
            if (places[i].Place.Start < upTo && places[i].Place.End > upTo)
            {
                upTo = Math.Max(Forwarded, places[i].Place.Start);
            }
        }

        upTo = Math.Max(upTo, limit);

        var text = new StringBuilder();
        TokenValidation? replaced = null;
        var position = Forwarded;
        foreach (var (place, verdict) in places)
        {
            if (place.Start >= upTo)
            {
                break;
            }

            if (place.End <= position)
            {
                continue;
            }

            if (place.Start >= position)
            {
                text.Append(buffer, position, place.Start - position).Append(place.Text);
                replaced ??= verdict with { Pattern = place.Pattern ?? verdict.Pattern };
            }

            // Overlapping places are one: the first one's text stands for all of it.
            position = place.End;
        }

        if (position < upTo)
        {
            text.Append(buffer, position, upTo - position);
            position = upTo;
        }

        Forwarded = position;
        _chunks.RemoveAll(c => c.Place.End <= position);
        return (text.Length == 0 ? null : text.ToString(), replaced);
    }
}
