namespace ContractCheck;

/// <summary>
/// Asks the ContractCheck analyzer to keep every <c>Dbc.Def</c>/<c>Dbc.DefSetter</c> clause of the class (or, on an
/// assembly, of every class) inside a decidable logic: quantifier-free linear arithmetic over integers and reals, equality
/// with uninterpreted pure functions, and bounded integer quantifiers (<c>Contract.ForAll/Exists(lo, hi, i =&gt; …)</c>)
/// without alternation. Clauses outside it are reported as warning CCK0009.
/// </summary>
/// <remarks>Only the analyzer reads this attribute; it changes nothing at run time.</remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
public sealed class DecidableContractsAttribute : Attribute
{
}
