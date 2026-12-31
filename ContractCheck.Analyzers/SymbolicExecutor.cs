using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace ContractCheck.Analyzers;

/// <summary>A construct the symbolic executor can't model: the member is reported as not verified, never assumed correct.</summary>
internal sealed class NotVerifiedException(string reason, SyntaxNode site) : Exception(reason)
{
    public SyntaxNode Site { get; } = site;
}

/// <summary>
/// Runs one member's body symbolically from <c>{invariants ∧ preconditions}</c> and hands every obligation to a
/// <see cref="VcBuilder"/>: postconditions and invariants at each exit, callee preconditions, inline checks and the loop rule.
/// </summary>
internal sealed class SymbolicExecutor
{
    /// <summary>Reads that differ between two evaluations in one state, so they aren't functions of it.</summary>
    private static readonly string[] Volatile =
    [
        "System.DateTime.Now", "System.DateTime.UtcNow", "System.DateTime.Today", "System.DateTimeOffset.Now", "System.DateTimeOffset.UtcNow",
        "System.Guid.NewGuid", "System.Guid.CreateVersion7", "System.Environment.", "System.Diagnostics.Stopwatch.", "System.Threading.",
    ];

    private readonly VerifiedClass verified;
    private readonly VerifiedMember member;
    private readonly VcBuilder script = new();
    private readonly SmtTranslator translator;
    private readonly FragmentWalker walker;
    private readonly HashSet<IMethodSymbol> inlining = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, (string Name, string Sort)> variables = new(SymbolEqualityComparer.Default);
    private readonly List<string> arguments = new();
    private string? problem;
    private int states;
    private State entry = new();
    private bool inLambda;

    public SymbolicExecutor(VerifiedClass verified, VerifiedMember member)
    {
        this.verified = verified;
        this.member = member;
        walker = new FragmentWalker(verified.Index.Symbols, verified.Pure, verified.Enumerable, (operation, reason) =>
            problem ??= $"{SmtLibGenerator.OneLine(operation.Syntax.ToString())}: {reason}");
        translator = new SmtTranslator(verified.Index.Symbols, walker, parameterNames: null);
    }

    public VcBuilder Script => script;

    public IReadOnlyList<string> Declarations => translator.Declarations;

    /// <summary>The contract members the body calls on <c>this</c>, whose contracts the proof relies on.</summary>
    public HashSet<IMethodSymbol> Callees { get; } = new(SymbolEqualityComparer.Default);

    private IMethodSymbol Method => member.Implementation;

    /// <exception cref="NotVerifiedException">The member uses something outside the supported subset.</exception>
    public void Run()
    {
        SyntaxNode site = Method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(verified.CancellationToken) ?? verified.Type.DeclaringSyntaxReferences[0].GetSyntax(verified.CancellationToken);
        CheckSignature(site);
        IBlockOperation? body = verified.Index.Body(Method, verified.CancellationToken);
        if (body?.DescendantsAndSelf().Any(static o => o is IInvalidOperation) == true
            || member.Clauses.Concat(verified.Invariants).Any(static c => c.Clause.Condition?.DescendantsAndSelf().Any(static o => o is IInvalidOperation) == true))
        {
            throw new IncompleteCodeException();
        }

        Enter(site);
        var state = new State(entry);
        if (body is not null)
        {
            if (Execute(body.Operations, state) is { } end)
            {
                Return(end, null, null, site: null);
            }
        }
        else if (Method.AssociatedSymbol is IPropertySymbol property && variables.ContainsKey(property))
        {
            // An auto-implemented accessor.
            if (Method.MethodKind == MethodKind.PropertyGet)
            {
                Return(state, state.Values[property], property.Type, site);
            }
            else
            {
                Assign(state, property, state.Values[Method.Parameters[0]]);
                Return(state, null, null, site);
            }
        }
        else
        {
            throw new NotVerifiedException("it has no body in this project", site);
        }
    }

    private void CheckSignature(SyntaxNode site)
    {
        string? reason =
            Method.IsAsync || Method.ReturnType.ToDisplayString().StartsWith("System.Threading.Tasks.", StringComparison.Ordinal) ? "asynchronous members aren't modelled"
            : Method.IsGenericMethod ? "generic methods aren't modelled"
            : Method.ReturnsByRef || Method.ReturnsByRefReadonly || Method.Parameters.Any(static p => p.RefKind != RefKind.None) ? "ref, out and in parameters and ref returns aren't modelled"
            : null;
        if (reason is not null)
        {
            throw new NotVerifiedException(reason, site);
        }

        if (Method.Parameters.Any(static p => p.Type.TypeKind == TypeKind.Error) || Method.ReturnType.TypeKind == TypeKind.Error)
        {
            throw new IncompleteCodeException();
        }

        if (member.Of(ClauseRole.Unknown).FirstOrDefault() is { } unknown)
        {
            throw new NotVerifiedException("a clause of its contract isn't a single Contract call", unknown.Clause.Site);
        }
    }

    /// <summary>Declares the entry state and assumes the invariants and preconditions in it.</summary>
    private void Enter(SyntaxNode site)
    {
        translator.Environment = new Frame(this, entry, entry);
        foreach (StateVariable variable in verified.Variables)
        {
            Input(variable.Symbol, variable.Name, variable.Type);
        }

        foreach (IParameterSymbol parameter in Method.Parameters)
        {
            // An unsupported type matters only if the body or the contract uses the parameter.
            Input(parameter, parameter.Name, parameter.Type);
            arguments.Add(entry.Values.TryGetValue(parameter, out string? value) ? value : string.Empty);
        }

        foreach (AppliedClause clause in verified.Invariants)
        {
            Assume(clause, "entry: invariant", new Frame(this, entry, entry), path: null);
        }

        foreach (AppliedClause clause in member.Of(ClauseRole.Requires))
        {
            Assume(clause, "entry: requires", new Frame(this, entry, entry) { Arguments = arguments }, path: null);
        }

        void Input(ISymbol symbol, string name, ITypeSymbol type)
        {
            if (type.TypeKind == TypeKind.Error)
            {
                throw new IncompleteCodeException();
            }

            try
            {
                string sort = translator.SortOf(type);
                variables[symbol] = (name, sort);
                entry.Values[symbol] = script.Declare(name, sort);
            }
            catch (UntranslatableException)
            {
                // Floating point: reading it reports the reason.
            }
        }
    }

