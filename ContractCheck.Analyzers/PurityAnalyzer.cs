using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace ContractCheck.Analyzers;

/// <summary>
/// Reports contract conditions that call members not known to be pure, or that assign (CCK0010): <c>Dbc.Def</c>/<c>DefSetter</c>
/// clause conditions, <c>Dbc.Loop</c> invariants, variants and exit conditions, and the conditions of the inline
/// <c>Dbc.Requires</c>/<c>Ensures</c>/<c>Ensuring</c>/<c>Assert</c>/<c>Assume</c>/<c>Invariant</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PurityAnalyzer : DiagnosticAnalyzer
{
    private static readonly string[] InlineChecks = ["Requires", "Ensures", "Assert", "Assume", "Invariant"];

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Descriptors.ImpureCondition);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (KnownSymbols.Create(start.Compilation) is not { } symbols)
            {
                return;
            }

            var purity = new PurityRules(start.Compilation.GetTypeByMetadataName("System.Diagnostics.Contracts.PureAttribute"));
            INamedTypeSymbol? loopContract = start.Compilation.GetTypeByMetadataName("ContractCheck.LoopContract");
            INamedTypeSymbol? decidable = start.Compilation.GetTypeByMetadataName("ContractCheck.DecidableContractsAttribute");
            bool assemblyDecidable = decidable is not null && DecidabilityAnalyzer.HasAttribute(start.Compilation.Assembly, decidable);
            start.RegisterSyntaxNodeAction(
                c =>
                {
                    // CCK0009 already reports impure calls and assignments in Def and Loop clauses where [DecidableContracts] applies.
                    bool coveredByDecidability = decidable is not null && (assemblyDecidable || DecidabilityAnalyzer.OptedIn(c.ContainingSymbol, decidable));
                    Analyze(c, symbols, loopContract, purity, coveredByDecidability);
                },
                SyntaxKind.InvocationExpression);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context, KnownSymbols symbols, INamedTypeSymbol? loopContract, PurityRules purity, bool coveredByDecidability)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        string? name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => null,
        };
        if (name is not ("Def" or "DefSetter" or "Requires" or "Ensures" or "Ensuring" or "Assert" or "Assume" or "Invariant" or "Variant" or "Until")
            || context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method)
        {
            return;
        }

        bool onDbc = SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.Dbc);
        if (onDbc && method.Name is "Def" or "DefSetter")
        {
            if (coveredByDecidability)
            {
                return;
            }

            SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
            for (int i = 0; i < arguments.Count; i++)
            {
                if (arguments[i].Expression is LambdaExpressionSyntax { ExpressionBody: { } body }
                    && DecidabilityAnalyzer.Condition(context.SemanticModel, body, symbols, context.CancellationToken) is { } condition
                    && (i > 0 || method.Name == "Def"))
                {
                    Check(context, condition, purity);
                }
            }

            return;
        }

        bool inline = onDbc && (InlineChecks.Contains(method.Name) || method.Name == "Ensuring");
        bool loop = loopContract is not null && SymbolEqualityComparer.Default.Equals(method.ContainingType, loopContract) && method.Name is "Invariant" or "Variant" or "Until";
        if (!(inline || loop)
            || (loop && coveredByDecidability)
            || context.SemanticModel.GetOperation(invocation, context.CancellationToken) is not IInvocationOperation operation)
        {
            return;
        }

        int ordinal = method.Name == "Ensuring" ? 1 : 0;
        if (operation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == ordinal) is { ArgumentKind: ArgumentKind.Explicit } argument)
        {
            Check(context, argument.Value, purity);
        }
    }

    private static void Check(SyntaxNodeAnalysisContext context, IOperation condition, PurityRules purity)
    {
        LocalScope scope = new(condition.Syntax);
        foreach (IOperation operation in condition.DescendantsAndSelf())
        {
            switch (operation)
            {
                case IInvocationOperation invocation when !purity.IsPure(invocation.TargetMethod) && !OnNewObject(invocation.Instance):
                    Report(context, invocation, $"{Name(invocation.TargetMethod)} is not known to be pure; contract conditions must not change state, because checks can be switched off – mark it [Pure] if it has no side effects");
                    break;
                case IAssignmentOperation assignment when !scope.DeclaresTarget(assignment.Target) && !OnNewObject(assignment.Target):
                    Report(context, assignment, "contract conditions must not assign, because checks can be switched off");
                    break;
                case IIncrementOrDecrementOperation step when !scope.DeclaresTarget(step.Target):
                    Report(context, step, "contract conditions must not increment or decrement, because checks can be switched off");
                    break;
                case IEventAssignmentOperation subscription:
                    Report(context, subscription, "contract conditions must not subscribe to or unsubscribe from events");
                    break;
            }
        }
    }

    /// <summary>Calls and assignments on the object being initialised (<c>new List&lt;int&gt; { 1 }</c>) change nothing that already exists.</summary>
    private static bool OnNewObject(IOperation? receiver) =>
        receiver switch
        {
            IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } => true,
            IMemberReferenceOperation member => OnNewObject(member.Instance),
            _ => false,
        };

    private static string Name(IMethodSymbol method)
    {
        method = method.ReducedFrom ?? method;
        string member = method.MethodKind is MethodKind.PropertySet && method.AssociatedSymbol is { } property ? property.Name + " setter" : method.Name;
        return $"{method.ContainingType.Name}.{member}";
    }

    private static void Report(SyntaxNodeAnalysisContext context, IOperation operation, string message) =>
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.ImpureCondition, operation.Syntax.GetLocation(), message));

    /// <summary>Locals and lambda parameters declared inside the condition may be assigned (e.g. in a statement lambda).</summary>
    private sealed class LocalScope(SyntaxNode scope)
    {
        public bool DeclaresTarget(IOperation target) =>
            target switch
            {
                ILocalReferenceOperation local => DeclaredInside(local.Local),
                IParameterReferenceOperation parameter => DeclaredInside(parameter.Parameter),
                _ => false,
            };

        private bool DeclaredInside(ISymbol symbol) =>
            symbol.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == scope.SyntaxTree && scope.Span.Contains(r.Span));
    }
}
