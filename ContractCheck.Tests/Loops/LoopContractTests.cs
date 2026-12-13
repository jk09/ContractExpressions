#define CONTRACTS_FULL

using System.Diagnostics.Contracts;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;

namespace ContractCheck.Tests.Loops;

/// <summary>
/// <see cref="Dbc.Loop(string, string, int)"/>: Eiffel's loop invariants and loop variant. The invariants are checked on entry and after every
/// iteration, the variant must stay non-negative and decrease with every iteration, and failures are reported like
/// every other contract failure.
/// </summary>
public class LoopContractTests
{
    [Fact]
    public void The_Eiffel_maximum_loop_runs_and_keeps_its_contract()
    {
        int[] a = [3, 9, 2, 9, 4];
        Assert.Equal(9, EiffelMax(a));
    }

    [Fact]
    public void Run_counts_the_iterations()
    {
        int i = 0;
        int iterations = Dbc.Loop()
            .From(() => i = 0)
            .Invariant(() => 0 <= i && i <= 10)
            .Until(() => i == 10)
            .Body(() => i++)
            .Variant(() => 10 - i)
            .Run();

        Assert.Equal(10, iterations);
        Assert.Equal(10, i);
    }

    [Fact]
    public void Run_with_an_exit_condition_true_on_entry_checks_the_clauses_once()
    {
        int checks = 0;
        LoopContract loop = Dbc.Loop()
            .Invariant(() => ++checks > 0)
            .Until(() => true)
            .Body(() => throw new InvalidOperationException("never runs"));

        Assert.Equal(0, loop.Run());
        Assert.Equal(1, checks);
    }

    [Fact]
    public void Invariants_are_checked_on_entry_and_after_every_iteration_in_declaration_order()
    {
        var log = new List<string>();
        int i = 0;
        Dbc.Loop()
            .Invariant(() => Log(log, "first"))
            .Invariant(() => Log(log, "second"))
            .Until(() => i == 2)
            .Body(() =>
            {
                log.Add("body");
                i++;
            })
            .Run();

        Assert.Equal(["first", "second", "body", "first", "second", "body", "first", "second"], log);
    }

    [Fact]
    public void From_runs_before_the_first_invariant_check()
    {
        int i = -1;
        Dbc.Loop()
            .From(() => i = 0)
            .Invariant(() => i >= 0)
            .Until(() => true)
            .Body(() => { })
            .Run();

        Assert.Equal(0, i);
    }

    [Fact]
    public void Invariant_false_on_entry_fails_before_the_body()
    {
        int bodies = 0;
        int i = 5;
        ContractViolationException exception = Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Loop()
            .Invariant(() => i < 5, "in_range")
            .Until(() => false)
            .Body(() => bodies++)
            .Run());

        Assert.Equal(0, bodies);
        Assert.Equal("i < 5", exception.Condition);
        Assert.Equal("in_range", exception.UserMessage);
        Assert.Equal("loop invariant in_range: i < 5", exception.ContractText);
        Assert.Equal(nameof(Invariant_false_on_entry_fails_before_the_body), exception.Method);
        Assert.Null(exception.InterfaceType);
        Assert.Null(exception.Member);
        Assert.StartsWith("Invariant failed: i < 5  in_range (loop invariant in Invariant_false_on_entry_fails_before_the_body, LoopContractTests.cs:", exception.Message, StringComparison.Ordinal);
        Assert.EndsWith(", on entry)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Invariant_broken_by_an_iteration_fails_after_that_iteration()
    {
        int i = 0;
        ContractViolationException exception = Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Loop()
            .Invariant(() => i <= 3)
            .Until(() => i == 10)
            .Body(() => i++)
            .Run());

        Assert.Equal(4, i);
        Assert.Equal("loop invariant: i <= 3", exception.ContractText);
        Assert.Null(exception.UserMessage);
        Assert.EndsWith(", after iteration 4)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Variant_that_does_not_decrease_fails()
    {
        int i = 0;
        ContractViolationException exception = Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Loop()
            .Until(() => i == 10)
            .Body(() => i++)
            .Variant(() => 5)
            .Run());

        Assert.Equal(1, i);
        Assert.Equal("5 < 5", exception.Condition);
        Assert.Equal("loop variant: 5", exception.ContractText);
        Assert.Equal("the variant was 5 and is 5: it must decrease", exception.UserMessage);
    }

    [Fact]
    public void A_tagged_variant_names_its_tag()
    {
        int i = 0;
        ContractViolationException exception = Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Loop()
            .Until(() => i == 10)
            .Body(() => i++)
            .Variant(() => 5, "decreasing")
            .Run());

        Assert.Equal("loop variant decreasing: 5", exception.ContractText);
        Assert.Equal("decreasing (the variant was 5 and is 5: it must decrease)", exception.UserMessage);
    }

