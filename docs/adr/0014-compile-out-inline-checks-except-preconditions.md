# 0014. Compile out inline checks except preconditions

- Status: Proposed
- Date: 2026-12-15
- Features: Inline
- Spec: birch-signal-t6m4wd

## Context
Inline contracts (`Dbc.Requires`, `Dbc.Ensures`, …) run in every call of ordinary methods, so their cost matters more
than at interface boundaries. Eiffel monitors assertions per build, and the design doc's §5.9 library keeps
preconditions always on and makes the other checks `[Conditional]`. `Dbc.CheckingLevel` already switches checks at run
time, but a check it skips still evaluates its argument.

## Options considered
1. **Runtime level only** – one switch; but arguments (often expensive quantifiers) are always evaluated.
2. **`[Conditional("CONTRACTS_FULL")]` on everything** – free when off; but preconditions guard callers and would vanish in builds that forget the symbol.
3. **`[Conditional("CONTRACTS_FULL")]` on Ensures/Assert/Assume/Invariant, preconditions always compiled, plus the runtime level for all** – free internal checks when off, preconditions kept.

## Decision
Option 3, the CodeContracts and design-doc split: callers' bugs are always caught, internal checks are a build choice.
`CONTRACTS_FULL` is the symbol the library already requires for `Contract.*` clauses, so there is one switch to learn.
`Ensuring` returns a value and cannot be conditional; the level decides whether its postcondition runs.

## Consequences
- A file without `CONTRACTS_FULL` silently drops `Dbc.Ensures`/`Assert`/`Assume`/`Invariant`, like `Debug.Assert` in Release; the README says so.
- `[DoesNotReturnIf(false)]` still informs flow analysis where the call was removed (as with `Debug.Assert`).
