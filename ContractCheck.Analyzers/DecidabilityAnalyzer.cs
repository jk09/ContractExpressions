using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace ContractCheck.Analyzers;

/// <summary>
/// In methods, types and assemblies marked <c>[DecidableContracts]</c>, reports <c>Dbc.Def</c> clause conditions and
/// <c>Dbc.Loop</c> invariants, variants and exit conditions outside the decidable fragment (CCK0009): quantifier-free linear arithmetic, equality with uninterpreted pure functions, and bounded integer
/// quantifiers without alternation.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DecidabilityAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Descriptors.UndecidableClause);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (KnownSymbols.Create(start.Compilation) is not { } symbols
                || start.Compilation.GetTypeByMetadataName("ContractCheck.DecidableContractsAttribute") is not { } optIn)
            {
                return;
            }

            bool assemblyOptedIn = HasAttribute(start.Compilation.Assembly, optIn);
            INamedTypeSymbol? pure = start.Compilation.GetTypeByMetadataName("System.Diagnostics.Contracts.PureAttribute");
            INamedTypeSymbol? enumerable = start.Compilation.GetTypeByMetadataName("System.Linq.Enumerable");
            INamedTypeSymbol? loopContract = start.Compilation.GetTypeByMetadataName("ContractCheck.LoopContract");
            start.RegisterSyntaxNodeAction(
                c => Analyze(c, symbols, optIn, assemblyOptedIn, pure, enumerable, loopContract),
                SyntaxKind.InvocationExpression);
        });
    }

    private static void Analyze(
        SyntaxNodeAnalysisContext context, KnownSymbols symbols, INamedTypeSymbol optIn, bool assemblyOptedIn, INamedTypeSymbol? pure, INamedTypeSymbol? enumerable, INamedTypeSymbol? loopContract)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        string? name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => null,
        };
        bool definition = name is "Def" or "DefSetter";
        bool loopClause = loopContract is not null && name is "Invariant" or "Variant" or "Until";
        if (!(definition || loopClause)
            || context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method
            || !SymbolEqualityComparer.Default.Equals(method.ContainingType, definition ? symbols.Dbc : loopContract)
            || !(assemblyOptedIn || OptedIn(context.ContainingSymbol, optIn)))
        {
            return;
        }

        var walker = new FragmentWalker(context, symbols, pure, enumerable);
        SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
        if (loopClause)
        {
            AnalyzeLoopClause(context, invocation, method, walker);
            return;
        }

        for (int i = 0; i < arguments.Count; i++)
        {
            if (arguments[i].Expression is LambdaExpressionSyntax { ExpressionBody: { } body }
                && Condition(context.SemanticModel, body, symbols, context) is { } condition
                && (i > 0 || method.Name == "Def"))
            {
                walker.Clause(condition);
            }
        }
    }

    /// <summary>
    /// Checks the first argument of <c>LoopContract.Invariant</c>/<c>Until</c> (a formula) or <c>Variant</c> (a term):
    /// it must be a lambda whose body is one expression.
    /// </summary>
    private static void AnalyzeLoopClause(SyntaxNodeAnalysisContext context, InvocationExpressionSyntax invocation, IMethodSymbol method, FragmentWalker walker)
    {
        if (context.SemanticModel.GetOperation(invocation, context.CancellationToken) is not IInvocationOperation operation
            || operation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0) is not { ArgumentKind: ArgumentKind.Explicit } argument)
        {
            return;
        }

        if (FragmentWalker.Body(argument.Value) is not { } body)
        {
            walker.ReportNotSingleExpression(argument.Value, method.Name);
        }
        else if (method.Name == "Variant")
        {
            walker.LoopVariant(body);
        }
        else
        {
            walker.Clause(body);
        }
    }

    /// <summary>The condition of a clause body that is one <c>Contract.Requires/Ensures/EnsuresOnThrow/Invariant/Assert/Assume</c> call.</summary>
    private static IOperation? Condition(SemanticModel model, ExpressionSyntax body, KnownSymbols symbols, SyntaxNodeAnalysisContext context)
    {
        while (body is ParenthesizedExpressionSyntax parenthesized)
        {
            body = parenthesized.Expression;
        }

        return body is InvocationExpressionSyntax { ArgumentList.Arguments.Count: > 0 } call
            && model.GetSymbolInfo(call, context.CancellationToken).Symbol is IMethodSymbol
            {
                Name: "Requires" or "Ensures" or "EnsuresOnThrow" or "Invariant" or "Assert" or "Assume",
            } clause
            && SymbolEqualityComparer.Default.Equals(clause.ContainingType, symbols.Contract)
                ? model.GetOperation(call.ArgumentList.Arguments[0].Expression, context.CancellationToken)
                : null;
    }

    private static bool OptedIn(ISymbol? symbol, INamedTypeSymbol optIn)
    {
        for (ISymbol? current = symbol; current is not null; current = current.ContainingSymbol)
        {
            if (current is INamedTypeSymbol or IMethodSymbol && HasAttribute(current, optIn))
            {
                return true;
            }

            if (current is INamespaceSymbol or IAssemblySymbol or IModuleSymbol)
            {
                return false;
            }
        }

        return false;
    }

    private static bool HasAttribute(ISymbol symbol, INamedTypeSymbol attribute) =>
        symbol.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute));
}

