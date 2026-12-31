using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace ContractCheck.Analyzers;

/// <summary>What a contract clause demands, or <see cref="Unknown"/> for an argument of <c>Dbc.Def</c> that isn't one contract call.</summary>
internal enum ClauseRole
{
    Requires,
    Ensures,
    EnsuresOnThrow,
    Invariant,
    Unknown,
}

/// <summary>A clause of an opted-in contract class (or a <c>Dbc.Invariant</c> of the verified class) before translation.</summary>
internal sealed class ContractClause(ClauseRole role, IOperation? condition, SyntaxNode site, INamedTypeSymbol? contract, IReadOnlyDictionary<(SyntaxTree, int), int> parameters, ITypeSymbol? exception)
{
    public ClauseRole Role { get; } = role;

    public IOperation? Condition { get; } = condition;

    /// <summary>The contract call, for source lines.</summary>
    public SyntaxNode Site { get; } = site;

    /// <summary>The interface the clause was defined for, or null for an invariant of the class itself.</summary>
    public INamedTypeSymbol? Contract { get; } = contract;

    /// <summary>The clause lambda's parameters by declaration: 0 is the receiver, n the member's n-th parameter.</summary>
    public IReadOnlyDictionary<(SyntaxTree, int), int> Parameters { get; } = parameters;

    public ITypeSymbol? Exception { get; } = exception;

    public string Text => SmtLibGenerator.OneLine((Condition?.Syntax ?? Site).ToString());
}

/// <summary>One <c>Dbc.Def</c> or <c>Dbc.DefSetter</c> call: a member with its clauses, or invariants when <see cref="Member"/> is null.</summary>
internal sealed class ContractDefinition(INamedTypeSymbol contract, ISymbol? member, bool setter, bool understood, IReadOnlyList<ContractClause> clauses)
{
    public INamedTypeSymbol Contract { get; } = contract;

    public ISymbol? Member { get; } = member;

    public bool Setter { get; } = setter;

    /// <summary>Whether the selector names a member (or the definition holds invariants).</summary>
    public bool Understood { get; } = understood;

    public IReadOnlyList<ContractClause> Clauses { get; } = clauses;
}

/// <summary>Every opted-in <c>Dbc.Def</c> of a compilation, collected once per compilation.</summary>
internal sealed class ContractIndex
{
    private static readonly ConditionalWeakTable<Compilation, ContractIndex> Cache = new();

    private readonly Dictionary<SyntaxTree, SemanticModel> models = new();

