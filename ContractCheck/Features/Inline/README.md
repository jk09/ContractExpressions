# Inline

Contracts inside method bodies (`Dbc.Requires`, `Dbc.Ensures`, `Dbc.Ensuring`, `Dbc.Assert`, `Dbc.Assume`, `Dbc.Invariant`), reported like proxy contracts: for concrete classes, private helpers and anything `Dbc.Make` doesn't proxy.

## Entry points
- `Dbc.Requires(cond, msg)` / `Dbc.Requires<TException>(cond, msg)` – preconditions, never compiled out – `Dbc.Inline.cs`
- `Dbc.Ensures` / `Dbc.Assert` / `Dbc.Assume` / `Dbc.Invariant` – `[Conditional("CONTRACTS_FULL")]`: removed, arguments included, from files that don't define the symbol – `Dbc.Inline.cs`
- `Dbc.Ensuring(result, r => …)` – checks a postcondition over a result and returns it; not conditional – `Dbc.Inline.cs`
- `InlineContracts.Fail` – builds the `ContractFailure` (condition text, `Dbc.<Method>(cond)`, `in <member>, <file>:<line>`) – `InlineContracts.cs`

## Invariants
- `condition` is `[DoesNotReturnIf(false)]`: after `Dbc.Requires(s is not null)` nullable analysis treats `s` as non-null – `InlineConditionalTests.Requires_makes_the_checked_variable_non_null_for_flow_analysis`
- Failures go through `FailureReporter` (`Contract.ContractFailed`, then `ContractViolationException`, or `TException` for `Requires<TException>`), with `Method` = the enclosing member and no interface – `InlineContractTests`, `InlineContractEventTests`
- Each `Dbc.CheckingLevel` checks the same kinds as for proxy clauses; `Ensuring` doesn't call its postcondition when postconditions are off – `InlineCheckingLevelTests`
- Inside a `[ContractInvariantMethod]` run by a proxy, failures carry the proxied interface and member and end `checked after I.M` / `checked by Dbc.Make` (`InvariantScope`, Enforcement) – `ImplementationInvariantTests.A_broken_implementation_invariant_reports_the_proxied_call`
- Without `CONTRACTS_FULL` only preconditions remain – `InlineConditionalTests.Only_preconditions_remain_in_a_file_without_CONTRACTS_FULL`

## Dependencies
- Features: Failures (`FailureReporter`, `TypedExceptionFactory`), Enforcement (`CheckingLevels`, `InvariantScope`), Definitions (`ClauseKind`, `SourceText`)
- External: none
- Config: `ContractCheck.CheckingLevel` (through Enforcement)

## Feature flags
| Flag | Default | Owner | Remove by |
|---|---|---|---|
| – | | | |

Spec: birch-signal-t6m4wd, lichen-orbit-w8d3jf · ADRs: 0014, 0016
