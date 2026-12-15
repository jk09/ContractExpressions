# Decidability

Opt-in compile-time check that contract clauses stay in a decidable logic, so a solver-backed verifier could always answer for them: quantifier-free linear arithmetic, equality with uninterpreted pure functions, and bounded integer quantifiers without alternation.

## Entry points
- `[DecidableContracts]` on a method or constructor, a type containing it, or the assembly – `DecidableContractsAttribute.cs`
- Analyzer rule CCK0009 (warning) on `Dbc.Def`/`Dbc.DefSetter` clauses and on `LoopContract.Invariant`/`Variant`/`Until` – `ContractCheck.Analyzers/DecidabilityAnalyzer.cs`, descriptor in `Descriptors.cs`

## Invariants
- Without the attribute nothing is reported, whatever the clauses contain – `DecidabilityAnalyzerTests.Classes_without_the_attribute_are_not_checked`, `Loop_clauses_without_the_attribute_are_not_checked`
- Loop invariants and `Until` are formulas, the variant a linear term; each must be a lambda with one expression (no statements, method groups or delegate variables) – `Linear_loop_clauses_are_decidable`, `Nonlinear_loop_variants_are_reported`, `Loop_clauses_with_statements_are_reported`, `Method_groups_as_loop_clauses_are_reported`
- Only the condition of each clause is checked (not messages or selectors); clauses CCK0002 rejects are skipped – `DecidabilityAnalyzerTests.Linear_arithmetic_equality_and_uninterpreted_functions_are_decidable`
- Each offending sub-expression is reported once, at the smallest node, and the walk doesn't descend into it – `DecidabilityAnalyzerTests.Each_offending_subexpression_is_reported_once`
- Quantifier kinds are taken after pushing negations inwards; `ForAll`/`Exists` nested under a quantifier of the other kind, or where they have both polarities (`==`, `!=`, `^` on `bool`, a `?:` condition), are reported – `A_universal_inside_an_existential_is_reported`, `Negation_turns_a_nested_existential_into_alternation`, `A_quantifier_under_boolean_equality_is_reported`
- Calls are uninterpreted functions only when pure: getters, operators, conversions, `[Pure]` methods or types, and the BCL queries in `PurityRules` (shared with CCK0010) – `Calls_that_are_not_known_to_be_pure_are_reported`
- `float`/`double` are reported, never modelled; integral types are mathematical integers and `decimal` is a real (no overflow) – `Floating_point_comparisons_are_reported`
- Run-time checking ignores the attribute.

## Dependencies
- Features: Loops (reads `LoopContract` calls, at compile time only); nothing at run time; the analyzer shares `KnownSymbols` and `Descriptors` with the other ContractCheck analyzers
- External: Roslyn 4.8 (`IOperation` trees)
- Config: severity through `.editorconfig` (`dotnet_diagnostic.CCK0009.severity`)

## Feature flags
| Flag | Default | Owner | Remove by |
|---|---|---|---|
| – | | | |

Specs: cedar-lattice-k4m8tz, ember-trellis-p3w9qd, fennel-quarry-z3h8pk · ADRs: 0012, 0015
