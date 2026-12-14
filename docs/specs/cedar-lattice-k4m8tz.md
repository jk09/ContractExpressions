# ContractCheck – compile-time check of contract decidability

## 1. Metadata

| Field | Value |
| --- | --- |
| **Feature name** | Decidable contracts (`[DecidableContracts]`, analyzer CCK0009) |
| **Spec ID** | cedar-lattice-k4m8tz |
| **Status** | Done |
| **Author** | Claude (Claude Code session for jk09) |
| **Owner** | jk09 |
| **Reviewers** | jk09 |
| **Created on** | 2026-12-14 12:00 +00:00 |
| **Last updated** | 2026-12-14 12:50 +00:00 |
| **Affected features** | `ContractCheck/Features/Decidability` (new: the opt-in attribute and the feature README); `ContractCheck.Analyzers` (new `DecidabilityAnalyzer`, descriptor CCK0009); `ContractCheck.Samples` (one contract class opts in) |
| **Target release** | ContractCheck 0.2.0 |
| **Related links** | Design doc "Design by Contract: Program Verification in Eiffel, C# and F#": §2.10 *Decidability and what tools can do*, §7.5 *Refinement types*, §9.5 *Purity*, §10.1 *How a deductive verifier works* |

## 2. Summary

- **Problem statement:** A clause is any boolean C# expression. Many such expressions are fine to check at run time, but no tool can ever prove them statically. Nonlinear arithmetic, quantifiers over collections, LINQ, impure calls and alternating quantifiers all fall in this group. Today nothing tells the author whether a contract could be handed to an SMT-based verifier (Dafny/Boogie style, refinement types) or only to the run-time proxy.
- **Desired outcome:** A contract class can opt in with `[DecidableContracts]`. The analyzer then warns (CCK0009) at every sub-expression of a clause that takes it outside a decidable logic, names the reason, and suggests a decidable rewrite where one exists.

## 3. Background and Context

- **Current behavior:** CCK0001–CCK0008 check that `Dbc.Def` clauses are well formed, with the same rules `Dbc.Make` applies at run time. They say nothing about the logic a condition belongs to.
- **Motivation:** The design doc (§2.10) names three ways to cope with undecidability: restrict the problem, ask for help, or give up soundness. ContractCheck's run-time checks give up completeness. This feature adds "restrict the problem". It checks at compile time that a contract stays inside the fragment SMT solvers decide without help (§7.5, §10.1): quantifier-free linear arithmetic over integers and reals, equality with uninterpreted functions, and bounded integer quantifiers without alternation. Such contracts can later be translated to a verifier, so authors can keep them in that fragment on purpose.
- **Related issues or references:** Liquid Haskell, F* and Dafny draw refinements from the same fragment (doc §7.5). Bradley–Manna–Sipma array property fragment (bounded ∀ over index ranges). CodeContracts' `[Pure]` (doc §9.5).

## 4. Goals

- A per-contract-class (or per-assembly) opt-in, so existing code and samples stay silent.
- A precise and explainable fragment. Every diagnostic names the construct and the reason it is undecidable.
- Purity is part of the fragment: only pure calls are uninterpreted functions.

## 5. Non-Goals

- Proving contracts, translating them to SMT-LIB, Boogie or Dafny, or running a solver.
- Decidability of whole verification conditions (combining clauses, method bodies, loops, frames). The check is per clause.
- Integer overflow and IEEE semantics. Integral types are modelled as mathematical integers and `decimal` as reals. `float`/`double` are rejected rather than modelled.
- Checking `Dbc.Loop` clauses, and checking that `[Pure]` methods really are pure.
- Any change to run-time behaviour.

## 6. User Stories

- As a contract author preparing contracts for a static verifier, I want the compiler to tell me which clauses no decision procedure can handle, so that I can rewrite them while I write them.
- As a reader of a contract class marked `[DecidableContracts]`, I want to know every clause is in a decidable logic, so that I can trust a solver-backed tool to give a definite answer for it.

## 7. Functional Requirements

