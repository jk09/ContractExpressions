# ContractCheck – contracts call only pure members (`[Pure]`, analyzer CCK0010)

## 1. Metadata

| Field | Value |
| --- | --- |
| **Feature name** | Purity check for contract conditions (CCK0010) |
| **Spec ID** | fennel-quarry-z3h8pk |
| **Status** | Active |
| **Author** | Claude (Claude Code session for jk09) |
| **Owner** | jk09 |
| **Reviewers** | jk09 |
| **Created on** | 2026-12-15 22:10 +00:00 |
| **Last updated** | 2026-12-15 22:09 +00:00 |
| **Affected features** | `ContractCheck.Analyzers` (new `PurityAnalyzer`, descriptor CCK0010, purity rules shared with `DecidabilityAnalyzer`); `ContractCheck/Features/Failures`, `ContractCheck/Features/Enforcement` (their query APIs marked `[Pure]`); `ContractCheck.Samples` (members called from clauses marked `[Pure]`) |
| **Target release** | ContractCheck 0.2.0 |
| **Related links** | Design doc §9.5 *Purity: the rule that makes checking safe*, §5.6 (side effects in `Debug.Assert`); ADR 0012 (decidability uses the same purity notion); spec birch-signal-t6m4wd |

## 2. Summary

- **Problem statement:** A contract condition that changes state makes the program behave differently depending on whether checks run. Checking levels, `[Conditional("CONTRACTS_FULL")]` inline checks and `Dbc.Loop(false)` all switch checks off. CodeContracts' static checker warned when a contract called a member not marked `[Pure]`. ContractCheck checks purity only inside the opt-in decidability rule (CCK0009).
- **Desired outcome:** An on-by-default warning, CCK0010, for every call in a contract condition to a member not known to be pure, and for every assignment or increment in one. The fix is `[Pure]` on the member, or a pure rewrite of the condition.

## 3. Background and Context

- **Current behavior:** The runtime already reads `[Pure]`: interface invariants are not checked after `[Pure]` members. `DecidabilityAnalyzer.IsPure` knows getters, operators, `[Pure]` members and types, and a short BCL list.
- **Motivation:** Design doc §9.5: "A custom analyzer that flags assertion arguments calling non-[Pure] methods is a practical safeguard in a contract-heavy codebase."

## 4. Goals

- Goal 1: Warn on impure calls and on mutation in every contract condition ContractCheck evaluates: `Dbc.Def`/`DefSetter` clauses, `Dbc.Loop` `Invariant`/`Variant`/`Until`, and the inline `Dbc.Requires`/`Ensures`/`Ensuring`/`Assert`/`Assume`/`Invariant` conditions.
- Goal 2: A known-pure list large enough that idiomatic clauses (LINQ queries, string and collection reads, `Math`, records, immutable collections) don't warn.
- Goal 3: ContractCheck's own query APIs and the samples are `[Pure]`-clean.

## 5. Non-Goals

- Non-goal 1: Proving purity. `[Pure]` is trusted, as in CodeContracts. Checking that a `[Pure]` method body is pure is follow-up work.
- Non-goal 2: Runtime enforcement.

## 6. User Stories

- As a developer, I want a warning when `Contract.Ensures(x.Pop() > 0)` would change the stack in checked builds only.
- As a developer, I want `[Pure]` on my interface's `IsEmpty()` to silence the warning and to tell the proxy that the member doesn't need invariant checks after it.

## 7. Functional Requirements

1. **CCK0010** (warning, category ContractCheck): reported on each invocation, object member access or mutation inside a contract condition that isn't known to be pure. The message reads `{Type}.{Member} is not known to be pure; contract conditions must not change state, because checks can be switched off – mark it [Pure] if it has no side effects`. Mutation (assignment, compound assignment, increment/decrement) gets its own message: `contract conditions must not assign ...`.
2. **Where:** the clause lambdas of `Dbc.Def`/`DefSetter`, including the invariant form. The condition lambdas of `LoopContract.Invariant`, `Variant` and `Until`. The `condition` argument of `Dbc.Requires`, `Requires<T>`, `Ensures`, `Assert`, `Assume` and `Invariant`, and the `postcondition` lambda of `Dbc.Ensuring`. Lambdas nested in a condition (LINQ predicates) are analysed too. Selector lambdas aren't conditions and are not analysed.
3. **Known pure** (shared `PurityRules`, also used by CCK0009):
   - property getters, user-defined operators and conversions;
   - members or types marked `[Pure]`, including the original definition of a constructed generic;
   - compiler-generated (implicitly declared) members, such as record `Equals`/`ToString`;
   - `readonly` struct members;
   - delegate `Invoke`;
   - `System.Diagnostics.Contracts.Contract` and `ContractCheck.Dbc` placeholder reads;
   - whole types: `string`, `Math`, `MathF`, `Enumerable`, `Convert`, `char`, primitive numerics and `decimal`, `Nullable<T>`, `TimeSpan`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `Guid`, `Version`, `Uri`, `BigInteger`, `Index`, `Range`, and every type in `System.Collections.Immutable`;
   - `object` members `Equals`, `GetHashCode`, `ToString`, `GetType` and `ReferenceEquals`;
   - on `System.Array` and on types in `System.Collections`, `.Generic`, `.ObjectModel` and `.Concurrent`, the read-only members `Contains`, `ContainsKey`, `ContainsValue`, `IndexOf`, `LastIndexOf`, `Exists`, `TrueForAll`, `Find`, `FindIndex`, `FindLast`, `FindLastIndex`, `FindAll`, `GetRange`, `BinarySearch`, `TryGetValue`, `Peek`, `TryPeek`, `ConvertAll`, `IsSubsetOf`, `IsSupersetOf`, `IsProperSubsetOf`, `IsProperSupersetOf`, `Overlaps`, `SetEquals` and `ToArray`;
   - `Equals`, `CompareTo` and `GetHashCode` of any type.