    [Fact]
    public void Variant_that_increases_fails()
    {
        int i = 0;
        ContractViolationException exception = Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Loop()
            .Until(() => i == 10)
            .Body(() => i++)
            .Variant(() => i)
            .Run());

        Assert.Equal("i < 0", exception.Condition);
    }

    [Fact]
    public void Negative_variant_fails_even_when_it_decreases()
    {
        int i = 0;
        ContractViolationException exception = Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Loop()
            .Until(() => i == 10)
            .Body(() => i++)
            .Variant(() => 2 - i)
            .Run());

        Assert.Equal(3, i);
        Assert.Equal("2 - i >= 0", exception.Condition);
        Assert.Equal("the variant is -1", exception.UserMessage);
    }

    [Fact]
    public void Negative_variant_on_entry_fails()
    {
        Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Loop().Variant(() => -1).Start());
    }

    [Fact]
    public void Start_and_Step_wrap_an_ordinary_while_loop()
    {
        int[] a = [4, 1, 7, 7, 0];
        int i = 0;
        int max = a[0];
        LoopContract loop = Dbc.Loop()
            .Invariant(() => 0 <= i && i < a.Length, "in_range")
            .Invariant(() => Contract.ForAll(0, i + 1, j => a[j] <= max), "is_max_so_far")
            .Invariant(() => Contract.Exists(0, i + 1, j => a[j] == max), "max_present")
            .Variant(() => a.Length - 1 - i)
            .Start();
        while (i != a.Length - 1)
        {
            i++;
            if (a[i] > max)
            {
                max = a[i];
            }

            loop.Step();
        }

        Assert.Equal(7, max);
        Assert.Equal(4, loop.Iterations);
        Assert.Equal(0, loop.LastVariant);
    }

    [Fact]
    public void Start_and_Step_wrap_a_foreach_loop_with_break()
    {
        int sum = 0;
        int seen = 0;
        int[] items = [1, 2, 3, 4, 5, 6];
        LoopContract loop = Dbc.Loop()
            .Invariant(() => sum == items.Take(seen).Sum(), "sum_so_far")
            .Variant(() => items.Length - seen)
            .Start();
        foreach (int item in items)
        {
            if (item > 4)
            {
                break;
            }

            sum += item;
            seen++;
            loop.Step();
        }

        Assert.Equal(10, sum);
    }

    [Fact]
    public void A_buggy_maximum_loop_is_caught_by_its_invariant()
    {
        int[] a = [1, 5, 3];
        int i = 0;
        int max = a[0];
        LoopContract loop = Dbc.Loop()
            .Invariant(() => Contract.ForAll(0, i + 1, j => a[j] <= max), "is_max_so_far")
            .Variant(() => a.Length - 1 - i)
            .Start();

        ContractViolationException exception = Expect.Violation(ContractFailureKind.Invariant, () =>
        {
            while (i != a.Length - 1)
            {
                i++;
                max = a[i]; // bug: forgets to compare
                loop.Step();
            }
        });

        Assert.Equal("is_max_so_far", exception.UserMessage);
        Assert.Equal(2, loop.Iterations);
    }

    [Fact]
    public void A_loop_contract_switched_off_evaluates_nothing_but_Run_still_loops()
    {
        int evaluations = 0;
        int i = 0;
        LoopContract loop = Dbc.Loop(check: false)
            .Invariant(() => ++evaluations < 0)
            .Until(() => i == 3)
            .Body(() => i++)
            .Variant(() => ++evaluations);

        Assert.Equal(3, loop.Run());
        Assert.Equal(0, evaluations);
        Assert.Null(loop.LastVariant);
    }

    [Fact]
    public void A_loop_contract_switched_on_checks_like_Dbc_Loop()
    {
        int i = 0;
        Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Loop(check: true).Invariant(() => i > 0).Start());
    }

    [Fact]
    public void Lambda_prefixes_are_stripped_from_the_reported_conditions()
    {
        int i = 1;
        ContractViolationException exception = Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Loop()
            .Invariant(static () => false)
            .Invariant(() => i == 0)
            .Start());

        Assert.Equal("false", exception.Condition);
    }

    [Fact]
    public void Exceptions_thrown_by_a_condition_propagate_unchanged()
    {
        Assert.Throws<IndexOutOfRangeException>(() => Dbc.Loop().Invariant(() => Array.Empty<int>()[1] == 0).Start());
    }

    [Fact]
    public void Clauses_cannot_be_added_after_the_loop_started()
    {
        LoopContract loop = Dbc.Loop().Start();

        Assert.Throws<InvalidOperationException>(() => loop.Invariant(() => true));
        Assert.Throws<InvalidOperationException>(() => loop.Variant(() => 1));
        Assert.Throws<InvalidOperationException>(() => loop.From(() => { }));
        Assert.Throws<InvalidOperationException>(() => loop.Until(() => true));
        Assert.Throws<InvalidOperationException>(() => loop.Body(() => { }));
        Assert.Throws<InvalidOperationException>(() => loop.Start());
        Assert.Throws<InvalidOperationException>(() => loop.Run());
    }

    [Fact]
    public void A_loop_has_at_most_one_variant_initialization_exit_condition_and_body()
    {
        Assert.Throws<InvalidOperationException>(() => Dbc.Loop().Variant(() => 1).Variant(() => 2));
        Assert.Throws<InvalidOperationException>(() => Dbc.Loop().From(() => { }).From(() => { }));
        Assert.Throws<InvalidOperationException>(() => Dbc.Loop().Until(() => true).Until(() => true));
        Assert.Throws<InvalidOperationException>(() => Dbc.Loop().Body(() => { }).Body(() => { }));
    }

    [Fact]
    public void Step_before_Start_and_Run_without_Until_or_Body_are_usage_errors()
    {
        Assert.Throws<InvalidOperationException>(() => Dbc.Loop().Step());
        Assert.Throws<InvalidOperationException>(() => Dbc.Loop().Body(() => { }).Run());
        Assert.Throws<InvalidOperationException>(() => Dbc.Loop().Until(() => true).Run());
    }

    [Fact]
    public void Null_clauses_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => Dbc.Loop().Invariant(null!));
        Assert.Throws<ArgumentNullException>(() => Dbc.Loop().Variant(null!));
        Assert.Throws<ArgumentNullException>(() => Dbc.Loop().From(null!));
        Assert.Throws<ArgumentNullException>(() => Dbc.Loop().Until(null!));
        Assert.Throws<ArgumentNullException>(() => Dbc.Loop().Body(null!));
    }

    // FsCheck: the Eiffel maximum loop keeps its contract on every non-empty array and computes the maximum.
    [Property]
    public Property Eiffel_maximum_keeps_its_contract(NonEmptyArray<int> values) =>
        (EiffelMax(values.Get) == values.Get.Max()).ToProperty();

    // FsCheck: a counting loop runs exactly n iterations, with the variant counting down to 0.
    [Property]
    public Property Counting_loop_runs_its_variant_down_to_zero(byte n)
    {
        int i = 0;
        LoopContract loop = Dbc.Loop()
            .Invariant(() => 0 <= i && i <= n)
            .Until(() => i == n)
            .Body(() => i++)
            .Variant(() => n - i);
        int iterations = loop.Run();
        return (iterations == n && loop.LastVariant == 0).ToProperty();
    }

    // FsCheck: whatever iteration first breaks an invariant, the loop stops right after it.
    [Property]
    public Property The_first_iteration_that_breaks_an_invariant_is_reported(PositiveInt limit)
    {
        int i = 0;
        int bound = limit.Get % 50;
        LoopContract loop = Dbc.Loop()
            .Invariant(() => i <= bound)
            .Until(() => i == 100)
            .Body(() => i++);
        ContractViolationException exception = Assert.Throws<ContractViolationException>(() => loop.Run());
        return (i == bound + 1 && loop.Iterations == bound + 1 && exception.Kind == ContractFailureKind.Invariant).ToProperty();
    }

    // FsCheck: any sequence of variant values passes exactly when it is non-negative and strictly decreasing.
    [Property]
    public Property Variants_pass_exactly_when_non_negative_and_strictly_decreasing(int[] values)
    {
        if (values.Length == 0)
        {
            return true.ToProperty();
        }

        int index = 0;
        LoopContract loop = Dbc.Loop().Variant(() => values[index]);
        bool expected = values.All(v => v >= 0) && values.Zip(values.Skip(1)).All(p => p.Second < p.First);
        bool passed;
        try
        {
            loop.Start();
            for (index = 1; index < values.Length; index++)
            {
                loop.Step();
            }

            passed = true;
        }
        catch (ContractViolationException)
        {
            passed = false;
        }

        return (passed == expected).ToProperty().Label($"expected {expected}, passed {passed}");
    }

    private static int EiffelMax(int[] a)
    {
        int i = 0;
        int max = 0;
        Dbc.Loop()
            .From(() =>
            {
                i = 0;
                max = a[0];
            })
            .Invariant(() => 0 <= i && i < a.Length, "in_range")
            .Invariant(() => Contract.ForAll(0, i + 1, j => a[j] <= max), "is_max_so_far")
            .Invariant(() => Contract.Exists(0, i + 1, j => a[j] == max), "max_present")
            .Until(() => i == a.Length - 1)
            .Body(() =>
            {
                i++;
                if (a[i] > max)
                {
                    max = a[i];
                }
            })
            .Variant(() => a.Length - 1 - i)
            .Run();
        return max;
    }

    private static bool Log(List<string> log, string entry)
    {
        log.Add(entry);
        return true;
    }
}

