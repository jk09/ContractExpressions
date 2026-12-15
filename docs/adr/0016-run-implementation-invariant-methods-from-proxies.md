# 0016. Run implementation invariant methods from proxies

- Status: Proposed
- Date: 2026-12-15
- Features: Enforcement, Inline
- Spec: lichen-orbit-w8d3jf

## Context
Interface invariants (`Dbc.Def`) can only talk about what an interface exposes. Eiffel's class invariants and
CodeContracts' `[ContractInvariantMethod]` also constrain an implementation's private state. The BCL attribute exists,
but `Contract.Invariant` in a method body needs the retired rewriter and terminates the process.

## Options considered
1. **Leave it to users** – call a `CheckInvariant()` by hand after each mutator (design doc §5.4); easy to forget.
2. **Read `Contract.Invariant` calls out of the method's IL** – keeps CodeContracts code unchanged, but needs an IL decompiler and still can't evaluate the calls.
3. **Run `[ContractInvariantMethod]` methods from `Dbc.Make` proxies; the methods use `Dbc.Invariant`** – plain C#, no IL work; checked at the same points as interface invariants.

## Decision
Option 3. The proxy runs the target's invariant methods (base class first) right after the interface invariants, with
the same rules: at creation, after non-pure members, async on success, `Full` level, `[ContractOption]` respected.
A thread-local `InvariantScope` lets `Dbc.Invariant` failures inside them report the proxied interface and member.
Signatures follow CodeContracts (parameterless, non-generic instance methods returning `void`), enforced by
`Dbc.Make` and analyzer CCK0011.

## Consequences
- Objects not behind a proxy don't get their invariant methods checked.
- Migrating CodeContracts code means replacing `Contract.Invariant` with `Dbc.Invariant` inside invariant methods (CCK0007 points there).
- An invariant method that calls proxied members of its own object recurses, as in CodeContracts.
