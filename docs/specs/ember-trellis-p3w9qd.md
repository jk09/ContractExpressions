# ContractCheck – decidability check for loop contracts

## 1. Metadata

| Field | Value |
| --- | --- |
| **Feature name** | Decidable loop contracts (CCK0009 on `Dbc.Loop` clauses) |
| **Spec ID** | ember-trellis-p3w9qd |
| **Status** | Active |
| **Author** | Claude (Claude Code session for jk09) |
| **Owner** | jk09 |
| **Reviewers** | jk09 |
| **Created on** | 2026-12-14 21:00 +00:00 |
| **Last updated** | 2026-12-14 21:45 +00:00 |
| **Affected features** | `ContractCheck/Features/Decidability` (method-level opt-in, loop clauses); `ContractCheck.Analyzers` (`DecidabilityAnalyzer`); `ContractCheck.Samples` (opt-in on loop sample methods) |
| **Target release** | ContractCheck 0.2.0 |
| **Related links** | Follows cedar-lattice-k4m8tz (PR #8) and lantern-meadow-q7k2zp (`Dbc.Loop`); ADR 0012 lists loops as follow-up work |

## 2. Summary

- **Problem statement:** CCK0009 keeps `Dbc.Def` clauses inside a decidable logic. `Dbc.Loop` invariants, variants and exit conditions aren't checked, yet a loop's verification conditions are built from exactly these, so they are where an undecidable construct hurts a verifier most.
- **Desired outcome:** The same fragment check runs on `LoopContract.Invariant`, `Variant` and `Until` in opted-in code. `[DecidableContracts]` can also be placed on a single method or constructor, because loop contracts live in method bodies.

## 3. Background and Context

- **Current behavior:** `DecidabilityAnalyzer` only looks at `Dbc.Def`/`Dbc.DefSetter` calls. `[DecidableContracts]` targets classes and assemblies.
- **Motivation:** The owner asked (2026-12-14) to check `Dbc.Loop` clauses for decidability too, and chose:
  - to check Invariant, Variant and Until;
  - to allow method-level opt-in;
  - to deliver the work in PR #9.
- **Related issues or references:**
  - Design doc §2.4–2.5: a loop needs an invariant and a variant, and those are where the prover needs help.
  - Design doc §10.1: verification conditions are discharged by SMT solvers.

## 4. Goals

- Check loop clauses with the same fragment and the same CCK0009 diagnostic as `Dbc.Def` clauses.
- Opt in per method, per type or per assembly.

## 5. Non-Goals

- Checking `From`/`Body` (program code), or `Start`/`Step`/`Run`.
- Checking that a variant really decreases, or that invariants are inductive. That would need a prover.
- Changing run-time behaviour.

## 6. User Stories

- As an author of an algorithm with Eiffel-style loop contracts, I want the compiler to tell me which invariant, variant or exit condition a solver couldn't decide, so that I can keep the loop provable.
- As an author, I want to opt in a single method, so that I don't have to opt in the whole class.

## 7. Functional Requirements

1. **Opt-in.** `[DecidableContracts]` also targets methods and constructors. A `LoopContract.Invariant`, `Variant` or `Until` call is checked when the attribute is on any of these:
   - the enclosing method, constructor or local function;
   - a type containing it;
   - the assembly.

   The rule for `Dbc.Def` calls is the same: a marked constructor or method opts in the `Dbc.Def` calls inside it.
2. **What is checked.** Only the first argument of each call: the `condition` of `Invariant`, the `variant` of `Variant` and the `exitCondition` of `Until`.
   - It must be a lambda whose body is a single expression: an expression body, or a block with one `return`.
   - Anything else is reported: a block with statements, a method group, or a delegate variable.
3. **Formulas and terms.**
   - `Invariant` and `Until` conditions are checked as formulas in positive position, exactly like `Dbc.Def` conditions.
   - The `Variant` expression is checked as a term: linear integer arithmetic over uninterpreted pure functions. A quantifier, comparison or other formula inside it is checked as it would be anywhere else in a term.
4. **Variables.** Captured locals and parameters are variables of the logic, like clause parameters.
5. **Same diagnostic.** CCK0009, with the same reasons, plus one new reason: "a loop clause must be a single expression".

## 8. Non-Functional Requirements

- Performance: `LoopContract` is resolved once per compilation. Invocations are filtered by name (`Invariant`/`Variant`/`Until`) before any semantic query.
- Reliability: incomplete code (unresolved symbols, missing arguments) is skipped, not reported.
- Compatibility: unchanged (Roslyn 4.8, netstandard2.0 analyzer). Widening `AttributeUsage` is source- and binary-compatible.

## 9. UX / UI Notes

- User flow:
  1. Put `[DecidableContracts]` on the method that holds the loop.
  2. Read the warnings on the invariants, variant and exit condition.
  3. Rewrite them, or mark helper functions `[Pure]`.
- Edge cases:
  - loops inside lambdas and local functions are checked when an enclosing method or type is marked;
  - `Invariant` calls on types other than `ContractCheck.LoopContract` are ignored.

## 10. Technical Notes

- Proposed approach:
  - In `DecidabilityAnalyzer`, resolve `ContractCheck.LoopContract`.
  - For invocations named `Invariant`/`Variant`/`Until` whose target is a `LoopContract` method, check the opt-in by walking `ContainingSymbol` (methods, local functions, types).
  - Unwrap the delegate-creation and anonymous-function operations to reach the returned expression, then call `FragmentWalker.Clause` (formula) or a new `FragmentWalker.Term` entry point (variant).
  - The opt-in walk for `Dbc.Def` becomes the same symbol walk.
- Dependencies: none new.
- Risks / unknowns: a mutable captured variable is a different value at every check. That is fine: the logic treats it as a variable, as a verifier would.
- Open questions: none.

## 11. Acceptance Criteria

- [x] Loop clauses in code without `[DecidableContracts]` produce no CCK0009.
- [x] With the attribute on the enclosing method, its type or the assembly, linear invariants, bounded quantifiers, linear variants and linear `Until` conditions are silent.
- [x] CCK0009 is reported for each of:
  - a nonlinear invariant (e.g. `(long)root * root <= n`);
  - a nonlinear variant;
  - an `Until` with a non-`[Pure]` call;
  - a collection quantifier in an invariant;
  - a block-bodied lambda with statements;
  - a method group.
- [x] `[DecidableContracts]` on a method also opts in `Dbc.Def` calls in it.
- [x] `LoopAlgorithms.Max` and `BinarySearch` in the samples are marked `[DecidableContracts]` and build without warnings.
- [x] Feature README, README section, spec and docs updated; `dotnet build` and `dotnet test` pass.

## 12. Testing / Verification

- Manual test plan: mark `LoopAlgorithms.IntegerSqrt` `[DecidableContracts]` and see CCK0009 on `root * root`.
- Automated test coverage: new tests in `DecidabilityAnalyzerTests`, one per criterion, using `AnalyzerHarness`.
- Regression considerations: existing CCK0009 tests stay green.

## 13. Rollout / Follow-up

- Rollout plan: ships in PR #9 together with the docs follow-up of cedar-lattice-k4m8tz.
- Follow-up work: emit SMT-LIB for opted-in loops.

## 14. Changes during implementation

- **Delegate variables and method groups.** These are covered by separate tests: `Delegate_variables_as_loop_clauses_are_reported` and `Method_groups_as_loop_clauses_are_reported`. A block with a single `return` is accepted, as specified.
- **Manual check.** Marking `IntegerSqrt` and `Gcd` reports exactly the expected constructs:
  - `(long)root * root` in the invariant and in the variant;
  - `SpecGcd`, which isn't `[Pure]`.

  Only `Max` and `BinarySearch` stay marked in the samples.
- **ADRs.** No new ADR. This is the follow-up that ADR 0012 lists, not a new decision. ADR bodies stay unchanged (append-only).
