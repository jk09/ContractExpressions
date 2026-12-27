using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace ContractCheck.Analyzers;

/// <summary>One proxy to emit, as text, so the incremental pipeline can compare it.</summary>
/// <param name="Interface">The fully qualified interface.</param>
/// <param name="Name">An identifier made from the interface's name.</param>
/// <param name="Members">The source of the proxy's members.</param>
internal sealed record ProxyModel(string Interface, string Name, string Members);

/// <summary>
/// Decides whether the generator can emit a proxy for an interface and writes its members. Supported: accessible non-generic
/// interfaces whose members, inherited ones included, are non-generic methods with by-value parameters and results, and
/// properties. An interface with anything else gets no proxy at all, so one proxy never mixes both mechanisms.
/// </summary>
internal sealed class ProxyShape
{
    private static readonly SymbolDisplayFormat TypeOf = SymbolDisplayFormat.FullyQualifiedFormat;

    private static readonly SymbolDisplayFormat Annotated =
        TypeOf.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private readonly Compilation compilation;
    private readonly StringBuilder source = new();
    private int members;

    private ProxyShape(Compilation compilation) => this.compilation = compilation;

    /// <summary>The proxy of <paramref name="contract"/>, or <see langword="null"/> when <c>Dbc.Make</c> must use <c>DispatchProxy</c>.</summary>
    public static ProxyModel? Describe(INamedTypeSymbol? contract, Compilation compilation, CancellationToken cancellationToken)
    {
        // Static lambdas and module initializers are C# 9; the support type is missing with an older ContractCheck.
        if (contract is not { TypeKind: TypeKind.Interface }
            || compilation is not CSharpCompilation { LanguageVersion: >= LanguageVersion.CSharp9 }
            || compilation.GetTypeByMetadataName("ContractCheck.CompilerServices.GeneratedProxies") is not { } support
            || compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.ModuleInitializerAttribute") is null)
        {
            return null;
        }

        var shape = new ProxyShape(compilation);
        for (INamedTypeSymbol? type = contract; type is not null; type = type.ContainingType)
        {
            if (type.IsGenericType)
            {
                return null;
            }
        }

        if (!shape.Usable(support) || !shape.Usable(contract))
        {
            return null;
        }

        var bases = new HashSet<string>(StringComparer.Ordinal);
        foreach (INamedTypeSymbol declaring in contract.AllInterfaces.Insert(0, contract))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!bases.Add(declaring.ToDisplayString(TypeOf)) || !shape.Usable(declaring) || !shape.TryAddMembers(declaring))
            {
                return null;
            }
        }

