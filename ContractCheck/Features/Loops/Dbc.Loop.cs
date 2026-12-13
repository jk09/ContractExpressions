using System.Runtime.CompilerServices;

namespace ContractCheck;

public static partial class Dbc
{
    /// <summary>
    /// Starts the contract of a loop: Eiffel's loop invariants and loop variant, which C# has no keywords for.
    /// </summary>
    /// <example>
    /// Eiffel-shaped, the maximum of an array:
    /// <code>
    /// int i = 0, max = 0;
    /// Dbc.Loop()
    ///     .From(() =&gt; { i = 0; max = a[0]; })
    ///     .Invariant(() =&gt; 0 &lt;= i &amp;&amp; i &lt; a.Length, "in_range")
    ///     .Invariant(() =&gt; Contract.ForAll(0, i + 1, j =&gt; a[j] &lt;= max), "is_max_so_far")
    ///     .Invariant(() =&gt; Contract.Exists(0, i + 1, j =&gt; a[j] == max), "max_present")
    ///     .Until(() =&gt; i == a.Length - 1)
    ///     .Body(() =&gt; { i++; if (a[i] &gt; max) { max = a[i]; } })
    ///     .Variant(() =&gt; a.Length - 1 - i)
    ///     .Run();
    /// </code>
    /// Around an ordinary C# loop:
    /// <code>
    /// var loop = Dbc.Loop()
    ///     .Invariant(() =&gt; 0 &lt;= i &amp;&amp; i &lt; a.Length, "in_range")
    ///     .Variant(() =&gt; a.Length - 1 - i)
    ///     .Start();
    /// while (i != a.Length - 1)
    /// {
    ///     i++;
    ///     if (a[i] &gt; max) { max = a[i]; }
    ///     loop.Step();
    /// }
    /// </code>
    /// </example>
    /// <param name="member">Filled in by the compiler: the method that contains the loop, reported on failures.</param>
    /// <param name="file">Filled in by the compiler: the source file, reported on failures.</param>
    /// <param name="line">Filled in by the compiler: the source line, reported on failures.</param>
    /// <returns>A loop contract to declare the clauses on.</returns>
    public static LoopContract Loop(
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0) => new(check: true, member, file, line);

    /// <summary>
    /// Starts the contract of a loop that is checked only when <paramref name="check"/> is <see langword="true"/> – for
    /// code that switches its contract checks on and off (a configuration flag, an environment variable). Unchecked,
    /// the clauses are recorded but never evaluated; <see cref="LoopContract.Run"/> still executes the loop.
    /// </summary>
    /// <param name="check">Whether the clauses are checked (at <see cref="ContractCheckingLevel.Full"/>).</param>
    /// <param name="member">Filled in by the compiler: the method that contains the loop, reported on failures.</param>
    /// <param name="file">Filled in by the compiler: the source file, reported on failures.</param>
    /// <param name="line">Filled in by the compiler: the source line, reported on failures.</param>
    /// <returns>A loop contract to declare the clauses on.</returns>
    public static LoopContract Loop(
        bool check,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0) => new(check, member, file, line);
}
