using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace ContractCheck.Analyzers;

/// <summary>
/// Translates a clause that <see cref="FragmentWalker"/> accepted into an SMT-LIB 2.6 term, collecting the declarations it
/// needs. Declarations are tagged: <c>S</c> sorts, <c>G</c> global declarations, <c>L</c> declarations local to a member
/// section, <c>D</c> constants of one sort that must be distinct (<c>D&lt;sort&gt;\t&lt;constant&gt;</c>).
/// </summary>
internal sealed class SmtTranslator(KnownSymbols symbols, FragmentWalker walker, IReadOnlyList<string>? parameterNames)
{
    public const string Sort = "S";
    public const string Global = "G";
    public const string Local = "L";
    public const string Distinct = "D";

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.MinimallyQualifiedFormat;
    private static readonly SymbolDisplayFormat PlainTypeFormat = TypeFormat.RemoveMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private readonly List<string> declarations = new();
    private readonly HashSet<string> declared = new(StringComparer.Ordinal);
    private readonly Dictionary<ISymbol, string> bound = new(SymbolEqualityComparer.Default);

    /// <summary>
    /// How parameters, locals and the members of the receiver are read when a method body or a clause about one of its states
    /// is translated. Without one, they are constants and uninterpreted functions, with an <c>old</c> twin for entry values.
    /// </summary>
    public ISmtEnvironment? Environment { get; set; }

    /// <summary>The tagged declarations collected so far, in order of first use.</summary>
    public IReadOnlyList<string> Declarations => declarations;

    /// <summary>The clause as an SMT-LIB term; <paramref name="old"/> reads every state-dependent function on entry.</summary>
    /// <exception cref="UntranslatableException">The clause uses a construct with no SMT-LIB counterpart here.</exception>
    public string Translate(IOperation operation, bool old) => T(operation, old);

