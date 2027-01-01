# ContractCheck – verification conditions for implementations

## 1. Metadata

| Field | Value |
| --- | --- |
| **Feature name** | Verification conditions (VCs) for `[DecidableContracts]` implementations |
| **Spec ID** | summit-ledger-k7p2qw |
| **Status** | Done |
| **Author** | Claude (Claude Code session for jk09) |
| **Owner** | jk09 |
| **Reviewers** | jk09 |
| **Created on** | 2026-12-26 21:00 +00:00 |
| **Last updated** | 2026-12-31 10:34 +00:00 |
| **Affected features** | `ContractCheck/Features/Decidability` (VC generation, docs); `ContractCheck.Analyzers` (`SmtTranslator` gains a state-aware mode, new `SymbolicExecutor`/`VcBuilder`, `SmtLibGenerator` emits `Verify_*` scripts); `ContractCheck.Samples` (new `Verified/Wallet` sample) |
| **Target release** | ContractCheck 0.2.0 |
| **Related links** | harbor-quill-r6n2vx and ADR 0017 (SMT-LIB scripts), whose follow-up list includes "verification conditions for implementations"; ember-trellis-p3w9qd (loop clauses); design doc §2.3–2.5 (Hoare logic, weakest preconditions, loop rule) and §10.1 (deductive verifiers) |

## 2. Summary

- **Problem statement:** The SMT-LIB scripts check that a contract is consistent, but not that an implementation meets it. A wrong `Withdraw` body passes every query today.
- **Desired outcome:** For each class marked `[DecidableContracts]` that implements an opted-in interface, the build emits a `Verify_<Class>.smt2` script. It holds one query per verification condition of each implemented member, as Hoare triples `{inv ∧ pre} body {inv ∧ post}` computed by symbolic execution of the body. `unsat` means the VC holds; `sat` gives z3's counterexample. Members with unsupported constructs are listed as not verified, with the reason.

## 3. Background and Context

- **Current behavior:** The scripts contain clause definitions and consistency queries. Implementation bodies are never read.
- **Motivation:** The owner asked (2026-12-26) for VCs for implementations, and chose:
  - opted-in classes of decidable interfaces;
  - core statements, modular calls and `Dbc.Loop` loops;
  - output in the SMT-LIB scripts;
  - mathematical integers, with no overflow VCs.
- **Checked against main (d286e33) on 2026-12-26:**
  - The MSBuild target extracts every `SmtLib.*.smt2.g.cs`, so `Verify_*` scripts need no change there.
  - Existing scripts say "every (check-sat) should answer sat"; `Verify_*` scripts expect `unsat` and need their own header.
  - CI emits the samples' scripts but doesn't run z3 on them.
  - `[DecidableContracts]` on a method (as in the `Loops` sample) checks its clauses only; it doesn't opt its class in to verification.
  - Proxies check no invariants when a member throws, and a call on `this` doesn't go through the proxy at all. The VCs have to cover both (requirement 6).
- **Related issues or references:**
  - Hoare logic and the loop rule (invariant on entry, preservation, variant decrease, exit), design doc §2.
  - Modular verification: calls are replaced by the callee's contract.

## 4. Goals

- Sound VCs for the supported subset of C#. A member is either verified against its full contract or reported as not verified; nothing in between is silently assumed.
- VCs that reuse the clause translation and the fragment of CCK0009, so the same decidable logic applies.
- A sample whose members all verify (every VC query `unsat` in z3).

## 5. Non-Goals

- Constructors: whether the invariants hold for a new object isn't checked (listed as not verified; `Dbc.Make` still checks it at run time).
- Exceptions the body doesn't throw itself: null dereferences, division by zero, index errors, and exceptions from callees that declare no `EnsuresOnThrow`.
- Changes to the object from outside the interface's members, such as public setters or derived classes.
- Integer overflow, IEEE semantics, arrays written by the body, heap objects other than `this`, aliasing, and concurrency.
- Loops without a `Dbc.Loop` contract, recursion, `async`/`await`, `try`/`catch`/`finally`, `goto`, `switch` statements, LINQ in bodies, and lambdas other than `Dbc.Loop`'s.
- Running z3 during the build, or reporting results as diagnostics.
- Proving termination of anything but `Dbc.Loop` loops with a variant.

## 6. User Stories

- As an author of a contract and its implementation, I want z3 to tell me whether `Withdraw` really keeps `Balance == old Balance - amount` and the invariant, so that I find the bug before a test does.
- As a reviewer, I want each unproven member listed with the construct that stopped it, so that I know what was and wasn't checked.

## 7. Functional Requirements

