using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace ContractCheck.Analyzers;

/// <summary>A clause as it applies to the verified class: with the type arguments the class implements the interface with.</summary>
internal sealed class AppliedClause(ContractClause clause, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol> types)
{
    public ContractClause Clause { get; } = clause;

    public IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol> Types { get; } = types;
}

/// <summary>A method or accessor of the class that implements contract interface members, with the clauses it must meet.</summary>
internal sealed class VerifiedMember(IMethodSymbol implementation)
{
    public IMethodSymbol Implementation { get; } = implementation;

    /// <summary>The interface members it implements.</summary>
    public List<IMethodSymbol> Implements { get; } = new();

    public List<AppliedClause> Clauses { get; } = new();

    public IEnumerable<AppliedClause> Of(ClauseRole role) => Clauses.Where(c => c.Clause.Role == role);
}

/// <summary>A variable of the object's state: an instance field, an auto-property or a captured primary constructor parameter.</summary>
internal sealed class StateVariable(ISymbol symbol, ITypeSymbol type, string name, bool readOnly)
{
    public ISymbol Symbol { get; } = symbol;

    public ITypeSymbol Type { get; } = type;

    public string Name { get; } = name;

    /// <summary>Whether only constructors can assign it, so that calls leave it unchanged.</summary>
    public bool ReadOnly { get; } = readOnly;
}

/// <summary>The code isn't valid C# yet: no script is generated for the class.</summary>
internal sealed class IncompleteCodeException : Exception;

/// <summary>What the symbolic executor knows about a class: its state, its contract members and its invariants.</summary>
internal sealed class VerifiedClass
{
    private readonly Dictionary<ISymbol, VerifiedMember> members = new(SymbolEqualityComparer.Default);
    private readonly PurityRules purity;

    private VerifiedClass(INamedTypeSymbol type, ContractIndex index, INamedTypeSymbol? pure, INamedTypeSymbol? enumerable, CancellationToken cancellationToken)
    {
        Type = type;
        Index = index;
        Pure = pure;
        Enumerable = enumerable;
        CancellationToken = cancellationToken;
        purity = new PurityRules(pure);
        Variables = State(type, cancellationToken).ToList();
    }

    public INamedTypeSymbol Type { get; }

    public ContractIndex Index { get; }

    public INamedTypeSymbol? Pure { get; }

    public INamedTypeSymbol? Enumerable { get; }

    public CancellationToken CancellationToken { get; }

    public IReadOnlyList<StateVariable> Variables { get; }

    /// <summary>The interface invariants, then the class's <c>[ContractInvariantMethod]</c> conditions.</summary>
    public List<AppliedClause> Invariants { get; } = new();

    public List<VerifiedMember> Members { get; } = new();

    /// <summary>Every implementation of a contract interface member, including the ones in base classes.</summary>
    public IEnumerable<IMethodSymbol> Contracted => members.Values.Select(static m => m.Implementation).OrderBy(static m => m.ToDisplayString(), StringComparer.Ordinal);

    /// <summary>Members and definitions that can't be verified whatever the bodies do: name, reason and place.</summary>
    public List<(string Member, string Reason, SyntaxNode? Site)> Excluded { get; } = new();

    /// <summary>The class with the opted-in contracts of its interfaces, or null when it has none.</summary>
    public static VerifiedClass? Create(INamedTypeSymbol type, ContractIndex index, CancellationToken cancellationToken)
    {
        var verified = new VerifiedClass(
            type,
            index,
            index.Compilation.GetTypeByMetadataName("System.Diagnostics.Contracts.PureAttribute"),
            index.Compilation.GetTypeByMetadataName("System.Linq.Enumerable"),
            cancellationToken);
        return verified.Load() ? verified : null;
    }

    public VerifiedMember? Find(IMethodSymbol implementation) => members.TryGetValue(implementation, out VerifiedMember? member) ? member : null;

    public bool IsPure(IMethodSymbol method) =>
        purity.IsPure(method) || (Find(method) is { } member && member.Implements.Any(purity.IsPure));

