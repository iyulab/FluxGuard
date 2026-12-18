using System.Text.RegularExpressions;
using FluxGuard.Abstractions;

namespace FluxGuard.L1.Patterns.PII;

/// <summary>
/// Tells a secret from the place where one goes. Text about a format («<c>postgres://user:password@host</c>»,
/// «<c>?api_key=YOUR_API_KEY</c>»), a reference to a variable and a masked log line match the secret patterns but hold no
/// secret. Every secret pattern asks the same question here, through <see cref="PatternDefinition.Validator"/>. The whole
/// value has to be a placeholder: one real part makes it a secret.
/// </summary>
internal static partial class SecretPlaceholder
{
    private const int MaxLength = 128;

    // More fields than this in one run of text is not a question about a format.
    private const int MaxFields = 32;

    /// <summary>
    /// A labelled value («<c>password=…</c>», «<c>"api_key": "…"</c>»). A match may hold several fields
    /// («<c>Password=****;Pwd=…</c>», compact JSON); the value is a placeholder only when every field that names a secret has one.
    /// </summary>
    public static bool HoldsSecretAfterLabel(string match)
    {
        var start = match.AsSpan().IndexOfAny(':', '=') + 1;
        for (var fields = 0; fields < MaxFields; fields++)
        {
            while (start < match.Length && char.IsWhiteSpace(match[start]))
                start++;

            if (match.Length - start <= MaxLength && IsPlaceholder(match[start..]))
                return false;

            if (!TryReadField(match, start, out var value, out var end) || !IsPlaceholder(value))
                return true;

            var next = SecretLabel().Match(match, end);
            while (next.Success && IsKeyOfStructuredData(match, next))
                next = next.NextMatch();
            if (!next.Success)
                return false;
            start = next.Index + next.Length;
        }

        return true;
    }

    // «"max_tokens":4096», «"CHECK_PASS":{…}»: after a quoted key only a quoted string can be a secret.
    private static bool IsKeyOfStructuredData(string match, Match label)
    {
        if (!label.Value.AsSpan().ContainsAny('"', '\''))
            return false;

        var value = label.Index + label.Length;
        while (value < match.Length && char.IsWhiteSpace(match[value]))
            value++;
        return value < match.Length && match[value] is not ('"' or '\'');
    }

    /// <summary>The credential of an <c>Authorization</c> header: what follows the scheme.</summary>
    public static bool HoldsSecretInHeader(string match) =>
        !IsPlaceholder(match[(match.AsSpan().LastIndexOfAny(" \t\r\n") + 1)..]);

    /// <summary>The password, or the lone token, before the <c>@</c> of a URL.</summary>
    public static bool HoldsSecretInUserInfo(string match)
    {
        var userInfo = match[(match.IndexOf("://", StringComparison.Ordinal) + 3)..^1];
        return !IsPlaceholder(userInfo[(userInfo.IndexOf(':') + 1)..]);
    }

    /// <summary>The value of a URL query parameter.</summary>
    public static bool HoldsSecretInParameter(string match) => !IsPlaceholder(match[(match.IndexOf('=') + 1)..]);

    /// <summary>Whether <paramref name="value"/>, apart from quotes and closing punctuation around it, only stands for a secret.</summary>
    public static bool IsPlaceholder(string value)
    {
        if (value.Length is 0 or > MaxLength)
            return false;

        // The quote goes on past the match, so most of the value is not here to judge.
        if (value[0] is '"' or '\'' && value.IndexOf(value[0], 1) < 0)
            return OpenBracket().IsMatch(value);

        var bracketed = Bracketed().Match(value);
        if (bracketed.Success)
            return LooksLikeAName(bracketed.Groups["name"].Value);

        return OpenBracket().IsMatch(value) || VariableName().IsMatch(value) || Words().IsMatch(value) || Mask().IsMatch(value)
            || (PartlyMasked().IsMatch(value) && value.Count(char.IsAsciiLetterOrDigit) <= 4);
    }

    // <token2> names something; <S3cret9> and <0a1b2c3d> are values that happen to stand in brackets.
    private static bool LooksLikeAName(string name)
    {
        var digits = name.Count(char.IsAsciiDigit);
        return digits == 0 || (digits <= 2 && !(name.Any(char.IsAsciiLetterUpper) && name.Any(char.IsAsciiLetterLower)));
    }

