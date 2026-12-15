using System.Diagnostics.Contracts;
using System.Linq.Expressions;

namespace ContractCheck;

/// <summary>Implements <c>Dbc.Def</c> and <c>Dbc.DefSetter</c>: compiles all clauses of one call, then registers them together.</summary>
internal static class ContractDefinitions
{
    /// <summary>
    /// Defines <paramref name="clauses"/> for the member <paramref name="member"/> selects. <paramref name="memberText"/> and
    /// <paramref name="clauseTexts"/> are the arguments' source texts the compiler captured with <c>[CallerArgumentExpression]</c>
    /// (<see langword="null"/> where it captured none); messages quote them, falling back to <see cref="ExpressionPrinter"/>.
    /// </summary>
    public static void Define(LambdaExpression member, LambdaExpression[] clauses, bool setter, string? memberText = null, string?[]? clauseTexts = null)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(clauses);
        for (int i = 0; i < clauses.Length; i++)
        {
            if (clauses[i] is null)
            {
                throw new ArgumentNullException(nameof(clauses), $"Contract clause {i} is null.");
            }
        }

        string? memberSource = SourceText.Normalize(memberText);
        string?[] clauseSources = [.. clauses.Select((_, i) => SourceText.Normalize(clauseTexts is not null && i < clauseTexts.Length ? clauseTexts[i] : null))];
        var errorTexts = new Dictionary<LambdaExpression, string>(ReferenceEqualityComparer.Instance);
        if (memberSource is not null)
        {
            errorTexts[member] = memberSource;
        }

        for (int i = 0; i < clauses.Length; i++)
        {
            if (clauseSources[i] is { } text)
            {
                errorTexts.TryAdd(clauses[i], text);
            }
        }

        using (DefinitionErrors.WithSourceTexts(errorTexts))
        {
            DefineCore(member, clauses, setter, memberSource, clauseSources);
        }
    }

    private static void DefineCore(LambdaExpression member, LambdaExpression[] clauses, bool setter, string? memberSource, string?[] clauseSources)
    {

        Type interfaceType = member.Parameters[0].Type;
        if (!interfaceType.IsInterface)
        {
            throw DefinitionErrors.Create(interfaceType, "contracts can only be defined for interfaces, because Dbc.Make proxies interfaces");
        }

        if (!setter && ClauseCompiler.AsContractCall(member.Body) is { } call)
        {
            if (call.Method.Name != nameof(Contract.Invariant))
            {
                throw DefinitionErrors.Create(
                    interfaceType,
                    member,
                    $"a Dbc.Def without a member selector can only define invariants; attach Contract.{call.Method.Name} to a member, e.g. Dbc.Def((IFoo x, int a) => x.M(a), (IFoo x, int a) => Contract.{call.Method.Name}(...))");
            }

            List<CompiledClause> invariants =
                [.. clauses.Prepend(member).Zip(clauseSources.Prepend(memberSource), (clause, text) => ClauseCompiler.Compile(clause, interfaceType, member: null, text))];
            ContractRegistry.For(interfaceType).AddInvariants(invariants);
            return;
        }

        MemberSignature signature = MemberSelector.Select(member, setter);
        List<CompiledClause> compiled = [.. clauses.Zip(clauseSources, (clause, text) => ClauseCompiler.Compile(clause, interfaceType, signature, text))];
        if (compiled.Count > 0)
        {
            ContractRegistry.For(interfaceType).AddMemberClauses(signature.Method, compiled);
        }
    }
}