    /// <summary>The class's member behind an interface member, or null if the interface implements it itself.</summary>
    public ISymbol? Implementation(ISymbol member, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol> types)
    {
        if (member.ContainingType.TypeKind != TypeKind.Interface)
        {
            return MostDerived(member);
        }

        ITypeSymbol contract = Map(member.ContainingType, types);
        INamedTypeSymbol? implemented = Type.AllInterfaces.FirstOrDefault(i => SymbolEqualityComparer.Default.Equals(i, contract));
        ISymbol? declared = implemented?.GetMembers(member.Name).FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, member.OriginalDefinition));
        return declared is null ? null : Type.FindImplementationForInterfaceMember(declared) is { ContainingType.TypeKind: not TypeKind.Interface } found ? found : null;
    }

    /// <summary>The override of a virtual member that runs for an object of exactly this class.</summary>
    private ISymbol MostDerived(ISymbol member)
    {
        for (INamedTypeSymbol? type = member.IsVirtual || member.IsAbstract || member.IsOverride ? Type : null; type is not null; type = type.BaseType)
        {
            foreach (ISymbol candidate in type.GetMembers(member.Name))
            {
                for (ISymbol? current = candidate; current is not null; current = Overridden(current))
                {
                    if (SymbolEqualityComparer.Default.Equals(current, member))
                    {
                        return candidate;
                    }
                }
            }
        }

        return member;
    }

    private static ISymbol? Overridden(ISymbol member) => member switch
    {
        IMethodSymbol method => method.OverriddenMethod,
        IPropertySymbol property => property.OverriddenProperty,
        _ => null,
    };

    public ITypeSymbol Map(ITypeSymbol type, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol> types)
    {
        if (types.Count == 0)
        {
            return type;
        }

        switch (type)
        {
            case ITypeParameterSymbol parameter:
                return types.TryGetValue(parameter, out ITypeSymbol? argument) ? argument : type;
            case IArrayTypeSymbol array:
                return Index.Compilation.CreateArrayTypeSymbol(Map(array.ElementType, types), array.Rank);
            case INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } named when named.TypeArguments.Length == named.OriginalDefinition.TypeParameters.Length:
                return named.OriginalDefinition.Construct(named.TypeArguments.Select(a => Map(a, types)).ToArray());
            default:
                return type;
        }
    }

    public static string Display(ISymbol symbol) => symbol.ToDisplayString(SmtLibGenerator.MemberFormat);

    /// <summary><c>Wallet.Balance.get</c> for accessors, so that the two of one property differ.</summary>
    public static string Name(IMethodSymbol method) => method.AssociatedSymbol is { } property
        ? $"{Display(property)}.{(method.MethodKind == MethodKind.PropertyGet ? "get" : "set")}"
        : Display(method);

    private bool Load()
    {
        var contracts = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var definitions = new List<(ContractDefinition Definition, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol> Types)>();
        foreach (ContractDefinition definition in Index.Definitions)
        {
            foreach (INamedTypeSymbol implemented in Type.AllInterfaces)
            {
                if (Unify(definition.Contract, implemented) is { } types)
                {
                    contracts.Add(implemented);
                    definitions.Add((definition, types));
                }
            }
        }

        if (contracts.Count == 0)
        {
            return false;
        }

        foreach (INamedTypeSymbol contract in Type.AllInterfaces.Where(i => contracts.Any(c => SymbolEqualityComparer.Default.Equals(c, i) || c.AllInterfaces.Contains(i, SymbolEqualityComparer.Default))))
        {
            foreach (ISymbol member in contract.GetMembers())
            {
                AddMember(member);
            }
        }

        foreach ((ContractDefinition definition, IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol> types) in definitions)
        {
            IEnumerable<AppliedClause> clauses = definition.Clauses.Select(c => new AppliedClause(c, types));
            if (!definition.Understood)
            {
                // Which member it constrains is unknown, so it could be any: as an unprovable invariant it blocks every change.
                Invariants.AddRange(clauses.Take(1).Select(static c => new AppliedClause(new ContractClause(ClauseRole.Unknown, null, c.Clause.Site, c.Clause.Contract, c.Clause.Parameters, null), c.Types)));
            }
            else if (definition.Member is null)
            {
                Invariants.AddRange(clauses);
            }
            else if (Accessor(definition.Member, definition.Setter) is { } selected
                && Implementation(selected.AssociatedSymbol ?? selected, types) is { } implementation
                && Accessor(implementation, definition.Setter) is { } method
                && Find(method) is { } member)
            {
                member.Clauses.AddRange(clauses);
            }
        }

        AddInvariantMethods();
        return true;
    }

    private void AddMember(ISymbol member)
    {
        switch (member)
        {
            case IMethodSymbol { IsStatic: false, MethodKind: MethodKind.Ordinary or MethodKind.PropertyGet or MethodKind.PropertySet } method:
                ISymbol? found = Type.FindImplementationForInterfaceMember(method);
                if (found is null)
                {
                    throw new IncompleteCodeException();
                }

                if (found is not IMethodSymbol implementation || implementation.ContainingType.TypeKind == TypeKind.Interface)
                {
                    Excluded.Add((Name(method), "it is implemented in the interface", null));
                }
                else if (!SymbolEqualityComparer.Default.Equals(implementation.ContainingType, Type))
                {
                    Excluded.Add((Name(implementation), $"it is implemented in the base class {implementation.ContainingType.Name}; mark that class [DecidableContracts] to verify it there", null));
                    Register(implementation, method, listed: false);
                }
                else
                {
                    Register(implementation, method, listed: true);
                }

                break;
            case IEventSymbol:
                Excluded.Add((Display(member), "events aren't modelled", null));
                break;
        }
    }

    private void Register(IMethodSymbol implementation, IMethodSymbol method, bool listed)
    {
        if (!members.TryGetValue(implementation, out VerifiedMember? verified))
        {
            verified = new VerifiedMember(implementation);
            members.Add(implementation, verified);
            if (listed)
            {
                Members.Add(verified);
            }
        }

        verified.Implements.Add(method);
    }

    /// <summary>The conditions of the <c>[ContractInvariantMethod]</c>s of the class and its base classes in this compilation.</summary>
    private void AddInvariantMethods()
    {
        INamedTypeSymbol? attribute = Index.Compilation.GetTypeByMetadataName("System.Diagnostics.Contracts.ContractInvariantMethodAttribute");
        var none = new Dictionary<(SyntaxTree, int), int>();
        for (INamedTypeSymbol? type = Type; attribute is not null && type is not null; type = type.BaseType)
        {
            foreach (IMethodSymbol method in type.GetMembers().OfType<IMethodSymbol>().Where(m => DecidabilityAnalyzer.HasAttribute(m, attribute)))
            {
                if (Index.Body(method, CancellationToken) is not { } body)
                {
                    continue;
                }

                foreach (IOperation statement in body.Operations.Where(static o => o is not IReturnOperation { IsImplicit: true }))
                {
                    IInvocationOperation? call = (statement as IExpressionStatementOperation)?.Operation as IInvocationOperation;
                    bool invariant = call is { TargetMethod.Name: "Invariant" } && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, Index.Symbols.Dbc);
                    Invariants.Add(new AppliedClause(
                        new ContractClause(invariant ? ClauseRole.Invariant : ClauseRole.Unknown, invariant ? FragmentWalker.Argument(call!, 0) : null, statement.Syntax, null, none, null),
                        new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default)));
                }
            }
        }
    }

    private static IMethodSymbol? Accessor(ISymbol member, bool setter) => member switch
    {
        IMethodSymbol method => method,
        IPropertySymbol property => setter ? property.SetMethod : property.GetMethod,
        _ => null,
    };

    /// <summary>The type arguments that make <paramref name="contract"/> (the T of <c>Dbc.Def</c>) the implemented interface.</summary>
    private static IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? Unify(INamedTypeSymbol contract, INamedTypeSymbol implemented)
    {
        if (!SymbolEqualityComparer.Default.Equals(contract.OriginalDefinition, implemented.OriginalDefinition))
        {
            return null;
        }

        var types = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        for (int i = 0; i < contract.TypeArguments.Length; i++)
        {
            ITypeSymbol argument = implemented.TypeArguments[i];
            if (contract.TypeArguments[i] is ITypeParameterSymbol parameter)
            {
                if (types.TryGetValue(parameter, out ITypeSymbol? known) && !SymbolEqualityComparer.Default.Equals(known, argument))
                {
                    return null;
                }

                types[parameter] = argument;
            }
            else if (!SymbolEqualityComparer.Default.Equals(contract.TypeArguments[i], argument))
            {
                return null;
            }
        }

        return types;
    }

    private static IEnumerable<StateVariable> State(INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        for (INamedTypeSymbol? current = type; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
        {
            string owner = current.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            foreach (IFieldSymbol field in current.GetMembers().OfType<IFieldSymbol>().Where(static f => f is { IsStatic: false, IsConst: false }))
            {
                if (field.AssociatedSymbol is IPropertySymbol property)
                {
                    if (IsAuto(property, cancellationToken))
                    {
                        yield return new StateVariable(property, property.Type, $"{owner}.{property.Name}", property.SetMethod is null or { IsInitOnly: true });
                    }
                    else
                    {
                        yield return new StateVariable(field, field.Type, $"{owner}.{property.Name}.field", readOnly: false);
                    }
                }
                else if (field.AssociatedSymbol is null && !field.IsImplicitlyDeclared)
                {
                    yield return new StateVariable(field, field.Type, $"{owner}.{field.Name}", field.IsReadOnly);
                }
            }

            foreach (IMethodSymbol constructor in current.InstanceConstructors)
            {
                if (constructor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) is TypeDeclarationSyntax)
                {
                    foreach (IParameterSymbol parameter in constructor.Parameters)
                    {
                        yield return new StateVariable(parameter, parameter.Type, $"{owner}.{parameter.Name}.parameter", readOnly: false);
                    }
                }
            }
        }
    }

    /// <summary>Whether no accessor of a property with a backing field has a body.</summary>
    private static bool IsAuto(IPropertySymbol property, CancellationToken cancellationToken) =>
        property.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken)).All(static s =>
            s is ParameterSyntax // the property of a positional record
            || s is PropertyDeclarationSyntax { ExpressionBody: null, AccessorList: { } accessors } && accessors.Accessors.All(static a => a.Body is null && a.ExpressionBody is null));
}
