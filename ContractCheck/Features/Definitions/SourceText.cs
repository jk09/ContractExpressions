using System.Text;

namespace ContractCheck;

/// <summary>
/// Turns the text the compiler captured for a <c>Dbc.Def</c> argument (<c>[CallerArgumentExpression]</c>) into the texts
/// failure messages quote: comments dropped, whitespace collapsed, the lambda body and its <c>Contract.*</c> condition
/// split off (clause lambdas are expression trees, so a body is always one expression, never a block). A small tokenizer skips string and character literals, so <c>=&gt;</c>, <c>,</c> or <c>)</c> inside them
/// never count. Nothing here throws: text that cannot be understood yields <see langword="null"/>, and callers fall back
/// to <see cref="ExpressionPrinter"/>.
/// </summary>
internal static class SourceText
{
    /// <summary>The body of a clause lambda and the condition of its <c>Contract.*</c> call.</summary>
    internal readonly record struct Clause(string ContractText, string ConditionText);

    /// <summary>
    /// Drops comments, collapses every run of whitespace (comments included) outside literals into one space, or into none
    /// after <c>(</c>/<c>[</c> and before <c>)</c>/<c>]</c>/<c>,</c>/<c>;</c>, and trims the result; <see langword="null"/>
    /// for missing or blank text.
    /// </summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var b = new StringBuilder(text.Length);
        bool pendingSpace = false;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] is '/' or '*')
            {
                i = SkipComment(text, i);
                pendingSpace = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                pendingSpace = true;
                i++;
                continue;
            }

            if (pendingSpace && b.Length > 0 && b[^1] is not ('(' or '[') && c is not (')' or ']' or ',' or ';'))
            {
                b.Append(' ');
            }

            pendingSpace = false;
            int end = LiteralEnd(text, i);
            if (end > i)
            {
                b.Append(text, i, end - i);
                i = end;
            }
            else
            {
                b.Append(c);
                i++;
            }
        }

        return b.Length == 0 ? null : b.ToString();
    }

    /// <summary>
    /// Splits the text of a clause lambda, e.g. <c>(IStack x) =&gt; Contract.Requires(x.Count &gt; 0, "empty")</c>, into its
    /// body <c>Contract.Requires(x.Count &gt; 0, "empty")</c> and condition <c>x.Count &gt; 0</c>. The body must be a call
    /// of <paramref name="methodName"/>, optionally qualified (<c>Contract.</c>, <c>global::System.Diagnostics.Contracts.Contract.</c>,
    /// or nothing under <c>using static</c>) and with type arguments.
    /// </summary>
    public static Clause? SplitClause(string? lambdaText, string methodName)
    {
        if (Normalize(lambdaText) is not { } text || LambdaBody(text) is not { } body)
        {
            return null;
        }

        // Head: [qualifier.]Name[<...>]
        int open = body.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0)
        {
            return null;
        }

        string head = body[..open].TrimEnd();
        if (head.EndsWith('>'))
        {
            int angle = head.IndexOf('<', StringComparison.Ordinal);
            if (angle <= 0)
            {
                return null;
            }

            head = head[..angle].TrimEnd();
        }

        int dot = head.LastIndexOfAny(['.', ':']);
        string name = head[(dot + 1)..].Trim();
        if (name != methodName || !IsQualifier(head[..(dot + 1)]))
        {
            return null;
        }

        int close = Matching(body, open);
        if (close != body.Length - 1)
        {
            return null;
        }

        int comma = TopLevel(body, open + 1, close, ',');
        string condition = body[(open + 1)..(comma < 0 ? close : comma)].Trim();
        return condition.Length == 0 ? null : new Clause(body, condition);
    }

    /// <summary>The body of a lambda's text (the text after its top-level <c>=&gt;</c>), or <see langword="null"/> if it has none.</summary>
    public static string? LambdaBody(string normalizedLambda)
    {
        int arrow = TopLevelArrow(normalizedLambda);
        string? body = arrow < 0 ? null : normalizedLambda[(arrow + 2)..].Trim();
        return string.IsNullOrEmpty(body) ? null : body;
    }

    private static bool IsQualifier(string qualifier)
    {
        foreach (char c in qualifier)
        {
            if (!(char.IsLetterOrDigit(c) || c is '_' or '.' or ':' or '@'))
            {
                return false;
            }
        }

        return true;
    }

    private static int TopLevelArrow(string text)
    {
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            int end = LiteralEnd(text, i);
            if (end > i)
            {
                i = end - 1;
                continue;
            }

            switch (text[i])
            {
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}':
                    depth--;
                    break;
                case '=' when depth == 0 && i + 1 < text.Length && text[i + 1] == '>':
                    return i;
            }
        }

        return -1;
    }

    /// <summary>The first <paramref name="separator"/> in [<paramref name="start"/>, <paramref name="end"/>) outside brackets and literals, or -1.</summary>
    private static int TopLevel(string text, int start, int end, char separator)
    {
        int depth = 0;
        for (int i = start; i < end; i++)
        {
            int literalEnd = LiteralEnd(text, i);
            if (literalEnd > i)
            {
                i = literalEnd - 1;
                continue;
            }

            char c = text[i];
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
            }
            else if (c == separator && depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The index of the bracket that closes the one at <paramref name="open"/>, or -1.</summary>
    private static int Matching(string text, int open)
    {
        int depth = 0;
        for (int i = open; i < text.Length; i++)
        {
            int end = LiteralEnd(text, i);
            if (end > i)
            {
                i = end - 1;
                continue;
            }

            char c = text[i];
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}' && --depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static int SkipComment(string text, int i)
    {
        if (text[i + 1] == '/')
        {
            int newline = text.IndexOf('\n', i);
            return newline < 0 ? text.Length : newline;
        }

        int close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
        return close < 0 ? text.Length : close + 2;
    }

    /// <summary>
    /// If a string or character literal starts at <paramref name="i"/>, the index just after it; otherwise <paramref name="i"/>.
    /// Handles regular, verbatim (<c>@"..."</c>), interpolated (<c>$"..."</c>, with nested holes), raw (<c>"""..."""</c>)
    /// and UTF-8 (<c>"..."u8</c>) strings and character literals. An unterminated literal runs to the end of the text.
    /// </summary>
    private static int LiteralEnd(string text, int i)
    {
        int p = i;
        bool verbatim = false;
        int dollars = 0;
        while (p < text.Length && text[p] is '$' or '@')
        {
            if (text[p] == '$')
            {
                dollars++;
            }
            else
            {
                verbatim = true;
            }

            p++;
        }

        if (p >= text.Length)
        {
            return i;
        }

        if (text[p] == '\'' && p == i)
        {
            return CharEnd(text, p);
        }

        if (text[p] != '"')
        {
            return i;
        }

        int quotes = 0;
        while (p + quotes < text.Length && text[p + quotes] == '"')
        {
            quotes++;
        }

        int end = quotes >= 3
            ? RawEnd(text, p, quotes, dollars)
            : quotes == 2 ? p + 2 // empty string ""
            : RegularEnd(text, p + 1, verbatim, dollars > 0);
        return SkipUtf8Suffix(text, end);
    }

    private static int SkipUtf8Suffix(string text, int end) =>
        end + 1 < text.Length && text[end] is 'u' or 'U' && text[end + 1] == '8' ? end + 2 : end;

    private static int CharEnd(string text, int p)
    {
        for (int i = p + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == '\'')
            {
                return i + 1;
            }
        }

        return text.Length;
    }

    private static int RegularEnd(string text, int i, bool verbatim, bool interpolated)
    {
        while (i < text.Length)
        {
            char c = text[i];
            if (!verbatim && c == '\\')
            {
                i += 2;
                continue;
            }

            if (c == '"')
            {
                if (verbatim && i + 1 < text.Length && text[i + 1] == '"')
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            if (interpolated && c == '{')
            {
                if (i + 1 < text.Length && text[i + 1] == '{')
                {
                    i += 2;
                    continue;
                }

                i = HoleEnd(text, i);
                continue;
            }

            i++;
        }

        return text.Length;
    }

    private static int RawEnd(string text, int p, int quotes, int dollars)
    {
        string delimiter = new('"', quotes);
        int i = p + quotes;
        while (i < text.Length)
        {
            if (dollars > 0 && text[i] == '{' && Run(text, i, '{') >= dollars)
            {
                int run = Run(text, i, '{');
                i = HoleEnd(text, i + run - 1);
                continue;
            }

            if (string.CompareOrdinal(text, i, delimiter, 0, quotes) == 0)
            {
                return i + quotes;
            }

            i++;
        }

        return text.Length;
    }

    private static int Run(string text, int i, char c)
    {
        int n = 0;
        while (i + n < text.Length && text[i + n] == c)
        {
            n++;
        }

        return n;
    }

    /// <summary>The index after the <c>}</c> that closes the interpolation hole opened at <paramref name="open"/>.</summary>
    private static int HoleEnd(string text, int open)
    {
        int depth = 0;
        for (int i = open; i < text.Length; i++)
        {
            int end = LiteralEnd(text, i);
            if (end > i)
            {
                i = end - 1;
                continue;
            }

            if (text[i] == '{')
            {
                depth++;
            }
            else if (text[i] == '}' && --depth == 0)
            {
                return i + 1;
            }
        }

        return text.Length;
    }
}
