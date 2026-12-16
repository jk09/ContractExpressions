# Decidability

Opt-in compile-time check that contract clauses stay in a decidable logic (quantifier-free linear arithmetic, equality with uninterpreted pure functions, bounded integer quantifiers without alternation), and SMT-LIB 2.6 scripts of those clauses for a solver such as Z3.

## Entry points
- `[DecidableContracts]` on a method or constructor, a type containing it, or the assembly – `DecidableContractsAttribute.cs`
- Analyzer rule CCK0009 (warning) on `Dbc.Def`/`Dbc.DefSetter` clauses and `LoopContract.Invariant`/`Variant`/`Until` – `ContractCheck.Analyzers/DecidabilityAnalyzer.cs`
- SMT-LIB generator: one script per contract interface and per `Dbc.Loop` chain, as constants of `ContractCheck.Generated.SmtLib` – `ContractCheck.Analyzers/SmtLibGenerator.cs`, `SmtTranslator.cs`
- `dotnet build -p:ContractCheckEmitSmtLib=true` writes them to `obj/<config>/<tfm>/smt/*.smt2` – `ContractCheck/build/ContractCheck.targets`

## Invariants
- Without the attribute nothing is reported or generated – `DecidabilityAnalyzerTests.Classes_without_the_attribute_are_not_checked`, `SmtLibGeneratorTests.Nothing_is_generated_without_the_attribute`
- Only clause conditions are checked; each offending sub-expression is reported once, at the smallest node – `Each_offending_subexpression_is_reported_once`
- Loop invariants and `Until` are formulas, the variant a linear term, each a single-expression lambda – `Linear_loop_clauses_are_decidable`, `Loop_clauses_with_statements_are_reported`
- Quantifier kinds are taken after pushing negations inwards; alternation and quantifiers with both polarities are reported – `A_universal_inside_an_existential_is_reported`, `A_quantifier_under_boolean_equality_is_reported`
- Calls are uninterpreted functions only when pure: getters, operators, `[Pure]`, and the BCL queries in `PurityRules` (shared with CCK0010) – `Calls_that_are_not_known_to_be_pure_are_reported`
- `float`/`double` are reported; integral types are `Int`, `decimal` is `Real`, no overflow – `Floating_point_comparisons_are_reported`
- Scripts: the receiver is `this`, `OldValue` reads `|old f|` twins, C# truncating `/`/`%` is encoded exactly; clauses CCK0009 reports become `; skipped` comments – `A_contract_becomes_declarations_named_clauses_and_queries`, `Clauses_outside_the_fragment_are_skipped_with_the_reason`
- Every query of a consistent contract answers `sat` in z3; vacuous preconditions and contradictory postconditions answer `unsat` – `Z3_answers_sat_for_every_query_of_consistent_contracts`, `Z3_finds_a_vacuous_precondition` (skipped without z3)
- Run-time checking ignores the attribute.

## Dependencies
- Features: Loops (reads `LoopContract` calls, at compile time only); the analyzers share `KnownSymbols`, `Descriptors` and `FragmentWalker`
- External: Roslyn 4.8 (`IOperation`, incremental generators); z3 only for the solver tests (CI installs it)
- Config: `dotnet_diagnostic.CCK0009.severity`; MSBuild `ContractCheckEmitSmtLib`, `ContractCheckSmtLibOutputPath`

## Feature flags
| Flag | Default | Owner | Remove by |
|---|---|---|---|
| – | | | |

Specs: cedar-lattice-k4m8tz, ember-trellis-p3w9qd, fennel-quarry-z3h8pk, harbor-quill-r6n2vx · ADRs: 0012, 0015, 0017
