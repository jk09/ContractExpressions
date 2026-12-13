#define CONTRACTS_FULL

using System.Diagnostics.Contracts;

namespace ContractCheck.Samples.Max;

public sealed class MaxUtils : IMaxUtils
{
    public int Max(int[] elements)
    {
        int max = int.MinValue;
        int seen = 0;

        // Eiffel's loop contract of the maximum (see Dbc.Loop): over the elements seen so far, max is an upper bound
        // and one of them. With no element seen, max is int.MinValue – the demo's known defect for empty arrays.
        LoopContract loop = Dbc.Loop()
            .Invariant(() => 0 <= seen && seen <= elements.Length, "in_range")
            .Invariant(() => Contract.ForAll(0, seen, j => elements[j] <= max), "is_max_so_far")
            .Invariant(() => seen == 0 || Contract.Exists(0, seen, j => elements[j] == max), "max_present")
            .Variant(() => elements.Length - seen)
            .Start();
        foreach (int element in elements)
        {
            if (max < element)
            {
                max = element;
            }

            seen++;
            loop.Step();
        }

        return max;
    }

    public int[]? ParseToInts(string[] original)
    {
        var result = new int[original.Length];
        int position = 0;
        int read = 0;
        LoopContract loop = Dbc.Loop()
            .Invariant(() => 0 <= position && position <= read && read <= original.Length, "parsed_at_most_read")
            .Variant(() => original.Length - read)
            .Start();
        foreach (string text in original)
        {
            if (int.TryParse(text, out int parsed))
            {
                result[position++] = parsed;
            }

            read++;
            loop.Step();
        }

        return position == 0 ? null : result;
    }
}