/// <summary>Where a formula sits: under an even or odd number of negations, or both (operand of a boolean <c>==</c>, <c>!=</c>, <c>^</c> or <c>?:</c> condition).</summary>
internal enum Polarity
{
    Positive,
    Negative,
    Both,
}

/// <summary>What a quantifier means once negations are pushed inwards.</summary>
internal enum Quantifier
{
    Universal,
    Existential,
}

/// <summary>Classifies a clause condition against the decidable fragment and reports the smallest sub-expressions outside it.</summary>
internal sealed class FragmentWalker(SyntaxNodeAnalysisContext context, KnownSymbols symbols, INamedTypeSymbol? pure, INamedTypeSymbol? enumerable)
{
    public void Clause(IOperation condition) => Formula(condition, Polarity.Positive, null);

    /// <summary>A loop variant: a linear integer term.</summary>
    public void LoopVariant(IOperation variant) => Term(variant, null);

    public void ReportNotSingleExpression(IOperation clause, string method) =>
        Report(clause, $"a loop clause must be a single expression; pass LoopContract.{method} a lambda such as () => expression, not a block with statements, a method group or a delegate variable");

    private void Formula(IOperation operation, Polarity polarity, Quantifier? enclosing)
    {
        if (operation.ConstantValue.HasValue || operation is IInvalidOperation)
        {
            return;
        }

        switch (operation)
        {
            case IParenthesizedOperation parenthesized:
                Formula(parenthesized.Operand, polarity, enclosing);
                return;
            case IConversionOperation { OperatorMethod: null } conversion when IsBoolean(conversion.Operand.Type):
                Formula(conversion.Operand, polarity, enclosing);
                return;
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } not:
                Formula(not.Operand, Flip(polarity), enclosing);
                return;
            case IBinaryOperation binary when IsBoolean(binary.LeftOperand.Type) && IsBoolean(binary.RightOperand.Type):
                Polarity operands = binary.OperatorKind switch
                {
                    BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr or BinaryOperatorKind.And or BinaryOperatorKind.Or => polarity,
                    _ => Polarity.Both,
                };
                Formula(binary.LeftOperand, operands, enclosing);
                Formula(binary.RightOperand, operands, enclosing);
                return;
            case IBinaryOperation comparison when IsComparison(comparison.OperatorKind):
                if (IsFloatingPoint(comparison.LeftOperand.Type) || IsFloatingPoint(comparison.RightOperand.Type))
                {
                    Report(comparison, "floating-point comparison; IEEE 754 values (NaN, rounding) are not linear real arithmetic, so use integers or decimal");
                    return;
                }

                Term(comparison.LeftOperand, enclosing);
                Term(comparison.RightOperand, enclosing);
                return;
            case IConditionalOperation { WhenFalse: { } whenFalse } conditional:
                Formula(conditional.Condition, Polarity.Both, enclosing);
                Formula(conditional.WhenTrue, polarity, enclosing);
                Formula(whenFalse, polarity, enclosing);
                return;
            case IIsTypeOperation isType:
                Term(isType.ValueOperand, enclosing);
                return;
            case IIsPatternOperation isPattern:
                Term(isPattern.Value, enclosing);
                Pattern(isPattern.Pattern, enclosing);
                return;
            case IInvocationOperation invocation when IsContract(invocation, "ForAll", "Exists"):
                Quantified(invocation, polarity, enclosing);
                return;
            default:
                Term(operation, enclosing);
                return;
        }
    }

    private void Quantified(IInvocationOperation invocation, Polarity polarity, Quantifier? enclosing)
    {
        if (!IsBounded(invocation))
        {
            ReportCollectionQuantifier(invocation);
            return;
        }

        if (polarity == Polarity.Both)
        {
            Report(invocation, $"Contract.{invocation.TargetMethod.Name} is both universal and existential here (an operand of a boolean ==, != or ^, or the condition of ?:); rewrite with && and ||");
            return;
        }

        bool forAll = invocation.TargetMethod.Name == "ForAll";
        Quantifier meaning = forAll == (polarity == Polarity.Positive) ? Quantifier.Universal : Quantifier.Existential;
        if (enclosing is { } outer && outer != meaning)
        {
            Report(
                invocation,
                $"quantifier alternation: this {(meaning == Quantifier.Universal ? "universal" : "existential")} quantifier is nested in an {(outer == Quantifier.Universal ? "universal" : "existential")} one, " +
                "and ∀∃/∃∀ formulas over uninterpreted functions are undecidable");
            return;
        }

        Term(Argument(invocation, 0), enclosing);
        Term(Argument(invocation, 1), enclosing);
        if (Body(Argument(invocation, 2)) is { } body)
        {
            Formula(body, polarity, meaning);
        }
        else
        {
            Report(Argument(invocation, 2), "the predicate of a bounded quantifier must be a lambda, e.g. i => xs[i] > 0");
        }
    }

    private void Term(IOperation operation, Quantifier? enclosing)
    {
        if (operation is IInvalidOperation)
        {
            return;
        }

        if (IsFloatingPoint(operation.Type))
        {
            Report(operation, "floating-point arithmetic; IEEE 754 values (NaN, rounding) are not linear real arithmetic, so use integers or decimal");
            return;
        }

        if (operation.ConstantValue.HasValue)
        {
            return;
        }

        switch (operation)
        {
            case IParameterReferenceOperation or ILocalReferenceOperation or IInstanceReferenceOperation:
                return;
            case IParenthesizedOperation parenthesized:
                Term(parenthesized.Operand, enclosing);
                return;
            case IFieldReferenceOperation field:
                if (field.Instance is { } fieldInstance)
                {
                    Term(fieldInstance, enclosing);
                }

                return;
            case IPropertyReferenceOperation property:
                if (property.Instance is { } propertyInstance)
                {
                    Term(propertyInstance, enclosing);
                }

                foreach (IArgumentOperation argument in property.Arguments)
                {
                    Term(argument.Value, enclosing);
                }

                return;
            case IArrayElementReferenceOperation element:
                Term(element.ArrayReference, enclosing);
                foreach (IOperation index in element.Indices)
                {
                    Term(index, enclosing);
                }

                return;
            case IConversionOperation conversion:
                Term(conversion.Operand, enclosing);
                return;
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Plus or UnaryOperatorKind.Minus } sign:
                Term(sign.Operand, enclosing);
                return;
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.BitwiseNegation } complement:
                Report(complement, "bitwise complement; bit-vector operations are not linear integer arithmetic");
                return;
            case IUnaryOperation or IIsTypeOperation or IIsPatternOperation:
                Formula(operation, Polarity.Both, enclosing);
                return;
            case IBinaryOperation binary:
                Binary(binary, enclosing);
                return;
            case IConditionalOperation { WhenFalse: { } whenFalse } conditional:
                Formula(conditional.Condition, Polarity.Both, enclosing);
                Term(conditional.WhenTrue, enclosing);
                Term(whenFalse, enclosing);
                return;
            case ICoalesceOperation coalesce:
                Term(coalesce.Value, enclosing);
                Term(coalesce.WhenNull, enclosing);
                return;
            case IInvocationOperation invocation:
                Call(invocation, enclosing);
                return;
            case IAnonymousFunctionOperation or IDelegateCreationOperation:
                Report(operation, "a lambda is higher-order; only the predicate of Contract.ForAll/Exists(lo, hi, i => ...) may be one");
                return;
            default:
                Report(operation, $"{Describe(operation)} is not a logical term");
                return;
        }
    }

    private void Binary(IBinaryOperation binary, Quantifier? enclosing)
    {
        if (IsBoolean(binary.LeftOperand.Type) || IsComparison(binary.OperatorKind))
        {
            Formula(binary, Polarity.Both, enclosing);
            return;
        }

        switch (binary.OperatorKind)
        {
            case BinaryOperatorKind.Add when binary.Type?.SpecialType == SpecialType.System_String:
                Report(binary, "string concatenation; strings are only decidable here up to equality, null and Length");
                return;
            case BinaryOperatorKind.Add or BinaryOperatorKind.Subtract:
                break;
            case BinaryOperatorKind.Multiply:
                if (!binary.LeftOperand.ConstantValue.HasValue && !binary.RightOperand.ConstantValue.HasValue)
                {
                    Report(binary, "nonlinear arithmetic: a product of two variables; multiply by constants only");
                    return;
                }

                break;
            case BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder:
                if (!IsNonZeroConstant(binary.RightOperand))
                {
                    string operatorText = binary.OperatorKind == BinaryOperatorKind.Divide ? "/" : "%";
                    Report(binary, $"nonlinear arithmetic: {operatorText} by a value that isn't a non-zero constant");
                    return;
                }

                break;
            case BinaryOperatorKind.And or BinaryOperatorKind.Or or BinaryOperatorKind.ExclusiveOr
                or BinaryOperatorKind.LeftShift or BinaryOperatorKind.RightShift or BinaryOperatorKind.UnsignedRightShift:
                Report(binary, "bitwise or shift operator; bit-vector operations are not linear integer arithmetic");
                return;
            default:
                Report(binary, $"operator {binary.OperatorKind} is not linear arithmetic");
                return;
        }

        Term(binary.LeftOperand, enclosing);
        Term(binary.RightOperand, enclosing);
    }

    private void Call(IInvocationOperation invocation, Quantifier? enclosing)
    {
        IMethodSymbol method = invocation.TargetMethod;
        if (SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.Contract))
        {
            switch (method.Name)
            {
                case "Result" or "ValueAtReturn":
                    return;
                case "OldValue":
                    Term(Argument(invocation, 0), enclosing);
                    return;
                case "ForAll" or "Exists" when !IsBounded(invocation):
                    ReportCollectionQuantifier(invocation);
                    return;
                case "ForAll" or "Exists":
                    Report(invocation, $"Contract.{method.Name} used as a value; quantifiers may only appear as formulas, not as arguments of functions");
                    return;
            }
        }

        if (enumerable is not null && SymbolEqualityComparer.Default.Equals((method.ReducedFrom ?? method).ContainingType, enumerable))
        {
            Report(invocation, $"LINQ ({method.Name}) iterates a collection, an unbounded quantifier; use Contract.ForAll/Exists(0, xs.Count, i => ... xs[i] ...)");
            return;
        }

        if (!IsPure(method))
        {
            Report(invocation, $"call to {method.ContainingType.Name}.{method.Name}, which is not known to be pure; only pure calls are uninterpreted functions, so mark it [Pure] if it has no side effects");
            return;
        }

        if (invocation.Instance is { } instance)
        {
            Term(instance, enclosing);
        }

        foreach (IArgumentOperation argument in invocation.Arguments)
        {
            Term(argument.Value, enclosing);
        }
    }

    private void Pattern(IPatternOperation pattern, Quantifier? enclosing)
    {
        switch (pattern)
        {
            case IConstantPatternOperation constant:
                Term(constant.Value, enclosing);
                return;
            case IRelationalPatternOperation relational:
                if (IsFloatingPoint(relational.InputType))
                {
                    Report(relational, "floating-point comparison; IEEE 754 values (NaN, rounding) are not linear real arithmetic, so use integers or decimal");
                }

                return;
            case INegatedPatternOperation negated:
                Pattern(negated.Pattern, enclosing);
                return;
            case IBinaryPatternOperation binaryPattern:
                Pattern(binaryPattern.LeftPattern, enclosing);
                Pattern(binaryPattern.RightPattern, enclosing);
                return;
            case ITypePatternOperation or IDiscardPatternOperation or IDeclarationPatternOperation:
                return;
            default:
                Report(pattern, "this pattern is not a linear constraint");
                return;
        }
    }

    private bool IsPure(IMethodSymbol method)
    {
        method = method.ReducedFrom ?? method;
        if (method.MethodKind is MethodKind.PropertyGet or MethodKind.UserDefinedOperator or MethodKind.Conversion
            || HasPure(method)
            || HasPure(method.ContainingType)
            || (method.OriginalDefinition is { } original && !SymbolEqualityComparer.Default.Equals(original, method) && HasPure(original)))
        {
            return true;
        }

        INamedTypeSymbol type = method.ContainingType;
        return (type.SpecialType, method.Name) switch
        {
            (SpecialType.System_Object, "Equals" or "ReferenceEquals") => true,
            (SpecialType.System_String, "IsNullOrEmpty" or "Equals") => true,
            (SpecialType.System_Nullable_T, "GetValueOrDefault") => true,
            (_, "Equals" or "CompareTo") when IsPrimitive(type) => true,
            _ => type.ToDisplayString() == "System.Math" && method.Name is "Abs" or "Min" or "Max" or "Sign",
        };
    }

    private bool HasPure(ISymbol symbol) =>
        pure is not null && symbol.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, pure));

    private void ReportCollectionQuantifier(IInvocationOperation invocation) =>
        Report(
            invocation,
            $"Contract.{invocation.TargetMethod.Name} over a collection is an unbounded quantifier; quantify over indexes instead, e.g. Contract.{invocation.TargetMethod.Name}(0, xs.Length, i => ... xs[i] ...)");

    private static bool IsBounded(IInvocationOperation invocation) =>
        invocation.TargetMethod.Parameters.Length == 3 && invocation.TargetMethod.Parameters[0].Type.SpecialType == SpecialType.System_Int32;

    private static IOperation Argument(IInvocationOperation invocation, int index) =>
        invocation.Arguments.First(a => a.Parameter?.Ordinal == index).Value;

    /// <summary>The returned expression of a single-expression lambda, through delegate creations and conversions.</summary>
    public static IOperation? Body(IOperation operation)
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
                    return lambda.Body.Operations.Length == 1 && lambda.Body.Operations[0] is IReturnOperation { ReturnedValue: { } value } ? value : null;
                default:
                    return null;
            }
        }
    }

    private bool IsContract(IInvocationOperation invocation, string first, string second) =>
        SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, symbols.Contract)
        && (invocation.TargetMethod.Name == first || invocation.TargetMethod.Name == second);

    private static bool IsComparison(BinaryOperatorKind kind) => kind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals
        or BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual;

    private static bool IsNonZeroConstant(IOperation operation) =>
        operation.ConstantValue is { HasValue: true, Value: { } value }
        && value switch
        {
            decimal d => d != 0m,
            char c => c != '\0',
            _ => System.Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture) != 0m,
        };

    private static bool IsBoolean(ITypeSymbol? type) =>
        type is not null
        && (type.SpecialType == SpecialType.System_Boolean
            || (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable && nullable.TypeArguments[0].SpecialType == SpecialType.System_Boolean));

    private static bool IsFloatingPoint(ITypeSymbol? type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        return type?.SpecialType is SpecialType.System_Single or SpecialType.System_Double;
    }

    private static bool IsPrimitive(INamedTypeSymbol type) => type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_Decimal;

    private static string Describe(IOperation operation) => operation switch
    {
        IObjectCreationOperation or IAnonymousObjectCreationOperation => "object creation",
        IArrayCreationOperation => "array creation",
        IAssignmentOperation => "assignment",
        IIncrementOrDecrementOperation => "increment or decrement",
        IAwaitOperation => "await",
        IThrowOperation => "throw",
        IInterpolatedStringOperation => "string interpolation",
        ITypeOfOperation => "typeof",
        IDefaultValueOperation => "default",
        ISizeOfOperation => "sizeof",
        ITupleOperation => "a tuple",
        _ => operation.Kind.ToString(),
    };

    private void Report(IOperation operation, string reason) =>
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.UndecidableClause, operation.Syntax.GetLocation(), operation.Syntax.ToString(), reason));

    private static Polarity Flip(Polarity polarity) => polarity switch
    {
        Polarity.Positive => Polarity.Negative,
        Polarity.Negative => Polarity.Positive,
        _ => Polarity.Both,
    };
}
