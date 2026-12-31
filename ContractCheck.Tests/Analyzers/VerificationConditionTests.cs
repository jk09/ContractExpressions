using System.Collections.Immutable;
using System.Text.RegularExpressions;
using static ContractCheck.Tests.Analyzers.Snippets;

namespace ContractCheck.Tests.Analyzers;

/// <summary>
/// The <c>Verify_*</c> scripts of [DecidableContracts] classes: correct members answer <c>unsat</c> to every query, broken
/// ones answer <c>sat</c> to the query of the broken obligation, and what can't be modelled is reported, never assumed.
/// </summary>
public sealed class VerificationConditionTests
{
    private const string Contracts = """
        public interface ICounter
        {
            int Value { get; }
            void Add(int n);
            void AddTwice(int n);
            bool TryTake(int n);
            void Take(int n);
            int Pick(int[] xs);
        }

        [DecidableContracts]
        public sealed class CounterContracts
        {
            public CounterContracts()
            {
                Dbc.Def((ICounter c) => Contract.Invariant(c.Value >= 0));
                Dbc.Def((ICounter c, int n) => c.Add(n),
                    (ICounter c, int n) => Contract.Requires(n > 0),
                    (ICounter c, int n) => Contract.Ensures(c.Value == Contract.OldValue(c.Value) + n));
                Dbc.Def((ICounter c, int n) => c.AddTwice(n),
                    (ICounter c, int n) => Contract.Requires(n > 0),
                    (ICounter c, int n) => Contract.Ensures(c.Value == Contract.OldValue(c.Value) + 2 * n));
                Dbc.Def((ICounter c, int n) => c.TryTake(n),
                    (ICounter c, int n) => Contract.Requires(n > 0),
                    (ICounter c, int n) => Contract.Ensures(Contract.Result<bool>() == (n <= Contract.OldValue(c.Value))),
                    (ICounter c, int n) => Contract.Ensures(c.Value == Contract.OldValue(c.Value) - (Contract.Result<bool>() ? n : 0)));
                Dbc.Def((ICounter c, int n) => c.Take(n),
                    (ICounter c, int n) => Contract.Requires(n > 0),
                    (ICounter c, int n) => Contract.Ensures(c.Value == Contract.OldValue(c.Value) - n),
                    (ICounter c, int n) => Contract.EnsuresOnThrow<InvalidOperationException>(c.Value == Contract.OldValue(c.Value)));
                Dbc.Def((ICounter c, int[] xs) => c.Pick(xs),
                    (ICounter c, int[] xs) => Contract.Requires(xs != null && xs.Length > 0),
                    (ICounter c, int[] xs) => Contract.Ensures(Contract.ForAll(0, xs.Length, i => xs[i] <= Contract.Result<int>())));
            }
        }

        """;

    private static readonly Dictionary<string, string> Correct = new(StringComparer.Ordinal)
    {
        ["Value"] = "public int Value => value;",
        ["Add"] = "public void Add(int n) { value += n; changes++; }",
        ["AddTwice"] = "public void AddTwice(int n) { Add(n); Add(n); }",
        ["TryTake"] = "public bool TryTake(int n) { if (n > value) { return false; } value -= n; return true; }",
        ["Take"] = "public void Take(int n) { if (n > Value) { throw new ArgumentOutOfRangeException(); } else { value = value - n; } }",
        ["Pick"] = """
            public int Pick(int[] xs)
            {
                int i = 1;
                int max = xs[0];
                var loop = Dbc.Loop()
                    .Invariant(() => 1 <= i && i <= xs.Length)
                    .Invariant(() => Contract.ForAll(0, i, j => xs[j] <= max))
                    .Variant(() => xs.Length - i)
                    .Start();
                while (i < xs.Length)
                {
                    if (xs[i] > max) { max = xs[i]; }
                    i++;
                    loop.Step();
                }

                return max;
            }
            """,
    };