/// <summary>Loop contracts follow the checking level.</summary>
[Collection(GlobalSettings.Name)]
public sealed class LoopContractSettingsTests : IDisposable
{
    public void Dispose() => Dbc.CheckingLevel = ContractCheckingLevel.Full;

    [Theory]
    [InlineData(ContractCheckingLevel.PreAndPost)]
    [InlineData(ContractCheckingLevel.Preconditions)]
    [InlineData(ContractCheckingLevel.ReleaseRequires)]
    [InlineData(ContractCheckingLevel.None)]
    public void Below_Full_the_clauses_are_not_evaluated(ContractCheckingLevel level)
    {
        Dbc.CheckingLevel = level;
        int evaluations = 0;
        int i = 0;

        int iterations = Dbc.Loop()
            .Invariant(() => ++evaluations < 0)
            .Until(() => i == 3)
            .Body(() => i++)
            .Variant(() => ++evaluations)
            .Run();

        Assert.Equal(3, iterations);
        Assert.Equal(0, evaluations);
    }

    [Fact]
    public void Variant_chain_restarts_after_unchecked_iterations()
    {
        int variant = 3;
        LoopContract loop = Dbc.Loop().Variant(() => variant).Start();
        Dbc.CheckingLevel = ContractCheckingLevel.None;
        variant = 10; // not checked
        loop.Step();
        Dbc.CheckingLevel = ContractCheckingLevel.Full;
        loop.Step(); // first checked value of a new chain: 10 is not compared with 3
        variant = 9;
        loop.Step();

        Assert.Equal(9, loop.LastVariant);
    }
}