1. **Opt-in.** `ContractCheck.DecidableContractsAttribute` (public, sealed, not `[Conditional]`) can be applied to classes and assemblies. The analyzer checks a `Dbc.Def`/`Dbc.DefSetter` call when the attribute is on the type that contains the call, on one of its containing types, or on the assembly. Otherwise it reports nothing.
2. **What is checked.** The condition argument (the first argument) of every clause: `Requires`, `Requires<TException>`, `Ensures`, `EnsuresOnThrow<TException>`, `Invariant`, `Assert` and `Assume`. This includes interface-level invariants. Message arguments and selectors are not checked. Clauses that CCK0002 already rejects are skipped.
3. **The fragment.** A condition is decidable when it is a formula built only from:
   - **Atoms:** `bool` constants, comparisons `== != < <= > >=` of terms, `is null`/`is not null`, constant, relational and type patterns (with `and`/`or`/`not`), and boolean terms.
   - **Connectives:** `! && || & | ^` on `bool`, and `?:` with a formula as its condition.
   - **Terms:**
     - constants;
     - clause parameters and quantifier indexes;
     - `Contract.Result<T>()`, `Contract.OldValue(term)`, `Contract.ValueAtReturn(out placeholder)` and `Dbc.Out<T>`/`Dbc.Ref<T>` placeholders;
     - field reads, property getters, indexer getters and array element reads on terms, treated as uninterpreted functions;
     - calls to pure methods with term arguments, also treated as uninterpreted functions;
     - unary `+ -`, binary `+ -`, `*` with at least one constant operand, and `/ %` with a non-zero constant divisor;
     - `?:` between terms;
     - conversions between integral, `char`, enum and `decimal` types, and reference/nullable conversions.
   - **Bounded quantifiers:** `Contract.ForAll(lo, hi, i => φ)` and `Contract.Exists(lo, hi, i => φ)`, where `lo` and `hi` are terms and `φ` is a formula. A quantifier is effectively universal when it is a `ForAll` in positive position or an `Exists` under an odd number of negations, and existential otherwise. Quantifiers nested inside each other must all be effectively of the same kind (no alternation). A quantifier must not appear where it has both polarities: as an operand of `==`, `!=` or `^` on `bool`, or in the condition of `?:`.
4. **Purity.** A method call is pure when one of these holds:
   - the method or its containing type is marked `[Pure]`;
   - it is a property or indexer getter;
   - it is a user-defined operator other than `*`, `/` and `%`, which follow the rules for arithmetic operators;
   - it is on a fixed list of known-pure BCL methods: `Math.Abs/Min/Max/Sign` on integral and `decimal` types (piecewise linear), `object.Equals`, `object.ReferenceEquals`, `string.IsNullOrEmpty`, `Nullable<T>.HasValue/Value/GetValueOrDefault()`, and `Equals`/`CompareTo` on primitive types.
