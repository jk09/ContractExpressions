namespace ContractCheck.Tests.Definitions.Sources;

/// <summary>
/// <see cref="SourceText"/>: the compiler-captured text of a clause lambda becomes the contract and condition texts that
/// messages quote. Literals are never split or collapsed; anything it cannot understand yields <see langword="null"/>.
/// </summary>
public class SourceTextTests
{
    [Theory]
    [InlineData("  x  =>\n\t  x.Count   > 0 ", "x => x.Count > 0")]
    [InlineData("x => x.A // first\n && x.B", "x => x.A && x.B")]
    [InlineData("x => x.A /* inline */ && x.B", "x => x.A && x.B")]
    [InlineData("x => x.Name == \"a  //  b\"", "x => x.Name == \"a  //  b\"")]
    [InlineData("x => x.Name == @\"a \"\"  /*\"", "x => x.Name == @\"a \"\"  /*\"")]
    [InlineData("x => x.C == ' '", "x => x.C == ' '")]
    [InlineData("x => M( a /* first */ , b\n )", "x => M(a, b)")]
    public void Normalize_drops_comments_and_collapses_whitespace_outside_literals(string text, string expected) =>
        Assert.Equal(expected, SourceText.Normalize(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    public void Normalize_returns_null_for_blank_text(string? text) => Assert.Null(SourceText.Normalize(text));

    [Theory]
    [InlineData("(IStack x) => Contract.Requires(x.Count > 0)", "Requires", "Contract.Requires(x.Count > 0)", "x.Count > 0")]
    [InlineData("(IStack x) => Contract.Requires(x.Count > 0, \"empty, really)\")", "Requires", "Contract.Requires(x.Count > 0, \"empty, really)\")", "x.Count > 0")]
    [InlineData("(IStack x) => Contract.Requires<ArgumentException>(x.Count > 0, nameof(x))", "Requires", "Contract.Requires<ArgumentException>(x.Count > 0, nameof(x))", "x.Count > 0")]
    [InlineData("(IStack x) => Contract.Ensures(Contract.Result<int>() >= Contract.OldValue(x.Count))", "Ensures", "Contract.Ensures(Contract.Result<int>() >= Contract.OldValue(x.Count))", "Contract.Result<int>() >= Contract.OldValue(x.Count)")]
    [InlineData("(IStack x) => Contract.EnsuresOnThrow<IOException>(x.Count == Contract.OldValue(x.Count))", "EnsuresOnThrow", "Contract.EnsuresOnThrow<IOException>(x.Count == Contract.OldValue(x.Count))", "x.Count == Contract.OldValue(x.Count)")]
    [InlineData("(IStack x) => Contract.Invariant(x.Count >= 0)", "Invariant", "Contract.Invariant(x.Count >= 0)", "x.Count >= 0")]
    [InlineData("(IStack x) => Contract.Assert(x.Count >= 0, \"=>\")", "Assert", "Contract.Assert(x.Count >= 0, \"=>\")", "x.Count >= 0")]
    [InlineData("(IStack x) => Contract.Assume(x.Name != \",\")", "Assume", "Contract.Assume(x.Name != \",\")", "x.Name != \",\"")]
    [InlineData("(IStack x) => Contract.Requires(x.Items.All(i => i > 0), $\"bad {x.Count, 3} {(x.Count > 1 ? \"a,b\" : \")\")}\")", "Requires", "Contract.Requires(x.Items.All(i => i > 0), $\"bad {x.Count, 3} {(x.Count > 1 ? \"a,b\" : \")\")}\")", "x.Items.All(i => i > 0)")]
    [InlineData("(IStack x) => Contract.Requires(x.Name != \"\"\"\n  a, \"b\" )\n  \"\"\")", "Requires", "Contract.Requires(x.Name != \"\"\"\n  a, \"b\" )\n  \"\"\")", "x.Name != \"\"\"\n  a, \"b\" )\n  \"\"\"")]
    [InlineData("(IStack x) => Contract.Requires(x.Bytes.SequenceEqual(\"a,\"u8.ToArray()))", "Requires", "Contract.Requires(x.Bytes.SequenceEqual(\"a,\"u8.ToArray()))", "x.Bytes.SequenceEqual(\"a,\"u8.ToArray())")]
    [InlineData("(IStack x) => Contract.Requires(x.C != ',' && x.C != '\\'')", "Requires", "Contract.Requires(x.C != ',' && x.C != '\\'')", "x.C != ',' && x.C != '\\''")]
    [InlineData("(IStack x) => global::System.Diagnostics.Contracts.Contract.Requires(x.Count > 0)", "Requires", "global::System.Diagnostics.Contracts.Contract.Requires(x.Count > 0)", "x.Count > 0")]
    [InlineData("(IStack x) => Requires(x.Count > 0)", "Requires", "Requires(x.Count > 0)", "x.Count > 0")]
    [InlineData("static (IStack x, int[] a) => Contract.Requires(a[0] > 0)", "Requires", "Contract.Requires(a[0] > 0)", "a[0] > 0")]
    [InlineData("(IStack x) =>\n    Contract.Requires(\n        x.Count > 0, // not empty\n        \"empty\")", "Requires", "Contract.Requires(x.Count > 0, \"empty\")", "x.Count > 0")]
    [InlineData("x => Contract.Requires(x.Count > 0)", "Requires", "Contract.Requires(x.Count > 0)", "x.Count > 0")]
    public void SplitClause_takes_the_body_and_its_first_argument(string text, string method, string contract, string condition)
    {
        SourceText.Clause? clause = SourceText.SplitClause(text, method);

        Assert.NotNull(clause);
        Assert.Equal(contract, clause.Value.ContractText);
        Assert.Equal(condition, clause.Value.ConditionText);
    }

    [Theory]
    [InlineData(null, "Requires")]
    [InlineData("myClause", "Requires")] // a clause passed as a variable
    [InlineData("Clauses.NotEmpty", "Requires")]
    [InlineData("(IStack x) => Contract.Ensures(x.Count > 0)", "Requires")] // another method than the tree's
    [InlineData("(IStack x) => Contract.Requires(x.Count > 0) || true", "Requires")] // not a single call
    [InlineData("(IStack x) => { Contract.Requires(x.Count > 0); }", "Requires")] // a block (not an expression tree anyway)
    [InlineData("(IStack x) => Contract.Requires()", "Requires")]
    [InlineData("(IStack x) => Contract.Requires(x.Count > 0", "Requires")] // unbalanced
    [InlineData("(IStack x) => Contract.Requires(\"unterminated)", "Requires")]
    [InlineData("(IStack x) => (Contract.Requires)(x.Count > 0)", "Requires")]
    public void SplitClause_returns_null_for_text_it_cannot_split(string? text, string method) =>
        Assert.Null(SourceText.SplitClause(text, method));
}
