#define CONTRACTS_FULL

using System.Diagnostics.Contracts;
using System.Linq.Expressions;
using System.Reflection;

namespace ContractCheck.Tests.Definitions.CallerArgumentTexts;

/// <summary>
/// <c>Dbc.Def</c>/<c>Dbc.DefSetter</c> calls with 1–8 clauses capture each clause's source text with
/// <c>[CallerArgumentExpression]</c>, and messages quote it; other calls fall back to <see cref="ExpressionPrinter"/> text
/// (spec quill-harbor-r4t8mz).
/// </summary>
public class CallerArgumentTextTests
{
    private const int Limit = 0x10;

    [Fact]
    public void Calls_with_1_to_8_clauses_capture_source_text_and_9_clauses_fall_back()
    {
        Dbc.Def((IByCount x, int a) => x.M1(a), (IByCount x, int a) => Contract.Requires(a != 1));
        Dbc.Def(
            (IByCount x, int a) => x.M2(a),
            (IByCount x, int a) => Contract.Requires(a != 1),
            (IByCount x, int a) => Contract.Requires(a != 2));
        Dbc.Def(
            (IByCount x, int a) => x.M3(a),
            (IByCount x, int a) => Contract.Requires(a != 1),
            (IByCount x, int a) => Contract.Requires(a != 2),
            (IByCount x, int a) => Contract.Requires(a != 3));
        Dbc.Def(
            (IByCount x, int a) => x.M4(a),
            (IByCount x, int a) => Contract.Requires(a != 1),
            (IByCount x, int a) => Contract.Requires(a != 2),
            (IByCount x, int a) => Contract.Requires(a != 3),
            (IByCount x, int a) => Contract.Requires(a != 4));
        Dbc.Def(
            (IByCount x, int a) => x.M5(a),
            (IByCount x, int a) => Contract.Requires(a != 1),
            (IByCount x, int a) => Contract.Requires(a != 2),
            (IByCount x, int a) => Contract.Requires(a != 3),
            (IByCount x, int a) => Contract.Requires(a != 4),
            (IByCount x, int a) => Contract.Requires(a != 5));
        Dbc.Def(
            (IByCount x, int a) => x.M6(a),
            (IByCount x, int a) => Contract.Requires(a != 1),
            (IByCount x, int a) => Contract.Requires(a != 2),
            (IByCount x, int a) => Contract.Requires(a != 3),
            (IByCount x, int a) => Contract.Requires(a != 4),
            (IByCount x, int a) => Contract.Requires(a != 5),
            (IByCount x, int a) => Contract.Requires(a != 6));
        Dbc.Def(
            (IByCount x, int a) => x.M7(a),
            (IByCount x, int a) => Contract.Requires(a != 1),
            (IByCount x, int a) => Contract.Requires(a != 2),
            (IByCount x, int a) => Contract.Requires(a != 3),
            (IByCount x, int a) => Contract.Requires(a != 4),
            (IByCount x, int a) => Contract.Requires(a != 5),
            (IByCount x, int a) => Contract.Requires(a != 6),
            (IByCount x, int a) => Contract.Requires(a != 7));
        Dbc.Def(
            (IByCount x, int a) => x.M8(a),
            (IByCount x, int a) => Contract.Requires(a != 1),
            (IByCount x, int a) => Contract.Requires(a != 2),
            (IByCount x, int a) => Contract.Requires(a != 3),
            (IByCount x, int a) => Contract.Requires(a != 4),
            (IByCount x, int a) => Contract.Requires(a != 5),
            (IByCount x, int a) => Contract.Requires(a != 6),
            (IByCount x, int a) => Contract.Requires(a != 7),
            (IByCount x, int a) => Contract.Requires(a != 8));
        Dbc.Def(
            (IByCount x, int a) => x.M9(a),
            (IByCount x, int a) => Contract.Requires(a != 1),
            (IByCount x, int a) => Contract.Requires(a != 2),
            (IByCount x, int a) => Contract.Requires(a != 3),
            (IByCount x, int a) => Contract.Requires(a != 4),
            (IByCount x, int a) => Contract.Requires(a != 5),
            (IByCount x, int a) => Contract.Requires(a != 6),
            (IByCount x, int a) => Contract.Requires(a != 7),
            (IByCount x, int a) => Contract.Requires(a != 8),
            (IByCount x, int a) => Contract.Requires(a != 9));

        IReadOnlyList<ContractClauseInfo> clauses = Dbc.Clauses<IByCount>();

        for (int count = 1; count <= 9; count++)
        {
            ContractClauseInfo[] ofMember = [.. clauses.Where(c => c.Member!.Name == $"M{count}")];
            Assert.Equal(count, ofMember.Length);
            Assert.All(ofMember, c => Assert.Equal(count <= 8, c.IsSourceText));
        }

        // Source text keeps the spelling (a != 1); the printer's fallback text is the same here, so check the binding through IsSourceText above.
        Assert.Equal("Contract.Requires(a != 8)", clauses.Last(c => c.Member!.Name == "M8").ContractText);
        Assert.Equal("a != 9", clauses.Last(c => c.Member!.Name == "M9").ConditionText);
    }