    // The value that starts at `start` and where it ends, when something other than the value follows it.
    private static bool TryReadField(string text, int start, out string value, out int end)
    {
        (value, end) = (string.Empty, text.Length);
        if (start >= text.Length)
            return false;

        if (text[start] is '"' or '\'')
        {
            end = text.IndexOf(text[start], start + 1);
            if (end < 0)
                return false;
            value = text[(start + 1)..end++];
            return end == text.Length || text[end] is ',' or ';' or '}' or ']' or ')';
        }

        var next = NextField().Match(text, start);
        if (!next.Success)
            return false;
        (value, end) = (text[start..next.Index], next.Index);
        return true;
    }

    // A value ends at quotes, closing punctuation or a word in another script («<password>로»). ':' and '=' are left out:
    // «password: password: …» goes on to the real value.
    private const string Start = @"^[""'`(]*";
    private const string End = @"[\s""'`.,;?()\]}>\u0080-\uFFFF]*$";

    // <password>, {password}, {{password}}, ${DB_PASSWORD}, $(DB_PASSWORD), %DB_PASSWORD%, [YOUR-PASSWORD], [REDACTED].
    // No ':' inside: ${DB_PASSWORD:-value} carries its default value.
    [GeneratedRegex(Start + @"(?:<(?<name>[^\W_][\w .\-]*)>|\$?\{{1,2} ?(?:env:|\.)?(?<name>\w[\w .\-]*)\}{1,2}|\$\((?<name>[A-Za-z_]\w*)\)|%(?<name>[A-Za-z_]\w+)%|\[(?<name>[^\W_][\w .\-]*)\])" + End,
        RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Bracketed();

    // «password=<your password>», «password=$(cat file)»: the match ends at the space.
    [GeneratedRegex(Start + @"(?:[<\[{]|\$\()[A-Za-z_\-]+$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OpenBracket();

    // $DB_PASSWORD, $env:DB_PASSWORD, MONGO_PASSWORD
    [GeneratedRegex(Start + @"(?:\$(?:env:)?[A-Z_][A-Z0-9_]*|[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)*_(?:PASSWORD|PASSWD|PASS|PWD|PW|KEY|TOKEN|SECRET))" + End,
        RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex VariableName();

    // Only words that name a secret or ask for one: password, YOUR_API_KEY, your-token-here, changeme, $password.
    [GeneratedRegex(Start + @"[$:@]?(?:(?:your|my|here|insert|enter|paste|replace|change|me|this|with|api|app|access|refresh|auth|bearer|jwt|client|service|account|private|secret|token|key|id|password|passwd|passphrase|pass|pwd|pw|user|name|login|database|db|credentials?|example|sample|placeholder|dummy|default|redacted|masked|hidden|removed|omitted|null|none|undefined|empty|true|false|string|value|guest)[_\-. ]?)+" + End,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Words();

    // ****, xxxx-xxxx, ••••, ..., ____, sk-xxxxxxxx, AKIAXXXXXXXX
    [GeneratedRegex(Start + @"(?:(?=[*•●xX\-]*(?:[*•●]{2}|[xX]{3}))[*•●xX\-]+|(?:AKIA|(?:[A-Za-z]{2,7}[_\-]){1,3})[xX*]{6,}|\.{3,}|…+|_{3,}|\?{3,}|#{3,})" + End,
        RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Mask();

    // ab****yz, sk-****
    [GeneratedRegex(@"[*•●]{3}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PartlyMasked();

    // The next «key=» or «"key":» after a separator. Without one, the separator belongs to the value.
    [GeneratedRegex(@"[;,&](?=[""']?[A-Za-z][\w.\-]*[""']?[:=])", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NextField();

    // A later field that names a secret, whatever the pattern that matched: "token" and "secret" have no pattern of their own.
    [GeneratedRegex(@"(?:pass|pwd|pw|secret|token|key|credential|auth|비밀번호|패스워드|비번|암호)[\w.\-]{0,32}[""']?\s*[:=]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SecretLabel();
}