    // Statements. Each returns the state after it, or null when control never gets there.

    private State? Execute(IReadOnlyList<IOperation> statements, State state)
    {
        for (int i = 0; i < statements.Count; i++)
        {
            State? next;
            if (LoopStart(statements[i]) is { } start)
            {
                next = While(start, i + 1 < statements.Count ? statements[i + 1] : null, state);
                i++;
            }
            else
            {
                next = Execute(statements[i], state);
            }

            if (next is null)
            {
                return null;
            }

            state = next;
        }

        return state;
    }

    private State? Execute(IOperation statement, State state)
    {
        verified.CancellationToken.ThrowIfCancellationRequested();
        switch (statement)
        {
            case IBlockOperation block:
                return Execute(block.Operations, state);
            case IEmptyOperation:
                return state;
            case IVariableDeclarationGroupOperation group:
                foreach (IVariableDeclaratorOperation declarator in group.Declarations.SelectMany(static d => d.Declarators))
                {
                    Declare(declarator, state);
                }

                return state;
            case IExpressionStatementOperation expression when Unwrap(expression.Operation) is IThrowOperation thrown:
                Throw(thrown, state);
                return null;
            case IExpressionStatementOperation { Operation: IInvocationOperation { TargetMethod.Name: "Run" } run } when IsLoopContract(run.TargetMethod.ContainingType):
                return RunChain(run, state);
            case IExpressionStatementOperation expression:
                Evaluate(expression.Operation, state);
                return state;
            case IThrowOperation thrown:
                Throw(thrown, state);
                return null;
            case IReturnOperation { Kind: OperationKind.Return } returned:
                if (inLambda)
                {
                    return returned is { IsImplicit: true, ReturnedValue: null }
                        ? state
                        : throw new NotVerifiedException("return inside a loop lambda isn't modelled", returned.Syntax);
                }

                if (returned.ReturnedValue is { } value && Unwrap(value) is IThrowOperation thrownValue)
                {
                    Throw(thrownValue, state);
                    return null;
                }

                Return(state, returned.ReturnedValue is { } result ? Evaluate(result, state) : null, returned.ReturnedValue?.Type, returned.Syntax);
                return null;
            case IConditionalOperation conditional:
                return If(conditional, state);
            case ILoopOperation loop:
                throw new NotVerifiedException("a loop needs a Dbc.Loop contract: a while loop right after Dbc.Loop()…Start() that ends with Step(), or a Run() chain", loop.Syntax);
            default:
                throw Unsupported(statement);
        }
    }

    private State? If(IConditionalOperation conditional, State state)
    {
        string condition = Evaluate(conditional.Condition, state)!;
        string text = SmtLibGenerator.OneLine(conditional.Condition.Syntax.ToString());
        State whenTrue = Branch(state, condition, text);
        State whenFalse = Branch(state, $"(not {condition})", $"!({text})");
        string? truePath = whenTrue.Path;
        string? falsePath = whenFalse.Path;
        State? afterTrue = Execute(conditional.WhenTrue, whenTrue);
        State? afterFalse = conditional.WhenFalse is { } otherwise ? Execute(otherwise, whenFalse) : whenFalse;
        if (afterTrue is null || afterFalse is null)
        {
            return afterTrue ?? afterFalse;
        }

        // Join: both paths go on here. The branch conditions exclude each other, so one path selects every value.
        var joined = new State(state) { Values = new Dictionary<ISymbol, string>(SymbolEqualityComparer.Default) };
        if (afterTrue.Path != truePath || afterFalse.Path != falsePath)
        {
            joined.Path = script.Define("path", "Bool", $"(or {afterTrue.Path} {afterFalse.Path})");
        }

        foreach (KeyValuePair<ISymbol, string> value in afterTrue.Values)
        {
            if (afterFalse.Values.TryGetValue(value.Key, out string? other))
            {
                joined.Values[value.Key] = value.Value == other
                    ? other
                    : script.Define(variables[value.Key].Name, variables[value.Key].Sort, $"(ite {afterTrue.Path} {value.Value} {other})");
            }
        }

        joined.Heap = afterTrue.Heap == afterFalse.Heap ? afterTrue.Heap : ++states;
        joined.Memory = afterTrue.Memory == afterFalse.Memory ? afterTrue.Memory : ++states;
        return joined;
    }

    private State Branch(State state, string condition, string text) => new(state)
    {
        Path = script.Define("path", "Bool", state.Path is null ? condition : $"(and {state.Path} {condition})"),
        Conditions = state.Conditions.Add(text),
    };

    private void Declare(IVariableDeclaratorOperation declarator, State state)
    {
        ILocalSymbol local = declarator.Symbol;
        if (local.IsRef || local.IsUsing)
        {
            throw new NotVerifiedException("ref and using locals aren't modelled", declarator.Syntax);
        }

        if (local.IsConst)
        {
            return;
        }

        string sort = Translating(declarator, () => translator.SortOf(local.Type));
        variables[local] = (local.Name, sort);
        IOperation? initializer = (declarator.Initializer ?? (declarator.Parent as IVariableDeclarationOperation)?.Initializer)?.Value;
        state.Values[local] = initializer is null
            ? script.Declare(local.Name, sort)
            : script.Define(local.Name, sort, Evaluate(initializer, state) ?? throw Unsupported(initializer));
    }

    // Exits.

    private void Return(State state, string? result, ITypeSymbol? type, SyntaxNode? site)
    {
        CheckPurity(state);
        string place = $"{(site is null ? "at the end" : $"returning at {VcBuilder.Where(site)}")}{PathOf(state)}";
        var frame = new Frame(this, state, entry) { Arguments = arguments, ReturnValue = result, ReturnSort = result is null ? null : translator.SortOf(type) };
        foreach (AppliedClause clause in member.Of(ClauseRole.Ensures))
        {
            Prove(clause, "postcondition", frame, state, place);
        }

        ProveInvariants(state, "invariant", place);
    }

