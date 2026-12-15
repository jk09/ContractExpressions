using System.Linq;
using Microsoft.CodeAnalysis;

namespace ContractCheck.Analyzers;

/// <summary>
/// Which members a contract condition may call: those marked <c>[Pure]</c> (on the member, its type or its original
/// definition), property getters, operators, compiler-generated and <c>readonly</c> struct members, delegate
/// <c>Invoke</c>, and a list of BCL members that read but never change state. Shared by CCK0009 (pure calls are
/// uninterpreted functions) and CCK0010 (conditions must not change state).
/// </summary>
internal sealed class PurityRules(INamedTypeSymbol? pureAttribute)
{
    /// <summary>Types whose every member is side-effect free (immutable values and static helpers).</summary>
    private static readonly string[] PureTypes =
    [
        "System.String", "System.Math", "System.MathF", "System.Linq.Enumerable", "System.Convert", "System.Char",
        "System.Decimal", "System.Nullable`1", "System.Type", "System.TimeSpan", "System.DateTime", "System.DateTimeOffset",
        "System.DateOnly", "System.TimeOnly", "System.Guid", "System.Version", "System.Uri",
        "System.Numerics.BigInteger", "System.Index", "System.Range", "System.Diagnostics.Contracts.Contract",
    ];

    /// <summary>Read-only members of arrays and BCL collections.</summary>
    private static readonly string[] CollectionReads =
    [
        "Contains", "ContainsKey", "ContainsValue", "IndexOf", "LastIndexOf", "Exists", "TrueForAll", "Find", "FindIndex",
        "FindLast", "FindLastIndex", "FindAll", "GetRange", "BinarySearch", "TryGetValue", "Peek", "TryPeek", "ConvertAll",
        "IsSubsetOf", "IsSupersetOf", "IsProperSubsetOf", "IsProperSupersetOf", "Overlaps", "SetEquals", "ToArray",
    ];

    private static readonly string[] CollectionNamespaces =
    [
        "System.Collections", "System.Collections.Generic", "System.Collections.ObjectModel", "System.Collections.Concurrent",
    ];

    public bool IsPure(IMethodSymbol method)
    {
        method = method.ReducedFrom ?? method;
        if (method.MethodKind is MethodKind.PropertyGet or MethodKind.UserDefinedOperator or MethodKind.BuiltinOperator
                or MethodKind.Conversion or MethodKind.DelegateInvoke
            || method.IsImplicitlyDeclared
            || (method.IsReadOnly && method.ContainingType.IsValueType)
            || HasPure(method)
            || HasPure(method.ContainingType)
            || (method.OriginalDefinition is { } original && !SymbolEqualityComparer.Default.Equals(original, method) && (HasPure(original) || original.IsImplicitlyDeclared))
            || (method.ContainingType.IsReadOnly && method.ContainingType.IsValueType && !method.IsStatic))
        {
            return true;
        }

        INamedTypeSymbol type = method.ContainingType;
        string? ns = type.ContainingNamespace is { IsGlobalNamespace: false } containing ? containing.ToDisplayString() : null;
        string typeName = ns is null ? type.MetadataName : $"{ns}.{type.MetadataName}";
        return method.Name is "Equals" or "CompareTo" or "GetHashCode"
            || (type.SpecialType == SpecialType.System_Object && method.Name is "ToString" or "GetType" or "ReferenceEquals")
            || IsPrimitive(type)
            || PureTypes.Contains(typeName)
            || ns == "System.Collections.Immutable"
            || ((type.SpecialType == SpecialType.System_Array || CollectionNamespaces.Contains(ns)) && CollectionReads.Contains(method.Name));
    }

    public bool HasPure(ISymbol symbol) =>
        pureAttribute is not null && symbol.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, pureAttribute));

    public static bool IsPrimitive(ITypeSymbol type) => type.SpecialType is
        SpecialType.System_Boolean or SpecialType.System_Char or SpecialType.System_SByte or SpecialType.System_Byte
        or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32
        or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Decimal or SpecialType.System_Single
        or SpecialType.System_Double or SpecialType.System_IntPtr or SpecialType.System_UIntPtr;
}
