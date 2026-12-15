using static ContractCheck.Tests.Analyzers.AnalyzerHarness;
using static ContractCheck.Tests.Analyzers.Snippets;

namespace ContractCheck.Tests.Analyzers;

/// <summary>CCK0009: clauses of [DecidableContracts] classes stay in the decidable fragment.</summary>
public sealed class DecidabilityAnalyzerTests
{
    private const string Numbers = """
        public interface INumbers
        {
            int Count { get; }
            decimal Balance { get; }
            double Ratio { get; }
            int[] Data { get; }
            bool Ready { get; }
            string Name { get; }
            int? Maybe { get; }
            int this[int index] { get; }
            int Square(int x);
            void Deposit(decimal amount);
            [Pure] int Weight(int i);
            int Next();
        }

        [Pure]
        public static class Pure
        {
            public static int Twice(int x) => 2 * x;
        }

        """;

    /// <summary>The prelude, <see cref="Numbers"/> and <paramref name="definitions"/> in a class marked [DecidableContracts].</summary>
    private static string Decidable(string definitions) => Prelude + Numbers + $$"""
        [DecidableContracts]
        public sealed class NumbersContracts
        {
            public NumbersContracts()
            {
                {{definitions}}
            }
        }
        """;

    private static Task Undecidable(string clauses, params string[] fragments) => ReportsAsync("CCK0009", Decidable(clauses), fragments);

    // Opt-in

    [Fact]
    public Task Classes_without_the_attribute_are_not_checked() => SilentAsync(Prelude + Numbers + """
        public sealed class NumbersContracts
        {
            public NumbersContracts()
            {
                Dbc.Def((INumbers x, int a) => x.Square(a), (INumbers x, int a) => Contract.Ensures(Contract.Result<int>() == a * a));
            }
        }
        """);

    [Fact]
    public Task The_attribute_on_a_containing_type_opts_in() => ReportsAsync("CCK0009", Prelude + Numbers + """
        [DecidableContracts]
        public static class Outer
        {
            public sealed class NumbersContracts
            {
                public NumbersContracts()
                {
                    Dbc.Def((INumbers x, int a) => x.Square(a), (INumbers x, int a) => Contract.Ensures(Contract.Result<int>() == [|a * a|]));
                }
            }
        }
        """, "nonlinear arithmetic");

    [Fact]
    public Task The_attribute_on_the_assembly_opts_in() => ReportsAsync(
        "CCK0009",
        Prelude.Replace("using ContractCheck;", "using ContractCheck;\n[assembly: DecidableContracts]", StringComparison.Ordinal) + Numbers + """
            public sealed class NumbersContracts
            {
                public NumbersContracts()
                {
                    Dbc.Def((INumbers x, int a) => x.Square(a), (INumbers x, int a) => Contract.Ensures(Contract.Result<int>() == [|a * a|]));
                }
            }
            """,
        "nonlinear arithmetic");

    // The fragment

    [Fact]
    public Task Linear_arithmetic_equality_and_uninterpreted_functions_are_decidable() => SilentAsync(Decidable("""
        Dbc.Def((INumbers x, decimal amount) => x.Deposit(amount),
            (INumbers x, decimal amount) => Contract.Requires(amount > 0, "positive"),
            (INumbers x, decimal amount) => Contract.Requires<ArgumentException>(amount <= 1000m - x.Balance),
            (INumbers x, decimal amount) => Contract.Ensures(x.Balance == Contract.OldValue(x.Balance) + amount),
            (INumbers x, decimal amount) => Contract.EnsuresOnThrow<InvalidOperationException>(x.Balance == Contract.OldValue(x.Balance)));
        Dbc.Def((INumbers x, int a) => x.Square(a),
            (INumbers x, int a) => Contract.Requires(a >= -46340 && a <= 46340 || !(a != 0)),
            (INumbers x, int a) => Contract.Ensures(Contract.Result<int>() >= 0 ? 3 * a - a / 2 + a % 4 >= -x.Count : x.Ready),
            (INumbers x, int a) => Contract.Ensures(x.Weight(a) == Pure.Twice(Math.Max(a, 0)) + x[a] - x.Data[a] + x.Name.Length),
            (INumbers x, int a) => Contract.Ensures(x.Name != null && !string.IsNullOrEmpty(x.Name) && x.Name == "n" | x.Name == null),
            (INumbers x, int a) => Contract.Ensures((x.Maybe ?? 0) == a.CompareTo(x.Count) && Equals(x.Name, x.Name) && (long)a + 'c' > 0));
        Dbc.Def((INumbers x) => Contract.Invariant(x.Count >= 0 && x.Data.Length == x.Count));
        """));

