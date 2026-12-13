using ContractCheck.Samples.Loops;

namespace ContractCheck.Samples.PropertyTests;

/// <summary>
/// Properties of <see cref="ILoopAlgorithms"/>: the members' postconditions and, inside the implementation, their loop
/// invariants and variants (<see cref="Dbc.Loop(string, string, int)"/>) are checked on every generated input. A loop contract failure is a
/// <see cref="System.Diagnostics.Contracts.ContractFailureKind.Invariant"/> violation, so it fails the property.
/// </summary>
public class LoopAlgorithmsProperties
{
    private static ILoopAlgorithms NewAlgorithms() => Dbc.Make<ILoopAlgorithms>(new LoopAlgorithms());

    [Property]
    public Property Max_keeps_the_contracts(NonEmptyArray<int> values) =>
        DbcPropertyTest.Check(NewAlgorithms, algorithms => algorithms.Max(values.Get));

    [Property]
    public Property Max_keeps_the_contracts_at_the_extremes(NonEmptyArray<IntWithMinMax> values) =>
        DbcPropertyTest.Check(NewAlgorithms, algorithms => algorithms.Max(values.Get.Select(v => v.Item).ToArray()));

    /// <summary>Sorted arrays from sorting a generated one; keys are biased to the array's own elements so hits are common.</summary>
    [Property]
    public Property BinarySearch_keeps_the_contracts(int[] values, int other, bool pickElement)
    {
        int[] sorted = values.Order().ToArray();
        int key = pickElement && sorted.Length > 0 ? sorted[Math.Abs(other % sorted.Length)] : other;
        return DbcPropertyTest.Check(NewAlgorithms, algorithms => algorithms.BinarySearch(sorted, key));
    }

    [Property]
    public Property BinarySearch_keeps_the_contracts_at_the_extremes(IntWithMinMax[] values, IntWithMinMax key)
    {
        int[] sorted = values.Select(v => v.Item).Order().ToArray();
        return DbcPropertyTest.Check(NewAlgorithms, algorithms => algorithms.BinarySearch(sorted, key.Item));
    }

    [Property]
    public Property Gcd_keeps_the_contracts(NonNegativeInt a, NonNegativeInt b) =>
        DbcPropertyTest.Check(NewAlgorithms, algorithms => algorithms.Gcd(a.Get, b.Get));

    [Property]
    public Property Gcd_keeps_the_contracts_at_the_extremes() =>
        Prop.ForAll(
            Arb.From(Gen.Elements(0, 1, 2, 1 << 30, int.MaxValue - 1, int.MaxValue)),
            Arb.From(Gen.Elements(0, 1, 3, 1 << 29, int.MaxValue)),
            (a, b) => DbcPropertyTest.Check(NewAlgorithms, algorithms => algorithms.Gcd(a, b)));

    [Property]
    public Property IntegerSqrt_keeps_the_contracts(NonNegativeInt n) =>
        DbcPropertyTest.Check(NewAlgorithms, algorithms => algorithms.IntegerSqrt(n.Get));

    /// <summary>Squares and their neighbours up to <see cref="int.MaxValue"/>; the loop needs √n iterations, so n stays below 10^8.</summary>
    [Property]
    public Property IntegerSqrt_keeps_the_contracts_around_squares(NonNegativeInt root, bool below) =>
        DbcPropertyTest.Check(NewAlgorithms, algorithms => algorithms.IntegerSqrt(Math.Max(0, (root.Get % 10_000) * (root.Get % 10_000) - (below ? 1 : 0))));
}
