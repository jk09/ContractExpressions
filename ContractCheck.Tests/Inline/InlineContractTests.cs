#define CONTRACTS_FULL

using System.Diagnostics.Contracts;

namespace ContractCheck.Tests.Inline;

/// <summary>
/// Inline contracts (<c>Dbc.Requires</c>, <c>Ensures</c>, <c>Ensuring</c>, <c>Assert</c>, <c>Assume</c>, <c>Invariant</c>):
/// failures are reported like proxy contracts, with the condition's source text and the enclosing method (spec birch-signal-t6m4wd).
/// </summary>
public class InlineContractTests
{
    [Fact]
    public void Passing_checks_do_nothing()
    {
        Dbc.Requires(true);
        Dbc.Requires<ArgumentException>(true);
        Dbc.Ensures(true);
        Dbc.Assert(true);
        Dbc.Assume(true);
        Dbc.Invariant(true);
        Assert.Equal(3, Dbc.Ensuring(3, r => r > 0));
    }

    [Fact]
    public void A_failed_precondition_names_the_condition_the_method_and_the_site()
    {
        int amount = -5;

        ContractViolationException exception = Expect.Violation(ContractFailureKind.Precondition, () => Withdraw(amount));

        Assert.Equal("amount > 0", exception.Condition);
        Assert.Equal("must be positive", exception.UserMessage);
        Assert.Equal("Dbc.Requires(amount > 0)", exception.ContractText);
        Assert.Equal(nameof(Withdraw), exception.Method);
        Assert.Null(exception.InterfaceType);
        Assert.Null(exception.Member);
        Assert.StartsWith("Precondition failed: amount > 0  must be positive (in Withdraw, InlineContractTests.cs:", exception.Message, StringComparison.Ordinal);
        Assert.True(exception.IsEntryCheckFailure());
    }

    [Theory]
    [InlineData(ContractFailureKind.Postcondition, "Dbc.Ensures(value < 0)")]
    [InlineData(ContractFailureKind.Assert, "Dbc.Assert(value < 0)")]
    [InlineData(ContractFailureKind.Assume, "Dbc.Assume(value < 0)")]
    [InlineData(ContractFailureKind.Invariant, "Dbc.Invariant(value < 0)")]
    public void Each_check_reports_its_kind(ContractFailureKind kind, string contractText)
    {
        int value = 1;
        Action check = kind switch
        {
            ContractFailureKind.Postcondition => () => Dbc.Ensures(value < 0),
            ContractFailureKind.Assert => () => Dbc.Assert(value < 0),
            ContractFailureKind.Assume => () => Dbc.Assume(value < 0),
            _ => () => Dbc.Invariant(value < 0),
        };

        ContractViolationException exception = Expect.Violation(kind, check);

        Assert.Equal("value < 0", exception.Condition);
        Assert.Equal(contractText, exception.ContractText);
    }

    [Fact]
    public void Requires_of_an_exception_type_throws_that_type()
    {
        int index = -1;

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => Dbc.Requires<ArgumentOutOfRangeException>(index >= 0, nameof(index)));

        Assert.Equal("index", exception.ParamName);
        Assert.Contains("Precondition failed: index >= 0", exception.Message, StringComparison.Ordinal);
        Assert.Equal(ContractFailureKind.Precondition, exception.GetContractFailureKind());
    }

    [Fact]
    public void Requires_of_an_exception_type_that_cannot_be_built_is_rejected() =>
        Assert.Contains(
            "cannot throw",
            Assert.Throws<InvalidOperationException>(() => Dbc.Requires<AbstractFailure>(false)).Message,
            StringComparison.Ordinal);

    [Fact]
    public void Ensuring_returns_the_result_and_reports_the_postcondition_text()
    {
        Assert.Equal(4, Max([1, 4, 2]));

        ContractViolationException exception = Expect.Violation(ContractFailureKind.Postcondition, () => BrokenMax([1, 4, 2]));

        Assert.Equal("r => xs.All(x => x <= r)", exception.Condition);
        Assert.Equal(nameof(BrokenMax), exception.Method);
    }

    [Fact]
    public void Requires_informs_nullable_flow_analysis()
    {
        // Compiles without CS8602 only because Dbc.Requires carries [DoesNotReturnIf(false)]; the analyzer-harness test checks the warning.
        static int Length(string? s)
        {
            Dbc.Requires(s is not null);
            return s.Length;
        }

        Assert.Equal(2, Length("ab"));
        Expect.Violation(ContractFailureKind.Precondition, () => Length(null));
    }

    private static void Withdraw(int amount) => Dbc.Requires(amount > 0, "must be positive");

    private static int Max(int[] xs) => Dbc.Ensuring(xs.Max(), r => xs.All(x => x <= r));

    private static int BrokenMax(int[] xs) => Dbc.Ensuring(xs.Min(), r => xs.All(x => x <= r));

    private abstract class AbstractFailure : Exception
    {
    }
}

[Collection(ContractFailedHandlers.Name)]
public sealed class InlineContractEventTests
{
    [Fact]
    public void A_handler_that_handles_the_failure_lets_the_call_continue()
    {
        List<string?> conditions = [];
        void Handler(object? sender, ContractFailedEventArgs e)
        {
            conditions.Add(e.Condition);
            e.SetHandled();
        }

        Contract.ContractFailed += Handler;
        try
        {
            int value = 0;
            Dbc.Requires(value > 0);
            Dbc.Invariant(value < 0);
            Assert.Equal(0, Dbc.Ensuring(value, v => v == 1));
        }
        finally
        {
            Contract.ContractFailed -= Handler;
        }

        Assert.Equal(["value > 0", "value < 0", "v => v == 1"], conditions);
    }
}

[Collection(GlobalSettings.Name)]
public sealed class InlineCheckingLevelTests : IDisposable
{
    public void Dispose() => Dbc.CheckingLevel = ContractCheckingLevel.Full;

    [Theory]
    [InlineData(ContractCheckingLevel.Full, "Requires Requires<> Ensures Ensuring Assert Assume Invariant")]
    [InlineData(ContractCheckingLevel.PreAndPost, "Requires Requires<> Ensures Ensuring")]
    [InlineData(ContractCheckingLevel.Preconditions, "Requires Requires<>")]
    [InlineData(ContractCheckingLevel.ReleaseRequires, "Requires<>")]
    [InlineData(ContractCheckingLevel.None, "")]
    public void Each_level_checks_exactly_its_kinds(ContractCheckingLevel level, string expected)
    {
        Dbc.CheckingLevel = level;
        bool postconditionCalled = false;
        (string Name, Action Check)[] checks =
        [
            ("Requires", () => Dbc.Requires(false)),
            ("Requires<>", () => Dbc.Requires<ArgumentException>(false)),
            ("Ensures", () => Dbc.Ensures(false)),
            ("Ensuring", () => Dbc.Ensuring(0, _ => { postconditionCalled = true; return false; })),
            ("Assert", () => Dbc.Assert(false)),
            ("Assume", () => Dbc.Assume(false)),
            ("Invariant", () => Dbc.Invariant(false)),
        ];

        string failed = string.Join(" ", checks.Where(c => Record.Exception(c.Check) is not null).Select(c => c.Name));

        Assert.Equal(expected, failed);
        Assert.Equal(expected.Contains("Ensuring", StringComparison.Ordinal), postconditionCalled);
    }
}
