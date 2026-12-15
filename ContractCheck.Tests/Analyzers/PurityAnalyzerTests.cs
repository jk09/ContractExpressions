using static ContractCheck.Tests.Analyzers.AnalyzerHarness;
using static ContractCheck.Tests.Analyzers.Snippets;

namespace ContractCheck.Tests.Analyzers;

/// <summary>CCK0010: contract conditions call only pure members and never assign (spec fennel-quarry-z3h8pk).</summary>
public sealed class PurityAnalyzerTests
{
    private const string Types = """
        public interface IQueue
        {
            int Count { get; }
            int Dequeue();
            [Pure] int PeekAt(int index);
            List<int> Items { get; }
            event EventHandler Changed;
        }

        [Pure]
        public static class Spec
        {
            public static bool Sorted(IReadOnlyList<int> xs) => true;
        }

        public sealed record Point(int X, int Y);

        public static class Helpers
        {
            public static bool Check(int value) => value > 0;
        }

        """;

    // Reported

    [Fact]
    public Task A_non_pure_interface_method_in_a_Def_clause_is_reported() => ReportsAsync(
        "CCK0010",
        Define(Types, "Dbc.Def((IQueue x) => x.Dequeue(), (IQueue x) => Contract.Requires([|x.Dequeue()|] >= 0));"),
        "IQueue.Dequeue is not known to be pure", "mark it [Pure]");

    [Fact]
    public Task A_mutating_collection_call_is_reported() => ReportsAsync(
        "CCK0010",
        Define(Types, "Dbc.Def((IQueue x) => Contract.Invariant([|x.Items.Remove(1)|] || true));"),
        "List.Remove is not known to be pure");

    [Fact]
    public Task An_unknown_static_helper_in_an_inline_check_is_reported() => ReportsAsync(
        "CCK0010",
        Method(Types, "Dbc.Requires([|Helpers.Check(n)|]);"),
        "Helpers.Check is not known to be pure");

    [Fact]
    public Task An_increment_in_an_inline_check_is_reported() => ReportsAsync(
        "CCK0010",
        Method(Types, "Dbc.Assert([|n++|] > 0);"),
        "must not increment or decrement");

    [Fact]
    public Task An_assignment_in_an_inline_check_is_reported() => ReportsAsync(
        "CCK0010",
        Method(Types, "Dbc.Invariant(([|n = 3|]) > 0);"),
        "must not assign");

    [Fact]
    public Task A_non_pure_call_in_an_Ensuring_postcondition_is_reported() => ReportsAsync(
        "CCK0010",
        Method(Types, "Dbc.Ensuring(n, r => [|Helpers.Check(r)|]);"),
        "Helpers.Check is not known to be pure");

    [Fact]
    public Task A_non_pure_call_in_a_loop_invariant_is_reported() => ReportsAsync(
        "CCK0010",
        Method(Types, "Dbc.Loop().Invariant(() => [|Helpers.Check(n)|]).Start();"),
        "Helpers.Check is not known to be pure");

    [Fact]
    public Task A_non_pure_call_inside_a_nested_lambda_is_reported() => ReportsAsync(
        "CCK0010",
        Define(Types, "Dbc.Def((IQueue x) => Contract.Invariant(x.Items.All(i => [|Helpers.Check(i)|])));"),
        "Helpers.Check is not known to be pure");

    // Silent

    [Fact]
    public Task Pure_members_and_known_pure_BCL_members_are_silent() => SilentAsync(Define(Types, """
        Dbc.Def((IQueue x) => Contract.Invariant(x.Count >= 0 && x.PeekAt(0) >= 0 && Spec.Sorted(x.Items)));
        Dbc.Def((IQueue x) => Contract.Invariant(x.Items.All(i => i > 0) && x.Items.Contains(1) && x.Items.IndexOf(2) < x.Count));
        Dbc.Def((IQueue x) => Contract.Invariant(Math.Abs(x.Count) == x.Count && x.Count.ToString().StartsWith("1") && x.Count.CompareTo(1) != 0));
        Dbc.Def((IQueue x) => Contract.Invariant(new Point(1, 2) == new Point(1, 2) && new Point(1, 2).ToString().Length > 0));
        Dbc.Def((IQueue x) => Contract.Invariant(ImmutableArray.Create(1, 2).Contains(1) && new List<int> { 1, 2 }.Count == 2));
        Dbc.Def((IQueue x) => x.Dequeue(), (IQueue x) => Contract.Ensures(Contract.ForAll(0, x.Count, i => x.PeekAt(i) >= 0) && x.Count < Contract.OldValue(x.Count)));
        Dbc.Def((IQueue x) => Contract.Invariant(string.IsNullOrEmpty(x.ToString()) || x.GetType().IsInterface || x.Equals(x)));
        """));

    [Fact]
    public Task Delegate_invocation_and_inline_locals_are_silent() => SilentAsync(Method(Types, """
        Func<int, bool> positive = v => v > 0;
        Dbc.Requires(positive(n));
        Dbc.Ensuring(n, r => { int twice = r * 2; twice++; return twice > r; });
        """));

    [Fact]
    public Task Selectors_are_not_conditions() => SilentAsync(Define(Types,
        "Dbc.Def((IQueue x) => x.Dequeue(), (IQueue x) => Contract.Ensures(Contract.Result<int>() >= 0));"));

    [Fact]
    public Task Decidable_scopes_are_left_to_CCK0009() => ReportsAsync(
        "CCK0009",
        Define(Types, "Dbc.Def((IQueue x) => Contract.Invariant([|x.Dequeue()|] >= 0));").Replace("public static class Definitions", "[DecidableContracts] public static class Definitions", StringComparison.Ordinal),
        "not known to be pure");

    private static string Define(string types, string definitions) =>
        Snippets.Define(definitions).Replace("public static class Definitions", types + "public static class Definitions", StringComparison.Ordinal)
            .Replace("using ContractCheck;", "using System.Collections.Immutable;\nusing ContractCheck;", StringComparison.Ordinal);

    private static string Method(string types, string body) => Define(types, "int n = 1;\n" + body);
}
