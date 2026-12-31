# Decidability

Opt-in compile-time check that contract clauses stay in a decidable logic (quantifier-free linear arithmetic, equality with uninterpreted pure functions, bounded integer quantifiers without alternation), and SMT-LIB 2.6 scripts for a solver such as Z3: consistency queries for those clauses, and verification conditions for the classes that implement them.

## Entry points
- `[DecidableContracts]` on a method or constructor, a type containing it, or the assembly – `DecidableContractsAttribute.cs`
- Analyzer rule CCK0009 (warning) on `Dbc.Def`/`Dbc.DefSetter` clauses and `LoopContract.Invariant`/`Variant`/`Until` – `ContractCheck.Analyzers/DecidabilityAnalyzer.cs`
- SMT-LIB generator: one script per contract interface and per `Dbc.Loop` chain, as constants of `ContractCheck.Generated.SmtLib` – `ContractCheck.Analyzers/SmtLibGenerator.cs`, `SmtTranslator.cs`
- `Verify_<Class>` scripts for classes marked `[DecidableContracts]` that implement an opted-in contract interface – `ImplementationVerifier.cs` (script), `VerifiedClass.cs` (state, members), `SymbolicExecutor.cs` (bodies), `VcBuilder.cs`, `ContractIndex.cs`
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
- In `Verify_*`, `unsat` means the condition always holds; a correct class answers `unsat` everywhere, a broken one `sat` at the broken obligation – `VerificationConditionTests` (z3), CI runs z3 on the `Verified/Wallet` sample
- What can't be modelled makes the member `; not verified` with the reason, never an assumption; a clause that can't be translated is left out only where it would be assumed – `Unsupported_constructs_are_reported_and_produce_no_queries`, `An_untranslatable_postcondition_leaves_the_member_unverified`
- Invariants are assumed on entry, so they are proven on return, on throw and before every call on `this` – `An_invariant_broken_at_a_call_is_found_even_if_it_is_repaired_later`
- After a loop or a call only the loop invariants or the callee's contract are known – `Only_the_loop_invariant_is_known_after_the_loop`, `A_callee_is_known_only_by_its_contract`
- Uninterpreted reads belong to one state, and another object may be `this` – `State_reads_do_not_survive_a_change_of_state`, `Another_object_may_be_this_one`
- Out of scope: constructors, array writes (so `NonNullStack` isn't opted in), overflow, exceptions the code doesn't throw itself.
- Run-time checking ignores the attribute.

## Dependencies
- Features: Loops (reads `LoopContract` calls, at compile time only); the analyzers share `KnownSymbols`, `Descriptors` and `FragmentWalker`
- External: Roslyn 4.8 (`IOperation`, incremental generators); z3 only for the solver tests (CI installs it)
- Config: `dotnet_diagnostic.CCK0009.severity`; MSBuild `ContractCheckEmitSmtLib`, `ContractCheckSmtLibOutputPath`

## Feature flags
| Flag | Default | Owner | Remove by |
|---|---|---|---|
| – | | | |

Specs: cedar-lattice-k4m8tz, ember-trellis-p3w9qd, fennel-quarry-z3h8pk, harbor-quill-r6n2vx, summit-ledger-k7p2qw · ADRs: 0012, 0015, 0017, 0019
