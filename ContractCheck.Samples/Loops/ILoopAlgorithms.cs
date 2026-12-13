#define CONTRACTS_FULL

using System.Diagnostics.Contracts;

namespace ContractCheck.Samples.Loops;

/// <summary>
/// Classic loops with Eiffel loop contracts (<see cref="Dbc.Loop(string, string, int)"/>): the implementation states the loop invariants and
/// variants, the contract class states what the loops achieve.
/// </summary>
[ContractClass(typeof(LoopAlgorithmsContracts))]
public interface ILoopAlgorithms
{
    /// <summary>The maximum of a non-empty array: the Eiffel textbook loop, written with <c>From</c>/<c>Until</c>/<c>Run</c>.</summary>
    int Max(int[] a);

    /// <summary>The index of <paramref name="key"/> in the ascending array <paramref name="sorted"/>, or -1.</summary>
    int BinarySearch(int[] sorted, int key);

    /// <summary>The greatest common divisor of two non-negative numbers (Euclid).</summary>
    int Gcd(int a, int b);

    /// <summary>The integer square root: the largest <c>r</c> with <c>r * r &lt;= n</c>.</summary>
    int IntegerSqrt(int n);
}
