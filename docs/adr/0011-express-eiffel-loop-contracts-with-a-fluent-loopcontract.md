# 0011. Express Eiffel loop contracts with a fluent LoopContract

- Status: Accepted
- Date: 2026-12-13
- Features: Loops, Failures
- Spec: lantern-meadow-q7k2zp

## Context
Eiffel loops carry `invariant` and `variant` clauses; C# has no keywords for them and `Dbc.Def` only reaches interface
members through a proxy. Loop contracts live inside method bodies, next to local variables.

## Options considered
1. **Expression-tree clauses like `Dbc.Def`** – printable conditions, but expression trees can't capture `ref` locals,
   spans or `await`, and compiling a tree per loop execution is slow.
2. **A source generator / analyzer rewriting annotated loops** – closest to keywords, but a large tooling investment
   and invisible control flow.
3. **A fluent runtime object with delegate clauses** – `Dbc.Loop().Invariant(…).Variant(…)`, the source text taken
   from `CallerArgumentExpression`; either runs the loop itself (`From`/`Until`/`Body`/`Run`, the Eiffel shape) or
   wraps any C# loop (`Start`, `Step`).

## Decision
Option 3. Failures reuse `FailureReporter` with kind `Invariant` (the BCL has no loop kinds; `Assert` would make
property tests discard the case as an entry-check failure) and a `loop invariant`/`loop variant` contract text.
Loop clauses belong to the `Full` checking level, like `Assert`. Variants are `long`.

## Consequences
- Loop contracts work in any method, with or without a proxy, in `async` methods and around `break`.
- Forgetting `Step()` in the wrapping form leaves iterations unchecked; the Eiffel form can't forget it.
- Conditions are delegates: no definition-time validation and no analyzer rules for them.
