using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace ContractCheck;

/// <summary>
/// Inline contracts for method bodies: the checks a <c>Dbc.Def</c> clause expresses on an interface, written where the
/// code is. Failures are reported like proxy contracts (<see cref="System.Diagnostics.Contracts.Contract.ContractFailed"/>,
/// then <see cref="ContractViolationException"/>) and follow <see cref="CheckingLevel"/>.
/// </summary>
/// <remarks>
/// <c>condition</c> carries <see cref="DoesNotReturnIfAttribute">[DoesNotReturnIf(false)]</see>, so nullable analysis
/// treats <c>Dbc.Requires(x is not null)</c> like an <c>if</c>/<c>throw</c> guard. <see cref="Ensures"/>,
/// <see cref="Assert"/>, <see cref="Assume"/> and <see cref="Invariant"/> are <c>[Conditional("CONTRACTS_FULL")]</c>: in a
/// file that doesn't define the symbol the compiler removes the call and its arguments, like <c>Debug.Assert</c> in Release.
/// Preconditions are never compiled out.
/// </remarks>
public static partial class Dbc
{
    /// <summary>Checks a precondition of the enclosing method.</summary>
    /// <param name="condition">The precondition; <see langword="false"/> is reported as a <c>Precondition</c> failure.</param>
    /// <param name="userMessage">Optional message added to the failure.</param>
    /// <param name="conditionText">Filled in by the compiler: the source text of <paramref name="condition"/>.</param>
    /// <param name="member">Filled in by the compiler: the enclosing method.</param>
    /// <param name="file">Filled in by the compiler: the source file.</param>
    /// <param name="line">Filled in by the compiler: the source line.</param>
    /// <exception cref="ContractViolationException">The condition is false and no <c>Contract.ContractFailed</c> handler handled the failure.</exception>
    public static void Requires(
        [DoesNotReturnIf(false)] bool condition,
        string? userMessage = null,
        [CallerArgumentExpression(nameof(condition))] string conditionText = "",
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        if (!condition)
        {
            InlineContracts.Fail(ClauseKind.Requires, nameof(Requires), conditionText, userMessage, member, file, line);
        }
    }