4. **CCK0009** keeps its own behaviour: LINQ and collection quantifiers are still reported first. It now shares `PurityRules`, so members newly known as pure are treated as uninterpreted functions there.
5. **Library:** `ContractFailureExtensions.GetContractFailureKind`/`IsEntryCheckFailure`, `Dbc.HasContracts` and `Dbc.Clauses<T>` are marked `[Pure]`, in files that define `CONTRACTS_FULL`.
6. **Samples** build warning-free (they use `TreatWarningsAsErrors`): every member they call from a clause and that isn't on the list gets `[Pure]` on the interface.

## 8. Non-Functional Requirements

- Performance: one operation-tree walk per condition, like CCK0009.
- Compatibility: a new warning that is on by default. Users silence it with `[Pure]` or `#pragma`/`.editorconfig`. Release notes mention it.

## 9. UX / UI Notes

- Edge cases: an interface member used in a clause on its own interface (`x.IsEmpty()`) warns until it is marked `[Pure]`. That is intended, because it is the CodeContracts rule. Calls inside `Contract.OldValue(...)` are also conditions.

## 10. Technical Notes

- Proposed approach: move `IsPure` from `DecidabilityAnalyzer` into `PurityRules`. Add `PurityAnalyzer`, which finds conditions the same way CCK0009 does (reusing its condition location helpers) and walks them with `IOperation`.
- Risks: noise on existing user code. The list in requirement 3 covers idiomatic clauses. Anything else is a real question for the author.

## 11. Acceptance Criteria

- [x] CCK0010 reports a non-`[Pure]` interface method, a `List<T>.Add`, an assignment and an increment in `Dbc.Def` clauses, `Dbc.Loop` clauses and inline `Dbc.*` conditions, at the exact span.
- [x] CCK0010 is silent on getters, operators, `[Pure]` members and types, LINQ, string, `Math`, collection reads, records, immutable collections, delegate `Invoke` and `Contract.*`.
- [x] Selector lambdas are not analysed.
- [x] CCK0009 tests pass unchanged, except for members newly known as pure.
- [x] Samples and the library build with no warnings, and the library's query APIs carry `[Pure]`.
- [x] Analyzer README section, `AnalyzerReleases.Unshipped.md` and the root README are updated.

## 12. Testing / Verification

- Automated test coverage: `PurityAnalyzerTests` (reports and silences per requirement 3), plus the existing analyzer suites.
- Regression considerations: `RuntimeAgreementTests` covers errors only, and CCK0010 is a warning. Check that it ignores warnings.

## 13. Rollout / Follow-up

- Follow-up work: verify `[Pure]` method bodies; a code fix that adds `[Pure]` to the called interface member.

## 14. Changes during implementation

- **Library `[Pure]`:** only `GetContractFailureKind` and `IsEntryCheckFailure`. `Dbc.HasContracts` and `Dbc.Clauses<T>` run contract classes the first time, and that registers clauses, so they are not pure. Enforcement didn't change.
- **No duplicates with CCK0009:** where `[DecidableContracts]` applies, CCK0010 skips `Def` and `Loop` clauses, because CCK0009 already reports impure calls and assignments there. Inline `Dbc.*` conditions, which CCK0009 doesn't analyse, are still checked.
- **Known-pure additions:** `System.Type` (its members only read reflection data) and built-in operators. Type names are compared by metadata name, because `ToDisplayString()` turns `System.String` into `string`.
- **Calls on the object being created** (collection initialisers, `new List<int> { 1 }`) and assignments to locals declared inside the condition (statement lambdas in `Ensuring`) are not reported.
- **Samples:** `IInventory.Available` and `LoopAlgorithms.SpecGcd` got `[Pure]`.
- **Existing tests:** a CCK0009 test pinned "string methods are not pure". It now asserts they are uninterpreted functions. `Loop_clauses_without_the_attribute_are_not_checked` now asserts no CCK0009, because CCK0010 rightly reports the unmarked `Gcd`. `RuntimeAgreementTests` accepts CCK0010 warnings: some tests count clause evaluations on purpose.
