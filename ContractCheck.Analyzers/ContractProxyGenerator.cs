using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ContractCheck.Analyzers;

/// <summary>
/// Emits a proxy class for every contract interface declared in the compilation (<c>[ContractClass]</c>,
/// <c>[ContractClassFor]</c>) and every interface <c>Dbc.Make&lt;T&gt;</c> is used with, and a module initializer that registers
/// them. Interfaces <see cref="ProxyShape"/> can't describe get none, so <c>Dbc.Make</c> falls back to <c>DispatchProxy</c>.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ContractProxyGenerator : IIncrementalGenerator
{
    /// <summary>The MSBuild property that turns the generator off.</summary>
    internal const string SwitchProperty = "build_property.ContractCheckGenerateProxies";

    private const string Support = "global::ContractCheck.CompilerServices.";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<ProxyModel?> declared = context.SyntaxProvider.ForAttributeWithMetadataName(
            "System.Diagnostics.Contracts.ContractClassAttribute",
            static (node, _) => node is InterfaceDeclarationSyntax,
            static (syntax, cancellationToken) => ProxyShape.Describe(syntax.TargetSymbol as INamedTypeSymbol, syntax.SemanticModel.Compilation, cancellationToken));
        IncrementalValuesProvider<ProxyModel?> contractClasses = context.SyntaxProvider.ForAttributeWithMetadataName(
            "System.Diagnostics.Contracts.ContractClassForAttribute",
            static (node, _) => node is ClassDeclarationSyntax,
            static (syntax, cancellationToken) => ProxyShape.Describe(ContractOf(syntax), syntax.SemanticModel.Compilation, cancellationToken));
        IncrementalValuesProvider<ProxyModel?> made = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is SimpleNameSyntax { Identifier.ValueText: "Make" },
            static (syntax, cancellationToken) => ProxyShape.Describe(MadeInterface(syntax, cancellationToken), syntax.SemanticModel.Compilation, cancellationToken));

        IncrementalValueProvider<bool> enabled = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
            !(options.GlobalOptions.TryGetValue(SwitchProperty, out string? value) && string.Equals(value.Trim(), "false", StringComparison.OrdinalIgnoreCase)));

        context.RegisterSourceOutput(
            declared.Collect().Combine(contractClasses.Collect()).Combine(made.Collect()).Combine(enabled),
            static (output, input) =>
            {
                if (input.Right)
                {
                    Emit(output, input.Left.Left.Left.Concat(input.Left.Left.Right).Concat(input.Left.Right));
                }
            });
    }

    /// <summary>The interface of this compilation that a contract class names; contracts of other assemblies' interfaces don't load from here.</summary>
    private static INamedTypeSymbol? ContractOf(GeneratorAttributeSyntaxContext syntax) =>
        syntax.Attributes[0].ConstructorArguments is { Length: 1 } arguments
        && arguments[0].Value is INamedTypeSymbol contract
        && SymbolEqualityComparer.Default.Equals(contract.ContainingAssembly, syntax.SemanticModel.Compilation.Assembly)
            ? contract
            : null;

    /// <summary>The type argument of <c>Dbc.Make&lt;T&gt;</c>, written or inferred, called or used as a method group.</summary>
    private static INamedTypeSymbol? MadeInterface(GeneratorSyntaxContext syntax, CancellationToken cancellationToken) =>
        syntax.SemanticModel.GetSymbolInfo(syntax.Node, cancellationToken).Symbol is IMethodSymbol { TypeArguments.Length: 1 } method
        && SymbolEqualityComparer.Default.Equals(method.ContainingType, syntax.SemanticModel.Compilation.GetTypeByMetadataName("ContractCheck.Dbc"))
            ? method.TypeArguments[0] as INamedTypeSymbol
            : null;

    private static void Emit(SourceProductionContext output, IEnumerable<ProxyModel?> all)
    {
        List<ProxyModel> proxies = all.OfType<ProxyModel>().Distinct().OrderBy(static p => p.Interface, StringComparer.Ordinal).ToList();
        if (proxies.Count == 0)
        {
            return;
        }

        // Case-insensitive, because the names are also file names (EmitCompilerGeneratedFiles).
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var registrations = new StringBuilder();
        foreach (ProxyModel proxy in proxies)
        {
            string name = proxy.Name + "ContractProxy";
            for (int n = 2; !names.Add(name); n++)
            {
                name = $"{proxy.Name}ContractProxy{n}";
            }

            output.AddSource(name + ".g.cs", ProxySource(proxy, name));
            registrations.Append("            ").Append(Support).Append("GeneratedProxies.Register<").Append(proxy.Interface).Append(">(static target => new ").Append(name).Append("(target));\n");
        }

        output.AddSource("ContractProxies.g.cs", Header() + $$"""
            namespace ContractCheck.Generated
            {
                /// <summary>Registers the generated proxies of this assembly with ContractCheck.</summary>
                {{GeneratedCode}}
                internal static class ContractProxies
                {
                    [global::System.Runtime.CompilerServices.ModuleInitializer]
                    internal static void Register()
                    {
            {{registrations.ToString().TrimEnd('\n')}}
                    }
                }
            }

            """.Replace("\r\n", "\n"));
    }

    private static string GeneratedCode { get; } =
        $"[global::System.CodeDom.Compiler.GeneratedCode(\"ContractCheck\", \"{typeof(ContractProxyGenerator).Assembly.GetName().Version}\")]";

    // Every warning is off: signatures repeat the interface's, whose obsolete members or nullability attributes would be reported again here.
    private static string Header() => "// <auto-generated/>\n#nullable enable\n#pragma warning disable\n\n";

    private static string ProxySource(ProxyModel proxy, string name) => Header() + $$"""
        namespace ContractCheck.Generated
        {
            /// <summary>Checks the contracts of <see cref="{{proxy.Interface}}"/> on every call.</summary>
            {{GeneratedCode}}
            internal sealed class {{name}} : {{Support}}GeneratedProxy<{{proxy.Interface}}>, {{proxy.Interface}}
            {
                internal {{name}}({{proxy.Interface}} target)
                    : base(target)
                {
                }
        {{proxy.Members}}    }
        }

        """.Replace("\r\n", "\n");
}
