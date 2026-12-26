# ContractCheck – SMT-LIB for decidable contracts

## 1. Metadata

| Field | Value |
| --- | --- |
| **Feature name** | SMT-LIB output for `[DecidableContracts]` clauses |
| **Spec ID** | harbor-quill-r6n2vx |
| **Status** | Done |
| **Author** | Claude (Claude Code session for jk09) |
| **Owner** | jk09 |
| **Reviewers** | jk09 |
| **Created on** | 2026-12-15 21:30 +00:00 |
| **Last updated** | 2026-12-16 20:25 +00:00 |
| **Affected features** | `ContractCheck/Features/Decidability` (SMT-LIB generator, MSBuild target); `ContractCheck.Analyzers` (new `SmtLibGenerator`, walker shared with `DecidabilityAnalyzer`); `ContractCheck` package (`build/ContractCheck.targets`); `ContractCheck.Samples` (imports the targets); CI (installs z3) |
| **Target release** | ContractCheck 0.2.0 |
| **Related links** | cedar-lattice-k4m8tz and ember-trellis-p3w9qd (CCK0009); ADR 0012 lists "emit SMT-LIB" as follow-up; design doc §10.1 (SMT solvers, Z3/CVC5) |

## 2. Summary

- **Problem statement:** CCK0009 guarantees that opted-in clauses are in a decidable logic, but nothing hands them to a solver. An author can't find out whether a contract is vacuous (its preconditions can never hold) or self-contradictory (its postconditions can't hold together).
- **Desired outcome:** For every opted-in interface contract and loop contract, the build produces an SMT-LIB 2.6 script. The script declares the logic symbols, defines each clause as a named predicate, and carries ready-made consistency queries that Z3 or CVC5 answer with `sat`/`unsat`.

## 3. Background and Context

- **Current behavior:** `DecidabilityAnalyzer` classifies clauses and reports CCK0009. There is no translation.
- **Motivation:** The owner asked (2026-12-15) to emit SMT-LIB for opted-in clauses, and chose:
  - a source generator that writes `.smt2` files through MSBuild;
  - definitions plus consistency queries;
  - tests that run Z3 when it is installed;
  - delivery after PR #10 merges.
- **Related issues or references:**
  - SMT-LIB 2.6 standard.
  - Z3 accepts `(set-logic ALL)`.
  - Analyzers and generators may not write files (RS1035), so the files are written by an MSBuild target from the generated sources.

## 4. Goals

- One `.smt2` script per contract interface and per `Dbc.Loop` chain in opted-in code, produced at build time.
- Scripts that load in Z3 without errors, where every query of a sound, non-vacuous contract answers `sat`.
- No new runtime dependency. The scripts are also available in the compiled assembly as constants.

## 5. Non-Goals

- Verification conditions for method bodies (wp of the implementation), frame conditions, and proving that variants decrease.
- Running a solver during the build, or reporting solver results as diagnostics.
- Modelling overflow or IEEE semantics. Integral types are `Int`, `decimal` is `Real`, and floating point never reaches the translator because CCK0009 rejects it.
- Translating clauses that CCK0009 reports. They are listed in the script as comments and left out.

## 6. User Stories

- As a contract author, I want an `.smt2` file per contract, so that I can ask Z3 whether my preconditions are satisfiable and my postconditions consistent.
- As a tool builder, I want each clause as a named SMT-LIB predicate, so that I can build my own verification conditions on top.

## 7. Functional Requirements

1. **Scope.** The generator covers the same calls CCK0009 checks: `Dbc.Def`/`Dbc.DefSetter` and `LoopContract.Invariant`/`Variant`/`Until` in code opted in with `[DecidableContracts]` (method, constructor, type or assembly).
2. **One script per group.**
   - Each contract interface gets one script, covering all `Dbc.Def` calls for it in the compilation: interface invariants and every member.
   - Each loop chain gets one script. A chain is the calls on one `Dbc.Loop()` expression, or on the local variable it is assigned to.
