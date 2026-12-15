using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace ContractCheck.Analyzers;

/// <summary>
/// Reports <c>[ContractInvariantMethod]</c> methods that <c>Dbc.Make</c> would reject (CCK0011), with the run-time reasons:
/// invariant methods are parameterless, non-generic instance methods returning <c>void</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InvariantMethodAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Descriptors.InvalidInvariantMethod);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (start.Compilation.GetTypeByMetadataName("System.Diagnostics.Contracts.ContractInvariantMethodAttribute") is not { } attribute)
            {
                return;
            }

            start.RegisterSymbolAction(c => Analyze(c, attribute), SymbolKind.Method);
        });
    }

    private static void Analyze(SymbolAnalysisContext context, INamedTypeSymbol attribute)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (!method.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute)) || WhyInvalid(method) is not { } reason)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Descriptors.InvalidInvariantMethod, method.Locations.FirstOrDefault(), method.ContainingType.Name, method.Name, reason));
    }

    /// <summary>The same reasons, in the same order, as <c>ImplementationInvariants.WhyInvalid</c> at run time.</summary>
    private static string? WhyInvalid(IMethodSymbol method) =>
        method.IsStatic ? "an invariant method must be an instance method"
        : !method.ReturnsVoid ? "an invariant method must return void"
        : method.Parameters.Length > 0 ? "an invariant method must not have parameters"
        : method.IsGenericMethod ? "an invariant method must not be generic"
        : null;
}