    private ContractIndex(Compilation compilation, KnownSymbols symbols, INamedTypeSymbol optIn, CancellationToken cancellationToken)
    {
        Compilation = compilation;
        Symbols = symbols;
        bool assemblyOptedIn = DecidabilityAnalyzer.HasAttribute(compilation.Assembly, optIn);
        var definitions = new List<ContractDefinition>();
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            foreach (InvocationExpressionSyntax invocation in tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (SmtLibGenerator.Name(invocation) is "Def" or "DefSetter")
                {
                    SemanticModel model = Model(tree);
                    if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method
                        && SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.Dbc)
                        && (assemblyOptedIn || DecidabilityAnalyzer.OptedIn(model.GetEnclosingSymbol(invocation.SpanStart, cancellationToken), optIn))
                        && Definition(model, invocation, method, cancellationToken) is { } definition)
                    {
                        definitions.Add(definition);
                    }
                }
            }
        }

        Definitions = definitions;
    }

    public Compilation Compilation { get; }

    public KnownSymbols Symbols { get; }

    public IReadOnlyList<ContractDefinition> Definitions { get; }

    public static ContractIndex Get(Compilation compilation, KnownSymbols symbols, INamedTypeSymbol optIn, CancellationToken cancellationToken)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(compilation, out ContractIndex? index))
            {
                index = new ContractIndex(compilation, symbols, optIn, cancellationToken);
                Cache.Add(compilation, index);
            }

            return index;
        }
    }

    public SemanticModel Model(SyntaxTree tree)
    {
        lock (models)
        {
            if (!models.TryGetValue(tree, out SemanticModel? model))
            {
                model = Compilation.GetSemanticModel(tree);
                models.Add(tree, model);
            }

            return model;
        }
    }

    /// <summary>The operation tree of a method or accessor: its block or expression body, or null (abstract, extern, auto-implemented).</summary>
    public IBlockOperation? Body(IMethodSymbol method, CancellationToken cancellationToken)
    {
        SyntaxNode? syntax = method.DeclaringSyntaxReferences
            .Concat(method.PartialImplementationPart?.DeclaringSyntaxReferences ?? Enumerable.Empty<SyntaxReference>())
            .Select(r => r.GetSyntax(cancellationToken))
            .LastOrDefault(static s => s is ArrowExpressionClauseSyntax or BaseMethodDeclarationSyntax { Body: not null } or BaseMethodDeclarationSyntax { ExpressionBody: not null }
                or AccessorDeclarationSyntax { Body: not null } or AccessorDeclarationSyntax { ExpressionBody: not null });
        return syntax is null
            ? null
            : Model(syntax.SyntaxTree).GetOperation(syntax, cancellationToken) switch
            {
                IMethodBodyOperation body => body.BlockBody ?? body.ExpressionBody,
                IBlockOperation block => block,
                _ => null,
            };
    }

    private ContractDefinition? Definition(SemanticModel model, InvocationExpressionSyntax invocation, IMethodSymbol method, CancellationToken cancellationToken)
    {
        SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
        if (method.TypeArguments.Length == 0 || method.TypeArguments[0] is not INamedTypeSymbol { TypeKind: TypeKind.Interface } contract || arguments.Count == 0)
        {
            return null;
        }

        ExpressionSyntax? selectorBody = (arguments[0].Expression as LambdaExpressionSyntax)?.ExpressionBody;
        bool invariants = method.Name == "Def"
            && selectorBody is not null
            && DecidabilityAnalyzer.ConditionCall(model, selectorBody, Symbols, cancellationToken) is { } call
            && model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol { Name: "Invariant" };
        ISymbol? member = invariants || selectorBody is null ? null : SmtLibGenerator.Selected(model, selectorBody, cancellationToken);
        var clauses = new List<ContractClause>();
        foreach (ArgumentSyntax argument in arguments.Skip(invariants ? 0 : 1))
        {
            if (model.GetTypeInfo(argument.Expression, cancellationToken).Type?.SpecialType != SpecialType.System_String)
            {
                clauses.Add(Clause(model, argument.Expression, contract, cancellationToken));
            }
        }

        return new ContractDefinition(contract, member, method.Name == "DefSetter", invariants || member is not null, clauses);
    }

    private ContractClause Clause(SemanticModel model, ExpressionSyntax argument, INamedTypeSymbol contract, CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<(SyntaxTree, int), int>();
        if (argument is not LambdaExpressionSyntax { ExpressionBody: { } body } lambda
            || DecidabilityAnalyzer.ConditionCall(model, body, Symbols, cancellationToken) is not { } call
            || model.GetSymbolInfo(call, cancellationToken).Symbol is not IMethodSymbol clause
            || model.GetOperation(call.ArgumentList.Arguments[0].Expression, cancellationToken) is not { } condition)
        {
            return new ContractClause(ClauseRole.Unknown, null, argument, contract, parameters, null);
        }

        int ordinal = 0;
        foreach (ParameterSyntax parameter in lambda is ParenthesizedLambdaExpressionSyntax parenthesized
                     ? parenthesized.ParameterList.Parameters
                     : Enumerable.Repeat(((SimpleLambdaExpressionSyntax)lambda).Parameter, 1))
        {
            parameters.Add((parameter.SyntaxTree, parameter.SpanStart), ordinal++);
        }

        ClauseRole role = clause.Name switch
        {
            "Ensures" => ClauseRole.Ensures,
            "EnsuresOnThrow" => ClauseRole.EnsuresOnThrow,
            "Invariant" => ClauseRole.Invariant,
            _ => ClauseRole.Requires,
        };
        return new ContractClause(role, condition, call, contract, parameters, clause.TypeArguments.FirstOrDefault());
    }
}