    [Fact]
    public void Failure_messages_quote_the_clause_as_written_without_comments()
    {
        Dbc.Def(
            (IWritten x, int amount) => x.Deposit(amount),
            (IWritten x, int amount) => Contract.Requires(
                amount > 0 && amount <= Limit, // at most 16
                "amount out of range"));

        ContractViolationException exception = Expect.Violation(ContractFailureKind.Precondition, () => Dbc.Make<IWritten>(new Written()).Deposit(17));

        Assert.Equal("amount > 0 && amount <= Limit", exception.Condition);
        Assert.Equal("Contract.Requires(amount > 0 && amount <= Limit, \"amount out of range\")", exception.ContractText);
    }

    [Fact]
    public void Multi_line_clauses_and_setter_clauses_are_split()
    {
        Dbc.Def(
            (IWritten x, int amount) => x.Withdraw(amount),
            (IWritten x, int amount) =>
                Contract.Requires(amount >= 0x0));
        Dbc.DefSetter((IWritten x) => x.Limit, (IWritten x, int value) => Contract.Requires(value >= 0x0, "negative"));

        IWritten proxy = Dbc.Make<IWritten>(new Written());

        Assert.Equal("amount >= 0x0", Expect.Violation(ContractFailureKind.Precondition, () => proxy.Withdraw(-1)).Condition);
        ContractViolationException setter = Expect.Violation(ContractFailureKind.Precondition, () => proxy.Limit = -1);
        Assert.Equal("value >= 0x0", setter.Condition);
        Assert.Equal("Contract.Requires(value >= 0x0, \"negative\")", setter.ContractText);
    }

    [Fact]
    public void Interface_invariants_capture_the_member_text_when_clauses_follow()
    {
        Dbc.Def((IInvariants x) => Contract.Invariant(x.Count >= 0x0), (IInvariants x) => Contract.Invariant(x.Count <= Limit));
        Dbc.Def((IInvariants x) => Contract.Invariant(x.Count != 0b111)); // one invariant alone binds to params: printer text

        ContractClauseInfo[] invariants = [.. Dbc.Clauses<IInvariants>()];

        Assert.Equal(
            [("x.Count >= 0x0", true), ("x.Count <= Limit", true), ("x.Count != 7", false)],
            invariants.Select(c => (c.ConditionText, c.IsSourceText)));
        Assert.All(invariants, c => Assert.Null(c.Member));
    }