5. **Diagnostic.** **CCK0009 *Contract outside the decidable fragment*.** Warning, category `ContractCheck`. It is reported on the smallest offending sub-expression (the analyzer doesn't descend into it), once per offending sub-expression. The message names the construct and the reason. At least these reasons are distinguished:
   - nonlinear arithmetic (`x * y`, `/` or `%` by a non-constant or zero);
   - floating-point arithmetic or comparison;
   - bitwise and shift operators on integers;
   - a quantifier over a collection, with the hint `Contract.ForAll(0, xs.Length, i => …xs[i]…)`;
   - quantifier alternation;
   - a quantifier in a position with both polarities;
   - a lambda or LINQ query outside a bounded quantifier;
   - a call to a method that is not known to be pure, with the hint "mark it [Pure] if it has no side effects";
   - an operation that is not a logical term: object creation, assignment, increment, `await`, `throw`, string interpolation, `typeof`, `default`, `sizeof`, `checked` with side effects.
6. **Release tracking.** CCK0009 is listed in `AnalyzerReleases.Unshipped.md` and in the README's analyzer table.

## 8. Non-Functional Requirements

- Performance: one `IOperation` walk per clause, and only in opted-in classes. No extra symbol lookups when the attribute is absent from the compilation.
- Reliability: the analyzer never throws on incomplete code. Erroneous operations are skipped, not reported.
- Compatibility: Roslyn 4.8 / netstandard2.0, like the existing analyzers. The attribute ships in `ContractCheck` for net8.0–net10.0.

## 9. UX / UI Notes

- User flow: put `[DecidableContracts]` on a contract class and see warnings in the IDE as you type, then rewrite the flagged clauses or move them to a contract class without the attribute.
- Edge cases:
  - clauses inside generic contract helpers (open types) are still checked, because the fragment doesn't depend on the type arguments;
  - `Contract.OldValue` of a quantifier index is a term;
  - the `ForAll`/`Exists` overloads over `IEnumerable<T>` are always reported, even with a pure predicate.

## 10. Technical Notes

- Proposed approach:
  - New `ContractCheck.Analyzers/DecidabilityAnalyzer.cs`. On a compilation start, resolve `ContractCheck.DecidableContractsAttribute`, `Dbc`, `Contract`, `PureAttribute` and the placeholders. Register an invocation action that finds `Dbc.Def`/`DefSetter` calls in opted-in types.
  - For each clause, get the condition's `IOperation`. Walk it with a small recursive classifier: `Formula(op, polarity, quantifierKind?)` and `Term(op)`. Each returns whether the node is in the fragment and reports at the first node that isn't.
  - Linearity is decided on the operation tree: an operand is a "constant" when `op.ConstantValue.HasValue`.
  - The attribute lives in `ContractCheck/Features/Decidability/DecidableContractsAttribute.cs`, with that folder's README.
- Dependencies: none new.
- Risks / unknowns:
  - The fragment is syntactic. A decidable formula written in an unusual shape, such as `x * y` where `y` is always 2, is reported. This is accepted, because the message explains the rewrite.
  - The list of known-pure BCL methods will need to grow.
- Open questions: none.

## 11. Acceptance Criteria

- [x] Without `[DecidableContracts]`, no CCK0009 is reported, even for clauses outside the fragment.
- [x] With the attribute on the contract class, a containing type or the assembly, the linear, quantifier-free and bounded-quantifier clauses of the samples (e.g. `amount > 0`, `a.Balance == Contract.OldValue(a.Balance) - amount`, `Contract.ForAll(0, x.Count, i => x[i] != null)`) are silent.
- [x] CCK0009 is reported, with the reason in the message, for each of:
  - nonlinear `*`, and `/` or `%` by a variable;
  - `float`/`double`;
  - bitwise operators;
  - collection `ForAll`/`Exists`;
  - LINQ;
  - alternation (`Exists(… ForAll(…))`, `Exists(… !Exists(…))` and `!ForAll(… Exists(…))`);
  - a quantifier under `==` on `bool`;
  - a non-`[Pure]` method call;
  - object creation.
- [x] Calls to `[Pure]` methods, getters, indexers and the known-pure BCL methods are silent.
- [x] Each diagnostic covers the smallest offending sub-expression.
- [x] One sample contract class in `ContractCheck.Samples` is marked `[DecidableContracts]` and builds without warnings (`TreatWarningsAsErrors`).
- [x] CCK0009 is listed in `AnalyzerReleases.Unshipped.md` and the README; the feature README for `Decidability` exists and is indexed in `docs/features.md`.
- [x] `dotnet build` and `dotnet test` pass.

## 12. Testing / Verification

- Manual test plan: open a sample contract class, add `[DecidableContracts]` and a nonlinear clause, and see CCK0009 in the build output.
- Automated test coverage: `ContractCheck.Tests/Analyzers/DecidabilityAnalyzerTests.cs`, using the existing `AnalyzerHarness`. There is one `ReportsAsync` test per reason and one `SilentAsync` test per accepted construct and for the opt-out case.
- Regression considerations: the existing analyzer tests must stay green. The new analyzer is added to `AnalyzerHarness.AllAnalyzers`, so snippets without the attribute must stay silent.

## 13. Rollout / Follow-up

- Rollout plan: ships with the analyzer in the `ContractCheck` package and is off unless a class opts in.
- Follow-up work:
  - check `Dbc.Loop` invariants and variants;
  - emit SMT-LIB for opted-in clauses;
  - a purity analyzer for `[Pure]` method bodies;
  - an option for full Presburger quantifiers.

## 14. Changes during implementation

- **Corrected example.** The alternation example `!ForAll(… ForAll(…))` in the acceptance criteria was wrong: it is ∃∃, so there is no alternation. It is replaced by `Exists(… !Exists(…))` and `!ForAll(… Exists(…))`, which the tests cover.
- **Patterns.** Clauses are expression trees, and C# rejects `is` patterns there (CS8122). Pattern handling in the analyzer is therefore only defensive. `is null` is written as `== null`.
- **Extra reasons.** Two reasons were added beyond the list in requirement 5:
  - a bounded quantifier used as a function argument ("used as a value");
  - string concatenation.
- **Sample.** The opted-in sample is `NonNullStackContracts` / `NonNullStackWithUpdatesContracts`. They are already decidable, so opting in changes nothing at run time. An assembly-wide trial run also flagged every expected construct in the other samples:
  - `float` in `BankAccount` and `CreditDebit`;
  - collection quantifiers in `Max`, `Loops` and `Devscovery`;
  - nonlinear `%` and `*` in `Loops`;
  - non-`[Pure]` `Available` in `Inventory`;
  - `Type.IsAssignableFrom` in `Operations`.
- **ADR.** ADR 0012 was drafted with Status `Proposed` and accepted by the owner on 2026-12-14.
