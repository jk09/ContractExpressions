#define CONTRACTS_FULL

using System.Diagnostics.Contracts;

namespace ContractCheck.Samples.Devscovery;

public sealed class ArrayExtensions(IMyMath math) : IArrayExtensions
{
    public ArrayExtensions()
        : this(Dbc.Make<IMyMath>(new MyMath()))
    {
    }

    public int[] Abs(int[] xs)
    {
        var result = new int[xs.Length];
        int i = 0;
        LoopContract loop = Dbc.Loop()
            .Invariant(() => 0 <= i && i <= xs.Length, "in_range")
            .Invariant(() => Contract.ForAll(0, i, j => result[j] >= 0), "done_part_non_negative")
            .Variant(() => xs.Length - i)
            .Start();
        while (i < xs.Length)
        {
            result[i] = math.AbsNetStyle(xs[i]);
            i++;
            loop.Step(); // the last statement of the body: Step checks the state the next iteration starts from
        }

        return result;
    }
}
