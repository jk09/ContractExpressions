namespace ContractCheck;

/// <summary>
/// Asks the ContractCheck analyzer to keep every <c>Dbc.Def</c>/<c>Dbc.DefSetter</c> clause and every <c>Dbc.Loop</c>
/// invariant, variant and exit condition in the marked method, constructor, class or assembly inside a decidable logic: quantifier-free linear arithmetic over integers and reals, equality
/// with uninterpreted pure functions, and bounded integer quantifiers (<c>Contract.ForAll/Exists(lo, hi, i =&gt; …)</c>)
/// without alternation. Clauses outside it are reported as warning CCK0009.
/// </summary>
/// <remarks>
/// On a class that implements an interface with decidable contracts, it also asks for a <c>Verify_*</c> SMT-LIB script with
/// the verification conditions of the class's members. Only the analyzer and the source generator read this attribute; it
/// changes nothing at run time.
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
public sealed class DecidableContractsAttribute : Attribute
{
}