3. **Translation.**
   - **Sorts:** `bool` → `Bool`; integral types, `char` and enums → `Int`; `decimal` → `Real`; any other type → an uninterpreted sort named after the type (`(declare-sort |IAccount| 0)`).
   - **Constants and variables:**
     - the receiver (first clause parameter) is `this`;
     - other parameters are named after the selector's parameters;
     - `Contract.Result<T>()` is `result`;
     - `out`/`ref` placeholders, captured locals and static fields are constants;
     - `null` is a constant `|null T|` per sort;
     - string literals are constants;
     - each sort's `null` and string-literal constants are asserted distinct.
   - **Functions:** getters, indexers, instance fields, array elements, `Length` and `[Pure]` calls are uninterpreted functions, with the receiver as the first argument.
   - **`OldValue`:** `Contract.OldValue(e)` translates `e` with every state-dependent function replaced by its `old` twin (`|old IAccount.Balance|`). Parameters keep their value.
   - **Arithmetic:** C# semantics.
     - `/` and `%` by a constant use truncation toward zero, written with `div`/`mod` and `ite`.
     - `decimal /` is `/`.
     - `Math.Abs/Min/Max/Sign` and primitive `CompareTo` are expanded to `ite`.
     - `Equals`/`ReferenceEquals` on same-sort arguments are `=`.
     - Conversions are `to_real`/`to_int`. Conversions between other sorts are uninterpreted.
   - **Quantifiers:** `Contract.ForAll(lo, hi, i => φ)` → `(forall ((i Int)) (=> (and (<= lo i) (< i hi)) φ))`, and `Exists` → `(exists ((i Int)) (and (<= lo i) (< i hi) φ))`.
4. **Script layout.**
   - A header comment: group, source file and lines.
   - `(set-logic ALL)`.
   - Global declarations: sorts, `this`, functions and their `old` twins, null and literal constants.
   - Invariants as `(define-fun |invariant N| () Bool …)`.
   - One `(push 1)`…`(pop 1)` section per member, holding:
     - member constants;
     - `(define-fun |<member> requires N| …)`, plus `ensures N` and `ensures-on-throw N`, with `Assert`/`Assume` counted as preconditions;
     - query 1: old invariants and old preconditions, then `(check-sat)`;
     - query 2: query 1 plus invariants and postconditions, then `(check-sat)`;
     - query 3, only when there are `EnsuresOnThrow` clauses: old invariants, old preconditions and the throw postconditions, then `(check-sat)`.

     Pre-state clauses in the queries use the old translation.
   - Loop scripts:
     - constants for every captured variable;
     - `loop invariant N`, `until` and `(define-fun variant () Int …)`;
     - one query: all invariants and `(>= variant 0)`, then `(check-sat)`.
   - Clauses outside the fragment appear as `; skipped (CCK0009): <source text>`.
   - Each query is preceded by a comment saying what `sat` and `unsat` mean.
5. **Generated code.**
   - The generator adds one source per script (`<Name>.smt2.g.cs`). Each defines a constant in `internal static partial class ContractCheck.Generated.SmtLib` as a verbatim string.
   - It also adds `SmtLib.g.cs` with `IReadOnlyDictionary<string, string> Scripts`, mapping the script name to the text.
   - Nothing is generated when nothing is opted in.
6. **Files.**
   - `build/ContractCheck.targets` is packed into the package. With `ContractCheckEmitSmtLib=true` it turns on `EmitCompilerGeneratedFiles`.
   - After `CoreCompile`, it writes each script to `$(IntermediateOutputPath)smt/<Name>.smt2`, using an inline `RoslynCodeTaskFactory` task that extracts the verbatim string.
   - The default is off.

## 8. Non-Functional Requirements