    /// <summary>A Counter that is correct except for the replaced members.</summary>
    private static string Counter(params string[] replacements)
    {
        var members = new Dictionary<string, string>(Correct, StringComparer.Ordinal);
        foreach (string replacement in replacements)
        {
            string name = Regex.Match(replacement, @"(\w+)\s*(\(|=>|\{)", RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value;
            Assert.True(members.ContainsKey(name), $"no member {name}");
            members[name] = replacement;
        }

        return Prelude + Contracts + $$"""
            [DecidableContracts]
            public sealed class Counter : ICounter
            {
                private int value;
                private int changes;
                {{string.Join("\n    ", members.Values)}}

                [ContractInvariantMethod]
                private void Invariants() { Dbc.Invariant(changes >= 0); }
            }
            """;
    }

    private static string Script(string source, string name = "Verify_Counter") => SmtLibGeneratorTests.Generate(source)[name];

    /// <summary>The descriptions of the queries that z3 doesn't answer with <c>unsat</c>.</summary>
    private static string[] Failures(string script)
    {
        string[] conditions = [.. script.Split('\n').Where(l => l.StartsWith("; VC ", StringComparison.Ordinal))];
        string[] answers = SmtLibGeneratorTests.Z3(script);
        Assert.NotEmpty(conditions);
        Assert.Equal(conditions.Length, answers.Length);
        return [.. conditions.Where((_, i) => answers[i] != "unsat")];
    }

    private static void Fails(string source, params string[] fragments)
    {
        string[] failures = Failures(Script(source));
        Assert.True(failures.Length > 0, "z3 verified the broken member");
        Assert.All(failures, f => Assert.True(fragments.All(p => f.Contains(p, StringComparison.Ordinal)), f));
    }

    private static void NotVerified(string source, string member, string reason, string name = "Verify_Counter")
    {
        string script = Script(source, name);
        string line = Assert.Single(script.Split('\n'), l => l.StartsWith($"; not verified: {member}", StringComparison.Ordinal));
        Assert.Contains(reason, line, StringComparison.Ordinal);
        Assert.DoesNotContain($"; {member}, which implements", script, StringComparison.Ordinal);
    }

    private static void OnlyConstructorsAreNotVerified(string script)
    {
        string line = Assert.Single(NotVerifiedLines(script).Split('\n'));
        Assert.Contains("constructors aren't checked", line, StringComparison.Ordinal);
    }

    private static string NotVerifiedLines(string script) => string.Join("\n", script.Split('\n').Where(l => l.StartsWith("; not verified", StringComparison.Ordinal)));

    // Scope

    [Fact]
    public void Classes_and_contracts_that_are_not_opted_in_get_no_script()
    {
        string source = Counter();
        string classOff = source.Replace("[DecidableContracts]\npublic sealed class Counter :", "public sealed class Counter :", StringComparison.Ordinal);
        string contractsOff = source.Replace("[DecidableContracts]\npublic sealed class CounterContracts", "public sealed class CounterContracts", StringComparison.Ordinal);
        Assert.NotEqual(source, classOff);
        Assert.NotEqual(source, contractsOff);
        Assert.Contains("Verify_Counter", SmtLibGeneratorTests.Generate(source));
        Assert.DoesNotContain("Verify_Counter", SmtLibGeneratorTests.Generate(classOff));
        Assert.DoesNotContain("Verify_Counter", SmtLibGeneratorTests.Generate(contractsOff));
    }

    [Fact]
    public void An_opted_in_assembly_opts_in_its_classes()
    {
        string source = Counter().Replace("[DecidableContracts]\n", string.Empty, StringComparison.Ordinal).Replace("public interface IStore", "[assembly: DecidableContracts]\npublic interface IStore", StringComparison.Ordinal);
        Assert.Contains("Verify_Counter", SmtLibGeneratorTests.Generate(source));
    }

    [Fact]
    public void Constructors_are_listed_as_not_verified() =>
        Assert.Contains("; not verified: Counter.Counter(): constructors aren't checked", Script(Counter()), StringComparison.Ordinal);

    // Correct code

    [Fact]
    public void Every_condition_of_a_correct_class_is_unsat()
    {
        string script = Script(Counter());
OnlyConstructorsAreNotVerified(script);
        Assert.Empty(Failures(script));
    }

    [Fact]
    public void Every_condition_of_the_wallet_sample_is_unsat()
    {
        string directory = Path.Combine(RepositoryRoot(), "ContractCheck.Samples", "Verified");
        string code = string.Join("\n", ((string[])["IWallet.cs", "Wallet.Contracts.cs", "Wallet.cs"]).Select(f => File.ReadAllText(Path.Combine(directory, f))));
        string body = Regex.Replace(code, @"^(#define|using|namespace) .*$", string.Empty, RegexOptions.Multiline, TimeSpan.FromSeconds(1));
        ImmutableDictionary<string, string> scripts = SmtLibGeneratorTests.Generate(
            "#define CONTRACTS_FULL\nusing System;\nusing System.Diagnostics.Contracts;\nusing ContractCheck;\n" + body);
        string script = scripts["Verify_Wallet"];
        OnlyConstructorsAreNotVerified(script);
        Assert.Empty(Failures(script));
    }

    [Theory]
    [InlineData("public void Add(int n) { int next = value; next++; next += n - 1; { value = next; } }")]
    [InlineData("public void Add(int n) { int next; if (n > 5) { next = value + n; } else { next = n + value; } value = next; }")]
    [InlineData("public void Add(int n) { value = value + n; return; }")]
    [InlineData("public void Add(int n) { Dbc.Requires(n >= 1); Dbc.Assert(value + n > value); this.value += n; }")]
    [InlineData("public void Add(int n) { int m = n; n = 0; value += m; }")]
    [InlineData("public void AddTwice(int n) { int before = value; ((ICounter)this).Add(n); if (!TryTake(n)) { Dbc.Assert(false); } value = before + 2 * n; }")]
    [InlineData("public bool TryTake(int n) { bool ok = n <= value; if (ok) value -= n; return ok; }")]
    [InlineData("public bool TryTake(int n) { bool ok = Covers(n); value -= ok ? n : 0; return ok; } [Pure] private bool Covers(int n) => n <= value;")]
    [InlineData("public int Pick(int[] xs) { int i = 0; int m = 0; Dbc.Loop().From(() => { i = 1; m = xs[0]; }).Invariant(() => 1 <= i && i <= xs.Length).Invariant(() => Contract.ForAll(0, i, j => xs[j] <= m)).Until(() => i == xs.Length).Body(() => { m = Math.Max(m, xs[i]); i++; }).Variant(() => xs.Length - i).Run(); return m; }")]
    [InlineData("public void Take(int n) { bool taken = TryTake(n); if (!taken) throw new InvalidOperationException($\"{n}\"); }")]
    public void Supported_statements_verify(string member)
    {
        string script = Script(Counter(member));
        OnlyConstructorsAreNotVerified(script);
        Assert.Empty(Failures(script));
    }

    // Broken code

    [Fact]
    public void A_postcondition_broken_on_one_branch_is_found() =>
        Fails(Counter("public void Add(int n) { if (n > 1000) { value += 1000; } else { value += n; } }"), "postcondition: c.Value == Contract.OldValue(c.Value) + n");

    [Fact]
    public void A_wrong_result_is_found_on_its_path() =>
        Fails(Counter("public bool TryTake(int n) { if (n >= value) { return false; } value -= n; return true; }"), "postcondition: Contract.Result<bool>()", "path: n >= value");

    [Fact]
    public void A_broken_interface_invariant_is_found() =>
        Fails(Counter("public bool TryTake(int n) { bool ok = n <= value; value -= n; return ok; }"), "c.Value");

    [Fact]
    public void A_broken_invariant_of_the_implementation_is_found() =>
        Fails(Counter("public void Add(int n) { value += n; changes--; }"), "invariant: changes >= 0");

    [Fact]
    public void A_broken_throw_postcondition_is_found() =>
        Fails(Counter("public void Take(int n) { value += 1; if (n >= value) { throw new InvalidOperationException(); } value -= n + 1; }"), "throw postcondition: c.Value == Contract.OldValue(c.Value)");

    [Fact]
    public void A_broken_invariant_at_a_throw_is_found() =>
        Fails(Counter("public void Take(int n) { if (n > value) { changes = -1; throw new ArgumentException(\"n\"); } value -= n; }"), "invariant on throw: changes >= 0");

    [Fact]
    public void A_missing_callee_precondition_is_found() =>
        Fails(Counter("public void AddTwice(int n) { Add(n); Add(n - 1); value++; }"), "callee precondition: n > 0", "calling Add");

    [Fact]
    public void An_invariant_broken_at_a_call_is_found_even_if_it_is_repaired_later() =>
        Fails(Counter("public void AddTwice(int n) { value += n; changes = -1; Add(n); changes = 0; }"), "invariant before a call: changes >= 0");

    [Fact]
    public void A_callee_is_known_only_by_its_contract() =>
        // Add changes nothing but value and changes, and says nothing about changes beyond the invariant.
        Fails(Counter("public void AddTwice(int n) { int before = changes; Add(n); Add(n); Dbc.Assert(changes == before + 2); }"), "inline check, Dbc.Assert: changes == before + 2");

    [Fact]
    public void A_failing_inline_check_is_found() =>
        Fails(Counter("public void Add(int n) { Dbc.Assert(n > 1); value += n; }"), "inline check, Dbc.Assert: n > 1");

    [Fact]
    public void An_exception_that_a_callee_declares_is_an_exit_of_the_caller()
    {
        // Take may throw InvalidOperationException; then TryTake must still keep the class invariant, and does.
        const string caller = "public bool TryTake(int n) { bool ok = n <= value; if (ok) { Take(n); } return ok; }";
        string script = Script(Counter(caller));
        Assert.Contains("invariant on throw: c.Value >= 0", script, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException from Take", script, StringComparison.Ordinal);
        Assert.Empty(Failures(script));

        // The caller promises more on that exception than the callee does.
        string source = Counter(caller).Replace(
            "Dbc.Def((ICounter c, int n) => c.Take(n),",
            """
            Dbc.Def((ICounter c, int n) => c.TryTake(n),
                        (ICounter c, int n) => Contract.EnsuresOnThrow<SystemException>(c.Value > Contract.OldValue(c.Value)));
                    Dbc.Def((ICounter c, int n) => c.Take(n),
            """,
            StringComparison.Ordinal);
        Fails(source, "throw postcondition: c.Value > Contract.OldValue(c.Value)", "InvalidOperationException from Take");
    }

    [Fact]
    public void A_loop_invariant_that_an_iteration_breaks_is_found() =>
        Fails(Counter(Correct["Pick"].Replace("if (xs[i] > max)", "if (xs[i] < max)", StringComparison.Ordinal)), "loop preservation: Contract.ForAll(0, i, j => xs[j] <= max)");

    [Fact]
    public void A_loop_invariant_that_does_not_hold_on_entry_is_found() =>
        Fails(Counter(Correct["Pick"].Replace("int i = 1;", "int i = 0;", StringComparison.Ordinal)), "loop entry: 1 <= i");

    [Fact]
    public void A_variant_that_does_not_decrease_is_found() =>
        Fails(Counter(Correct["Pick"].Replace("i++;", "if (xs[i] < max) { i++; }", StringComparison.Ordinal)), "variant decreases: xs.Length - i");

    [Fact]
    public void Only_the_loop_invariant_is_known_after_the_loop() =>
        Fails(
            Counter(Correct["Pick"].Replace(".Invariant(() => 1 <= i && i <= xs.Length)", ".Invariant(() => 1 <= i)", StringComparison.Ordinal)
                .Replace(".Variant(() => xs.Length - i)", string.Empty, StringComparison.Ordinal)
                .Replace("return max;", "Dbc.Assert(i == xs.Length); return max;", StringComparison.Ordinal)),
            "Dbc.Assert: i == xs.Length");

    // Not verified

    [Theory]
    [InlineData("for (int i = 0; i < n; i++) { value++; }", "a loop needs a Dbc.Loop contract")]
    [InlineData("while (n > 0) { value++; n--; }", "a loop needs a Dbc.Loop contract")]
    [InlineData("try { value += n; } finally { }", "Try isn't modelled")]
    [InlineData("switch (n) { default: value += n; break; }", "Switch isn't modelled")]
    [InlineData("var list = new List<int>(); list.Add(n); value += n;", "object creation is not a logical term")]
    [InlineData("Console.WriteLine(n); value += n;", "not known to be pure")]
    [InlineData("Helper(); value += n; } private void Helper() { value = 0;", "Helper, which has no contract")]
    [InlineData("value += n * value;", "nonlinear arithmetic")]
    [InlineData("value *= n;", "nonlinear arithmetic")]
    [InlineData("Action a = () => value = 0; a(); value += n;", "higher-order")]
    [InlineData("Holder.Field = n; value += n;", "can be assigned")]
    [InlineData("ref int v = ref value; v += n;", "ref and using locals")]
    [InlineData("void Local() { value += n; } Local();", "LocalFunction isn't modelled")]
    [InlineData("if (TryTake(n) && n > 1) { value += n; }", "TryTake")]
    [InlineData("var d = new Dictionary<int, int>(); value += n;", "object creation")]
    [InlineData("int.TryParse(\"1\", out int v); value += v;", "int v")]
    [InlineData("if (DateTime.Now == DateTime.Now) { value += n; }", "")]
    [InlineData("throw null!;", "only throw new E(...)")]
    [InlineData("double d = 1; value += n;", "floating")]
    [InlineData("goto end; end: value += n;", "Branch isn't modelled")]
    [InlineData("var loop = Dbc.Loop().Invariant(() => value >= 0).Start(); value += n;", "Start() must be followed by a while loop")]
    [InlineData("var loop = Dbc.Loop().Invariant(() => value >= 0).Start(); while (n > 0) { n--; }", "Start() must be followed by a while loop")]
    public void Unsupported_constructs_are_reported_and_produce_no_queries(string body, string reason) =>
        NotVerified(Counter($"public void Add(int n) {{ {body} }}"), "Counter.Add(int)", reason);

    [Fact]
    public void Recursion_is_not_verified()
    {
        string source = Counter("public void Add(int n) { AddTwice(n); }");
        NotVerified(source, "Counter.Add(int)", "it calls itself");
        NotVerified(source, "Counter.AddTwice(int)", "it calls itself");
        NotVerified(Counter("public void Add(int n) { Add(n); }"), "Counter.Add(int)", "it calls itself");
    }

    [Fact]
    public void Callers_of_a_member_that_is_not_verified_say_so() =>
        Assert.Contains("; relies on the contract of Counter.Add(int), which is not verified here", Script(Counter("public void Add(int n) { try { value += n; } finally { } }")), StringComparison.Ordinal);

    [Fact]
    public void A_getter_that_changes_state_is_not_verified() =>
        NotVerified(Counter("public int Value { get { changes++; return value; } }"), "Counter.Value.get", "changes the object's state");

    [Fact]
    public void An_untranslatable_postcondition_leaves_the_member_unverified()
    {
        string source = Counter().Replace("Contract.Ensures(c.Value == Contract.OldValue(c.Value) + n)", "Contract.Ensures(c.Value * c.Value >= 0 && c.Value == Contract.OldValue(c.Value) + n)", StringComparison.Ordinal);
        NotVerified(source, "Counter.Add(int)", "postcondition can't be proven: c.Value * c.Value: nonlinear arithmetic");
        // Its caller may still rely on what can be translated, and leaves the clause out.
        Assert.Contains("; left out, Add ensures: c.Value * c.Value", Script(source), StringComparison.Ordinal);
    }

    [Fact]
    public void Code_that_does_not_compile_yet_gets_no_script_and_no_crash()
    {
        foreach (string broken in (string[])["public void Add(int n) { value += ; }", "public void Add(int n) { value += missing; }", "public void Add(Missing n) { }", "public void Add(int n) {"])
        {
            Microsoft.CodeAnalysis.CSharp.CSharpCompilation compilation = AnalyzerHarness.Compile(Counter(broken));
            Microsoft.CodeAnalysis.GeneratorDriverRunResult result = Microsoft.CodeAnalysis.CSharp.CSharpGeneratorDriver.Create(new ContractCheck.Analyzers.SmtLibGenerator())
                .RunGenerators(compilation, TestContext.Current.CancellationToken).GetRunResult();
            Assert.Null(Assert.Single(result.Results).Exception);
            Assert.DoesNotContain(result.GeneratedTrees, t => t.FilePath.Contains("Verify_", StringComparison.Ordinal));
        }
    }

    // The script

    private static readonly Regex SourceLine = new(@"Snippet\.cs\(\d+\)", RegexOptions.None, TimeSpan.FromSeconds(1));

    [Fact]
    public void The_script_of_a_small_class_is_exact()
    {
        string script = Script(
            Prelude + """
            public interface ISwitch
            {
                bool On { get; }
                void Flip(bool force);
            }

            [DecidableContracts]
            public sealed class SwitchContracts
            {
                public SwitchContracts()
                {
                    Dbc.Def((ISwitch s, bool force) => s.Flip(force),
                        (ISwitch s, bool force) => Contract.Ensures(s.On == (force || !Contract.OldValue(s.On))));
                }
            }

            [DecidableContracts]
            public sealed class Switch : ISwitch
            {
                public bool On { get; private set; }

                public void Flip(bool force)
                {
                    if (force) { On = true; } else { On = !On; }
                }
            }
            """,
            "Verify_Switch");
        Assert.Equal(ExpectedSwitch, SourceLine.Replace(script, "Snippet.cs(N)").TrimEnd('\n'));
        Assert.Empty(Failures(script));
    }

    // The object model

    [Fact]
    public void State_reads_do_not_survive_a_change_of_state()
    {
        // Twice has more than a return statement, so it is an uninterpreted function: equal in one state, unrelated after a change.
        const string helper = " [Pure] private int Twice(int k) { int twice = k; return twice + value; }";
        Assert.Empty(Failures(Script(Counter("public void Add(int n) { Dbc.Assert(Twice(1) == Twice(1)); value += n; }" + helper))));
        Fails(Counter("public void Add(int n) { int a = Twice(1); value += n; Dbc.Assert(a == Twice(1)); }" + helper), "Dbc.Assert: a == Twice(1)");
    }

    [Fact]
    public void Array_elements_do_not_survive_a_call()
    {
        Assert.Empty(Failures(Script(Counter("public int Pick(int[] xs) { int a = xs[0]; changes++; Dbc.Assert(a == xs[0]); Dbc.Assume(Contract.ForAll(0, xs.Length, i => xs[i] <= a)); return a; }"))));
        Fails(Counter("public int Pick(int[] xs) { int a = xs[0]; Add(1); Dbc.Assert(a == xs[0]); Dbc.Assume(Contract.ForAll(0, xs.Length, i => xs[i] <= a)); return a; }"), "Dbc.Assert: a == xs[0]");
    }

    [Fact]
    public void Another_object_may_be_this_one()
    {
        const string alias = " private Counter other = null!; private ICounter Other => other;";
        Fails(Counter("public void Add(int n) { int before = other.value; value += n; Dbc.Assert(before == other.value); }" + alias), "Dbc.Assert: before == other.value");
        Fails(Counter("public void Add(int n) { int before = Other.Value; value += n; Dbc.Assert(before == Other.Value); }" + alias), "Dbc.Assert: before == Other.Value");
        NotVerified(Counter("public void Add(int n) { other.value = 0; value += n; }" + alias), "Counter.Add(int)", "can be assigned");
        NotVerified(Counter("public void Add(int n) { value += n; Other.Take(1); }" + alias), "Counter.Add(int)", "not known to be pure");
    }

    [Theory]
    [InlineData("object a = xs.Length; object b = xs.Length; Dbc.Assert(a == b);", "boxing")]
    [InlineData("Dbc.Assert(DateTime.Now.Ticks == DateTime.Now.Ticks);", "Now differs from read to read")]
    [InlineData("Dbc.Assert(Guid.NewGuid().GetHashCode() == Guid.NewGuid().GetHashCode());", "NewGuid differs from call to call")]
    [InlineData("Dbc.Assert(xs.Equals(xs));", "Equals of a type that may define its own equality")]
    [InlineData("Func<int> f = Next; int a = f(); int b = f(); Dbc.Assert(a == b); } private int Next() { return changes++;", "")]
    public void Expressions_that_are_not_functions_of_the_state_are_not_verified(string body, string reason) =>
        NotVerified(Counter($"public int Pick(int[] xs) {{ {body.Replace("}", "return 0; }", StringComparison.Ordinal)} {(body.Contains('}', StringComparison.Ordinal) ? string.Empty : "return 0;")} }}"), "Counter.Pick(int[])", reason);

