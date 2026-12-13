using System.Diagnostics.Contracts;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace ContractCheck;

/// <summary>
/// The loop invariants and the loop variant of one loop – Eiffel's <c>from … invariant … until … loop … variant … end</c>.
/// Create one with <see cref="Dbc.Loop(string, string, int)"/> right before the loop.
/// </summary>
/// <remarks>
/// <para>Two ways to use it:</para>
/// <list type="bullet">
/// <item>Eiffel-shaped: <see cref="From"/>, <see cref="Invariant"/>, <see cref="Until"/>, <see cref="Body"/>,
/// <see cref="Variant"/>, then <see cref="Run"/> executes the loop and checks the clauses.</item>
/// <item>Around any C# loop (<c>for</c>, <c>while</c>, <c>foreach</c>, with <c>break</c>, <c>ref</c> locals or
/// <c>await</c>): declare the clauses, call <see cref="Start"/> before the first iteration and <see cref="Step"/> at the
/// end of every iteration.</item>
/// </list>
/// <para>
/// The invariants are checked when the loop is entered (after the initialization) and after every iteration, exactly
/// as in Eiffel, so they also hold when the loop exits. The variant must be non-negative whenever the invariants are
/// checked and must decrease with every iteration, which proves that the loop terminates.
/// </para>
/// <para>
/// A failed clause is reported like every other contract failure: <see cref="Contract.ContractFailed"/> is raised, then a
/// <see cref="ContractViolationException"/> of kind <see cref="ContractFailureKind.Invariant"/> is thrown unless a
/// handler called <see cref="ContractFailedEventArgs.SetHandled"/>. Its <see cref="ContractViolationException.ContractText"/>
/// starts with <c>loop invariant</c> or <c>loop variant</c>, and its <see cref="ContractViolationException.Method"/>
/// is the method that created the loop contract. The clauses are checked only at
/// <see cref="ContractCheckingLevel.Full"/>, like <c>Contract.Assert</c>; below it the conditions and the variant are not
/// evaluated. <see cref="Dbc.Loop(bool, string, string, int)"/> switches the checks of one loop off.
/// </para>
/// <para>An instance belongs to one execution of one loop; it is not thread-safe.</para>
/// </remarks>
public sealed partial class LoopContract
{
    private readonly List<Clause> invariants = [];
    private readonly string member;
    private readonly string site;
    private readonly bool check;
    private Func<long>? variant;
    private string? variantText;
    private string? variantTag;
    private Action? initialization;
    private Func<bool>? exit;
    private Action? body;
    private long? lastVariant;

    internal LoopContract(bool check, string member, string file, int line)
    {
        this.check = check;
        this.member = member;
        site = $"{member}, {Path.GetFileName(file)}:{line}";
    }

    /// <summary>Whether <see cref="Start"/> (or <see cref="Run"/>) was called.</summary>
    public bool Started { get; private set; }

    /// <summary>The iterations completed so far: the number of <see cref="Step"/> calls.</summary>
    public int Iterations { get; private set; }

    /// <summary>The variant's value when the clauses were last checked, or <see langword="null"/> if it was never evaluated.</summary>
    public long? LastVariant => lastVariant;

    /// <summary>Eiffel's <c>from</c>: the initialization <see cref="Run"/> (or <see cref="Start"/>) executes first.</summary>
    /// <param name="initialization">Sets up the loop's variables.</param>
    /// <exception cref="InvalidOperationException">The loop already started, or it already has an initialization.</exception>
    public LoopContract From(Action initialization)
    {
        ArgumentNullException.ThrowIfNull(initialization);
        EnsureNotStarted();
        if (this.initialization is not null)
        {
            throw new InvalidOperationException("The loop already has a From initialization.");
        }

        this.initialization = initialization;
        return this;
    }

    /// <summary>Adds a loop invariant: a condition that holds on entry and after every iteration.</summary>
    /// <param name="condition">The condition.</param>
    /// <param name="tag">An optional name, like Eiffel's <c>in_range:</c>; reported as the failure's user message.</param>
    /// <param name="conditionText">Filled in by the compiler: the source text of <paramref name="condition"/>.</param>
    /// <exception cref="InvalidOperationException">The loop already started.</exception>
    public LoopContract Invariant(Func<bool> condition, string? tag = null, [CallerArgumentExpression(nameof(condition))] string? conditionText = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        EnsureNotStarted();
        invariants.Add(new Clause(condition, tag, SourceText(conditionText)));
        return this;
    }

    /// <summary>Sets the loop variant: an integer that stays non-negative and decreases with every iteration.</summary>
    /// <param name="variant">Computes the variant.</param>
    /// <param name="tag">An optional name, like Eiffel's <c>variant decreasing: …</c>; reported before the variant's values.</param>
    /// <param name="variantText">Filled in by the compiler: the source text of <paramref name="variant"/>.</param>
    /// <exception cref="InvalidOperationException">The loop already started, or it already has a variant.</exception>
    public LoopContract Variant(Func<long> variant, string? tag = null, [CallerArgumentExpression(nameof(variant))] string? variantText = null)
    {
        ArgumentNullException.ThrowIfNull(variant);
        EnsureNotStarted();
        if (this.variant is not null)
        {
            throw new InvalidOperationException("The loop already has a variant; a loop has at most one.");
        }

        this.variant = variant;
        variantTag = tag;
        this.variantText = SourceText(variantText);
        return this;
    }