1. **Scope.** A class is verified when it carries `[DecidableContracts]` (on the class, a containing type or the assembly) and implements at least one interface with `Dbc.Def` contracts in an opted-in contract class of the same compilation.
   - Every member of such an interface that the class implements gets VCs against:
     - its preconditions, postconditions and throw postconditions;
     - the interface invariants;
     - the class's `[ContractInvariantMethod]` conditions (`Dbc.Invariant`), which are invariants over the implementation's own fields.
   - Getters that the contract calls are interpreted by their implementation, not left uninterpreted.
2. **State model.**
   - The state is the instance fields of `this`. An auto-property is its backing field.
   - Each field has a constant per version, e.g. `|Wallet.balance@0|`, `|Wallet.balance@1|`.
   - Parameters and locals are constants or SSA versions.
   - In a contract clause:
     - a read of an interface getter on the receiver becomes the implementation's getter: a field read for an auto-property, the getter's expression body evaluated in that state, or a state-indexed uninterpreted function when neither applies;
     - `OldValue` evaluates in the entry state;
     - `Result` is the returned value.
3. **Supported statements.** A body is executed symbolically along all paths, with `ite` merges at joins. Supported:
   - **Data flow:** expression bodies; local declarations and assignments, including compound assignments, `++` and `--`; assignments to fields and auto-properties of `this`.
   - **Control flow:** `if`/`else`, `return`, and `throw new E(...)`. A throw is an exceptional exit checked against `EnsuresOnThrow<E'>` where `E` is `E'` or derives from it.
   - **Calls:**
     - calls on `this` to members of the opted-in interface are modular: assert the callee's preconditions and the invariants, havoc every field, assume the callee's postconditions and the invariants;
     - if the callee declares `EnsuresOnThrow<E>`, the call also has an exceptional exit that assumes that clause;
     - pure calls follow CCK0009's purity rules: a pure call on `this` is inlined if it is expression-bodied, and otherwise becomes a state-indexed uninterpreted function;
     - pure static calls are uninterpreted functions, with `Math` and `CompareTo` expanded as in the clause translation;
     - `Dbc.*` inline checks become asserts (`Requires`/`Assert` are VCs) or assumptions (`Assume`).
   - **Loops:** a `while` loop preceded by `var loop = Dbc.Loop()…Start()` and calling `loop.Step()` at the end of its body, or a `Dbc.Loop().From(…).Until(…).Body(…).Run()` chain. Both use the loop rule:
     - the invariants hold on entry;
     - the fields and locals the body assigns are havocked;
     - the invariants, the loop guard and the body together re-establish the invariants;
     - the variant is non-negative and strictly decreases;
     - after the loop, the invariants and the negated guard are assumed.
   - Anything else makes the member **not verified**, with the construct and line.
4. **VCs and queries.**
   - Each VC is emitted as `(push 1)`, its hypotheses asserted, `(assert (not <goal>))`, `(check-sat)`, `(pop 1)`. The expected answer is `unsat`.
   - Each query has a comment naming:
     - the member;
     - the VC kind: postcondition, invariant (on return, on throw, before a call), throw postcondition, callee precondition, inline check, loop entry, loop preservation or variant;
     - the path (the branch conditions taken);
     - the source line.
   - The script header explains `unsat` = verified and `sat` = counterexample (run `(get-model)` after it).
5. **Scripts.**
   - Each verified class gets a script named `Verify_<Class>`: in `ContractCheck.Generated.SmtLib`, and written to `obj/…/smt/Verify_<Class>.smt2` by the existing MSBuild target.
   - The script declares everything it needs, so it doesn't depend on the interface script.
   - Not-verified members appear as `; not verified: <member>: <reason> [file(line)]`.
6. **Soundness rules.**
   - A call or construct the executor can't model never becomes an assumption: the member is not verified.
   - Pure calls whose value depends on `this` are indexed by the state version, so they can't carry values across a state change. The same holds for reads of other objects, because a modular call may change them.
   - Every member may assume the invariants on entry, so they must hold wherever another member can start: on return, on throw, and before each modular call.
   - A postcondition or invariant to prove, or a callee precondition or invariant to assert, that is outside the fragment makes the member not verified. A clause that would only be assumed is left out, with a comment.
   - Recursion, direct or through other members, makes the member not verified.
   - The script header lists what isn't checked (section 5).

## 8. Non-Functional Requirements

- Performance: only opted-in classes are executed. Paths are merged with `ite` rather than enumerated, so the script size is linear in the body size for code without loops.
- Reliability: incomplete or invalid code produces no script for that class, and never a generator crash.
- Compatibility: Roslyn 4.8 / netstandard2.0. No new package dependencies.

## 9. UX / UI Notes

- User flow:
  1. Mark the implementing class `[DecidableContracts]`.
  2. Run `dotnet build -p:ContractCheckEmitSmtLib=true`.
  3. Run `z3 obj/Debug/net10.0/smt/Verify_Wallet.smt2` and expect one `unsat` per VC.
  4. For a `sat`, add `(get-model)` after that query to see the counterexample.
