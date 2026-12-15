#define CONTRACTS_FULL

using System.Diagnostics.Contracts;

namespace ContractCheck.Samples.Loops;

public sealed class LoopAlgorithms : ILoopAlgorithms
{
    [DecidableContracts] // CCK0009 keeps the loop clauses decidable
    public int Max(int[] a)
    {
        // from i := 1; max := a [1] invariant … until i = a.count loop … variant a.count - i end (0-based here)
        int i = 0;
        int max = 0;
        Dbc.Loop()
            .From(() =>
            {
                i = 0;
                max = a[0];
            })
            .Invariant(() => 0 <= i && i < a.Length, "in_range")
            .Invariant(() => Contract.ForAll(0, i + 1, j => a[j] <= max), "is_max_so_far")
            .Invariant(() => Contract.Exists(0, i + 1, j => a[j] == max), "max_present")
            .Until(() => i == a.Length - 1)
            .Body(() =>
            {
                i++;
                if (a[i] > max)
                {
                    max = a[i];
                }
            })
            .Variant(() => a.Length - 1 - i)
            .Run();
        return max;
    }

    [DecidableContracts] // CCK0009 keeps the loop clauses decidable
    public int BinarySearch(int[] sorted, int key)
    {
        int low = 0;
        int high = sorted.Length; // the key, if present, is in sorted[low..high)
        LoopContract loop = Dbc.Loop()
            .Invariant(() => 0 <= low && low <= high && high <= sorted.Length, "in_range")
            .Invariant(() => Contract.ForAll(0, low, j => sorted[j] < key), "left_smaller")
            .Invariant(() => Contract.ForAll(high, sorted.Length, j => sorted[j] >= key), "right_not_smaller")
            .Variant(() => high - low)
            .Start();
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (sorted[middle] < key)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }

            loop.Step();
        }

        return low < sorted.Length && sorted[low] == key ? low : -1;
    }

    public int Gcd(int a, int b)
    {
        int x = a;
        int y = b;
        LoopContract loop = Dbc.Loop()
            .Invariant(() => x >= 0 && y >= 0, "non_negative")
            .Invariant(() => SpecGcd(x, y) == SpecGcd(a, b), "same_gcd")
            .Variant(() => y)
            .Start();
        while (y != 0)
        {
            (x, y) = (y, x % y);
            loop.Step();
        }

        return x;
    }

    public int IntegerSqrt(int n)
    {
        int root = 0;
        LoopContract loop = Dbc.Loop()
            .Invariant(() => (long)root * root <= n, "root_not_too_big")
            .Variant(() => n - ((long)root * root))
            .Start();
        while ((root + 1L) * (root + 1L) <= n)
        {
            root++;
            loop.Step();
        }

        return root;
    }

    // The specification function of the loop invariant (Eiffel: gcd (x, y) = gcd (a, b)): recursive Euclid.
    [Pure] // a specification function, called from loop invariants (CCK0010)
    private static int SpecGcd(int x, int y) => y == 0 ? x : SpecGcd(y, x % y);
}