    [Fact]
    public void Quantified_variables_do_not_capture_program_variables()
    {
        // The parameter j of the helper is replaced by the quantified i, inside a quantifier that also binds an i.
        const string helper = " [Pure] private bool AtMost(int[] a, int j, int m) => Contract.ForAll(0, a.Length, i => a[j] <= m || i < 0);";
        Fails(Counter("public int Pick(int[] xs) { int m = xs[0]; Dbc.Assume(Contract.ForAll(0, xs.Length, i => xs[i] <= m)); Dbc.Assert(!Contract.Exists(0, xs.Length, i => !AtMost(xs, i, m - 1))); return m; }" + helper), "Dbc.Assert");
        Assert.Empty(Failures(Script(Counter("public int Pick(int[] xs) { int m = xs[0]; Dbc.Assume(Contract.ForAll(0, xs.Length, i => xs[i] <= m)); Dbc.Assert(Contract.ForAll(0, xs.Length, i => AtMost(xs, i, m))); return m; }" + helper))));
    }

    private const string ExpectedSwitch = """
        ; SMT-LIB 2.6 verification conditions for Switch, generated by ContractCheck because the class is marked [DecidableContracts].
        ; Each VC asks for a counterexample. unsat: the condition always holds. sat: it can fail, as far as the contracts and loop
        ; invariants tell; (get-model) after that (check-sat) shows how. Members under "; not verified" have no VCs.
        ; |x@n| is version n of a variable, |f@sN| the function f in state N; |path@n| holds when execution gets there.
        ; Integral types are Int and decimal is Real (no overflow or rounding).
        ; Not checked: constructors, exceptions that the code doesn't throw itself or that a callee doesn't declare with EnsuresOnThrow,
        ; whether getters and [Pure] methods that are only named here are pure, and changes from outside the members below (other members, public
        ; fields and setters, derived classes, threads).
        (set-logic ALL)
        ; not verified: Switch.Switch(): constructors aren't checked

        ; Switch.On.get, which implements ISwitch.On.get
        ; nothing to prove: it changes no state and has no postconditions

        ; Switch.Flip(bool), which implements ISwitch.Flip(bool)
        (push 1)
        (declare-const |Switch.On@0| Bool)
        (declare-const |force@0| Bool)
        (define-fun |path@0| () Bool |force@0|)
        (define-fun |Switch.On@1| () Bool true)
        (define-fun |Switch.On@2| () Bool (not |Switch.On@0|))
        (define-fun |Switch.On@3| () Bool (ite |path@0| |Switch.On@1| |Switch.On@2|))
        ; VC 1: postcondition: s.On == (force || !Contract.OldValue(s.On)) [Snippet.cs(N)]; at the end
        (push 1)
        (assert (not (= |Switch.On@3| (or |force@0| (not |Switch.On@0|)))))
        (check-sat)
        (pop 1)
        (pop 1)
        """;