    [Fact]
    public void Clauses_passed_as_variables_or_with_null_text_fall_back_to_printed_text()
    {
        Expression<Action<IFallback, int>> clause = (x, a) => Contract.Requires(a > 0x0);
        Dbc.Def((IFallback x, int a) => x.M(a), clause);
        Dbc.Def((IFallback x, int a) => x.N(a), (IFallback x, int a) => Contract.Requires(a > 0x0), memberText: null, contract1Text: null);

        Assert.All(Dbc.Clauses<IFallback>(), c =>
        {
            Assert.False(c.IsSourceText);
            Assert.Equal("a > 0", c.ConditionText);
        });
    }

    [Fact]
    public void Definition_errors_quote_the_offending_lambda_as_written()
    {
        Expect.DefinitionError(
            () => Dbc.Def((IRejected x, int a) => x.M(a), (IRejected x, int a) => Contract.Requires(a > 0x0), (IRejected x, int a) => Console.WriteLine(a /* log */)),
            "(IRejected x, int a) => Console.WriteLine(a) – a contract clause must be a single call");
        Expect.DefinitionError(
            () => Dbc.Def((IRejected x) => x.GetHashCode(), (IRejected x) => Contract.Requires(x != null)),
            "(IRejected x) => x.GetHashCode() – 'GetHashCode' is not a member of IRejected");

        // A sub-expression the error points into keeps the printed text, after the lambda's source text.
        Expect.DefinitionError(
            () => Dbc.Def((IRejected x, int a) => x.M(a), (IRejected x, int a) => Contract.Requires(Contract.Result<int>() > 0x0)),
            "(IRejected x, int a) => Contract.Requires(Contract.Result<int>() > 0x0) – ");
        Assert.Empty(Dbc.Clauses<IRejected>());
    }

    [Fact]
    public void Repeated_calls_keep_using_the_params_overload_for_explicit_arrays()
    {
        Dbc.Def((IFallback x, int a) => x.O(a), [(IFallback x, int a) => Contract.Requires(a > 0x0)]);

        ContractClauseInfo clause = Assert.Single(Dbc.Clauses<IFallback>(), c => c.Member!.Name == "O");
        Assert.False(clause.IsSourceText);
    }

    [Fact]
    public void Every_params_overload_has_fixed_count_overloads_for_1_to_8_clauses()
    {
        MethodInfo[] methods = [.. typeof(Dbc).GetMethods().Where(m => m.Name is nameof(Dbc.Def) or nameof(Dbc.DefSetter))];
        MethodInfo[] withParams = [.. methods.Where(m => m.GetParameters()[^1].IsDefined(typeof(ParamArrayAttribute)))];

        Assert.Equal(47, withParams.Length); // Def: 0–15 parameters, void and value-returning; DefSetter: 0–14 index parameters
        foreach (MethodInfo method in withParams)
        {
            for (int count = 1; count <= 8; count++)
            {
                Assert.Single(methods, m =>
                    m.Name == method.Name
                    && m.GetGenericArguments().Length == method.GetGenericArguments().Length
                    && m.GetParameters()[0].ParameterType.GetGenericArguments()[0].GetGenericTypeDefinition() == method.GetParameters()[0].ParameterType.GetGenericArguments()[0].GetGenericTypeDefinition()
                    && m.GetParameters().Length == 2 + (2 * count));
            }
        }

        Assert.Equal(47 * 9, methods.Length);
    }
}

public interface IByCount
{
    void M1(int a);

    void M2(int a);

    void M3(int a);

    void M4(int a);

    void M5(int a);

    void M6(int a);

    void M7(int a);

    void M8(int a);

    void M9(int a);
}

public interface IWritten
{
    int Limit { get; set; }

    void Deposit(int amount);

    void Withdraw(int amount);
}

public sealed class Written : IWritten
{
    public int Limit { get; set; }

    public void Deposit(int amount)
    {
    }

    public void Withdraw(int amount)
    {
    }
}

public interface IInvariants
{
    int Count { get; }
}

public interface IFallback
{
    void M(int a);

    void N(int a);

    void O(int a);
}

public interface IRejected
{
    void M(int a);
}