    [Fact]
    public Task Bounded_quantifiers_without_alternation_are_decidable() => SilentAsync(Decidable("""
        Dbc.Def((INumbers x) => Contract.Invariant(Contract.ForAll(0, x.Count, i => x[i] >= 0 && Contract.ForAll(i + 1, x.Count, j => x[i] <= x[j]))),
            (INumbers x) => Contract.Invariant(!Contract.Exists(0, x.Count, i => x.Data[i] < 0)),
            (INumbers x) => Contract.Invariant(!Contract.ForAll(0, x.Count, i => Contract.ForAll(0, i, j => x[j] == 0))),
            (INumbers x) => Contract.Invariant(x.Count == 0 || Contract.Exists(0, x.Count, i => Contract.Exists(0, i, j => x[i] == x[j]))));
        Dbc.Def((INumbers x, int a) => x.Square(a),
            (INumbers x, int a) => Contract.Ensures(Contract.ForAll(0, x.Count, i => x[i] == Contract.OldValue(x[i]))));
        """));

    [Fact]
    public Task Nonlinear_multiplication_is_reported() => Undecidable(
        "Dbc.Def((INumbers x, int a) => x.Square(a), (INumbers x, int a) => Contract.Ensures(Contract.Result<int>() == [|a * a|]));",
        "a * a is outside the decidable fragment", "nonlinear arithmetic: a product of two variables");

    [Fact]
    public Task Division_by_a_variable_is_reported() => Undecidable(
        "Dbc.Def((INumbers x, int a) => x.Square(a), (INumbers x, int a) => Contract.Requires([|x.Count % a|] == 0));",
        "% by a value that isn't a non-zero constant");

    [Fact]
    public Task Division_by_zero_is_reported() => Undecidable(
        "Dbc.Def((INumbers x, int a) => x.Square(a), (INumbers x, int a) => Contract.Requires([|a / 0|] == 0));",
        "/ by a value that isn't a non-zero constant");