    /// <summary>Checks a precondition of the enclosing method and throws <typeparamref name="TException"/> when it fails, like <c>Contract.Requires&lt;TException&gt;</c>.</summary>
    /// <typeparam name="TException">The exception to throw, built from its <c>(paramName, message)</c>, <c>(message)</c> or parameterless constructor.</typeparam>
    /// <param name="condition">The precondition.</param>
    /// <param name="userMessage">Optional message; passed as <c>paramName</c> to a <c>(paramName, message)</c> constructor, like CodeContracts did.</param>
    /// <param name="conditionText">Filled in by the compiler: the source text of <paramref name="condition"/>.</param>
    /// <param name="member">Filled in by the compiler: the enclosing method.</param>
    /// <param name="file">Filled in by the compiler: the source file.</param>
    /// <param name="line">Filled in by the compiler: the source line.</param>
    /// <exception cref="InvalidOperationException"><typeparamref name="TException"/> cannot be constructed.</exception>
    public static void Requires<TException>(
        [DoesNotReturnIf(false)] bool condition,
        string? userMessage = null,
        [CallerArgumentExpression(nameof(condition))] string conditionText = "",
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
        where TException : Exception
    {
        if (!condition)
        {
            InlineContracts.Fail(ClauseKind.RequiresOfException, $"{nameof(Requires)}<{TypeNames.Format(typeof(TException))}>", conditionText, userMessage, member, file, line, typeof(TException));
        }
    }

    /// <summary>Checks a postcondition of the enclosing method; removed from files that don't define <c>CONTRACTS_FULL</c>.</summary>
    /// <param name="condition">The postcondition.</param>
    /// <param name="userMessage">Optional message added to the failure.</param>
    /// <param name="conditionText">Filled in by the compiler: the source text of <paramref name="condition"/>.</param>
    /// <param name="member">Filled in by the compiler: the enclosing method.</param>
    /// <param name="file">Filled in by the compiler: the source file.</param>
    /// <param name="line">Filled in by the compiler: the source line.</param>
    [Conditional("CONTRACTS_FULL")]
    public static void Ensures(
        [DoesNotReturnIf(false)] bool condition,
        string? userMessage = null,
        [CallerArgumentExpression(nameof(condition))] string conditionText = "",
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        if (!condition)
        {
            InlineContracts.Fail(ClauseKind.Ensures, nameof(Ensures), conditionText, userMessage, member, file, line);
        }
    }

    /// <summary>Checks the postcondition of a result and returns the result; never compiled out, because it returns a value.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="result">The result to check and return.</param>
    /// <param name="postcondition">The postcondition over the result; not called when <see cref="CheckingLevel"/> excludes postconditions.</param>
    /// <param name="userMessage">Optional message added to the failure.</param>
    /// <param name="conditionText">Filled in by the compiler: the source text of <paramref name="postcondition"/>.</param>
    /// <param name="member">Filled in by the compiler: the enclosing method.</param>
    /// <param name="file">Filled in by the compiler: the source file.</param>
    /// <param name="line">Filled in by the compiler: the source line.</param>
    /// <returns><paramref name="result"/>.</returns>
    public static T Ensuring<T>(
        T result,
        Func<T, bool> postcondition,
        string? userMessage = null,
        [CallerArgumentExpression(nameof(postcondition))] string conditionText = "",
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        ArgumentNullException.ThrowIfNull(postcondition);
        if (InlineContracts.Checked(ClauseKind.Ensures) && !postcondition(result))
        {
            InlineContracts.Fail(ClauseKind.Ensures, nameof(Ensuring), conditionText, userMessage, member, file, line);
        }

        return result;
    }

    /// <summary>Checks an assertion; removed from files that don't define <c>CONTRACTS_FULL</c>.</summary>
    /// <param name="condition">The assertion.</param>
    /// <param name="userMessage">Optional message added to the failure.</param>
    /// <param name="conditionText">Filled in by the compiler: the source text of <paramref name="condition"/>.</param>
    /// <param name="member">Filled in by the compiler: the enclosing method.</param>
    /// <param name="file">Filled in by the compiler: the source file.</param>
    /// <param name="line">Filled in by the compiler: the source line.</param>
    [Conditional("CONTRACTS_FULL")]
    public static void Assert(
        [DoesNotReturnIf(false)] bool condition,
        string? userMessage = null,
        [CallerArgumentExpression(nameof(condition))] string conditionText = "",
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        if (!condition)
        {
            InlineContracts.Fail(ClauseKind.Assert, nameof(Assert), conditionText, userMessage, member, file, line);
        }
    }

    /// <summary>States an assumption (a fact static tools may take for granted); checked at run time like an assertion and removed from files that don't define <c>CONTRACTS_FULL</c>.</summary>
    /// <param name="condition">The assumption.</param>
    /// <param name="userMessage">Optional message added to the failure.</param>
    /// <param name="conditionText">Filled in by the compiler: the source text of <paramref name="condition"/>.</param>
    /// <param name="member">Filled in by the compiler: the enclosing method.</param>
    /// <param name="file">Filled in by the compiler: the source file.</param>
    /// <param name="line">Filled in by the compiler: the source line.</param>
    [Conditional("CONTRACTS_FULL")]
    public static void Assume(
        [DoesNotReturnIf(false)] bool condition,
        string? userMessage = null,
        [CallerArgumentExpression(nameof(condition))] string conditionText = "",
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        if (!condition)
        {
            InlineContracts.Fail(ClauseKind.Assume, nameof(Assume), conditionText, userMessage, member, file, line);
        }
    }

    /// <summary>Checks a class invariant, typically at the end of a constructor or mutating method; removed from files that don't define <c>CONTRACTS_FULL</c>.</summary>
    /// <param name="condition">The invariant.</param>
    /// <param name="userMessage">Optional message added to the failure.</param>
    /// <param name="conditionText">Filled in by the compiler: the source text of <paramref name="condition"/>.</param>
    /// <param name="member">Filled in by the compiler: the enclosing method.</param>
    /// <param name="file">Filled in by the compiler: the source file.</param>
    /// <param name="line">Filled in by the compiler: the source line.</param>
    [Conditional("CONTRACTS_FULL")]
    public static void Invariant(
        [DoesNotReturnIf(false)] bool condition,
        string? userMessage = null,
        [CallerArgumentExpression(nameof(condition))] string conditionText = "",
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        if (!condition)
        {
            InlineContracts.Fail(ClauseKind.Invariant, nameof(Invariant), conditionText, userMessage, member, file, line);
        }
    }
}
