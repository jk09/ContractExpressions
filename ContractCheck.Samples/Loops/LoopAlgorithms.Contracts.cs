#define CONTRACTS_FULL

using System.Diagnostics.Contracts;

namespace ContractCheck.Samples.Loops;

[ContractClassFor(typeof(ILoopAlgorithms))]
internal sealed class LoopAlgorithmsContracts
{
    public LoopAlgorithmsContracts()
    {
        Dbc.Def(static (ILoopAlgorithms l, int[] a) => l.Max(a),
            static (ILoopAlgorithms l, int[] a) => Contract.Requires(a != null && a.Length > 0),
            static (ILoopAlgorithms l, int[] a) => Contract.Ensures(Contract.ForAll(a, x => x <= Contract.Result<int>())),
            static (ILoopAlgorithms l, int[] a) => Contract.Ensures(Contract.Exists(a, x => x == Contract.Result<int>())));

        Dbc.Def(static (ILoopAlgorithms l, int[] sorted, int key) => l.BinarySearch(sorted, key),
            static (ILoopAlgorithms l, int[] sorted, int key) => Contract.Requires(sorted != null),
            static (ILoopAlgorithms l, int[] sorted, int key) => Contract.Requires(Contract.ForAll(0, Math.Max(0, sorted.Length - 1), i => sorted[i] <= sorted[i + 1])),
            static (ILoopAlgorithms l, int[] sorted, int key) => Contract.Ensures(Contract.Result<int>() >= -1 && Contract.Result<int>() < sorted.Length),
            static (ILoopAlgorithms l, int[] sorted, int key) => Contract.Ensures(Contract.Result<int>() == -1 || sorted[Contract.Result<int>()] == key),
            static (ILoopAlgorithms l, int[] sorted, int key) => Contract.Ensures(Contract.Result<int>() != -1 || !Contract.Exists(sorted, x => x == key)));

        Dbc.Def(static (ILoopAlgorithms l, int a, int b) => l.Gcd(a, b),
            static (ILoopAlgorithms l, int a, int b) => Contract.Requires(a >= 0 && b >= 0),
            static (ILoopAlgorithms l, int a, int b) => Contract.Ensures(Contract.Result<int>() >= 0),
            static (ILoopAlgorithms l, int a, int b) => Contract.Ensures(Contract.Result<int>() == 0 ? a == 0 && b == 0 : a % Contract.Result<int>() == 0 && b % Contract.Result<int>() == 0));

        Dbc.Def(static (ILoopAlgorithms l, int n) => l.IntegerSqrt(n),
            static (ILoopAlgorithms l, int n) => Contract.Requires(n >= 0),
            static (ILoopAlgorithms l, int n) => Contract.Ensures((long)Contract.Result<int>() * Contract.Result<int>() <= n),
            static (ILoopAlgorithms l, int n) => Contract.Ensures((Contract.Result<int>() + 1L) * (Contract.Result<int>() + 1L) > n));
    }
}
