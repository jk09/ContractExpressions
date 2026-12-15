// This file deliberately does not define CONTRACTS_FULL.

using System.Diagnostics.Contracts;
using Microsoft.CodeAnalysis;
using static ContractCheck.Tests.Analyzers.AnalyzerHarness;

namespace ContractCheck.Tests.Inline;

/// <summary>
/// Without <c>CONTRACTS_FULL</c> the compiler removes <c>Dbc.Ensures</c>, <c>Assert</c>, <c>Assume</c> and
/// <c>Invariant</c> calls with their arguments; <c>Dbc.Requires</c> stays. <c>[DoesNotReturnIf(false)]</c> feeds nullable
/// analysis (spec birch-signal-t6m4wd).
/// </summary>
public class InlineConditionalTests
{
    [Fact]
    public void Only_preconditions_remain_in_a_file_without_CONTRACTS_FULL()
    {
        int evaluated = 0;
        bool False()
        {
            evaluated++;
            return false;
        }

        Dbc.Ensures(False());
        Dbc.Assert(False());
        Dbc.Assume(False());
        Dbc.Invariant(False());
        Assert.Equal(0, evaluated);

        Expect.Violation(ContractFailureKind.Precondition, () => Dbc.Requires(False()));
        Assert.Equal(1, evaluated);
    }

    [Fact]
    public void Requires_makes_the_checked_variable_non_null_for_flow_analysis()
    {
        const string Template = """
            using ContractCheck;

            public static class C
            {
                public static int Length(string? s)
                {
                    GUARD
                    return s.Length;
                }
            }
            """;

        Assert.Empty(NullableWarnings(Template.Replace("GUARD", "Dbc.Requires(s is not null);", StringComparison.Ordinal)));
        Assert.Empty(NullableWarnings(Template.Replace("GUARD", "Dbc.Requires<System.ArgumentNullException>(s != null);", StringComparison.Ordinal)));
        Assert.Empty(NullableWarnings(Template.Replace("GUARD", "Dbc.Assert(s != null);", StringComparison.Ordinal)));
        Assert.Contains(NullableWarnings(Template.Replace("GUARD", string.Empty, StringComparison.Ordinal)), d => d.Id == "CS8602");
    }

    private static Diagnostic[] NullableWarnings(string source) =>
        [.. Compile(source).GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Id.StartsWith("CS86", StringComparison.Ordinal))];
}