    private const string Boxes = """
        public interface IBox<T>
        {
            T Content { get; set; }
            int Version { get; }
            void Put(T item);
        }

        [DecidableContracts]
        public sealed class BoxContracts<T>
        {
            public BoxContracts()
            {
                Dbc.Def((IBox<T> b, T item) => b.Put(item),
                    (IBox<T> b, T item) => Contract.Ensures(b.Version == Contract.OldValue(b.Version) + 1));
                Dbc.DefSetter((IBox<T> b) => b.Content,
                    (IBox<T> b, T item) => Contract.Ensures(b.Version == Contract.OldValue(b.Version)));
            }
        }

        """;

    [Fact]
    public void Generic_interfaces_explicit_implementations_and_auto_properties_are_modelled()
    {
        string script = Script(
            Prelude + Boxes + """
            [DecidableContracts]
            public class Box(int first) : IBox<string>
            {
                private readonly int start = first;
                public string Content { get; set; } = "";
                public int Version { get; private set; } = first;
                void IBox<string>.Put(string item) { Content = item; Version++; Dbc.Assert(Content == item); Dbc.Assert(start <= start); }
            }
            """,
            "Verify_Box");
        OnlyConstructorsAreNotVerified(script);
        Assert.Contains("which implements IBox<string>.Put(string)", script, StringComparison.Ordinal);
        Assert.Contains("which implements IBox<string>.Content.set", script, StringComparison.Ordinal);
        Assert.Empty(Failures(script));
    }

    [Fact]
    public void Members_of_a_base_class_are_verified_only_there()
    {
        string source = Prelude + Boxes + """
            public class Base : IBox<int>
            {
                public int Content { get; set; }
                public int Version { get; protected set; }
                public virtual void Put(int item) { Version++; }
            }

            [DecidableContracts]
            public sealed class Derived : Base, IBox<int>
            {
                public override void Put(int item) { Content = item; Version += 1; }
            }
            """;
        NotVerified(source, "Base.Content.set", "implemented in the base class Base", "Verify_Derived");
        Assert.Empty(Failures(Script(source, "Verify_Derived")));
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ContractExpressions.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("ContractExpressions.sln not found above the test directory.");
    }
}
