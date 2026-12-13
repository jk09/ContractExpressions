# ContractCheck – Eiffel loop invariants and loop variants

## 1. Metadata

| Field | Value |
| --- | --- |
| **Feature name** | Loop invariants and loop variants (`Dbc.Loop`) |
| **Spec ID** | lantern-meadow-q7k2zp |
| **Status** | Active |
| **Author** | Claude (Claude Code session for jk09) |
| **Owner** | jk09 |
| **Reviewers** | jk09 |
| **Created on** | 2026-12-13 10:00 +00:00 |
| **Last updated** | 2026-12-13 12:00 +00:00 |
| **Affected features** | `ContractCheck/Features/Loops` (new), `ContractCheck/Features/Failures` (location and method name of failures outside a proxy); `ContractCheck.Samples` (loop sample, loop contracts in `MaxUtils`, `ArrayExtensions`) |
| **Target release** | ContractCheck 0.2.0 |
| **Related links** | jk09/bassia (applies `Dbc.Loop` to a few loops of `Bassia.Core`) |

## 2. Summary

- **Problem statement:** ContractCheck covers Eiffel's preconditions, postconditions and class invariants, but not its loop invariants and loop variants, so loop correctness and termination arguments stay in comments.
- **Desired outcome:** `Dbc.Loop()` states loop invariants and a loop variant, checks them on entry and after every iteration, and reports failures like every other contract failure.

## 3. Background and Context

- **Current behavior:** Contracts only exist on interface members, checked by a `Dbc.Make` proxy.
- **Motivation:** The owner asked (2026-12-13) for Eiffel's loop (in)variants, with the C# shape left to the implementer, applied to the submodule's tests and to a few cases in Bassia.
- **Related issues or references:** Eiffel loop semantics (ECMA-367 §8.15): the invariant holds after `from` and after every execution of the body; the variant is a non-negative integer that decreases with every iteration.

## 4. Goals

- Eiffel-shaped loops (`from`, `invariant`, `until`, `loop`, `variant`) in C#.
- Loop contracts around ordinary C# loops without restructuring them.
- Failures that read like the other contract failures and that property tests treat as failures.

## 5. Non-Goals

- Compile-time verification or an analyzer for loop clauses.
- Loop contracts in expression trees / `Dbc.Def`.
- New checking levels; loop contracts follow the `Full` level.

## 6. User Stories

- As a developer, I want to write the Eiffel maximum loop with its invariants and variant in C# so that a wrong loop fails at the iteration that breaks it.
- As a developer, I want to add an invariant and a variant to an existing `while`/`foreach` loop with two extra calls.
- As a test author, I want loop contract failures inside implementations to fail FsCheck properties.

## 7. Functional Requirements

1. `Dbc.Loop()` returns a `LoopContract`; `Invariant(Func<bool>, tag?)` adds invariants, `Variant(Func<long>, tag?)` sets the single variant, `From`, `Until`, `Body` set the Eiffel parts, all before the loop starts.
2. `Run()` executes `From`, checks the clauses, then while `Until` is false runs `Body` and checks the clauses; it returns the iteration count.
3. `Start()` runs `From` (if any) and checks the clauses; `Step()` counts an iteration and checks the clauses.
4. A check evaluates every invariant in declaration order, then the variant: it must be ≥ 0, and after an iteration < the previous value.
5. A failure raises `Contract.ContractFailed` and throws `ContractViolationException` (kind `Invariant`, `Condition` = the clause's source text, `UserMessage` = the tag, or for the variant its tag and values, `ContractText` = `loop invariant <tag>: …` / `loop variant: …`, `Method` = the enclosing method) unless a handler marks it handled.
6. Below `ContractCheckingLevel.Full` no condition or variant is evaluated; neither are they for `Dbc.Loop(check: false)`.
7. Usage errors (clause after start, second variant/From/Until/Body, `Step` before `Start`, `Run` without `Until`/`Body`, null delegates) throw `InvalidOperationException` / `ArgumentNullException`.

## 8. Non-Functional Requirements

- Performance: one delegate call per clause per iteration; nothing when checking is below `Full`.
- Compatibility: .NET 8, 9, 10; no change to existing public behaviour.

## 9. UX / UI Notes

- Edge cases: an exception thrown by a condition propagates unchanged; a handled failure lets the loop continue.

## 10. Technical Notes

- Proposed approach: new feature folder `Features/Loops`; `FailureReporter` gains an optional method name and location for failures outside a proxy. See ADR 0011.
- Open questions: none – the owner left the C# shape to the implementer.

## 11. Acceptance Criteria

- [x] AC1: The Eiffel maximum loop from the request runs with `From`/`Invariant`/`Until`/`Body`/`Variant`/`Run` and keeps its contract on every non-empty array (FsCheck) – `LoopContractTests.Eiffel_maximum_keeps_its_contract`.
- [x] AC2: Invariants are checked on entry and after every iteration in declaration order; a broken one fails at the breaking iteration – `LoopContractTests`.
- [x] AC3: A variant passes exactly when non-negative and strictly decreasing (FsCheck) – `Variants_pass_exactly_when_non_negative_and_strictly_decreasing`.
- [x] AC4: `Start`/`Step` work around `while` and `foreach` with `break` – `LoopContractTests`.
- [x] AC5: Failures raise `Contract.ContractFailed`, are kind `Invariant`, and are not entry-check failures – `LoopContractEventTests`, `LoopSampleTests`.
- [x] AC6: Below `Full`, or with `Dbc.Loop(check: false)`, no clause is evaluated – `LoopContractSettingsTests`, `A_loop_contract_switched_off_evaluates_nothing_but_Run_still_loops`.
- [x] AC7: The samples use loop contracts (`MaxUtils`, `ArrayExtensions`, new `Loops/LoopAlgorithms`), with property tests in `ContractCheck.Samples.PropertyTests` (`LoopAlgorithmsProperties`).
- [x] AC8: `dotnet test ContractExpressions.sln` passes in Debug and Release.
- [x] AC9: README, feature README, features index, ADR 0011 and the skill reference document `Dbc.Loop`.

## 12. Testing / Verification

- Automated test coverage: `ContractCheck.Tests/Loops/LoopContractTests.cs` (facts + FsCheck properties), `ContractCheck.Samples.PropertyTests/LoopAlgorithmsProperties.cs`; existing sample properties (`MaxUtilsProperties`, `MyMathProperties`) now also exercise the loop contracts in `MaxUtils` and `ArrayExtensions`.
- Regression considerations: the known `Max` empty-array defect stays (its loop contract allows `seen == 0`).

## 13. Rollout / Follow-up

- Follow-up work: analyzer hints for a `LoopContract` whose `Step` is never called.

## 14. Changes during implementation

- Added `Dbc.Loop(bool check)`: Bassia keeps its contract checks off by default (`BASSIA_CONTRACTS`), so its loop contracts need a per-call-site switch rather than the process-wide checking level.