    private string T(IOperation operation, bool old)
    {
        if (operation.ConstantValue.HasValue)
        {
            return Constant(operation.ConstantValue.Value, operation.Type);
        }

        switch (operation)
        {
            case IParenthesizedOperation parenthesized:
                return T(parenthesized.Operand, old);
            case IConversionOperation conversion:
                Environment?.Check(conversion);
                return Convert(T(conversion.Operand, old), conversion.Operand.Type, conversion.Type);
            case IParameterReferenceOperation parameter:
                return Parameter(parameter.Parameter);
            case ILocalReferenceOperation local:
                return Environment is { } locals ? locals.Local(local) : Const(Quote(local.Local.Name), SortOf(local.Type), Global);
            case IInstanceReferenceOperation instance:
                return Environment is { } receiver ? receiver.This(instance) : Const("this", SortOf(instance.Type), Global);
            case IFieldReferenceOperation or IPropertyReferenceOperation or IInvocationOperation when Environment?.Member(operation, old) is { } member:
                return member;
            case IFieldReferenceOperation field:
                return Apply(old, StabilityOf(field.Field), $"{Owner(field.Field, field.Instance)}.{field.Field.Name}", field.Instance, Array.Empty<IOperation>(), field.Type);
            case IPropertyReferenceOperation property:
                Environment?.Check(property);
                return Apply(
                    old,
                    StabilityOf(property.Property),
                    $"{Owner(property.Property, property.Instance)}.{(property.Property.IsIndexer ? "this[]" : property.Property.Name)}",
                    property.Instance,
                    property.Arguments.Select(static a => a.Value).ToArray(),
                    property.Type);
            case IArrayElementReferenceOperation element:
                return Apply(old, Stability.Memory, $"{Display(element.ArrayReference.Type)}.[]", element.ArrayReference, element.Indices.ToArray(), element.Type);
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } not:
                return $"(not {T(not.Operand, old)})";
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Minus } minus:
                return $"(- {T(minus.Operand, old)})";
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Plus } plus:
                return T(plus.Operand, old);
            case IBinaryOperation binary:
                Environment?.Check(binary);
                return Binary(binary, old);
            case IConditionalOperation { WhenFalse: { } whenFalse } conditional:
                return $"(ite {T(conditional.Condition, old)} {T(conditional.WhenTrue, old)} {T(whenFalse, old)})";
            case ICoalesceOperation coalesce when SortOf(coalesce.Value.Type) == SortOf(coalesce.WhenNull.Type):
                string value = T(coalesce.Value, old);
                return $"(ite (= {value} {Null(coalesce.Value.Type)}) {T(coalesce.WhenNull, old)} {value})";
            case IIsTypeOperation isType:
                return Function($"is {Display(isType.TypeOperand)}", new[] { SortOf(isType.ValueOperand.Type) }, "Bool", old: false, Stability.Immutable, new[] { T(isType.ValueOperand, old) });
            case IInvocationOperation invocation:
                return Call(invocation, old);
            default:
                throw new UntranslatableException($"{operation.Kind} has no SMT-LIB translation");
        }
    }

    private string Binary(IBinaryOperation binary, bool old)
    {
        string left = T(binary.LeftOperand, old);
        string right = T(binary.RightOperand, old);
        string leftSort = SortOf(binary.LeftOperand.Type);
        string rightSort = SortOf(binary.RightOperand.Type);
        return Binary(binary.OperatorKind, left, right, leftSort, rightSort, binary.RightOperand.ConstantValue.Value);
    }

    /// <summary>A binary operator applied to translated operands; <paramref name="rightConstant"/> is the right operand's constant value, if any.</summary>
    public static string Binary(BinaryOperatorKind kind, string left, string right, string leftSort, string rightSort, object? rightConstant)
    {
        switch (kind)
        {
            case BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.And when leftSort == "Bool":
                return $"(and {left} {right})";
            case BinaryOperatorKind.ConditionalOr or BinaryOperatorKind.Or when leftSort == "Bool":
                return $"(or {left} {right})";
            case BinaryOperatorKind.ExclusiveOr when leftSort == "Bool":
                return $"(xor {left} {right})";
            case BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals:
                if (leftSort != rightSort)
                {
                    throw new UntranslatableException($"== between sorts {leftSort} and {rightSort}");
                }

                return kind == BinaryOperatorKind.Equals ? $"(= {left} {right})" : $"(not (= {left} {right}))";
            case BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual
                when IsArithmetic(leftSort) && leftSort == rightSort:
                string op = kind switch
                {
                    BinaryOperatorKind.LessThan => "<",
                    BinaryOperatorKind.LessThanOrEqual => "<=",
                    BinaryOperatorKind.GreaterThan => ">",
                    _ => ">=",
                };
                return $"({op} {left} {right})";
            case BinaryOperatorKind.Add when IsArithmetic(leftSort):
                return $"(+ {left} {right})";
            case BinaryOperatorKind.Subtract when IsArithmetic(leftSort):
                return $"(- {left} {right})";
            case BinaryOperatorKind.Multiply when IsArithmetic(leftSort):
                return $"(* {left} {right})";
            case BinaryOperatorKind.Divide when leftSort == "Real":
                return $"(/ {left} {right})";
            case BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder when leftSort == "Int" && rightConstant is { } divisor:
                // C# truncates toward zero; SMT-LIB div is Euclidean, so divide the magnitudes and restore the sign.
                decimal c = System.Convert.ToDecimal(divisor, CultureInfo.InvariantCulture);
                string magnitude = Integer(Math.Abs(c));
                string quotient = $"(ite (>= {left} 0) (div {left} {magnitude}) (- (div (- {left}) {magnitude})))";
                if (c < 0)
                {
                    quotient = $"(- {quotient})";
                }

                return kind == BinaryOperatorKind.Divide ? quotient : $"(- {left} (* {right} {quotient}))";
            default:
                throw new UntranslatableException($"operator {kind} on {leftSort}");
        }
    }

    private string Call(IInvocationOperation invocation, bool old)
    {
        IMethodSymbol method = invocation.TargetMethod;
        Environment?.Check(invocation);
        IOperation[] arguments = invocation.Arguments.OrderBy(static a => a.Parameter?.Ordinal ?? 0).Select(static a => a.Value).ToArray();
        if (SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.Contract))
        {
            switch (method.Name)
            {
                case "Result":
                    return Environment is { } environment
                        ? environment.Result(SortOf(method.TypeArguments[0]))
                        : Const("result", SortOf(method.TypeArguments[0]), Local);
                case "OldValue":
                    return T(arguments[0], old: true);
                case "ValueAtReturn":
                    return T(arguments[0], old);
                case "ForAll" or "Exists" when FragmentWalker.IsBounded(invocation):
                    return Quantifier(invocation, old);
            }
        }

        string[] translated = arguments.Select(a => T(a, old)).ToArray();
        string[] sorts = arguments.Select(a => SortOf(a.Type)).ToArray();
        string? instance = invocation.Instance is { } receiver ? T(receiver, old) : null;
        string? instanceSort = invocation.Instance is { } r ? SortOf(r.Type) : null;
        string type = method.ContainingType.ToDisplayString();
        switch (type, method.Name, translated.Length)
        {
            case ("System.Math", "Abs", 1) when IsArithmetic(sorts[0]):
                return $"(ite (>= {translated[0]} {Zero(sorts[0])}) {translated[0]} (- {translated[0]}))";
            case ("System.Math", "Min", 2) when IsArithmetic(sorts[0]) && sorts[0] == sorts[1]:
                return $"(ite (<= {translated[0]} {translated[1]}) {translated[0]} {translated[1]})";
            case ("System.Math", "Max", 2) when IsArithmetic(sorts[0]) && sorts[0] == sorts[1]:
                return $"(ite (>= {translated[0]} {translated[1]}) {translated[0]} {translated[1]})";
            case ("System.Math", "Sign", 1) when IsArithmetic(sorts[0]):
                return $"(ite (> {translated[0]} {Zero(sorts[0])}) 1 (ite (= {translated[0]} {Zero(sorts[0])}) 0 (- 1)))";
            case (_, "CompareTo", 1) when instance is not null && IsArithmetic(instanceSort!) && instanceSort == sorts[0]:
                return $"(ite (< {instance} {translated[0]}) (- 1) (ite (= {instance} {translated[0]}) 0 1))";
            case ("object", "ReferenceEquals" or "Equals", 2) or ("string", "Equals", 2) when sorts[0] == sorts[1]:
                return $"(= {translated[0]} {translated[1]})";
            case (_, "Equals", 1) when instance is not null && instanceSort == sorts[0]:
                return $"(= {instance} {translated[0]})";
        }

        if (!walker.IsPure(method))
        {
            throw new UntranslatableException($"call to {method.Name}, which is not known to be pure");
        }

        var domain = new List<string>();
        var values = new List<string>();
        if (instance is not null)
        {
            domain.Add(instanceSort!);
            values.Add(instance);
        }

        domain.AddRange(sorts);
        values.AddRange(translated);
        string parameters = string.Join(", ", method.Parameters.Select(p => Display(p.Type)));
        string owner = invocation.Instance is { } i ? Display(i.Type) : Display(method.ContainingType);
        return Function($"{owner}.{method.Name}({parameters})", domain, SortOf(method.ReturnType), old, StabilityOf(method), values);
    }

    private string Quantifier(IInvocationOperation invocation, bool old)
    {
        string low = T(FragmentWalker.Argument(invocation, 0), old);
        string high = T(FragmentWalker.Argument(invocation, 1), old);
        IOperation predicate = FragmentWalker.Argument(invocation, 2);
        IAnonymousFunctionOperation lambda = Lambda(predicate) ?? throw new UntranslatableException("the quantifier's predicate is not a lambda");
        IOperation body = FragmentWalker.Body(predicate) ?? throw new UntranslatableException("the quantifier's predicate is not one expression");
        IParameterSymbol index = lambda.Symbol.Parameters[0];
        string suffix = string.Empty;
        string name = Quote(index.Name);
        while (declared.Contains($"{Global}{name}") || declared.Contains($"{Local}{name}") || bound.ContainsValue(name))
        {
            suffix += "'";
            name = Quote(index.Name + suffix);
        }

        bound[index] = name;
        try
        {
            string range = $"(<= {low} {name}) (< {name} {high})";
            string formula = T(body, old);
            return invocation.TargetMethod.Name == "ForAll"
                ? $"(forall (({name} Int)) (=> (and {range}) {formula}))"
                : $"(exists (({name} Int)) (and {range} {formula}))";
        }
        finally
        {
            bound.Remove(index);
        }
    }

    private static IAnonymousFunctionOperation? Lambda(IOperation operation)
    {
        while (true)
        {
            switch (operation)
            {
                case IDelegateCreationOperation creation:
                    operation = creation.Target;
                    break;
                case IConversionOperation conversion:
                    operation = conversion.Operand;
                    break;
                case IAnonymousFunctionOperation lambda:
                    return lambda;
                default:
                    return null;
            }
        }
    }

    private string Parameter(IParameterSymbol parameter)
    {
        if (bound.TryGetValue(parameter, out string? name))
        {
            return name;
        }

        if (Environment is { } environment)
        {
            return environment.Parameter(parameter);
        }

        string sort = SortOf(parameter.Type);
        bool clauseParameter = parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction };
        if (parameterNames is null || !clauseParameter)
        {
            // A captured parameter of the method that holds a loop.
            return Const(Quote(parameter.Name), sort, Global);
        }

        if (parameter.Ordinal == 0)
        {
            return Const("this", sort, Global);
        }

        string canonical = parameter.Ordinal < parameterNames.Count ? parameterNames[parameter.Ordinal] : parameter.Name;
        return Const(Quote(canonical), sort, Local);
    }

    /// <summary>A state-dependent read: a constant (static, no arguments) or a function of the receiver and arguments.</summary>
    private string Apply(bool old, Stability stability, string name, IOperation? instance, IReadOnlyList<IOperation> arguments, ITypeSymbol? type)
    {
        var domain = new List<string>();
        var values = new List<string>();
        if (instance is not null)
        {
            domain.Add(SortOf(instance.Type));
            values.Add(T(instance, old));
        }

        foreach (IOperation argument in arguments)
        {
            domain.Add(SortOf(argument.Type));
            values.Add(T(argument, old));
        }

        return Function(name, domain, SortOf(type), old, stability, values);
    }

    /// <summary>Applies an uninterpreted function, declaring it; a function of the state gets one symbol per state.</summary>
    public string Function(string name, IReadOnlyList<string> domain, string range, bool old, Stability stability, IReadOnlyList<string> values)
    {
        string symbol = Quote(Environment is { } environment ? name + environment.Version(stability, old) : old ? "old " + name : name);
        Declare(Global, domain.Count == 0 ? $"(declare-const {symbol} {range})" : $"(declare-fun {symbol} ({string.Join(" ", domain)}) {range})");
        return values.Count == 0 ? symbol : $"({symbol} {string.Join(" ", values)})";
    }

    public string Const(string symbol, string sort, string scope)
    {
        Declare(scope, $"(declare-const {symbol} {sort})");
        declared.Add(scope + symbol);
        return symbol;
    }

    public string Convert(string term, ITypeSymbol? from, ITypeSymbol? to)
    {
        string source = SortOf(from);
        string target = SortOf(to);
        return (source, target) switch
        {
            _ when source == target => term,
            ("Int", "Real") => $"(to_real {term})",
            ("Real", "Int") => $"(ite (>= {term} 0.0) (to_int {term}) (- (to_int (- {term}))))",
            _ => Function($"convert {source.Trim('|')} {target.Trim('|')}", new[] { source }, target, old: false, Stability.Immutable, new[] { term }),
        };
    }

    private string Constant(object? value, ITypeSymbol? type)
    {
        switch (value)
        {
            case null:
                return Null(type);
            case bool b:
                return b ? "true" : "false";
        }

        string sort = SortOf(type);
        switch (value)
        {
            case string s:
                string literal = Quote("\"" + s + "\"");
                Const(literal, sort, Global);
                Declare(Distinct, $"{sort}\t{literal}");
                return literal;
            case char ch when sort == "Int":
                return Integer(ch);
            case float or double:
                throw new UntranslatableException("floating-point constant");
        }

        decimal number = System.Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        return sort switch
        {
            "Int" => Integer(number),
            "Real" => Real(number),
            _ => throw new UntranslatableException($"constant {value} of sort {sort}"),
        };
    }

    private string Null(ITypeSymbol? type)
    {
        string sort = SortOf(type);
        if (sort is "Int" or "Real" or "Bool")
        {
            throw new UntranslatableException($"null of sort {sort}");
        }

        string symbol = Quote("null " + sort.Trim('|'));
        Const(symbol, sort, Global);
        Declare(Distinct, $"{sort}\t{symbol}");
        return symbol;
    }

    /// <summary>The SMT-LIB sort of a C# type, declaring it if it isn't built in.</summary>
    public string SortOf(ITypeSymbol? type)
    {
        if (type is null)
        {
            throw new UntranslatableException("an expression without a type");
        }

        type = Environment?.Map(type) ?? type;

        if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlying })
        {
            type = underlying;
        }

        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean:
                return "Bool";
            case SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16
                or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Char:
                return "Int";
            case SpecialType.System_Decimal:
                return "Real";
            case SpecialType.System_Single or SpecialType.System_Double:
                throw new UntranslatableException("floating point");
        }

        string sort = Quote(Display(type));
        Declare(Sort, $"(declare-sort {sort} 0)");
        return sort;
    }

    private void Declare(string scope, string line)
    {
        if (declared.Add(scope + "\u0001" + line))
        {
            declarations.Add(scope + line);
        }
    }

    private string Owner(ISymbol member, IOperation? instance) =>
        instance?.Type is { } type ? Display(type) : Display(member.ContainingType);

    private static bool IsArithmetic(string sort) => sort is "Int" or "Real";

    private static string Zero(string sort) => sort == "Real" ? "0.0" : "0";

    private static string Integer(decimal value) =>
        value < 0 ? $"(- {(-value).ToString("0", CultureInfo.InvariantCulture)})" : value.ToString("0", CultureInfo.InvariantCulture);

    private static string Real(decimal value)
    {
        string text = Math.Abs(value).ToString("0.0###########################", CultureInfo.InvariantCulture);
        return value < 0 ? $"(- {text})" : text;
    }

    /// <summary>
    /// What can change the value of a pure read: nothing (strings, numbers, lengths of arrays), only code outside the body
    /// (array elements, since bodies that write arrays aren't modelled), or any assignment to a field.
    /// </summary>
    private static Stability StabilityOf(ISymbol member)
    {
        bool value = IsValue(member.ContainingType);
        return member switch
        {
            IFieldSymbol { IsStatic: true, IsReadOnly: true } => Stability.Immutable,
            IPropertySymbol { Name: "Length" or "LongLength" or "Rank", ContainingType.SpecialType: SpecialType.System_Array } => Stability.Immutable,
            IPropertySymbol { IsStatic: false } when value => Stability.Immutable,
            IMethodSymbol method when (value || method.ContainingType.ToDisplayString() == "System.Math") && method.Parameters.All(static p => IsValue(p.Type)) => Stability.Immutable,
            _ => Stability.Heap,
        };
    }

    private static bool IsValue(ITypeSymbol? type) =>
        type is not null && (type.TypeKind == TypeKind.Enum || type.SpecialType == SpecialType.System_String || PurityRules.IsPrimitive(type));

    // Interface and implementation may differ in nullable annotations, which must not make two sorts of one type.
    public string Display(ITypeSymbol? type) => type is null ? "?" : Environment is { } environment ? environment.Map(type).ToDisplayString(PlainTypeFormat) : Name(type);

    private static string Name(ITypeSymbol type) =>
        (type.IsReferenceType ? type.WithNullableAnnotation(NullableAnnotation.NotAnnotated) : type).ToDisplayString(TypeFormat);

    /// <summary>A quoted SMT-LIB symbol; <c>|</c> and <c>\</c> can't appear inside one, so they become <c>/</c>.</summary>
    public static string Quote(string name) => "|" + name.Replace('|', '/').Replace('\\', '/') + "|";
}

/// <summary>What can change the value of an uninterpreted function between two states of a method body.</summary>
internal enum Stability
{
    Immutable,
    Memory,
    Heap,
}

/// <summary>The state a method body, or a clause about one of its states, is translated in.</summary>
internal interface ISmtEnvironment
{
    string Parameter(IParameterSymbol parameter);

    string Local(ILocalReferenceOperation local);

    string This(IInstanceReferenceOperation instance);

    string Result(string sort);

    /// <summary>The value of a member read on the receiver, or null when <paramref name="operation"/> reads something else.</summary>
    string? Member(IOperation operation, bool old);

    /// <summary>The suffix that names a function in the current (or entry) state.</summary>
    string Version(Stability stability, bool old);

    /// <summary>Throws <see cref="UntranslatableException"/> for calls that the purity rules allow in clauses but a proof can't rely on.</summary>
    void Check(IOperation operation);

    /// <summary>Replaces type parameters of a contract class by the types the verified class uses.</summary>
    ITypeSymbol Map(ITypeSymbol type);
}

/// <summary>A clause the translator can't express in SMT-LIB.</summary>
internal sealed class UntranslatableException(string reason) : Exception(reason);
