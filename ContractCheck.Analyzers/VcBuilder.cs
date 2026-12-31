using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace ContractCheck.Analyzers;

/// <summary>
/// Collects the definitions, assumptions and verification conditions of one member in execution order and renders them as
/// SMT-LIB. An assumption is asserted once, before the conditions that may use it, and is guarded by the path it was made
/// on, so the script stays linear in the size of the body.
/// </summary>
internal sealed class VcBuilder
{
    private static readonly Regex Symbol = new(@"\|[^|]*\|", RegexOptions.CultureInvariant);

    private readonly List<Item> items = new();
    private readonly Dictionary<string, int> versions = new(StringComparer.Ordinal);

    /// <summary>The number of verification conditions so far.</summary>
    public int Conditions { get; private set; }

    /// <summary>A constant with an arbitrary value: an input, or a variable after a call or loop changed it.</summary>
    public string Declare(string name, string sort)
    {
        string symbol = Fresh(name);
        items.Add(new Item(symbol, $"(declare-const {symbol} {sort})"));
        return symbol;
    }

    /// <summary>The next version of a variable, with its value.</summary>
    public string Define(string name, string sort, string term)
    {
        string symbol = Fresh(name);
        items.Add(new Item(symbol, $"(define-fun {symbol} () {sort} {term})"));
        return symbol;
    }

    public void Comment(string text) => items.Add(new Item(null, "; " + text));

    public void Assume(string? path, string term, string comment)
    {
        Comment(comment);
        items.Add(new Item(null, $"(assert {(path is null ? term : $"(=> {path} {term})")})"));
    }

    public void Prove(string? path, string goal, string description)
    {
        Comment($"VC {(++Conditions).ToString(CultureInfo.InvariantCulture)}: {description}");
        string assumed = path is null ? string.Empty : $"(assert {path})\n";
        items.Add(new Item(null, $"(push 1)\n{assumed}(assert (not {goal}))\n(check-sat)\n(pop 1)"));
    }

    /// <summary>The lines of the member's section, without definitions nothing uses.</summary>
    public void Render(StringBuilder script, IReadOnlyList<string> declarations)
    {
        // Backwards, so that a definition counts as used only if something after it that stays uses it.
        var used = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<string>();
        foreach (Item item in Enumerable.Reverse(items))
        {
            if (item.Symbol is not null && !used.Contains(item.Symbol))
            {
                continue;
            }

            kept.Add(item.Text);
            if (!item.Text.StartsWith(";", StringComparison.Ordinal))
            {
                foreach (Match match in Symbol.Matches(item.Text))
                {
                    used.Add(match.Value);
                }
            }
        }

        foreach (string declaration in declarations.Where(static d => d[0] is 'G' or 'L').Select(static d => d.Substring(1)))
        {
            // "(declare-fun |name| …" and "(declare-const |name| …"; the receiver is the unquoted constant this.
            if (Symbol.Match(declaration) is not { Success: true } name || declaration.StartsWith("(declare-const this ", StringComparison.Ordinal) || used.Contains(name.Value))
            {
                Line(script, declaration);
            }
        }

        foreach (IGrouping<string, string> distinct in declarations.Where(static d => d[0] == 'D')
                     .Select(static d => d.Substring(1).Split('\t'))
                     .Where(d => used.Contains(d[1]))
                     .GroupBy(static d => d[0], static d => d[1]))
        {
            if (distinct.Count() > 1)
            {
                Line(script, $"(assert (distinct {string.Join(" ", distinct)}))");
            }
        }

        foreach (string text in Enumerable.Reverse(kept))
        {
            Line(script, text);
        }
    }

    /// <summary><c>File.cs(12)</c>, the way the other scripts name source lines.</summary>
    public static string Where(SyntaxNode node)
    {
        FileLinePositionSpan span = node.GetLocation().GetLineSpan();
        return $"{Path.GetFileName(span.Path)}({(span.StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)})";
    }

    private static void Line(StringBuilder script, string text) => script.Append(text).Append('\n');

    /// <summary>C# names can't contain <c>@</c>, so versions never collide with quantified variables or functions.</summary>
    private string Fresh(string name)
    {
        versions.TryGetValue(name, out int version);
        versions[name] = version + 1;
        return SmtTranslator.Quote($"{name}@{version.ToString(CultureInfo.InvariantCulture)}");
    }

    private readonly struct Item(string? symbol, string text)
    {
        public string? Symbol { get; } = symbol;

        public string Text { get; } = text;
    }
}
