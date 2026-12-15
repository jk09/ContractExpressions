using static ContractCheck.Tests.Analyzers.AnalyzerHarness;

namespace ContractCheck.Tests.Analyzers;

/// <summary>CCK0011: [ContractInvariantMethod] methods Dbc.Make would reject, with its reasons (spec lichen-orbit-w8d3jf).</summary>
public sealed class InvariantMethodAnalyzerTests
{
    [Theory]
    [InlineData("private static void [|Check|]() { }", "an invariant method must be an instance method")]
    [InlineData("private bool [|Check|]() => true;", "an invariant method must return void")]
    [InlineData("private void [|Check|](int x) { }", "an invariant method must not have parameters")]
    [InlineData("private void [|Check|]<T>() { }", "an invariant method must not be generic")]
    public Task Invalid_invariant_methods_are_reported(string method, string reason) => ReportsAsync(
        "CCK0011",
        Source(method),
        $"Invalid contract invariant method Stack.Check: {reason}");

    [Fact]
    public Task A_valid_invariant_method_is_silent() => SilentAsync(Source("private void Check() => Dbc.Invariant(count >= 0);"));

    private static string Source(string method) => $$"""
        #define CONTRACTS_FULL
        using System.Diagnostics.Contracts;
        using ContractCheck;

        public sealed class Stack
        {
            private int count;

            public void Push() => count++;

            [ContractInvariantMethod]
            {{method}}
        }
        """;
}