    private void Throw(IThrowOperation thrown, State state)
    {
        if (thrown.Exception is null || Unwrap(thrown.Exception) is not IObjectCreationOperation { Initializer: null } creation)
        {
            throw new NotVerifiedException("only throw new E(...) is modelled", thrown.Syntax);
        }

        foreach (IOperation operation in creation.Arguments.SelectMany(static a => a.Value.DescendantsAndSelf()))
        {
            if (operation is IAssignmentOperation or IIncrementOrDecrementOperation or IAnonymousFunctionOperation or IObjectCreationOperation or IAwaitOperation
                || (operation is IInvocationOperation call && (!verified.IsPure(call.TargetMethod) || call.TargetMethod.MethodKind == MethodKind.DelegateInvoke)))
            {
                throw new NotVerifiedException("an argument of the exception may have side effects", operation.Syntax);
            }
        }

        ThrowExit(state, creation.Type!, exact: true, $"throwing {creation.Type!.Name} at {VcBuilder.Where(thrown.Syntax)}{PathOf(state)}");
    }

    private void ThrowExit(State state, ITypeSymbol exception, bool exact, string place)
    {
        CheckPurity(state);
        var frame = new Frame(this, state, entry) { Arguments = arguments };
        foreach (AppliedClause clause in member.Of(ClauseRole.EnsuresOnThrow))
        {
            // A declared exception type also stands for the types derived from it.
            if (clause.Clause.Exception is { } declared && (DerivesFrom(exception, declared) || (!exact && DerivesFrom(declared, exception))))
            {
                Prove(clause, "throw postcondition", frame, state, place);
            }
        }

        ProveInvariants(state, "invariant on throw", place);
    }

    /// <summary>The next member assumes the invariants, so they must hold wherever this one hands over control.</summary>
    private void ProveInvariants(State state, string kind, string place)
    {
        if (!Changed(state))
        {
            return;
        }

        foreach (AppliedClause clause in verified.Invariants)
        {
            Prove(clause, kind, new Frame(this, state, entry), state, place);
        }
    }

    /// <summary>Clauses and other bodies read getters and <c>[Pure]</c> members as functions of the state, so they must leave it alone.</summary>
    private void CheckPurity(State state)
    {
        if (Changed(state) && verified.IsPure(Method))
        {
            throw new NotVerifiedException("a getter or [Pure] member changes the object's state", Method.DeclaringSyntaxReferences[0].GetSyntax(verified.CancellationToken));
        }
    }

    private bool Changed(State state) => state.Heap != entry.Heap || state.Memory != entry.Memory;

    // Expressions. Calls on this, assignments and ++/-- are allowed only as a whole statement, initializer, assigned or
    // returned value, or condition; anywhere deeper the fragment check rejects them.