/// <summary>Loop contract failures raise <c>Contract.ContractFailed</c>; a handled failure lets the loop go on.</summary>
[Collection(ContractFailedHandlers.Name)]
public sealed class LoopContractEventTests
{
    [Fact]
    public void A_handled_failure_lets_the_loop_continue()
    {
        int failures = 0;
        EventHandler<ContractFailedEventArgs> handler = (_, e) =>
        {
            failures++;
            e.SetHandled();
        };
        Contract.ContractFailed += handler;
        try
        {
            int i = 0;
            int iterations = Dbc.Loop()
                .Invariant(() => i < 2)
                .Until(() => i == 4)
                .Body(() => i++)
                .Run();

            Assert.Equal(4, iterations);
            Assert.Equal(3, failures); // after iterations 2, 3 and 4
        }
        finally
        {
            Contract.ContractFailed -= handler;
        }
    }
}

/// <summary>The loop sample: loop contracts inside an implementation that a <c>Dbc.Make</c> proxy checks.</summary>
public class LoopSampleTests
{
    private static global::ContractCheck.Samples.Loops.ILoopAlgorithms Algorithms() => Dbc.Make<global::ContractCheck.Samples.Loops.ILoopAlgorithms>(new global::ContractCheck.Samples.Loops.LoopAlgorithms());

    [Fact]
    public void Sample_loops_compute_their_results()
    {
        Assert.Equal(9, Algorithms().Max([3, 9, 2]));
        Assert.Equal(2, Algorithms().BinarySearch([1, 3, 5, 7], 5));
        Assert.Equal(-1, Algorithms().BinarySearch([1, 3, 5, 7], 4));
        Assert.Equal(6, Algorithms().Gcd(54, 24));
        Assert.Equal(0, Algorithms().Gcd(0, 0));
        Assert.Equal(46340, Algorithms().IntegerSqrt(int.MaxValue));
    }

    [Fact]
    public void A_loop_invariant_failure_inside_a_proxied_member_is_not_an_entry_check_failure()
    {
        ContractViolationException exception = Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Make<global::ContractCheck.Samples.Loops.ILoopAlgorithms>(new BrokenSqrt()).IntegerSqrt(10));

        Assert.False(exception.IsEntryCheckFailure());
        Assert.Equal("root_not_too_big", exception.UserMessage);
        Assert.Equal(nameof(BrokenSqrt.IntegerSqrt), exception.Method);
    }

    private sealed class BrokenSqrt : global::ContractCheck.Samples.Loops.ILoopAlgorithms
    {
        public int Max(int[] a) => a.Max();

        public int BinarySearch(int[] sorted, int key) => Array.IndexOf(sorted, key);

        public int Gcd(int a, int b) => 1;

        public int IntegerSqrt(int n)
        {
            int root = 0;
            LoopContract loop = Dbc.Loop()
                .Invariant(() => (long)root * root <= n, "root_not_too_big")
                .Variant(() => n - ((long)root * root))
                .Start();
            while (root * root <= n) // off by one: steps past the root
            {
                root++;
                loop.Step();
            }

            return root;
        }
    }
}