    /// <summary>Eiffel's <c>until</c>: the exit condition <see cref="Run"/> tests before every iteration.</summary>
    /// <param name="exitCondition">Returns <see langword="true"/> when the loop is done.</param>
    /// <exception cref="InvalidOperationException">The loop already started, or it already has an exit condition.</exception>
    public LoopContract Until(Func<bool> exitCondition)
    {
        ArgumentNullException.ThrowIfNull(exitCondition);
        EnsureNotStarted();
        if (exit is not null)
        {
            throw new InvalidOperationException("The loop already has an Until exit condition.");
        }

        exit = exitCondition;
        return this;
    }

    /// <summary>Eiffel's <c>loop</c>: the body <see cref="Run"/> executes while the exit condition is false.</summary>
    /// <param name="iteration">One iteration.</param>
    /// <exception cref="InvalidOperationException">The loop already started, or it already has a body.</exception>
    public LoopContract Body(Action iteration)
    {
        ArgumentNullException.ThrowIfNull(iteration);
        EnsureNotStarted();
        if (body is not null)
        {
            throw new InvalidOperationException("The loop already has a Body.");
        }

        body = iteration;
        return this;
    }

    /// <summary>
    /// Enters the loop: runs the <see cref="From"/> initialization, if any, then checks the invariants and that the
    /// variant is non-negative.
    /// </summary>
    /// <returns>This instance, so <c>var loop = Dbc.Loop().Invariant(…).Variant(…).Start();</c> reads naturally.</returns>
    /// <exception cref="InvalidOperationException">The loop already started.</exception>
    /// <exception cref="ContractViolationException">A clause does not hold.</exception>
    public LoopContract Start()
    {
        EnsureNotStarted();
        Started = true;
        initialization?.Invoke();
        Check(entry: true);
        return this;
    }

    /// <summary>
    /// Ends one iteration: checks the invariants, that the variant is non-negative, and that it is smaller than at the
    /// previous check. Call it as the last statement of the loop body.
    /// </summary>
    /// <exception cref="InvalidOperationException">The loop has not started.</exception>
    /// <exception cref="ContractViolationException">A clause does not hold.</exception>
    public void Step()
    {
        if (!Started)
        {
            throw new InvalidOperationException("Call Start before the first iteration of the loop.");
        }

        Iterations++;
        Check(entry: false);
    }

    /// <summary>
    /// Executes the Eiffel loop: <see cref="Start"/>, then while the <see cref="Until"/> condition is false the
    /// <see cref="Body"/> followed by <see cref="Step"/>.
    /// </summary>
    /// <returns>The number of iterations.</returns>
    /// <exception cref="InvalidOperationException">The loop already started, or it has no <see cref="Until"/> or <see cref="Body"/>.</exception>
    /// <exception cref="ContractViolationException">A clause does not hold.</exception>
    public int Run()
    {
        if (exit is null || body is null)
        {
            throw new InvalidOperationException("Run needs an Until exit condition and a Body.");
        }

        Start();
        while (!exit())
        {
            body();
            Step();
        }

        return Iterations;
    }

    private void EnsureNotStarted()
    {
        if (Started)
        {
            throw new InvalidOperationException("The loop already started; declare its clauses before Start or Run.");
        }
    }

    private void Check(bool entry)
    {
        if (!check || CheckingLevels.Current != ContractCheckingLevel.Full)
        {
            // Unchecked iterations break the chain of variant values: start a new one at the next checked iteration.
            lastVariant = null;
            return;
        }

        string when = entry ? "on entry" : $"after iteration {Iterations}";
        foreach (Clause clause in invariants)
        {
            if (!clause.Condition())
            {
                string contract = clause.Tag is null ? $"loop invariant: {clause.Text}" : $"loop invariant {clause.Tag}: {clause.Text}";
                Report(clause.Text, clause.Tag, contract, $"loop invariant in {site}, {when}");
            }
        }

        if (variant is null)
        {
            return;
        }

        long value = variant();
        long? previous = lastVariant;
        lastVariant = value;
        string variantContract = variantTag is null ? $"loop variant: {variantText}" : $"loop variant {variantTag}: {variantText}";
        if (value < 0)
        {
            Report($"{variantText} >= 0", VariantMessage($"the variant is {value}"), variantContract, $"loop variant in {site}, {when}");
        }

        if (!entry && previous is long before && value >= before)
        {
            Report($"{variantText} < {before}", VariantMessage($"the variant was {before} and is {value}: it must decrease"), variantContract, $"loop variant in {site}, {when}");
        }
    }

    private void Report(string condition, string? userMessage, string contractText, string location) =>
        FailureReporter.Report(new ContractFailure(
            ContractFailureKind.Invariant,
            condition,
            userMessage,
            contractText,
            InterfaceType: null,
            Member: null,
            MethodName: member,
            Location: location));

    private string VariantMessage(string detail) => variantTag is null ? detail : $"{variantTag} ({detail})";

    /// <summary>Strips the <c>() =&gt;</c> of a lambda, so the text reads like a condition.</summary>
    private static string SourceText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "<condition>";
        }

        return LambdaPrefix().Replace(text.Trim(), string.Empty);
    }

    [GeneratedRegex(@"^(static\s+)?\(\s*\)\s*=>\s*")]
    private static partial Regex LambdaPrefix();

    private sealed record Clause(Func<bool> Condition, string? Tag, string Text);
}