- Edge cases:
  - a class implementing several opted-in interfaces gets one script with all of them;
  - explicit interface implementations are supported;
  - a member implemented in a base class is verified only if that base class is opted in.

## 10. Technical Notes

- Proposed approach:
  - `SmtTranslator` gets an optional environment that resolves parameters, locals, fields, `this` getters, `Result` and old state. Without one, it behaves as it does today.
  - A new `SymbolicExecutor` walks the body's `IOperation` tree. It keeps a variable map, a path condition and a list of exits, merging at joins.
  - A `VcBuilder` turns exits, calls, checks and loops into queries.
  - `SmtLibGenerator` adds a class-declaration pipeline for opted-in classes, finds the contract clauses of their interfaces in the compilation, and emits `Verify_*` scripts.
- Dependencies: none new. CI already installs z3.
- Risks / unknowns:
  - mapping interface getters to implementations (expression bodies, explicit implementations);
  - matching the `Dbc.Loop` `Start`/`Step` pattern;
  - keeping the generator fast on large classes.
- Open questions: none.

## 11. Acceptance Criteria

- [x] No `Verify_*` script is generated for classes without `[DecidableContracts]`, or for classes whose interfaces have no opted-in contract.
- [x] For a correct implementation, every VC answers `unsat` in z3. The implementation covers:
  - field updates;
  - `if`/`else` with an early `return`;
  - a `throw` checked against `EnsuresOnThrow`;
  - a modular call to another member;
  - expression-bodied getters;
  - a `[ContractInvariantMethod]`;
  - a `Dbc.Loop` while-loop and a `Run` chain.
- [x] For deliberately wrong implementations, z3 answers `sat` on the right query:
  - a postcondition broken on one branch;
  - a broken invariant;
  - a missing callee precondition;
  - an invariant broken at a call on `this`, and at a `throw`;
  - a non-preserved loop invariant;
  - a non-decreasing variant.
- [x] Unsupported constructs, such as a `for` loop without `Dbc.Loop`, `try`, or an impure call on another object, make the member `; not verified` with the reason, and produce no queries for it.
- [x] A member whose postcondition is outside the fragment is `; not verified`, not verified against the remaining clauses.
- [x] Constructors of a verified class are listed as not verified.
- [x] The expected exact text is produced for one small verified member.
- [x] The `Verified/Wallet` sample is marked `[DecidableContracts]`. `dotnet build ContractCheck.Samples -p:ContractCheckEmitSmtLib=true` writes `Verify_Wallet.smt2`, z3 answers `unsat` for every query in it (also in CI), and the sample has a runtime test.
- [x] The NonNullStack sample isn't opted in to verification, because it writes arrays (documented as an example of what's out of scope).
- [x] Feature README, README, `CHANGELOG.md`, spec and ADR (next free number) are updated. `dotnet build` and `dotnet test` pass.

## 12. Testing / Verification

- Manual test plan: the sample build, then z3 on `Verify_Wallet.smt2`, then break `Withdraw` locally and see `sat`.
- Automated test coverage: `ContractCheck.Tests/Analyzers/VerificationConditionTests.cs`, with z3-backed tests (skipped without z3) and text assertions.
- Regression considerations: the existing SMT-LIB and CCK0009/CCK0010 tests stay green. The translator without an environment is unchanged.

## 13. Rollout / Follow-up

- Rollout plan: part of the opt-in SMT-LIB output. Nothing changes for code that doesn't opt in.
- Follow-up work:
  - constructors (field initializers and constructor bodies establish the invariants);
  - overflow VCs;
  - array writes (SMT array theory);
  - other heap objects and frames;
  - solver results as diagnostics.

## 14. Changes during implementation

- Hypotheses are asserted once per member, before the queries that may use them and guarded by the path they hold on, instead of again in each query. This keeps scripts linear in the body.
- Conditions that can't fail because the object's state didn't change (invariants at the exit of a getter) get no query. A member with no obligations says `nothing to prove`.
- `VcBuilder` only collects and renders; the obligations are created in `SymbolicExecutor`. `ContractIndex` and `VerifiedClass` find the contracts and the class's state, and `ImplementationVerifier` writes the script.
- Loop rule: the class invariants aren't added to a loop's invariants. A loop that calls members of `this` has to state the ones it needs, as `Wallet.DepositCoins` does.
- Also not verified, with the reason: async and generic members, `ref`/`out`/`in` parameters, events, a getter or `[Pure]` member that changes state, and a contract member with preconditions called inside a larger expression.
- Also rejected, because the uninterpreted-function view would be wrong for them: delegate calls, user-defined operators and `Equals`, boxing, and reads such as `DateTime.Now` that differ within one state.
- ADR 0019 was drafted with Status `Proposed` and accepted by the owner on 2026-12-31.