- Performance: an incremental generator with equatable models. Only invocations named `Def`, `DefSetter`, `Invariant`, `Variant` or `Until` reach the semantic transform.
- Reliability: invalid code produces no script rather than a broken one. Symbol names are quoted `|…|`, with `|` and `\` replaced.
- Compatibility: Roslyn 4.8 / netstandard2.0. The MSBuild target uses only SDK-provided task factories.

## 9. UX / UI Notes

- User flow:
  1. Run `dotnet build -p:ContractCheckEmitSmtLib=true`.
  2. Run `z3 obj/Debug/net10.0/smt/INonNullStack.smt2`.
  3. Read one `sat` per query. An `unsat` points at a vacuous or contradictory contract.
- Edge cases:
  - generic contract interfaces (`INonNullStack<T>`) get a sort per closed or open type name;
  - several `Dbc.Def` calls for one interface across files are merged into one script;
  - a `Dbc.Loop` whose clauses are added through a local variable is one chain.

## 10. Technical Notes

- Proposed approach:
  - `FragmentWalker` gets a pluggable sink: the analyzer reports, the generator records problems.
  - A new `SmtTranslator` maps `IOperation` to SMT-LIB terms and collects declarations.
  - `SmtLibGenerator` (`IIncrementalGenerator`) produces per-clause records, then `Collect()`s and groups them into scripts.
- Dependencies: none new in the libraries. CI installs `z3` with apt.
- Risks / unknowns:
  - C# truncating division has to be encoded exactly.
  - Uninterpreted sort names for generic types.
  - Extracting the verbatim strings in MSBuild.
- Open questions: none.

## 11. Acceptance Criteria

- [x] Nothing is generated without `[DecidableContracts]`.
- [x] The generator produces the expected exact SMT-LIB text for a small interface contract:
  - requires, ensures with `OldValue` and `Result`;
  - an invariant;
  - a bounded quantifier;
  - `/` and `%` by constants;
  - `null`;
  - a `[Pure]` call.
- [x] The generator produces the expected SMT-LIB for a loop chain: invariants, `until` and the variant.
- [x] Clauses outside the fragment appear as `; skipped (CCK0009)` comments.
- [x] With z3 on PATH, z3 answers `sat` for every query of the sample-like contracts. A vacuous contract (`a > 0` and `a < 0`) answers `unsat` for query 1. Without z3 these tests are skipped with a message.
- [x] `ContractCheck.Generated.SmtLib.Scripts` is available in an opted-in compilation.
- [x] `dotnet build ContractCheck.Samples -p:ContractCheckEmitSmtLib=true` writes `.smt2` files for the opted-in samples (NonNullStack, `LoopAlgorithms.Max`, `BinarySearch`), and z3 answers `sat` for all of them.
- [x] CI installs z3. Feature README, README, spec and `docs/features.md` are updated. `dotnet build` and `dotnet test` pass.

## 12. Testing / Verification

- Manual test plan: the sample build with `ContractCheckEmitSmtLib=true`, then z3 on each file.
- Automated test coverage: `ContractCheck.Tests/Analyzers/SmtLibGeneratorTests.cs`, using `CSharpGeneratorDriver`. It covers text snapshots and z3 runs, which are skipped without z3.
- Regression considerations: the CCK0009 tests stay green after the walker refactoring.

## 13. Rollout / Follow-up

- Rollout plan: ships in the `ContractCheck` package and is off unless opted in. Files are only written when the property is set.
- Follow-up work:
  - verification conditions for implementations;
  - CVC5 in CI;
  - reporting solver results as diagnostics.

## 14. Changes during implementation

- **Interface invariants only.** An interface whose contract has only invariants gets one query: "the invariants can hold together".
- **Loop scripts.** `until` is defined but not used in the query, as specified. Loop invariant names use the tag when there is one (`|loop invariant in_range|`).
- **Sort names.** Reference types drop the nullable annotation, so `string?` and `string` share the sort `|string|`. Generic interfaces keep their type parameters, e.g. `|INonNullStack<T>|`.
- **Script names.**
  - Interfaces use an identifier made from the type name, e.g. `INonNullStack_T`.
  - Loops use `Loop_<Type>_<Method>_L<line>`, so a loop's name changes when lines above it move.
- **Import order (2026-12-26).** With the package installed, `ContractCheckEmitSmtLib=true` failed the build (MSB5029):
  NuGet imports `ContractCheck.targets` after the SDK has derived `CompilerGeneratedFilesOutputPath`. The targets file now
  sets that path itself. The samples import the file at the same point as NuGet, and CI emits their scripts.
- **Tests.**
  - Snapshot tests replace the source line numbers before comparing.
  - An extra z3 test checks that contradictory postconditions answer `unsat` for query 2.
  - Without z3 on PATH, the solver tests are skipped. This was verified by running them with a PATH that leaves z3 out.
- **Samples.** The sample build wrote `INonNullStack_T`, `INonNullStackWithUpdates_T`, `Loop_LoopAlgorithms_Max_L15` and `Loop_LoopAlgorithms_BinarySearch_L43`. z3 answers `sat` for every query in them.
- **ADR.** ADR 0017 was drafted with Status `Proposed` and accepted by the owner on 2026-12-20. It records the choice of a generator plus an MSBuild target over a run-time API or a CLI tool.
