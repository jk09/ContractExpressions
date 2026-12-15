namespace ContractCheck;

public static partial class Dbc
{
    /// <summary>
    /// Lists the contract clauses that apply to <typeparamref name="T"/>: its own, then those of the interfaces it extends
    /// (nearest first; none when contract inheritance is switched off for <typeparamref name="T"/>). For each interface,
    /// the invariants come first, then the clauses of each member in definition order.
    /// </summary>
    /// <remarks>Runs the contract classes of the interfaces once, as <see cref="Make{T}(T)"/> does, so the result does not depend on whether a proxy was made.</remarks>
    /// <typeparam name="T">The contract interface.</typeparam>
    /// <returns>The clauses, with the source text they were written with where the compiler captured it.</returns>
    /// <exception cref="ArgumentException"><typeparamref name="T"/> is not an interface.</exception>
    /// <exception cref="InvalidOperationException">A contract class or contract definition of <typeparamref name="T"/> is invalid.</exception>
    public static IReadOnlyList<ContractClauseInfo> Clauses<T>()
        where T : class
    {
        Type interfaceType = typeof(T);
        if (!interfaceType.IsInterface)
        {
            throw new ArgumentException($"Dbc.Clauses needs an interface type, but {TypeNames.Format(interfaceType)} is not an interface.");
        }

        ContractClassLoader.EnsureLoaded(interfaceType);
        IEnumerable<Type> sources = ContractAttributes.InheritanceDisabled(interfaceType)
            ? [interfaceType]
            : InterfaceHierarchy.BaseFirst(interfaceType).Reverse();

        List<ContractClauseInfo> result = [];
        foreach (Type type in sources)
        {
            if (ContractRegistry.Find(type) is not { } contracts)
            {
                continue;
            }

            result.AddRange(contracts.Invariants.Select(clause => ContractClauseInfo.From(type, method: null, clause)));
            foreach (var method in contracts.Members)
            {
                result.AddRange(contracts.ClausesFor(method).Select(clause => ContractClauseInfo.From(type, method, clause)));
            }
        }

        return result;
    }
}