    private string? Evaluate(IOperation operation, State state)
    {
        switch (operation)
        {
            case IParenthesizedOperation parenthesized:
                return Evaluate(parenthesized.Operand, state);
            case ISimpleAssignmentOperation { IsRef: false } assignment:
                string? assigned = Evaluate(assignment.Value, state) ?? throw Unsupported(assignment.Value);
                return assignment.Target is IDiscardOperation ? assigned : Assign(state, Target(assignment.Target, state), assigned);
            case ICompoundAssignmentOperation compound:
                return Compound(compound, state);
            case IIncrementOrDecrementOperation increment:
                ISymbol counter = Target(increment.Target, state);
                string before = state.Values[counter];
                if (increment.OperatorMethod is { } method && !IsBuiltIn(method) || variables[counter].Sort is not ("Int" or "Real"))
                {
                    throw Unsupported(increment);
                }

                string one = variables[counter].Sort == "Real" ? "1.0" : "1";
                string after = Assign(state, counter, $"({(increment.Kind == OperationKind.Increment ? "+" : "-")} {before} {one})");
                return increment.IsPostfix ? before : after;
            case IInvocationOperation { TargetMethod: { IsStatic: true } check } call when SymbolEqualityComparer.Default.Equals(check.ContainingType, verified.Index.Symbols.Dbc):
                InlineCheck(call, state);
                return null;
            case IInvocationOperation { Instance: { } instance } call when IsThis(instance) && !(instance.Syntax is BaseExpressionSyntax && (call.TargetMethod.IsVirtual || call.TargetMethod.IsOverride)):
                IMethodSymbol target = verified.Implementation(call.TargetMethod, NoTypes) as IMethodSymbol ?? call.TargetMethod;
                bool pure = verified.IsPure(target) || verified.IsPure(call.TargetMethod);
                if (verified.Find(target) is { } callee && (!pure || callee.Clauses.Count > 0))
                {
                    return ModularCall(call, target, callee, pure, state);
                }

                return pure
                    ? Pure(call, state)
                    : throw new NotVerifiedException($"call to {target.Name}, which has no contract to replace it with: it is neither [Pure] nor a member of an opted-in interface", call.Syntax);
            case IConversionOperation conversion when Effectful(conversion.Operand):
                string operand = Evaluate(conversion.Operand, state) ?? throw Unsupported(conversion.Operand);
                return Translating(conversion, () =>
                {
                    translator.Environment!.Check(conversion);
                    return translator.Convert(operand, conversion.Operand.Type, conversion.Type);
                });
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } not when Effectful(not.Operand):
                return $"(not {Evaluate(not.Operand, state) ?? throw Unsupported(not.Operand)})";
            default:
                return Pure(operation, state);
        }
    }

    private static bool Effectful(IOperation operation) => operation switch
    {
        IParenthesizedOperation parenthesized => Effectful(parenthesized.Operand),
        IConversionOperation conversion => Effectful(conversion.Operand),
        IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } not => Effectful(not.Operand),
        IInvocationOperation { Instance: not null } or IAssignmentOperation or IIncrementOrDecrementOperation => true,
        _ => false,
    };

    /// <summary>A side-effect-free expression of the fragment, as a term over the current state.</summary>
    private string Pure(IOperation operation, State state) => Translate(operation, new Frame(this, state, state) { InBody = true });

    private string Compound(ICompoundAssignmentOperation compound, State state)
    {
        ISymbol target = Target(compound.Target, state);
        string left = state.Values[target];
        string right = Evaluate(compound.Value, state) ?? throw Unsupported(compound.Value);
        string sort = variables[target].Sort;
        object? constant = compound.Value.ConstantValue.Value;
        bool linear = compound.OperatorKind switch
        {
            BinaryOperatorKind.Multiply => constant is not null,
            BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder => constant is not null && !IsZero(constant),
            _ => true,
        };
        if (!linear)
        {
            throw new NotVerifiedException("nonlinear arithmetic: only constant factors and non-zero constant divisors are supported", compound.Syntax);
        }

        string value = Translating(compound, () =>
            compound.OperatorMethod is { } method && !IsBuiltIn(method) ? throw new UntranslatableException("a user-defined operator")
            : translator.SortOf(compound.Value.Type) != sort ? throw new UntranslatableException("a compound assignment that converts its target")
            : SmtTranslator.Binary(compound.OperatorKind, left, right, sort, sort, constant));
        return Assign(state, target, value);
    }

    private static bool IsZero(object constant) => Convert.ToDecimal(constant is char ch ? (int)ch : constant, System.Globalization.CultureInfo.InvariantCulture) == 0;

    /// <summary>The local, parameter, field of <c>this</c> or auto-property of <c>this</c> that is assigned.</summary>
    private ISymbol Target(IOperation target, State state)
    {
        ISymbol? symbol = target switch
        {
            ILocalReferenceOperation local => local.Local,
            IParameterReferenceOperation parameter => parameter.Parameter,
            IFieldReferenceOperation { Instance: { } instance } field when IsThis(instance) => field.Field,
            IPropertyReferenceOperation { Instance: { } instance } property when IsThis(instance) && instance!.Syntax is not BaseExpressionSyntax => verified.Implementation(property.Property, NoTypes),
            _ => null,
        };
        return symbol is not null && state.Values.ContainsKey(symbol)
            ? symbol
            : throw new NotVerifiedException("only locals, parameters, and fields and auto-properties of this can be assigned", target.Syntax);
    }

    private string Assign(State state, ISymbol target, string value)
    {
        (string name, string sort) = variables[target];
        string version = script.Define(name, sort, value);
        state.Values[target] = version;
        if (IsState(target))
        {
            state.Heap = ++states;
        }

        return version;
    }

    private bool IsState(ISymbol symbol) => verified.Variables.Any(v => SymbolEqualityComparer.Default.Equals(v.Symbol, symbol));

    private void InlineCheck(IInvocationOperation call, State state)
    {
        string name = call.TargetMethod.Name;
        if (name is not ("Requires" or "Ensures" or "Assert" or "Assume" or "Invariant"))
        {
            throw Unsupported(call);
        }

        IOperation condition = FragmentWalker.Argument(call, 0);
        string term = Pure(condition, state);
        string text = $"Dbc.{name}: {SmtLibGenerator.OneLine(condition.Syntax.ToString())} [{VcBuilder.Where(call.Syntax)}]";
        if (name != "Assume")
        {
            script.Prove(state.Path, term, $"inline check, {text}{PathOf(state)}");
        }

        // Later code runs only if the check passed.
        script.Assume(state.Path, term, (name == "Assume" ? "assumed, " : "checked, ") + text);
    }

    /// <summary>Replaces a call on <c>this</c> by the callee's contract.</summary>
    private string? ModularCall(IInvocationOperation call, IMethodSymbol target, VerifiedMember callee, bool pure, State state)
    {
        if (target.IsGenericMethod || target.Parameters.Any(static p => p.RefKind != RefKind.None) || target.ReturnType.ToDisplayString().StartsWith("System.Threading.Tasks.", StringComparison.Ordinal))
        {
            throw new NotVerifiedException($"call to {target.Name}: generic and asynchronous members and ref, out and in parameters aren't modelled", call.Syntax);
        }

        if (callee.Of(ClauseRole.Unknown).FirstOrDefault() is { } unknown)
        {
            throw new NotVerifiedException($"call to {target.Name}, whose contract has a clause that isn't a single Contract call", unknown.Clause.Site);
        }

        string[] values = call.Arguments.OrderBy(static a => a.Parameter?.Ordinal ?? 0).Select(a => Pure(a.Value, state)).ToArray();
        string place = $"calling {target.Name} at {VcBuilder.Where(call.Syntax)}{PathOf(state)}";
        var before = new State(state);
        foreach (AppliedClause clause in callee.Of(ClauseRole.Requires))
        {
            Prove(clause, "callee precondition", new Frame(this, before, before) { Arguments = values }, before, place);
        }

        ProveInvariants(before, "invariant before a call", place);
        Callees.Add(target);
        if (!pure)
        {
            Havoc(state, verified.Variables.Where(static v => !v.ReadOnly).Select(static v => v.Symbol), memory: true);
        }

        foreach (ITypeSymbol exception in callee.Of(ClauseRole.EnsuresOnThrow).Select(static c => c.Clause.Exception).OfType<ITypeSymbol>().Distinct<ITypeSymbol>(SymbolEqualityComparer.Default).ToList())
        {
            State thrown = Branch(before, script.Declare($"{target.Name} throws {exception.Name}", "Bool"), $"{target.Name} throws {exception.Name}");
            if (!pure)
            {
                Havoc(thrown, verified.Variables.Where(static v => !v.ReadOnly).Select(static v => v.Symbol), memory: true);
            }

            foreach (AppliedClause clause in callee.Of(ClauseRole.EnsuresOnThrow).Where(c => DerivesFrom(exception, c.Clause.Exception)))
            {
                Assume(clause, $"{target.Name} ensures on throw", new Frame(this, thrown, before) { Arguments = values }, thrown.Path);
            }

            AssumeInvariants(thrown, target.Name);
            ThrowExit(thrown, exception, exact: false, $"{exception.Name} from {target.Name} at {VcBuilder.Where(call.Syntax)}{PathOf(thrown)}");
        }

        string? sort = target.ReturnsVoid ? null : Translating(call, () => translator.SortOf(target.ReturnType));
        string? result = sort is null ? null : pure ? Translate(call, new Frame(this, state, state)) : script.Declare($"result of {target.Name}", sort);
        foreach (AppliedClause clause in callee.Of(ClauseRole.Ensures))
        {
            Assume(clause, $"{target.Name} ensures", new Frame(this, state, before) { Arguments = values, ReturnValue = result, ReturnSort = sort }, state.Path);
        }

        if (!pure)
        {
            AssumeInvariants(state, target.Name);
        }

        return result;
    }

    private void AssumeInvariants(State state, string callee)
    {
        foreach (AppliedClause clause in verified.Invariants)
        {
            Assume(clause, $"{callee} keeps the invariant", new Frame(this, state, state), state.Path);
        }
    }

    /// <summary>Forgets the values of variables, and with <paramref name="memory"/> everything known about other objects.</summary>
    private void Havoc(State state, IEnumerable<ISymbol> symbols, bool memory)
    {
        bool heap = memory;
        foreach (ISymbol symbol in symbols.Where(state.Values.ContainsKey).ToList())
        {
            state.Values[symbol] = script.Declare(variables[symbol].Name, variables[symbol].Sort);
            heap |= IsState(symbol);
        }

        if (heap)
        {
            state.Heap = ++states;
        }

        if (memory)
        {
            state.Memory = ++states;
        }
    }

    // Loops: the invariants hold on entry, and one iteration from any state that satisfies them and the guard keeps them
    // and decreases the variant. After the loop only the invariants and the negated guard are known.

    private bool IsLoopContract(ITypeSymbol? type) =>
        type is not null && SymbolEqualityComparer.Default.Equals(type, verified.Index.Compilation.GetTypeByMetadataName("ContractCheck.LoopContract"));

    /// <summary>The declarator of <c>var loop = Dbc.Loop()…Start();</c>, or null for other statements.</summary>
    private IVariableDeclaratorOperation? LoopStart(IOperation statement)
    {
        IVariableDeclaratorOperation[] declarators = statement is IVariableDeclarationGroupOperation group ? group.Declarations.SelectMany(static d => d.Declarators).ToArray() : [];
        return declarators.Length == 1 && IsLoopContract(declarators[0].Symbol.Type) ? declarators[0] : null;
    }

    private State While(IVariableDeclaratorOperation declarator, IOperation? next, State state)
    {
        IOperation? initializer = (declarator.Initializer ?? (declarator.Parent as IVariableDeclarationOperation)?.Initializer)?.Value;
        if (initializer is not IInvocationOperation { TargetMethod.Name: "Start" } start)
        {
            throw new NotVerifiedException("a loop contract must be one Dbc.Loop()…Start() chain", declarator.Syntax);
        }

        if (next is not IWhileLoopOperation { ConditionIsTop: true, ConditionIsUntil: false, Condition: { } condition, Body: IBlockOperation body } loop
            || body.Operations.LastOrDefault() is not IExpressionStatementOperation { Operation: IInvocationOperation { TargetMethod.Name: "Step", Instance: ILocalReferenceOperation stepped } }
            || !SymbolEqualityComparer.Default.Equals(stepped.Local, declarator.Symbol))
        {
            throw new NotVerifiedException("Start() must be followed by a while loop whose last statement is Step()", (next ?? declarator).Syntax);
        }

        LoopClauses clauses = Clauses(start, "Invariant", "Variant", "From");
        IOperation[] iteration = body.Operations.Take(body.Operations.Length - 1).ToArray();
        return Loop(clauses, condition, negated: false, iteration, s => Execute(iteration, s), loop.Syntax, state);
    }

    private State RunChain(IInvocationOperation run, State state)
    {
        LoopClauses clauses = Clauses(run, "Invariant", "Variant", "From", "Until", "Body");
        if (clauses.Until is null || clauses.Body is null)
        {
            throw new NotVerifiedException("Run() needs Until and Body in the same chain", run.Syntax);
        }

        IBlockOperation body = clauses.Body;
        return Loop(clauses, clauses.Until, negated: true, [body], s => InLambda(body, s), run.Syntax, state);
    }

    private State? InLambda(IBlockOperation body, State state)
    {
        bool outer = inLambda;
        inLambda = true;
        try
        {
            return Execute(body.Operations, state);
        }
        finally
        {
            inLambda = outer;
        }
    }

    private State Loop(LoopClauses clauses, IOperation condition, bool negated, IOperation[] iteration, Func<State, State?> execute, SyntaxNode site, State state)
    {
        if (clauses.From is { } from)
        {
            state = InLambda(from, state) ?? throw new NotVerifiedException("the loop's From always throws", from.Syntax);
        }

        string where = $"loop at {VcBuilder.Where(site)}";
        ProveLoop(clauses, state, "loop entry", where);
        if (clauses.Variant is { } entryVariant)
        {
            script.Prove(state.Path, $"(>= {Pure(entryVariant, state)} 0)", $"variant is not negative on entry: {Text(entryVariant)}; {where}{PathOf(state)}");
        }

        (List<ISymbol> assigned, bool calls) = Assigned(iteration);
        var head = new State(state);
        Havoc(head, assigned, calls);
        foreach (IOperation invariant in clauses.Invariants)
        {
            script.Assume(head.Path, Pure(invariant, head), $"{where}, any iteration: {Text(invariant)}");
        }

        string? before = null;
        if (clauses.Variant is { } variant)
        {
            before = script.Define("variant", "Int", Pure(variant, head));
            script.Assume(head.Path, $"(>= {before} 0)", $"{where}, any iteration: the variant is not negative");
        }
        else
        {
            script.Comment($"{where} has no variant: its termination isn't checked");
        }

        string guard = Pure(condition, head);
        string text = Text(condition);
        if (negated)
        {
            guard = $"(not {guard})";
        }

        State inside = Branch(head, guard, negated ? $"!({text})" : text);
        State after = Branch(head, $"(not {guard})", negated ? text : $"!({text})");
        if (execute(inside) is { } end)
        {
            ProveLoop(clauses, end, "loop preservation", where);
            if (clauses.Variant is { } decreasing)
            {
                string value = script.Define("variant", "Int", Pure(decreasing, end));
                script.Prove(end.Path, $"(>= {value} 0)", $"variant is not negative after an iteration: {Text(decreasing)}; {where}{PathOf(end)}");
                script.Prove(end.Path, $"(< {value} {before})", $"variant decreases: {Text(decreasing)}; {where}{PathOf(end)}");
            }
        }

        return after;
    }

    private void ProveLoop(LoopClauses clauses, State state, string kind, string where)
    {
        foreach (IOperation invariant in clauses.Invariants)
        {
            script.Prove(state.Path, Pure(invariant, state), $"{kind}: {Text(invariant)}; {where}{PathOf(state)}");
        }
    }

    /// <summary>Every variable an iteration may assign, and whether it calls a member that may change any field.</summary>
    private (List<ISymbol> Assigned, bool Calls) Assigned(IOperation[] iteration)
    {
        var assigned = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        bool calls = false;
        foreach (IOperation operation in iteration.SelectMany(static i => i.DescendantsAndSelf()))
        {
            IOperation? target = operation switch
            {
                IAssignmentOperation assignment => assignment.Target,
                IIncrementOrDecrementOperation increment => increment.Target,
                _ => null,
            };
            ISymbol? symbol = target switch
            {
                ILocalReferenceOperation local => local.Local,
                IParameterReferenceOperation parameter => parameter.Parameter,
                IFieldReferenceOperation field => field.Field,
                IPropertyReferenceOperation property => verified.Implementation(property.Property, NoTypes),
                _ => null,
            };
            if (symbol is not null)
            {
                assigned.Add(symbol);
            }

            if (operation is IInvocationOperation { Instance: { } instance } call && IsThis(instance))
            {
                calls |= !verified.IsPure(call.TargetMethod);
            }
        }

        if (calls)
        {
            assigned.UnionWith(verified.Variables.Where(static v => !v.ReadOnly).Select(static v => v.Symbol));
        }

        // In declaration order, so the script doesn't depend on hashing.
        return (variables.Keys.Where(assigned.Contains).ToList(), calls);
    }

    private LoopClauses Clauses(IInvocationOperation terminal, params string[] allowed)
    {
        var clauses = new LoopClauses();
        IOperation? current = terminal.Instance;
        while (current is IInvocationOperation call)
        {
            string name = call.TargetMethod.Name;
            if (name == "Loop" && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, verified.Index.Symbols.Dbc))
            {
                clauses.Invariants.Reverse();
                return clauses;
            }

            if (!IsLoopContract(call.TargetMethod.ContainingType) || !allowed.Contains(name))
            {
                break;
            }

            IOperation argument = FragmentWalker.Argument(call, 0);
            switch (name)
            {
                case "From":
                    clauses.From = LambdaBlock(argument);
                    break;
                case "Body":
                    clauses.Body = LambdaBlock(argument);
                    break;
                default:
                    IOperation clause = FragmentWalker.Body(argument) ?? throw new NotVerifiedException("a loop clause must be a single expression", argument.Syntax);
                    switch (name)
                    {
                        case "Invariant":
                            clauses.Invariants.Add(clause);
                            break;
                        case "Variant":
                            clauses.Variant = clause;
                            break;
                        default:
                            clauses.Until = clause;
                            break;
                    }

                    break;
            }

            current = call.Instance;
        }

        throw new NotVerifiedException("a loop contract must be one chain that starts with Dbc.Loop()", terminal.Syntax);
    }

    private static IBlockOperation LambdaBlock(IOperation argument)
    {
        while (argument is IConversionOperation or IDelegateCreationOperation)
        {
            argument = argument is IConversionOperation conversion ? conversion.Operand : ((IDelegateCreationOperation)argument).Target;
        }

        return argument is IAnonymousFunctionOperation { Symbol.IsAsync: false } lambda ? lambda.Body : throw new NotVerifiedException("From and Body must be lambdas", argument.Syntax);
    }

    // Clauses.

    /// <summary>A hypothesis; one that can't be translated is left out, which can only make fewer conditions provable.</summary>
    private void Assume(AppliedClause clause, string kind, Frame frame, string? path)
    {
        string text = $"{kind}: {clause.Clause.Text} [{VcBuilder.Where(clause.Clause.Site)}]";
        try
        {
            script.Assume(path, Translate(clause, frame), text);
        }
        catch (NotVerifiedException exception)
        {
            script.Comment($"left out, {text}: {exception.Message}");
        }
    }

    private void Prove(AppliedClause clause, string kind, Frame frame, State state, string place)
    {
        try
        {
            script.Prove(state.Path, Translate(clause, frame), $"{kind}: {clause.Clause.Text} [{VcBuilder.Where(clause.Clause.Site)}]; {place}");
        }
        catch (NotVerifiedException exception)
        {
            throw new NotVerifiedException($"{kind} can't be proven: {exception.Message}", clause.Clause.Site);
        }
    }

    private string Translate(AppliedClause clause, Frame frame) => clause.Clause.Condition is { } condition
        ? Translate(condition, new Frame(frame) { Applied = clause })
        : throw new NotVerifiedException("it isn't a single contract call", clause.Clause.Site);

    private string Translate(IOperation operation, Frame frame)
    {
        problem = null;
        if (operation.Type?.SpecialType == SpecialType.System_Boolean)
        {
            walker.Clause(operation);
        }
        else
        {
            walker.LoopVariant(operation);
        }

        if (problem is not null)
        {
            throw new NotVerifiedException(problem, operation.Syntax);
        }

        ISmtEnvironment? outer = translator.Environment;
        translator.Environment = frame;
        try
        {
            return Translating(operation, () => translator.Translate(operation, old: false));
        }
        finally
        {
            translator.Environment = outer;
        }
    }

    private static string Translating(IOperation operation, Func<string> translate)
    {
        try
        {
            return translate();
        }
        catch (UntranslatableException exception)
        {
            throw new NotVerifiedException($"{SmtLibGenerator.OneLine(operation.Syntax.ToString())}: {exception.Message}", operation.Syntax);
        }
    }

    // Helpers.

    private static readonly Dictionary<ITypeParameterSymbol, ITypeSymbol> NoTypes = new(SymbolEqualityComparer.Default);

    private static string Text(IOperation operation) => SmtLibGenerator.OneLine(operation.Syntax.ToString());

    private static string PathOf(State state) => state.Conditions.Count == 0 ? string.Empty : $"; path: {string.Join(" && ", state.Conditions)}";

    private static bool DerivesFrom(ITypeSymbol type, ITypeSymbol? ancestor)
    {
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBuiltIn(IMethodSymbol method) => method.ContainingType is { } type && (type.SpecialType == SpecialType.System_String || PurityRules.IsPrimitive(type));

    private static IOperation Unwrap(IOperation operation)
    {
        while (operation is IParenthesizedOperation or IConversionOperation { OperatorMethod: null })
        {
            operation = operation is IParenthesizedOperation parenthesized ? parenthesized.Operand : ((IConversionOperation)operation).Operand;
        }

        return operation;
    }

    private static bool IsThis(IOperation? instance) => instance is not null && Unwrap(instance) is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance };

    private static NotVerifiedException Unsupported(IOperation operation) => new($"{SmtLibGenerator.OneLine(FirstLine(operation.Syntax))}: {operation.Kind} isn't modelled", operation.Syntax);

    private static string FirstLine(SyntaxNode node) => node.ToString().Split('\n')[0];

    private sealed class LoopClauses
    {
        public List<IOperation> Invariants { get; } = new();

        public IOperation? Variant { get; set; }

        public IOperation? Until { get; set; }

        public IBlockOperation? From { get; set; }

        public IBlockOperation? Body { get; set; }
    }

    /// <summary>The variables at one point of one path.</summary>
    private sealed class State
    {
        public State()
        {
        }

        public State(State other)
        {
            Values = new Dictionary<ISymbol, string>(other.Values, SymbolEqualityComparer.Default);
            Heap = other.Heap;
            Memory = other.Memory;
            Path = other.Path;
            Conditions = other.Conditions;
        }

        public Dictionary<ISymbol, string> Values { get; set; } = new(SymbolEqualityComparer.Default);

        /// <summary>Changes with every assignment to the object's state and every call that may change anything.</summary>
        public int Heap { get; set; }

        /// <summary>Changes only with calls: bodies that write arrays aren't modelled.</summary>
        public int Memory { get; set; }

        /// <summary>The symbol of the condition under which execution gets here; null for always.</summary>
        public string? Path { get; set; }

        /// <summary>The branch conditions taken, as written.</summary>
        public ImmutableList<string> Conditions { get; set; } = ImmutableList<string>.Empty;
    }

    /// <summary>Reads parameters, locals and members of the object in one state (and in <c>OldValue</c>, in an earlier one).</summary>
    private sealed class Frame : ISmtEnvironment
    {
        private readonly SymbolicExecutor executor;
        private readonly State now;
        private readonly State old;

        public Frame(SymbolicExecutor executor, State now, State old)
        {
            this.executor = executor;
            this.now = now;
            this.old = old;
        }

        public Frame(Frame other)
            : this(other.executor, other.now, other.old)
        {
            Arguments = other.Arguments;
            ReturnValue = other.ReturnValue;
            ReturnSort = other.ReturnSort;
            InBody = other.InBody;
        }

        /// <summary>The clause being translated, or null for code of the class.</summary>
        public AppliedClause? Applied { get; set; }

        /// <summary>The values of the clause's member parameters.</summary>
        public IReadOnlyList<string> Arguments { get; set; } = [];

        /// <summary>The parameters of an inlined member.</summary>
        public Dictionary<ISymbol, string>? Inlined { get; set; }

        public string? ReturnValue { get; set; }

        public string? ReturnSort { get; set; }

        /// <summary>Whether this is executed code, where reading a member that has preconditions would need a proof.</summary>
        public bool InBody { get; set; }

        public string Parameter(IParameterSymbol parameter)
        {
            if (Ordinal(parameter) is { } ordinal)
            {
                return ordinal == 0
                    ? executor.translator.Convert(Receiver(), executor.verified.Type, parameter.Type)
                    : ordinal <= Arguments.Count && Arguments[ordinal - 1].Length > 0 ? Arguments[ordinal - 1] : throw new UntranslatableException($"parameter {parameter.Name} has a type that isn't modelled");
            }

            return Inlined is not null && Inlined.TryGetValue(parameter, out string? argument) ? argument
                : now.Values.TryGetValue(parameter, out string? value) ? value
                : throw new UntranslatableException($"parameter {parameter.Name} isn't modelled here");
        }

        public string Local(ILocalReferenceOperation local) =>
            now.Values.TryGetValue(local.Local, out string? value) ? value : throw new UntranslatableException($"{local.Local.Name} isn't modelled here");

        public string This(IInstanceReferenceOperation instance) => IsThis(instance) && Applied?.Clause.Contract is null
            ? Receiver()
            : throw new UntranslatableException("a reference to the contract class or an object under construction");

        public string Result(string sort) => ReturnValue is null ? throw new UntranslatableException("Contract.Result where nothing is returned")
            : sort != ReturnSort ? throw new UntranslatableException($"Contract.Result of sort {sort}, but the member returns {ReturnSort}")
            : ReturnValue;

        /// <remarks>Marked apart from the versions of variables: a field of this is a variable, the same field of another object a function.</remarks>
        public string Version(Stability stability, bool entry) => stability switch
        {
            Stability.Immutable => string.Empty,
            Stability.Memory => $"@s{(entry ? old : now).Memory}",
            _ => $"@s{(entry ? old : now).Heap}",
        };

        public ITypeSymbol Map(ITypeSymbol type) => Applied is null ? type : executor.verified.Map(type, Applied.Types);

        public string? Member(IOperation operation, bool entry)
        {
            RejectBaseCall(operation);
            switch (operation)
            {
                case IFieldReferenceOperation { Instance: { } instance } field when IsReceiver(instance):
                    return (entry ? old : now).Values.TryGetValue(field.Field, out string? value) ? value
                        : field.Field.AssociatedSymbol is { } owner && (entry ? old : now).Values.TryGetValue(owner, out value) ? value
                        : throw new UntranslatableException($"field {field.Field.Name} has a type or a declaring class that isn't modelled");
                case IPropertyReferenceOperation { Instance: { } instance } property when IsReceiver(instance):
                    return Read(property, entry);
                case IInvocationOperation { Instance: { } instance } call when IsReceiver(instance):
                    Check(call);
                    IMethodSymbol target = executor.verified.Implementation(call.TargetMethod, Types) as IMethodSymbol ?? call.TargetMethod;
                    if (!executor.verified.IsPure(target) && !executor.verified.IsPure(call.TargetMethod))
                    {
                        throw new UntranslatableException($"call to {target.Name}, which isn't known to be pure, inside an expression; give it its own statement");
                    }

                    return Call(target, call.Arguments, call.Type, entry);
                default:
                    return null;
            }
        }

        public void Check(IOperation operation)
        {
            string? reason = operation switch
            {
                IInvocationOperation { TargetMethod.MethodKind: MethodKind.DelegateInvoke } => "calling a delegate may change anything",
                IInvocationOperation call when call.Arguments.Any(static a => a.Parameter is { RefKind: not RefKind.None }) => "a call with ref, out or in arguments",
                IInvocationOperation call when IsVolatile(call.TargetMethod) => $"{call.TargetMethod.Name} differs from call to call",
                IInvocationOperation { TargetMethod: { Name: "Equals", IsStatic: var isStatic, ContainingType: var type } } call
                    when !IsValue((isStatic ? call.Arguments[0].Parameter!.Type : call.Instance?.Type) ?? type) => "Equals of a type that may define its own equality",
                IInvocationOperation { TargetMethod: { Name: "ReferenceEquals", ContainingType.SpecialType: SpecialType.System_Object } } => "ReferenceEquals; compare references with ==",
                IPropertyReferenceOperation property when IsVolatile(property.Property) => $"{property.Property.Name} differs from read to read",
                IBinaryOperation { OperatorMethod: { } method } when !IsBuiltIn(method) => "a user-defined operator",
                IConversionOperation { OperatorMethod: { } method } when !IsBuiltIn(method) => "a user-defined conversion",
                IConversionOperation { Operand: { ConstantValue.HasValue: false, Type: { } from }, Type: { IsReferenceType: true, SpecialType: not SpecialType.System_String } }
                    when from.IsValueType || from.SpecialType == SpecialType.System_String => "boxing or converting a string to a reference type loses its value equality",
                _ => null,
            };
            if (reason is not null)
            {
                throw new UntranslatableException(reason);
            }
        }

        /// <summary><c>base.Member</c> runs another body than the class's own override, which is what the rest of the model means.</summary>
        private static void RejectBaseCall(IOperation operation)
        {
            (IOperation? instance, ISymbol? member) = operation switch
            {
                IPropertyReferenceOperation property => (property.Instance, (ISymbol?)property.Property),
                IInvocationOperation call => (call.Instance, call.TargetMethod),
                _ => (null, null),
            };
            if (instance?.Syntax is BaseExpressionSyntax && (member!.IsVirtual || member.IsOverride))
            {
                throw new UntranslatableException($"base.{member.Name} is virtual");
            }
        }

        private IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol> Types => Applied?.Types ?? NoTypes;

        private static bool IsValue(ITypeSymbol? type) =>
            type is not null && (type.TypeKind == TypeKind.Enum || type.SpecialType == SpecialType.System_String || PurityRules.IsPrimitive(type));

        private static bool IsVolatile(ISymbol symbol)
        {
            string name = $"{symbol.ContainingType.ToDisplayString()}.{symbol.Name}";
            return Volatile.Any(v => v.EndsWith(".", StringComparison.Ordinal) ? name.StartsWith(v, StringComparison.Ordinal) : name == v);
        }

        private int? Ordinal(IParameterSymbol parameter) =>
            Applied is not null
            && parameter.DeclaringSyntaxReferences.FirstOrDefault() is { } declaration
            && Applied.Clause.Parameters.TryGetValue((declaration.SyntaxTree, declaration.Span.Start), out int ordinal)
                ? ordinal
                : null;

        private bool IsReceiver(IOperation? instance) => instance is null ? false : Unwrap(instance) switch
        {
            IInstanceReferenceOperation self => IsThis(self) && Applied?.Clause.Contract is null,
            IParameterReferenceOperation parameter => Ordinal(parameter.Parameter) == 0,
            _ => false,
        };

        private string Receiver() => executor.translator.Const("this", executor.translator.SortOf(executor.verified.Type), SmtTranslator.Global);

        private string Read(IPropertyReferenceOperation read, bool entry)
        {
            State state = entry ? old : now;
            ISymbol? target = executor.verified.Implementation(read.Property, Types);
            if (target is IPropertySymbol property)
            {
                if (property.GetMethod is { } getter && InBody && executor.verified.Find(getter)?.Of(ClauseRole.Requires).Any() == true)
                {
                    throw new UntranslatableException($"{property.Name} has preconditions, which can't be checked when it is read");
                }

                if (state.Values.TryGetValue(property, out string? value))
                {
                    return value;
                }

                if (property.GetMethod is { } accessor && Inline(accessor, read.Arguments, entry) is { } inlined)
                {
                    return inlined;
                }
            }

            string name = read.Property.IsIndexer ? "this[]" : (target ?? read.Property).Name;
            return Opaque($"this.{name}", read.Arguments, read.Type, entry);
        }

        private string Call(IMethodSymbol target, ImmutableArray<IArgumentOperation> arguments, ITypeSymbol? type, bool entry)
        {
            if (InBody && executor.verified.Find(target)?.Of(ClauseRole.Requires).Any() == true)
            {
                throw new UntranslatableException($"{target.Name} has preconditions; call it in its own statement so they can be checked");
            }

            string parameters = string.Join(", ", target.Parameters.Select(p => executor.translator.Display(p.Type)));
            return Inline(target, arguments, entry) ?? Opaque($"this.{target.Name}({parameters})", arguments, type, entry);
        }

        /// <summary>The value of an expression-bodied pure member, or null when its body is a block or not in this project.</summary>
        private string? Inline(IMethodSymbol method, ImmutableArray<IArgumentOperation> arguments, bool entry)
        {
            if (method.IsGenericMethod
                || !SymbolEqualityComparer.Default.Equals(method, method.OriginalDefinition)
                || executor.verified.Index.Body(method, executor.verified.CancellationToken) is not { Operations: { Length: 1 } operations }
                || operations[0] is not IReturnOperation { ReturnedValue: { } value })
            {
                return null;
            }

            if (!executor.inlining.Add(method))
            {
                throw new UntranslatableException($"{method.Name} is recursive");
            }

            try
            {
                var parameters = new Dictionary<ISymbol, string>(SymbolEqualityComparer.Default);
                foreach (IArgumentOperation argument in arguments)
                {
                    parameters[method.Parameters[argument.Parameter!.Ordinal]] = executor.translator.Translate(argument.Value, entry);
                }

                State state = entry ? old : now;
                string? outer = executor.problem;
                try
                {
                    return executor.Translate(value, new Frame(executor, state, state) { Inlined = parameters, InBody = InBody });
                }
                catch (NotVerifiedException exception)
                {
                    throw new UntranslatableException($"in {method.AssociatedSymbol?.Name ?? method.Name}: {exception.Message}");
                }
                finally
                {
                    executor.problem = outer;
                }
            }
            finally
            {
                executor.inlining.Remove(method);
            }
        }

        private string Opaque(string name, ImmutableArray<IArgumentOperation> arguments, ITypeSymbol? type, bool entry)
        {
            IOperation[] ordered = arguments.OrderBy(static a => a.Parameter?.Ordinal ?? 0).Select(static a => a.Value).ToArray();
            return executor.translator.Function(
                name,
                ordered.Select(a => executor.translator.SortOf(a.Type)).ToArray(),
                executor.translator.SortOf(type),
                entry,
                Stability.Heap,
                ordered.Select(a => executor.translator.Translate(a, entry)).ToArray());
        }
    }
}
