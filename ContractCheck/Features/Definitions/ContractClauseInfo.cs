using System.Diagnostics.Contracts;
using System.Reflection;

namespace ContractCheck;

/// <summary>One defined contract clause, as <see cref="Dbc.Clauses{T}"/> lists it.</summary>
/// <param name="Interface">The interface the clause was defined for: the queried one or one it extends.</param>
/// <param name="Member">
/// The member the clause is attached to: the <see cref="PropertyInfo"/> of a property or indexer (getter or setter, see
/// <paramref name="IsSetter"/>), else the <see cref="MethodInfo"/>; <see langword="null"/> for an interface invariant.
/// </param>
/// <param name="IsSetter">The clause belongs to the setter of <paramref name="Member"/> (<c>Dbc.DefSetter</c>).</param>
/// <param name="Kind">The kind of failure the clause reports.</param>
/// <param name="ExceptionType"><c>TException</c> of <c>Requires&lt;TException&gt;</c> or <c>EnsuresOnThrow&lt;TException&gt;</c>, else <see langword="null"/>.</param>
/// <param name="ContractText">The whole clause, e.g. <c>Contract.Requires(amount &gt; 0)</c>.</param>
/// <param name="ConditionText">The condition, e.g. <c>amount &gt; 0</c>.</param>
/// <param name="IsSourceText">
/// The texts are the source as written, captured by the compiler; <see langword="false"/> when they were printed from the
/// expression tree (a <c>Dbc.Def</c> call with no or more than 8 clauses, or a clause passed as a variable).
/// </param>
public sealed record ContractClauseInfo(
    Type Interface,
    MemberInfo? Member,
    bool IsSetter,
    ContractFailureKind Kind,
    Type? ExceptionType,
    string ContractText,
    string ConditionText,
    bool IsSourceText)
{
    internal static ContractClauseInfo From(Type interfaceType, MethodInfo? method, CompiledClause clause)
    {
        PropertyInfo? property = method is { IsSpecialName: true }
            ? method.DeclaringType!
                .GetProperties(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(p => p.GetMethod == method || p.SetMethod == method)
            : null;
        return new ContractClauseInfo(
            interfaceType,
            (MemberInfo?)property ?? method,
            property is not null && property.SetMethod == method,
            clause.FailureKind,
            clause.ExceptionType,
            clause.ContractText,
            clause.ConditionText,
            clause.IsSourceText);
    }
}