    [Fact]
    public Task Floating_point_comparisons_are_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant([|x.Ratio >= 0.5|]));",
        "floating-point comparison");

    [Fact]
    public Task Floating_point_arithmetic_is_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant((int)([|x.Ratio * 2|]) >= x.Count));",
        "floating-point arithmetic");

    [Fact]
    public Task Bitwise_operators_are_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant(([|x.Count & 1|]) == 0));",
        "bitwise or shift operator");

    [Fact]
    public Task Collection_quantifiers_are_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant([|Contract.ForAll(x.Data, d => d >= 0)|]));",
        "Contract.ForAll over a collection is an unbounded quantifier", "Contract.ForAll(0, xs.Length, i => ... xs[i] ...)");

    [Fact]
    public Task Linq_is_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant([|x.Data.Sum()|] >= 0));",
        "LINQ (Sum) iterates a collection");

    [Fact]
    public Task A_universal_inside_an_existential_is_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant(Contract.Exists(0, x.Count, i => [|Contract.ForAll(0, x.Count, j => x[i] >= x[j])|])));",
        "quantifier alternation: this universal quantifier is nested in an existential one");

    [Fact]
    public Task Negation_turns_a_nested_existential_into_alternation() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant(Contract.Exists(0, x.Count, i => ![|Contract.Exists(0, x.Count, j => x[j] > x[i])|])));",
        "quantifier alternation: this universal quantifier is nested in an existential one");

    [Fact]
    public Task Negation_of_a_universal_over_an_existential_is_alternation() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant(!Contract.ForAll(0, x.Count, i => [|Contract.Exists(0, x.Count, j => x[j] > x[i])|])));",
        "quantifier alternation: this universal quantifier is nested in an existential one");

    [Fact]
    public Task A_quantifier_under_boolean_equality_is_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant(x.Ready == [|Contract.ForAll(0, x.Count, i => x[i] > 0)|]));",
        "is both universal and existential here");

    [Fact]
    public Task A_quantifier_as_a_function_argument_is_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant(Equals([|Contract.ForAll(0, x.Count, i => x[i] > 0)|], x.Ready)));",
        "Contract.ForAll used as a value");

    [Fact]
    public Task Calls_that_are_not_known_to_be_pure_are_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant([|x.Next()|] > 0));",
        "call to INumbers.Next, which is not known to be pure", "mark it [Pure]");

    [Fact]
    public Task String_methods_are_pure_uninterpreted_functions() => SilentAsync(Decidable(
        "Dbc.Def((INumbers x) => Contract.Invariant(x.Name.Contains(\"a\")));"));

    [Fact]
    public Task String_concatenation_is_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant([|x.Name + \"a\"|] != \"b\"));",
        "string concatenation");

    [Fact]
    public Task Object_creation_is_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant([|new object()|] != null));",
        "object creation is not a logical term");

    [Fact]
    public Task Lambdas_outside_a_bounded_quantifier_are_reported() => Undecidable(
        "Dbc.Def((INumbers x) => Contract.Invariant(Equals([|(Func<int>)(() => 1)|], null)));",
        "a lambda is higher-order");

    [Fact]
    public async Task Each_offending_subexpression_is_reported_once()
    {
        var diagnostics = await AnalyzeAsync(Decidable("""
            Dbc.Def((INumbers x, int a) => x.Square(a),
                (INumbers x, int a) => Contract.Requires(a * a > x.Count * x.Count),
                (INumbers x, int a) => Contract.Ensures(Contract.Result<int>() == a * a + x.Next()));
            """));
        Assert.Equal(["a * a", "x.Count * x.Count", "a * a", "x.Next()"], diagnostics.OrderBy(d => d.Location.SourceSpan.Start).Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Split(" is outside")[0]));
        Assert.All(diagnostics, d => Assert.Equal("CCK0009", d.Id));
    }
    // Dbc.Loop clauses

    /// <summary>The prelude plus a method holding <paramref name="body"/>, with <paramref name="attributes"/> on the class and on the method.</summary>
    private static string Loop(string body, string classAttribute = "", string methodAttribute = "[DecidableContracts]") => Prelude + Numbers + $$"""
        {{classAttribute}}
        public sealed class Algorithms
        {
            private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);

            [Pure]
            private static int Clamp(int a) => a < 0 ? 0 : a;

            private static bool Done() => true;

            {{methodAttribute}}
            public int Run(int[] a, int n)
            {
                int i = 0;
                long root = 0;
                {{body}}
                return i;
            }
        }
        """;

    [Fact]
    public async Task Loop_clauses_without_the_attribute_are_not_checked() =>
        Assert.DoesNotContain(
            await AnalyzeAsync(Loop(
                "Dbc.Loop().Invariant(() => root * root <= n).Variant(() => n - root * root).Until(() => Gcd(i, n) == 1).Start();",
                methodAttribute: "")),
            d => d.Id == "CCK0009");

    [Fact]
    public Task Linear_loop_clauses_are_decidable() => SilentAsync(Loop("""
        Dbc.Loop()
            .Invariant(() => 0 <= i && i <= a.Length, "in_range")
            .Invariant(() => Contract.ForAll(0, i, j => a[j] <= Clamp(n)))
            .Invariant(() => { return i >= 0; })
            .Variant(() => a.Length - i, "decreasing")
            .Until(() => i == a.Length || a[i] > 2 * n)
            .Body(() => i++)
            .Run();
        """));

    [Fact]
    public Task The_attribute_on_the_class_opts_in_loops() => ReportsAsync(
        "CCK0009",
        Loop("Dbc.Loop().Invariant(() => [|root * root|] <= n).Start();", classAttribute: "[DecidableContracts]", methodAttribute: ""),
        "nonlinear arithmetic");

    [Fact]
    public Task Nonlinear_loop_invariants_are_reported() => ReportsAsync(
        "CCK0009",
        Loop("Dbc.Loop().Invariant(() => [|root * root|] <= n).Start();"),
        "root * root is outside the decidable fragment", "nonlinear arithmetic");

    [Fact]
    public Task Nonlinear_loop_variants_are_reported() => ReportsAsync(
        "CCK0009",
        Loop("Dbc.Loop().Variant(() => n - [|root * root|]).Start();"),
        "nonlinear arithmetic");

    [Fact]
    public Task Impure_calls_in_Until_are_reported() => ReportsAsync(
        "CCK0009",
        Loop("Dbc.Loop().Until(() => [|Gcd(i, n)|] == 1).Body(() => i++).Run();"),
        "call to Algorithms.Gcd, which is not known to be pure");

    [Fact]
    public Task Collection_quantifiers_in_loop_invariants_are_reported() => ReportsAsync(
        "CCK0009",
        Loop("Dbc.Loop().Invariant(() => [|Contract.ForAll(a, x => x > 0)|]).Start();"),
        "Contract.ForAll over a collection");

    [Fact]
    public Task Loop_clauses_with_statements_are_reported() => ReportsAsync(
        "CCK0009",
        Loop("Dbc.Loop().Invariant([|() => { int k = i; return k >= 0; }|]).Start();"),
        "a loop clause must be a single expression");

    [Fact]
    public Task Delegate_variables_as_loop_clauses_are_reported() => ReportsAsync(
        "CCK0009",
        Loop("Func<long> v = () => i; Dbc.Loop().Variant([|v|]).Start();"),
        "pass LoopContract.Variant a lambda");

    [Fact]
    public Task Method_groups_as_loop_clauses_are_reported() => ReportsAsync(
        "CCK0009",
        Loop("Dbc.Loop().Until([|Done|]).Body(() => i++).Run();"),
        "pass LoopContract.Until a lambda");

    [Fact]
    public Task The_attribute_on_a_method_opts_in_its_definitions() => ReportsAsync("CCK0009", Prelude + Numbers + """
        public sealed class NumbersContracts
        {
            [DecidableContracts]
            public NumbersContracts()
            {
                Dbc.Def((INumbers x, int a) => x.Square(a), (INumbers x, int a) => Contract.Ensures(Contract.Result<int>() == [|a * a|]));
            }
        }
        """, "nonlinear arithmetic");
}
