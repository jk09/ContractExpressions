using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace ContractCheck.Analyzers;

/// <summary>
/// Emits an SMT-LIB 2.6 script for every contract interface and every <c>Dbc.Loop</c> chain in code marked
/// <c>[DecidableContracts]</c>: declarations, each clause as a named <c>define-fun</c>, and consistency queries. A class
/// marked <c>[DecidableContracts]</c> that implements such an interface also gets a <c>Verify_*</c> script with the
/// verification conditions of its members (<see cref="ImplementationVerifier"/>). The scripts become constants of
/// <c>ContractCheck.Generated.SmtLib</c>; the package's MSBuild target writes them to <c>.smt2</c> files when
/// <c>ContractCheckEmitSmtLib</c> is <c>true</c>.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class SmtLibGenerator : IIncrementalGenerator
{
    internal static readonly SymbolDisplayFormat MemberFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValueProvider<ImmutableArray<ClauseModel>> clauses = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is InvocationExpressionSyntax invocation
                    && Name(invocation) is "Def" or "DefSetter" or "Invariant" or "Variant" or "Until",
                static (syntax, cancellationToken) => Transform(syntax, cancellationToken))
            .SelectMany(static (models, _) => models.Items)
            .Collect();
        IncrementalValueProvider<ImmutableArray<VerificationScript>> classes = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax or RecordDeclarationSyntax,
                static (syntax, cancellationToken) => ImplementationVerifier.Verify(syntax, cancellationToken))
            .Where(static script => script is not null)
            .Select(static (script, _) => script!)
            .Collect();
        context.RegisterSourceOutput(clauses.Combine(classes), static (output, all) => Emit(output, all.Left, all.Right));
    }

    internal static string? Name(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => null,
    };

    private static EquatableArray<ClauseModel> Transform(GeneratorSyntaxContext syntax, CancellationToken cancellationToken)
    {
        var invocation = (InvocationExpressionSyntax)syntax.Node;
        SemanticModel model = syntax.SemanticModel;
        Compilation compilation = model.Compilation;
        if (KnownSymbols.Create(compilation) is not { } symbols
            || compilation.GetTypeByMetadataName("ContractCheck.DecidableContractsAttribute") is not { } optIn
            || model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method)
        {
            return default;
        }

        INamedTypeSymbol? loopContract = compilation.GetTypeByMetadataName("ContractCheck.LoopContract");
        bool definition = method.Name is "Def" or "DefSetter" && SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.Dbc);
        bool loop = loopContract is not null && SymbolEqualityComparer.Default.Equals(method.ContainingType, loopContract);
        if (!(definition || loop)
            || !(DecidabilityAnalyzer.HasAttribute(compilation.Assembly, optIn)
                || DecidabilityAnalyzer.OptedIn(model.GetEnclosingSymbol(invocation.SpanStart, cancellationToken), optIn)))
        {
            return default;
        }

        var context = new TransformContext(
            model,
            symbols,
            compilation.GetTypeByMetadataName("System.Diagnostics.Contracts.PureAttribute"),
            compilation.GetTypeByMetadataName("System.Linq.Enumerable"),
            cancellationToken);
        return new EquatableArray<ClauseModel>(definition ? Definition(context, invocation, method) : Loop(context, invocation, method));
    }

    private static ImmutableArray<ClauseModel> Definition(TransformContext context, InvocationExpressionSyntax invocation, IMethodSymbol method)
    {
        if (method.TypeArguments.Length == 0
            || method.TypeArguments[0] is not INamedTypeSymbol { TypeKind: TypeKind.Interface } contract
            || invocation.ArgumentList.Arguments.Count == 0
            || invocation.ArgumentList.Arguments[0].Expression is not LambdaExpressionSyntax { ExpressionBody: { } selectorBody } selector)
        {
            return ImmutableArray<ClauseModel>.Empty;
        }

        string contractName = contract.ToDisplayString(MemberFormat);
        bool invariantForm = method.Name == "Def"
            && DecidabilityAnalyzer.ConditionCall(context.Model, selectorBody, context.Symbols, context.CancellationToken) is { } call
            && context.Model.GetSymbolInfo(call, context.CancellationToken).Symbol is IMethodSymbol { Name: "Invariant" };
        string member = string.Empty;
        if (!invariantForm)
        {
            if (Selected(context.Model, selectorBody, context.CancellationToken) is not { } selected)
            {
                return ImmutableArray<ClauseModel>.Empty;
            }

            member = selected.ToDisplayString(MemberFormat) + (method.Name == "DefSetter" ? " (setter)" : string.Empty);
        }

        List<string> parameterNames = Parameters(selector);
        var walker = new ProblemWalker(context);
        var translator = new SmtTranslator(context.Symbols, walker.Walker, parameterNames);
        var models = ImmutableArray.CreateBuilder<ClauseModel>();
        SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
        for (int i = invariantForm ? 0 : 1; i < arguments.Count; i++)
        {
            if (arguments[i].Expression is not LambdaExpressionSyntax { ExpressionBody: { } body }
                || DecidabilityAnalyzer.ConditionCall(context.Model, body, context.Symbols, context.CancellationToken) is not { } clauseCall
                || context.Model.GetSymbolInfo(clauseCall, context.CancellationToken).Symbol is not IMethodSymbol clauseMethod
                || context.Model.GetOperation(clauseCall.ArgumentList.Arguments[0].Expression, context.CancellationToken) is not { } condition)
            {
                continue;
            }

            string kind = clauseMethod.Name switch
            {
                "Ensures" => "ensures",
                "EnsuresOnThrow" => "ensures-on-throw",
                "Invariant" => "invariant",
                _ => "requires",
            };
            bool needsOld = kind is "requires" or "invariant";
            models.Add(Clause(context, walker, translator, condition, kind, tag: null, needsOld, formula: true, "contract:" + contractName, $"the contract of {contractName}", member, clauseCall));
        }

        return models.ToImmutable();
    }

    private static ImmutableArray<ClauseModel> Loop(TransformContext context, InvocationExpressionSyntax invocation, IMethodSymbol method)
    {
        if (method.Name is not ("Invariant" or "Variant" or "Until")
            || context.Model.GetOperation(invocation, context.CancellationToken) is not IInvocationOperation operation
            || operation.Arguments.FirstOrDefault(static a => a.Parameter?.Ordinal == 0) is not { ArgumentKind: ArgumentKind.Explicit } argument
            || ChainRoot(context, invocation) is not { } root)
        {
            return ImmutableArray<ClauseModel>.Empty;
        }

        string? tag = operation.Arguments.FirstOrDefault(static a => a.Parameter?.Ordinal == 1)?.Value.ConstantValue.Value as string;
        string kind = method.Name switch
        {
            "Invariant" => "loop invariant",
            "Variant" => "variant",
            _ => "until",
        };
        FileLinePositionSpan rootSpan = root.GetLocation().GetLineSpan();
        string where = context.Model.GetEnclosingSymbol(root.SpanStart, context.CancellationToken) is { } enclosing
            ? (enclosing.ContainingType is { } type ? type.Name + "." : string.Empty) + enclosing.Name
            : "?";
        string key = $"loop:{rootSpan.Path}:{root.SpanStart}";
        string title = $"the loop in {where} at {Path.GetFileName(rootSpan.Path)}({rootSpan.StartLinePosition.Line + 1})";
        var walker = new ProblemWalker(context);
        var translator = new SmtTranslator(context.Symbols, walker.Walker, parameterNames: null);
        if (FragmentWalker.Body(argument.Value) is not { } body)
        {
            return ImmutableArray.Create(Skipped(context, kind, tag, key, title, string.Empty, argument.Value.Syntax, "a loop clause must be a single expression"));
        }

        return ImmutableArray.Create(Clause(context, walker, translator, body, kind, tag, needsOld: false, formula: kind != "variant", key, title, string.Empty, argument.Value.Syntax));
    }

    private static ClauseModel Clause(
        TransformContext context, ProblemWalker walker, SmtTranslator translator, IOperation condition, string kind, string? tag, bool needsOld, bool formula,
        string key, string title, string member, SyntaxNode site)
    {
        string? problem = formula ? walker.FormulaProblem(condition) : walker.TermProblem(condition);
        if (problem is not null)
        {
            return Skipped(context, kind, tag, key, title, member, condition.Syntax, problem, site);
        }

        try
        {
            string smt = translator.Translate(condition, old: false);
            string? oldSmt = needsOld ? translator.Translate(condition, old: true) : null;
            return Model(context, kind, tag, key, title, member, condition.Syntax, site, smt, oldSmt, skip: null, translator.Declarations);
        }
        catch (UntranslatableException exception)
        {
            return Skipped(context, kind, tag, key, title, member, condition.Syntax, exception.Message, site);
        }
    }

    private static ClauseModel Skipped(TransformContext context, string kind, string? tag, string key, string title, string member, SyntaxNode text, string reason, SyntaxNode? site = null) =>
        Model(context, kind, tag, key, title, member, text, site ?? text, smt: null, oldSmt: null, reason, Array.Empty<string>());

    private static ClauseModel Model(
        TransformContext context, string kind, string? tag, string key, string title, string member, SyntaxNode text, SyntaxNode site, string? smt, string? oldSmt, string? skip,
        IReadOnlyList<string> declarations)
    {
        FileLinePositionSpan span = site.GetLocation().GetLineSpan();
        return new ClauseModel(
            key,
            title,
            member,
            kind,
            tag,
            OneLine(text.ToString()),
            smt,
            oldSmt,
            skip,
            new EquatableArray<string>(declarations.ToImmutableArray()),
            span.Path,
            Path.GetFileName(span.Path),
            span.StartLinePosition.Line + 1,
            site.SpanStart);
    }

    /// <summary>The <c>Dbc.Loop()</c> invocation, or the declarator of the local it is assigned to, that a clause call is chained on.</summary>
    private static SyntaxNode? ChainRoot(TransformContext context, InvocationExpressionSyntax invocation)
    {
        ExpressionSyntax current = invocation;
        while (current is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access })
        {
            if (context.Model.GetSymbolInfo(current, context.CancellationToken).Symbol is IMethodSymbol { Name: "Loop" } loop
                && SymbolEqualityComparer.Default.Equals(loop.ContainingType, context.Symbols.Dbc))
            {
                return current.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator } ? declarator : current;
            }

            current = access.Expression;
        }

        if (current is InvocationExpressionSyntax rootCall
            && context.Model.GetSymbolInfo(rootCall, context.CancellationToken).Symbol is IMethodSymbol { Name: "Loop" } rootLoop
            && SymbolEqualityComparer.Default.Equals(rootLoop.ContainingType, context.Symbols.Dbc))
        {
            return rootCall.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator } ? declarator : rootCall;
        }

        if (current is IdentifierNameSyntax identifier
            && context.Model.GetSymbolInfo(identifier, context.CancellationToken).Symbol is ILocalSymbol local
            && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(context.CancellationToken) is { } declaration)
        {
            return declaration;
        }

        return null;
    }

    internal static ISymbol? Selected(SemanticModel model, ExpressionSyntax body, CancellationToken cancellationToken)
    {
        while (body is ParenthesizedExpressionSyntax or CastExpressionSyntax)
        {
            body = body is ParenthesizedExpressionSyntax parenthesized ? parenthesized.Expression : ((CastExpressionSyntax)body).Expression;
        }

        return body is InvocationExpressionSyntax or MemberAccessExpressionSyntax or ElementAccessExpressionSyntax
            ? model.GetSymbolInfo(body, cancellationToken).Symbol
            : null;
    }

    private static List<string> Parameters(LambdaExpressionSyntax lambda) => lambda switch
    {
        SimpleLambdaExpressionSyntax simple => new List<string> { simple.Parameter.Identifier.ValueText },
        ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized.ParameterList.Parameters.Select(static p => p.Identifier.ValueText).ToList(),
        _ => new List<string>(),
    };

    internal static string OneLine(string text) => string.Join(" ", text.Split(new[] { '\r', '\n', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries));

    private static void Emit(SourceProductionContext output, ImmutableArray<ClauseModel> clauses, ImmutableArray<VerificationScript> classes)
    {
        if (clauses.IsDefaultOrEmpty && classes.IsDefaultOrEmpty)
        {
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var scripts = new List<(string Name, string Title)>();
        foreach (IGrouping<string, ClauseModel> group in clauses.GroupBy(static c => c.Key).OrderBy(static g => g.Key, StringComparer.Ordinal))
        {
            List<ClauseModel> ordered = group.OrderBy(static c => c.FilePath, StringComparer.Ordinal).ThenBy(static c => c.Position).ToList();
            bool isLoop = group.Key.StartsWith("loop:", StringComparison.Ordinal);
            string title = ordered[0].Title;
            string name = UniqueName(names, isLoop ? LoopName(ordered[0]) : Identifier(title.Substring("the contract of ".Length)));
            string script = isLoop ? RenderLoop(title, ordered) : RenderContract(title, ordered);
            scripts.Add((name, title));
            output.AddSource($"SmtLib.{name}.smt2.g.cs", ScriptSource(name, title, script));
        }

        foreach (VerificationScript verification in classes.OrderBy(static c => c.Key, StringComparer.Ordinal))
        {
            string name = UniqueName(names, "Verify_" + Identifier(verification.ClassName));
            string title = $"the implementation {verification.ClassName}";
            scripts.Add((name, title));
            output.AddSource($"SmtLib.{name}.smt2.g.cs", ScriptSource(name, title, verification.Script));
        }

        var index = new StringBuilder();
        index.AppendLine("// <auto-generated/>");
        index.AppendLine("namespace ContractCheck.Generated");
        index.AppendLine("{");
        index.AppendLine("    /// <summary>SMT-LIB 2.6 scripts of the [DecidableContracts] clauses and classes of this assembly, generated by ContractCheck.</summary>");
        index.AppendLine("    internal static partial class SmtLib");
        index.AppendLine("    {");
        index.AppendLine("        /// <summary>Every script, by name.</summary>");
        index.AppendLine("        internal static global::System.Collections.Generic.IReadOnlyDictionary<string, string> Scripts { get; } =");
        index.AppendLine("            new global::System.Collections.Generic.Dictionary<string, string>");
        index.AppendLine("            {");
        foreach ((string name, _) in scripts)
        {
            index.AppendLine($"                [\"{name}\"] = {name},");
        }

        index.AppendLine("            };");
        index.AppendLine("    }");
        index.AppendLine("}");
        output.AddSource("SmtLib.g.cs", index.ToString());
    }

    private static string RenderContract(string title, List<ClauseModel> clauses)
    {
        var script = Header(title, clauses);
        AppendGlobals(script, clauses);
        List<ClauseModel> invariants = clauses.Where(static c => c.Member.Length == 0).ToList();
        var invariantNames = new List<string>();
        if (invariants.Count > 0)
        {
            script.AppendLine();
            script.AppendLine("; Interface invariants");
            int n = 0;
            foreach (ClauseModel invariant in invariants)
            {
                if (Define(script, invariant, $"invariant {++n}", "Bool") is { } defined)
                {
                    invariantNames.Add(defined);
                }
            }
        }

        foreach (IGrouping<string, ClauseModel> member in clauses.Where(static c => c.Member.Length > 0).GroupBy(static c => c.Member))
        {
            script.AppendLine();
            script.AppendLine($"; {member.Key}");
            script.AppendLine("(push 1)");
            foreach (string local in Declarations(member, SmtTranslator.Local))
            {
                script.AppendLine(local);
            }

            var requires = new List<string>();
            var ensures = new List<string>();
            var throws = new List<string>();
            var counters = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ClauseModel clause in member)
            {
                counters[clause.Kind] = counters.TryGetValue(clause.Kind, out int count) ? count + 1 : 1;
                if (Define(script, clause, $"{clause.Kind} {counters[clause.Kind]}", "Bool") is not { } defined)
                {
                    continue;
                }

                (clause.Kind switch { "requires" => requires, "ensures" => ensures, _ => throws }).Add(defined);
            }

            List<string> entry = invariantNames.Select(Old).Concat(requires.Select(Old)).ToList();
            Query(script, "Query 1: the invariants and preconditions can hold on entry. unsat: no caller can ever call this member.", entry);
            Query(script, "Query 2: the postconditions and invariants can hold on return. unsat: no implementation can satisfy the contract.", entry.Concat(invariantNames).Concat(ensures));
            if (throws.Count > 0)
            {
                Query(script, "Query 3: the postconditions on throw can hold. unsat: the member can never throw the listed exceptions.", entry.Concat(throws));
            }

            script.AppendLine("(pop 1)");
        }

        if (invariantNames.Count > 0 && !clauses.Any(static c => c.Member.Length > 0))
        {
            script.AppendLine();
            Query(script, "Query: the invariants can hold together. unsat: no object can satisfy them.", invariantNames);
        }

        return script.ToString();
    }

    private static string RenderLoop(string title, List<ClauseModel> clauses)
    {
        var script = Header(title, clauses);
        AppendGlobals(script, clauses);
        script.AppendLine();
        var invariants = new List<string>();
        string? variant = null;
        int n = 0;
        foreach (ClauseModel clause in clauses)
        {
            string name = clause.Kind switch
            {
                "loop invariant" => $"loop invariant {(clause.Tag is { } tag ? tag : (++n).ToString(System.Globalization.CultureInfo.InvariantCulture))}",
                _ => clause.Kind,
            };
            if (Define(script, clause, name, clause.Kind == "variant" ? "Int" : "Bool") is not { } defined)
            {
                continue;
            }

            if (clause.Kind == "loop invariant")
            {
                invariants.Add(defined);
            }
            else if (clause.Kind == "variant")
            {
                variant = defined;
            }
        }

        script.AppendLine();
        Query(
            script,
            "Query: the invariants and a non-negative variant can hold together. unsat: the loop contract can never be met.",
            variant is null ? invariants : invariants.Concat(new[] { $"(>= {variant} 0)" }));
        return script.ToString();
    }

    private static StringBuilder Header(string title, List<ClauseModel> clauses)
    {
        var script = new StringBuilder();
        script.AppendLine($"; SMT-LIB 2.6 for {title}, generated by ContractCheck from [DecidableContracts] clauses.");
        script.AppendLine($"; Sources: {string.Join(", ", clauses.Select(static c => $"{c.FileName}({c.Line})").Distinct())}");
        script.AppendLine("; Integral types are Int and decimal is Real (no overflow); getters, fields and [Pure] calls are uninterpreted functions;");
        script.AppendLine("; |old f| is f on entry. Every (check-sat) should answer sat.");
        script.AppendLine("(set-logic ALL)");
        return script;
    }

    private static void AppendGlobals(StringBuilder script, List<ClauseModel> clauses)
    {
        foreach (string sort in Declarations(clauses, SmtTranslator.Sort))
        {
            script.AppendLine(sort);
        }

        foreach (string global in Declarations(clauses, SmtTranslator.Global))
        {
            script.AppendLine(global);
        }

        foreach (IGrouping<string, string> distinct in Declarations(clauses, SmtTranslator.Distinct)
                     .Select(static d => d.Split('\t'))
                     .GroupBy(static d => d[0], static d => d[1]))
        {
            if (distinct.Count() > 1)
            {
                script.AppendLine($"(assert (distinct {string.Join(" ", distinct)}))");
            }
        }
    }

    private static IEnumerable<string> Declarations(IEnumerable<ClauseModel> clauses, string scope) =>
        clauses.SelectMany(static c => c.Declarations.Items)
            .Where(d => d.StartsWith(scope, StringComparison.Ordinal))
            .Select(d => d.Substring(scope.Length))
            .Distinct(StringComparer.Ordinal);

    /// <summary>Writes the clause as a <c>define-fun</c> (and its <c>old</c> twin) or a skipped comment; returns the defined symbol.</summary>
    private static string? Define(StringBuilder script, ClauseModel clause, string name, string sort)
    {
        script.AppendLine($"; {clause.Kind}{(clause.Tag is { } tag ? " " + tag : string.Empty)}: {clause.Text}   [{clause.FileName}({clause.Line})]");
        if (clause.Smt is null)
        {
            script.AppendLine($"; skipped (CCK0009): {clause.Skip}");
            return null;
        }

        string symbol = SmtTranslator.Quote(name);
        script.AppendLine($"(define-fun {symbol} () {sort} {clause.Smt})");
        if (clause.OldSmt is { } old)
        {
            script.AppendLine($"(define-fun {SmtTranslator.Quote("old " + name)} () {sort} {old})");
        }

        return symbol;
    }

    private static string Old(string symbol) => "|old " + symbol.Substring(1);

    private static void Query(StringBuilder script, string comment, IEnumerable<string> assertions)
    {
        script.AppendLine($"; {comment}");
        script.AppendLine("(push 1)");
        foreach (string assertion in assertions)
        {
            script.AppendLine($"(assert {assertion})");
        }

        script.AppendLine("(check-sat)");
        script.AppendLine("(pop 1)");
    }

    private static string ScriptSource(string name, string title, string script) =>
        "// <auto-generated/>\n" +
        "namespace ContractCheck.Generated\n" +
        "{\n" +
        "    internal static partial class SmtLib\n" +
        "    {\n" +
        $"        /// <summary>SMT-LIB 2.6 for {System.Security.SecurityElement.Escape(title)}.</summary>\n" +
        $"        internal const string {name} = @\"{script.Replace("\r\n", "\n").Replace("\"", "\"\"")}\";\n" +
        "    }\n" +
        "}\n";

    private static string LoopName(ClauseModel clause)
    {
        // "the loop in Type.Method at File.cs(12)" → Loop_Type_Method_L12
        string where = clause.Title.Substring("the loop in ".Length);
        int at = where.LastIndexOf(" at ", StringComparison.Ordinal);
        int open = where.LastIndexOf('(');
        string line = open >= 0 ? where.Substring(open + 1).TrimEnd(')') : "0";
        return Identifier($"Loop_{where.Substring(0, at)}_L{line}");
    }

    private static string Identifier(string text)
    {
        var builder = new StringBuilder();
        foreach (char ch in text)
        {
            builder.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        }

        string identifier = builder.ToString().Trim('_');
        while (identifier.Contains("__"))
        {
            identifier = identifier.Replace("__", "_");
        }

        return identifier.Length == 0 || char.IsDigit(identifier[0]) ? "_" + identifier : identifier;
    }

    private static string UniqueName(HashSet<string> names, string name)
    {
        string unique = name;
        for (int i = 2; !names.Add(unique); i++)
        {
            unique = $"{name}_{i}";
        }

        return unique;
    }

    /// <summary>Runs <see cref="FragmentWalker"/> and remembers the first problem it reports.</summary>
    private sealed class ProblemWalker
    {
        private string? problem;

        public ProblemWalker(TransformContext context) =>
            Walker = new FragmentWalker(context.Symbols, context.Pure, context.Enumerable, (operation, reason) => problem ??= $"{OneLine(operation.Syntax.ToString())}: {reason}");

        public FragmentWalker Walker { get; }

        public string? FormulaProblem(IOperation condition)
        {
            problem = null;
            Walker.Clause(condition);
            return problem;
        }

        public string? TermProblem(IOperation term)
        {
            problem = null;
            Walker.LoopVariant(term);
            return problem;
        }
    }

    private sealed class TransformContext(SemanticModel model, KnownSymbols symbols, INamedTypeSymbol? pure, INamedTypeSymbol? enumerable, CancellationToken cancellationToken)
    {
        public SemanticModel Model { get; } = model;

        public KnownSymbols Symbols { get; } = symbols;

        public INamedTypeSymbol? Pure { get; } = pure;

        public INamedTypeSymbol? Enumerable { get; } = enumerable;

        public CancellationToken CancellationToken { get; } = cancellationToken;
    }
}

/// <summary>One translated (or skipped) clause, the unit the incremental pipeline caches.</summary>
internal sealed record ClauseModel(
    string Key,
    string Title,
    string Member,
    string Kind,
    string? Tag,
    string Text,
    string? Smt,
    string? OldSmt,
    string? Skip,
    EquatableArray<string> Declarations,
    string FilePath,
    string FileName,
    int Line,
    int Position);

/// <summary>An immutable array compared by its items, for incremental generator models.</summary>
internal readonly struct EquatableArray<T>(ImmutableArray<T> items) : IEquatable<EquatableArray<T>>
    where T : IEquatable<T>
{
    public ImmutableArray<T> Items => items.IsDefault ? ImmutableArray<T>.Empty : items;

    public bool Equals(EquatableArray<T> other) => Items.SequenceEqual(other.Items);

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode()
    {
        int hash = 17;
        foreach (T item in Items)
        {
            hash = (hash * 31) + (item?.GetHashCode() ?? 0);
        }

        return hash;
    }
}
