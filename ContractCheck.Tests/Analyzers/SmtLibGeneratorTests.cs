using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.RegularExpressions;
using ContractCheck.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static ContractCheck.Tests.Analyzers.AnalyzerHarness;
using static ContractCheck.Tests.Analyzers.Snippets;

namespace ContractCheck.Tests.Analyzers;

/// <summary>The SMT-LIB generator: exact scripts for [DecidableContracts] clauses, and z3's answers when z3 is installed.</summary>
public sealed class SmtLibGeneratorTests
{
    private const string Account = """
        public interface IAccount
        {
            decimal Balance { get; }
            int Count { get; }
            string? Owner { get; }
            void Deposit(decimal amount);
            int Split(int total, int parts);
            [Pure] int Fee(int amount);
        }

        [DecidableContracts]
        public sealed class AccountContracts
        {
            public AccountContracts()
            {
                Dbc.Def((IAccount a, decimal amount) => a.Deposit(amount),
                    (IAccount a, decimal amount) => Contract.Requires(amount > 0),
                    (IAccount a, decimal amount) => Contract.Ensures(a.Balance == Contract.OldValue(a.Balance) + amount),
                    (IAccount a, decimal amount) => Contract.EnsuresOnThrow<InvalidOperationException>(a.Balance == Contract.OldValue(a.Balance)));
                Dbc.Def((IAccount a, int total, int parts) => a.Split(total, parts),
                    (IAccount a, int total, int parts) => Contract.Requires(parts == 3 && total >= -7),
                    (IAccount a, int total, int parts) => Contract.Ensures(Contract.Result<int>() == total / 3 + total % 2 - a.Fee(total)),
                    (IAccount a, int total, int parts) => Contract.Ensures(a.Count * a.Count >= 0));
                Dbc.Def((IAccount a) => Contract.Invariant(a.Balance >= 0m && a.Owner != null),
                    (IAccount a) => Contract.Invariant(Contract.ForAll(0, a.Count, i => a.Fee(i) >= i)));
            }
        }
        """;