        string name = contract.ToDisplayString(TypeOf).Replace("global::", string.Empty).Replace("@", string.Empty).Replace('.', '_');
        return new ProxyModel(contract.ToDisplayString(TypeOf), name, shape.source.ToString());
    }

    private bool TryAddMembers(INamedTypeSymbol declaring)
    {
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (ISymbol member in declaring.GetMembers())
        {
            if (member is INamedTypeSymbol or IFieldSymbol || member is { IsStatic: true, IsAbstract: false, IsVirtual: false })
            {
                continue;
            }

            // Private, sealed and re-implementing members aren't dispatched through the interface like the others.
            if (member.IsStatic || !(member.IsAbstract || member.IsVirtual) || member.DeclaredAccessibility != Accessibility.Public || member.HasUnsupportedMetadata || Restricted(member))
            {
                return false;
            }

            switch (member)
            {
                case IMethodSymbol { MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet }:
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Ordinary } method when Supported(method) && signatures.Add(Signature(method)):
                    AddMethod(declaring, method);
                    break;
                case IPropertySymbol property when Supported(property):
                    AddProperty(declaring, property);
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    private bool Supported(IMethodSymbol method) =>
        !method.IsGenericMethod
        && !method.IsVararg
        && method.RefKind == RefKind.None
        && method.ReturnTypeCustomModifiers.IsEmpty
        && (method.ReturnsVoid || Usable(method.ReturnType))
        && method.Parameters.All(p => p.RefKind == RefKind.None && p.CustomModifiers.IsEmpty && Usable(p.Type));

    private bool Supported(IPropertySymbol property) =>
        property.Parameters.IsEmpty
        && property.RefKind == RefKind.None
        && property.TypeCustomModifiers.IsEmpty
        && Usable(property.Type)
        && Supported(property.GetMethod, property)
        && Supported(property.SetMethod, property);

    private static bool Supported(IMethodSymbol? accessor, IPropertySymbol property) =>
        accessor is null
        || (accessor is { IsInitOnly: false, DeclaredAccessibility: Accessibility.Public }
            && accessor.IsAbstract == property.IsAbstract
            && !Restricted(accessor));

    /// <summary>Whether generated code can name <paramref name="type"/> and pass its values as <see cref="object"/>.</summary>
    private bool Usable(ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                return Usable(array.ElementType);
            case INamedTypeSymbol { TypeKind: not TypeKind.Error, IsFileLocal: false, IsRefLikeType: false } named:
                return named.SpecialType != SpecialType.System_Void
                    && compilation.IsSymbolAccessibleWithin(named, compilation.Assembly)
                    && Nameable(named)
                    && Containing(named).All(t => !Restricted(t) && t.TypeArguments.All(Usable));
            default:
                // Pointers, function pointers, ref structs, type parameters, dynamic (its typeof doesn't compile).
                return false;
        }
    }

    /// <summary>Whether <c>global::Name</c> means this type: no extern alias, and no second reference declaring the same name.</summary>
    private bool Nameable(INamedTypeSymbol type)
    {
        INamedTypeSymbol outermost = Containing(type).Last().OriginalDefinition;
        if (compilation.GetMetadataReference(outermost.ContainingAssembly) is { Properties.Aliases: { IsEmpty: false } aliases } && !aliases.Contains("global"))
        {
            return false;
        }

        string name = outermost.ContainingNamespace is { IsGlobalNamespace: false } space
            ? space.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat.WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.None)) + "." + outermost.MetadataName
            : outermost.MetadataName;
        return SymbolEqualityComparer.Default.Equals(compilation.GetTypeByMetadataName(name), outermost);
    }

    private static IEnumerable<INamedTypeSymbol> Containing(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            yield return current;
        }
    }

    /// <summary>Using the symbol is a compiler error that generated code can't suppress: <c>[Obsolete(…, error: true)]</c> or <c>[Experimental]</c>.</summary>
    private static bool Restricted(ISymbol symbol) => symbol.GetAttributes().Any(static attribute =>
        attribute.AttributeClass?.ToDisplayString() switch
        {
            "System.ObsoleteAttribute" => attribute.ConstructorArguments is { Length: 2 } arguments && arguments[1].Value is true,
            "System.Diagnostics.CodeAnalysis.ExperimentalAttribute" => true,
            _ => false,
        });

    private static string Signature(IMethodSymbol method) =>
        method.Name + "(" + string.Join(",", method.Parameters.Select(static p => p.Type.ToDisplayString(TypeOf))) + ")";

    private void AddMethod(INamedTypeSymbol declaring, IMethodSymbol method)
    {
        string type = declaring.ToDisplayString(TypeOf);
        string name = Escape(method.Name);
        string field = $"Member{members++}";

        // Parameters keep their names unless one hides the field.
        bool rename = method.Parameters.Any(static p => p.Name.Length == 0 || p.Name.StartsWith("Member", StringComparison.Ordinal));
        string[] names = method.Parameters.Select((p, i) => rename ? $"p{i}" : Escape(p.Name)).ToArray();
        string parameters = string.Join(", ", method.Parameters.Select((p, i) => $"{p.Type.ToDisplayString(Annotated)} {names[i]}"));
        string call = $"(({type})target).{name}({string.Join(", ", method.Parameters.Select(static (p, i) => Argument(p.Type, i)))})";
        AddField(field, type, method.Name, method.Parameters.Select(static p => p.Type), call, method.ReturnsVoid);

        string invoke = Invoke(field, names);
        string result = method.ReturnsVoid ? "void" : method.ReturnType.ToDisplayString(Annotated);
        string body = method.ReturnsVoid ? invoke : $"({result}){invoke}!";
        source.Append($"\n        {result} {type}.{name}({parameters}) =>\n            {body};\n");
    }

    private void AddProperty(INamedTypeSymbol declaring, IPropertySymbol property)
    {
        string type = declaring.ToDisplayString(TypeOf);
        string name = Escape(property.Name);
        string result = property.Type.ToDisplayString(Annotated);
        var accessors = new StringBuilder();
        if (property.GetMethod is { } getter)
        {
            string field = $"Member{members++}";
            AddField(field, type, getter.MetadataName, Array.Empty<ITypeSymbol>(), $"(({type})target).{name}", isVoid: false);
            accessors.Append($"            get => ({result}){Invoke(field)}!;\n");
        }

        if (property.SetMethod is { } setter)
        {
            string field = $"Member{members++}";
            AddField(field, type, setter.MetadataName, new[] { property.Type }, $"(({type})target).{name} = {Argument(property.Type, 0)}", isVoid: true);
            accessors.Append($"            set => {Invoke(field, "value")};\n");
        }

        source.Append($"\n        {result} {type}.{name}\n        {{\n{accessors}        }}\n");
    }

    private void AddField(string field, string type, string metadataName, IEnumerable<ITypeSymbol> parameters, string call, bool isVoid)
    {
        string types = string.Join(", ", parameters.Select(static p => $"typeof({p.ToDisplayString(TypeOf)})"));
        string lambda = isVoid ? $"{{ {call}; return null; }}" : call;
        source.Append($"\n        private static readonly global::ContractCheck.CompilerServices.GeneratedProxyMember {field} = new(\n")
            .Append($"            typeof({type}), {SymbolDisplay.FormatLiteral(metadataName, quote: true)}, new global::System.Type[] {{ {types} }},\n")
            .Append($"            static (target, arguments) => {lambda});\n");
    }

    // An explicit array: a single argument of type object[] would otherwise become the params array itself.
    private static string Invoke(string field, params string[] arguments) =>
        arguments.Length == 0 ? $"base.Invoke({field})" : $"base.Invoke({field}, new object?[] {{ {string.Join(", ", arguments)} }})";

    private static string Argument(ITypeSymbol type, int index) => $"({type.ToDisplayString(Annotated)})arguments[{index}]!";

    private static string Escape(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
}
