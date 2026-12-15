#define CONTRACTS_FULL

using System.Diagnostics.Contracts;
using System.Reflection;

namespace ContractCheck.Tests.Definitions.ClausesQuery;

/// <summary>
/// <c>Dbc.Clauses&lt;T&gt;()</c> lists the clauses that apply to an interface, with their source text: own invariants,
/// then the clauses of each member (members in the order of their first definition, clauses in definition order), then those of the interfaces it extends (spec quill-harbor-r4t8mz).
/// </summary>
public class ClausesQueryTests
{
    [Fact]
    public void Lists_own_then_inherited_clauses_in_definition_order_without_making_a_proxy()
    {
        IReadOnlyList<ContractClauseInfo> clauses = Dbc.Clauses<IQueue>();

        Assert.Equal(
            [
                (typeof(IQueue), null, false, ContractFailureKind.Invariant, "Contract.Invariant(x.Count <= x.Capacity)"),
                (typeof(IQueue), null, false, ContractFailureKind.Invariant, "Contract.Invariant(x.Capacity > 0)"),
                (typeof(IQueue), "Enqueue", false, ContractFailureKind.Precondition, "Contract.Requires(item != null, \"no nulls\")"),
                (typeof(IQueue), "Enqueue", false, ContractFailureKind.Postcondition, "Contract.Ensures(x.Count == Contract.OldValue(x.Count) + 1)"),
                (typeof(IQueue), "Enqueue", false, ContractFailureKind.Postcondition, "Contract.Ensures(x.Count > 0)"),
                (typeof(IQueue), "Capacity", true, ContractFailureKind.Precondition, "Contract.Requires<ArgumentOutOfRangeException>(value > 0)"),
                (typeof(IQueue), "Dequeue", false, ContractFailureKind.PostconditionOnException, "Contract.EnsuresOnThrow<InvalidOperationException>(x.Count == 0)"),
                (typeof(ISized), null, false, ContractFailureKind.Invariant, "Contract.Invariant(x.Count >= 0)"),
                (typeof(ISized), null, false, ContractFailureKind.Invariant, "Contract.Invariant(x.Count < int.MaxValue)"),
                (typeof(ISized), "Count", false, ContractFailureKind.Postcondition, "Contract.Ensures(Contract.Result<int>() >= 0)"),
            ],
            clauses.Select(c => (c.Interface, c.Member?.Name, c.IsSetter, c.Kind, c.ContractText)));
        Assert.All(clauses, c => Assert.True(c.IsSourceText));
    }

    [Fact]
    public void Reports_members_condition_text_and_exception_types()
    {
        IReadOnlyList<ContractClauseInfo> clauses = Dbc.Clauses<IQueue>();

        ContractClauseInfo setter = Assert.Single(clauses, c => c.IsSetter);
        Assert.IsAssignableFrom<PropertyInfo>(setter.Member);
        Assert.Equal(typeof(ArgumentOutOfRangeException), setter.ExceptionType);
        Assert.Equal("value > 0", setter.ConditionText);

        ContractClauseInfo onThrow = Assert.Single(clauses, c => c.Kind == ContractFailureKind.PostconditionOnException);
        Assert.IsAssignableFrom<MethodInfo>(onThrow.Member);
        Assert.Equal(typeof(InvalidOperationException), onThrow.ExceptionType);

        Assert.IsAssignableFrom<PropertyInfo>(Assert.Single(clauses, c => c.Member?.Name == "Count").Member);
    }

    [Fact]
    public void Lists_nothing_for_an_interface_without_contracts() => Assert.Empty(Dbc.Clauses<IUncontracted>());

    [Fact]
    public void Rejects_a_type_that_is_not_an_interface() =>
        Assert.Throws<ArgumentException>(() => Dbc.Clauses<string>());
}

[ContractClass(typeof(SizedContracts))]
public interface ISized
{
    int Count { get; }
}

[ContractClass(typeof(QueueContracts))]
public interface IQueue : ISized
{
    int Capacity { get; set; }

    void Enqueue(string item);

    string Dequeue();
}

public interface IUncontracted
{
    void M();
}

[ContractClassFor(typeof(ISized))]
internal sealed class SizedContracts
{
    public SizedContracts()
    {
        Dbc.Def((ISized x) => Contract.Invariant(x.Count >= 0), (ISized x) => Contract.Invariant(x.Count < int.MaxValue));
        Dbc.Def((ISized x) => x.Count, (ISized x) => Contract.Ensures(Contract.Result<int>() >= 0));
    }
}

[ContractClassFor(typeof(IQueue))]
internal sealed class QueueContracts
{
    public QueueContracts()
    {
        Dbc.Def(
            (IQueue x, string item) => x.Enqueue(item),
            (IQueue x, string item) => Contract.Requires(item != null, "no nulls"),
            (IQueue x, string item) => Contract.Ensures(x.Count == Contract.OldValue(x.Count) + 1));
        Dbc.DefSetter((IQueue x) => x.Capacity, (IQueue x, int value) => Contract.Requires<ArgumentOutOfRangeException>(value > 0));
        Dbc.Def((IQueue x) => Contract.Invariant(x.Count <= x.Capacity), (IQueue x) => Contract.Invariant(x.Capacity > 0));
        Dbc.Def((IQueue x) => x.Dequeue(), (IQueue x) => Contract.EnsuresOnThrow<InvalidOperationException>(x.Count == 0));
        Dbc.Def((IQueue x, string item) => x.Enqueue(item), (IQueue x, string item) => Contract.Ensures(x.Count > 0));
    }
}