    /// <summary>Runs the generator on a snippet that must compile and returns its scripts by name.</summary>
    internal static ImmutableDictionary<string, string> Generate(string source)
    {
        CSharpCompilation compilation = Compile(source);
        Diagnostic[] errors = [.. compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error)];
        Assert.True(errors.Length == 0, "The snippet doesn't compile:\n" + string.Join("\n", errors.Select(e => e.ToString())));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new SmtLibGenerator()).RunGeneratorsAndUpdateCompilation(
            compilation, out Compilation output, out ImmutableArray<Diagnostic> diagnostics, TestContext.Current.CancellationToken);
        Assert.Empty(diagnostics);
        Diagnostic[] outputErrors = [.. output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error)];
        Assert.True(outputErrors.Length == 0, "The generated code doesn't compile:\n" + string.Join("\n", outputErrors.Select(e => e.ToString())));
        return driver.GetRunResult().GeneratedTrees
            .Where(t => t.FilePath.EndsWith(".smt2.g.cs", StringComparison.Ordinal))
            .ToImmutableDictionary(t => Path.GetFileName(t.FilePath)["SmtLib.".Length..^".smt2.g.cs".Length], t => Extract(t.ToString()));
    }

    /// <summary>The script inside a generated source, as the MSBuild target extracts it.</summary>
    private static string Extract(string source)
    {
        int start = source.IndexOf("= @\"", StringComparison.Ordinal) + 4;
        int end = source.LastIndexOf("\";", StringComparison.Ordinal);
        return source[start..end].Replace("\"\"", "\"", StringComparison.Ordinal);
    }

    private const string Loops = """
        public sealed class Algorithms
        {
            [DecidableContracts]
            public int Search(int[] sorted, int key)
            {
                int low = 0;
                int high = sorted.Length;
                LoopContract loop = Dbc.Loop()
                    .Invariant(() => 0 <= low && low <= high && high <= sorted.Length, "in_range")
                    .Invariant(() => Contract.ForAll(0, low, j => sorted[j] < key))
                    .Variant(() => high - low)
                    .Start();
                while (low < high)
                {
                    int middle = low + ((high - low) / 2);
                    if (sorted[middle] < key) { low = middle + 1; } else { high = middle; }
                    loop.Step();
                }

                int i = 0;
                Dbc.Loop().Invariant(() => i * i >= 0).Until(() => i == 10).Body(() => i++).Run();
                return low;
            }
        }
        """;

    private static readonly Regex SourceLine = new(@"Snippet\.cs\(\d+\)", RegexOptions.None, TimeSpan.FromSeconds(1));

    private static string Normalize(string script) => SourceLine.Replace(script.Replace("\r\n", "\n", StringComparison.Ordinal), "Snippet.cs(N)").TrimEnd('\n');

    [Fact]
    public void Nothing_is_generated_without_the_attribute() =>
        Assert.Empty(Generate(Prelude + Account.Replace("[DecidableContracts]", string.Empty, StringComparison.Ordinal) + Loops.Replace("[DecidableContracts]", string.Empty, StringComparison.Ordinal)));

    [Fact]
    public void A_contract_becomes_declarations_named_clauses_and_queries() =>
        Assert.Equal(ExpectedAccount, Normalize(Generate(Prelude + Account)["IAccount"]));

    [Fact]
    public void A_loop_chain_becomes_one_script() =>
        Assert.Equal(ExpectedLoop, Normalize(Generate(Prelude + Account + Loops)["Loop_Algorithms_Search_L76"]));

    [Fact]
    public void Clauses_outside_the_fragment_are_skipped_with_the_reason()
    {
        ImmutableDictionary<string, string> scripts = Generate(Prelude + Account + Loops);
        Assert.Contains("; skipped (CCK0009): i * i: nonlinear arithmetic", scripts["Loop_Algorithms_Search_L89"], StringComparison.Ordinal);
        Assert.Contains("(define-fun |until| () Bool (= |i| 10))", scripts["Loop_Algorithms_Search_L89"], StringComparison.Ordinal);
    }

    [Fact]
    public void Generic_interfaces_and_merged_definitions_share_one_script()
    {
        ImmutableDictionary<string, string> scripts = Generate(Prelude + """
            public interface IStack<T> where T : class
            {
                int Count { get; }
                bool IsEmpty { get; }
                void Push(T value);
            }

            [DecidableContracts]
            public sealed class StackContracts<T> where T : class
            {
                public StackContracts()
                {
                    Dbc.Def((IStack<T> s, T value) => s.Push(value),
                        (IStack<T> s, T value) => Contract.Requires(value != null),
                        (IStack<T> s, T value) => Contract.Ensures(s.Count == Contract.OldValue(s.Count) + 1));
                    Dbc.Def((IStack<T> s) => Contract.Invariant(s.IsEmpty == (s.Count == 0)));
                }
            }
            """);
        string script = Assert.Single(scripts, s => s.Key == "IStack_T").Value;
        Assert.Contains("(declare-sort |IStack<T>| 0)", script, StringComparison.Ordinal);
        Assert.Contains("(define-fun |invariant 1| () Bool (= (|IStack<T>.IsEmpty| this) (= (|IStack<T>.Count| this) 0)))", script, StringComparison.Ordinal);
        Assert.Contains("; IStack<T>.Push(T)", script, StringComparison.Ordinal);
    }

    [Fact]
    public void The_scripts_are_compiled_into_the_assembly()
    {
        CSharpCompilation compilation = Compile(Prelude + Account);
        CSharpGeneratorDriver.Create(new SmtLibGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out _, TestContext.Current.CancellationToken);
        INamedTypeSymbol? smtLib = output.GetTypeByMetadataName("ContractCheck.Generated.SmtLib");
        Assert.NotNull(smtLib);
        Assert.Single(smtLib.GetMembers("Scripts"));
        Assert.Single(smtLib.GetMembers("IAccount"));
    }

    // z3

    [Fact]
    public void Z3_answers_sat_for_every_query_of_consistent_contracts()
    {
        foreach ((string name, string script) in Generate(Prelude + Account + Loops))
        {
            string[] answers = Z3(script);
            Assert.NotEmpty(answers);
            Assert.True(answers.All(a => a == "sat"), $"{name}: {string.Join(", ", answers)}");
        }
    }

    [Fact]
    public void Z3_finds_a_vacuous_precondition()
    {
        string script = Generate(Prelude + """
            public interface ICounter
            {
                void Add(int a);
            }

            [DecidableContracts]
            public sealed class CounterContracts
            {
                public CounterContracts()
                {
                    Dbc.Def((ICounter c, int a) => c.Add(a),
                        (ICounter c, int a) => Contract.Requires(a > 0),
                        (ICounter c, int a) => Contract.Requires(a < 0));
                }
            }
            """)["ICounter"];
        Assert.Equal(["unsat", "unsat"], Z3(script));
    }

    [Fact]
    public void Z3_finds_contradictory_postconditions()
    {
        string script = Generate(Prelude + """
            public interface ICounter
            {
                int Value { get; }
                int Next();
            }

            [DecidableContracts]
            public sealed class CounterContracts
            {
                public CounterContracts()
                {
                    Dbc.Def((ICounter c) => c.Next(),
                        (ICounter c) => Contract.Ensures(Contract.Result<int>() == c.Value / 2),
                        (ICounter c) => Contract.Ensures(Contract.Result<int>() > c.Value && c.Value >= 0));
                }
            }
            """)["ICounter"];
        Assert.Equal(["sat", "unsat"], Z3(script));
    }

    /// <summary>The answers z3 gives for a script; skips the test when z3 isn't on PATH.</summary>
    internal static string[] Z3(string script)
    {
        string? z3 = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator)
            .Select(directory => Path.Combine(directory, OperatingSystem.IsWindows() ? "z3.exe" : "z3"))
            .FirstOrDefault(File.Exists);
        if (z3 is null)
        {
            Assert.Skip("z3 is not installed (it isn't on PATH); install it to check the generated SMT-LIB with a solver.");
        }

        var start = new ProcessStartInfo(z3, "-in") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using Process process = Process.Start(start)!;
        process.StandardInput.Write(script);
        process.StandardInput.Close();
        string output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(30_000), "z3 timed out");
        string[] answers = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.True(answers.All(a => a is "sat" or "unsat"), "z3 reported:\n" + output);
        return answers;
    }

    private const string ExpectedAccount = """"
        ; SMT-LIB 2.6 for the contract of IAccount, generated by ContractCheck from [DecidableContracts] clauses.
        ; Sources: Snippet.cs(N), Snippet.cs(N), Snippet.cs(N), Snippet.cs(N), Snippet.cs(N), Snippet.cs(N), Snippet.cs(N), Snippet.cs(N)
        ; Integral types are Int and decimal is Real (no overflow); getters, fields and [Pure] calls are uninterpreted functions;
        ; |old f| is f on entry. Every (check-sat) should answer sat.
        (set-logic ALL)
        (declare-sort |IAccount| 0)
        (declare-sort |string| 0)
        (declare-const this |IAccount|)
        (declare-fun |IAccount.Balance| (|IAccount|) Real)
        (declare-fun |old IAccount.Balance| (|IAccount|) Real)
        (declare-fun |IAccount.Fee(int)| (|IAccount| Int) Int)
        (declare-fun |IAccount.Owner| (|IAccount|) |string|)
        (declare-const |null string| |string|)
        (declare-fun |old IAccount.Owner| (|IAccount|) |string|)
        (declare-fun |IAccount.Count| (|IAccount|) Int)
        (declare-fun |old IAccount.Count| (|IAccount|) Int)
        (declare-fun |old IAccount.Fee(int)| (|IAccount| Int) Int)

        ; Interface invariants
        ; invariant: a.Balance >= 0m && a.Owner != null   [Snippet.cs(N)]
        (define-fun |invariant 1| () Bool (and (>= (|IAccount.Balance| this) 0.0) (not (= (|IAccount.Owner| this) |null string|))))
        (define-fun |old invariant 1| () Bool (and (>= (|old IAccount.Balance| this) 0.0) (not (= (|old IAccount.Owner| this) |null string|))))
        ; invariant: Contract.ForAll(0, a.Count, i => a.Fee(i) >= i)   [Snippet.cs(N)]
        (define-fun |invariant 2| () Bool (forall ((|i| Int)) (=> (and (<= 0 |i|) (< |i| (|IAccount.Count| this))) (>= (|IAccount.Fee(int)| this |i|) |i|))))
        (define-fun |old invariant 2| () Bool (forall ((|i| Int)) (=> (and (<= 0 |i|) (< |i| (|old IAccount.Count| this))) (>= (|old IAccount.Fee(int)| this |i|) |i|))))

        ; IAccount.Deposit(decimal)
        (push 1)
        (declare-const |amount| Real)
        ; requires: amount > 0   [Snippet.cs(N)]
        (define-fun |requires 1| () Bool (> |amount| 0.0))
        (define-fun |old requires 1| () Bool (> |amount| 0.0))
        ; ensures: a.Balance == Contract.OldValue(a.Balance) + amount   [Snippet.cs(N)]
        (define-fun |ensures 1| () Bool (= (|IAccount.Balance| this) (+ (|old IAccount.Balance| this) |amount|)))
        ; ensures-on-throw: a.Balance == Contract.OldValue(a.Balance)   [Snippet.cs(N)]
        (define-fun |ensures-on-throw 1| () Bool (= (|IAccount.Balance| this) (|old IAccount.Balance| this)))
        ; Query 1: the invariants and preconditions can hold on entry. unsat: no caller can ever call this member.
        (push 1)
        (assert |old invariant 1|)
        (assert |old invariant 2|)
        (assert |old requires 1|)
        (check-sat)
        (pop 1)
        ; Query 2: the postconditions and invariants can hold on return. unsat: no implementation can satisfy the contract.
        (push 1)
        (assert |old invariant 1|)
        (assert |old invariant 2|)
        (assert |old requires 1|)
        (assert |invariant 1|)
        (assert |invariant 2|)
        (assert |ensures 1|)
        (check-sat)
        (pop 1)
        ; Query 3: the postconditions on throw can hold. unsat: the member can never throw the listed exceptions.
        (push 1)
        (assert |old invariant 1|)
        (assert |old invariant 2|)
        (assert |old requires 1|)
        (assert |ensures-on-throw 1|)
        (check-sat)
        (pop 1)
        (pop 1)

        ; IAccount.Split(int, int)
        (push 1)
        (declare-const |parts| Int)
        (declare-const |total| Int)
        (declare-const result Int)
        ; requires: parts == 3 && total >= -7   [Snippet.cs(N)]
        (define-fun |requires 1| () Bool (and (= |parts| 3) (>= |total| (- 7))))
        (define-fun |old requires 1| () Bool (and (= |parts| 3) (>= |total| (- 7))))
        ; ensures: Contract.Result<int>() == total / 3 + total % 2 - a.Fee(total)   [Snippet.cs(N)]
        (define-fun |ensures 1| () Bool (= result (- (+ (ite (>= |total| 0) (div |total| 3) (- (div (- |total|) 3))) (- |total| (* 2 (ite (>= |total| 0) (div |total| 2) (- (div (- |total|) 2)))))) (|IAccount.Fee(int)| this |total|))))
        ; ensures: a.Count * a.Count >= 0   [Snippet.cs(N)]
        ; skipped (CCK0009): a.Count * a.Count: nonlinear arithmetic: a product of two variables; multiply by constants only
        ; Query 1: the invariants and preconditions can hold on entry. unsat: no caller can ever call this member.
        (push 1)
        (assert |old invariant 1|)
        (assert |old invariant 2|)
        (assert |old requires 1|)
        (check-sat)
        (pop 1)
        ; Query 2: the postconditions and invariants can hold on return. unsat: no implementation can satisfy the contract.
        (push 1)
        (assert |old invariant 1|)
        (assert |old invariant 2|)
        (assert |old requires 1|)
        (assert |invariant 1|)
        (assert |invariant 2|)
        (assert |ensures 1|)
        (check-sat)
        (pop 1)
        (pop 1)
        """";

    private const string ExpectedLoop = """"
        ; SMT-LIB 2.6 for the loop in Algorithms.Search at Snippet.cs(N), generated by ContractCheck from [DecidableContracts] clauses.
        ; Sources: Snippet.cs(N), Snippet.cs(N), Snippet.cs(N)
        ; Integral types are Int and decimal is Real (no overflow); getters, fields and [Pure] calls are uninterpreted functions;
        ; |old f| is f on entry. Every (check-sat) should answer sat.
        (set-logic ALL)
        (declare-sort |int[]| 0)
        (declare-const |low| Int)
        (declare-const |high| Int)
        (declare-const |sorted| |int[]|)
        (declare-fun |int[].Length| (|int[]|) Int)
        (declare-fun |int[].[]| (|int[]| Int) Int)
        (declare-const |key| Int)

        ; loop invariant in_range: 0 <= low && low <= high && high <= sorted.Length   [Snippet.cs(N)]
        (define-fun |loop invariant in_range| () Bool (and (and (<= 0 |low|) (<= |low| |high|)) (<= |high| (|int[].Length| |sorted|))))
        ; loop invariant: Contract.ForAll(0, low, j => sorted[j] < key)   [Snippet.cs(N)]
        (define-fun |loop invariant 1| () Bool (forall ((|j| Int)) (=> (and (<= 0 |j|) (< |j| |low|)) (< (|int[].[]| |sorted| |j|) |key|))))
        ; variant: high - low   [Snippet.cs(N)]
        (define-fun |variant| () Int (- |high| |low|))

        ; Query: the invariants and a non-negative variant can hold together. unsat: the loop contract can never be met.
        (push 1)
        (assert |loop invariant in_range|)
        (assert |loop invariant 1|)
        (assert (>= |variant| 0))
        (check-sat)
        (pop 1)
        """";
}
