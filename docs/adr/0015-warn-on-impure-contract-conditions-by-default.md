# 0015. Warn on impure contract conditions by default

- Status: Proposed
- Date: 2026-12-15
- Features: Decidability, Inline (analyzer CCK0010)
- Spec: fennel-quarry-z3h8pk

## Context
Contract checks can be switched off (checking levels, `[Conditional("CONTRACTS_FULL")]` inline checks, `Dbc.Loop(false)`),
so a condition with a side effect makes checked and unchecked runs differ (design doc §9.5). CodeContracts warned on
calls to non-`[Pure]` members. ContractCheck checked purity only inside the opt-in decidability rule (CCK0009).

## Options considered
1. **Opt-in, like `[DecidableContracts]`** – no noise; but the people who need it most never opt in.
2. **On by default, `[Pure]` only** – CodeContracts' rule; but every LINQ or `string` call warns.
3. **On by default, `[Pure]` plus a list of known side-effect-free BCL members** – idiomatic clauses stay quiet; unknown calls ask the author.

## Decision
Option 3, a warning. The list (`PurityRules`) is shared with CCK0009, so both rules agree on what is pure. In
`[DecidableContracts]` scopes CCK0009 already reports impure calls, so CCK0010 stays silent there.

## Consequences
- Existing code may get new warnings for its own query methods; `[Pure]` fixes them and also spares those members the proxy's invariant check.
- `[Pure]` is trusted, not verified; checking `[Pure]` bodies is follow-up work.
- A missing BCL member on the list is a false positive: add it to `PurityRules`.
