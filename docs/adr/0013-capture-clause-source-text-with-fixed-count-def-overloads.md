# 0013. Capture clause source text with fixed-count `Dbc.Def` overloads

- Status: Proposed
- Date: 2026-12-15
- Features: Definitions, Enforcement
- Spec: quill-harbor-r4t8mz

## Context
Failure messages printed clauses from the expression tree. That text differs from the source: `int.MinValue` becomes
`-2147483648`, `!` and comments are lost, closures and constants change. `[CallerArgumentExpression]` gives the exact
text, but such a parameter must be optional, and an optional parameter cannot follow `Dbc.Def`'s `params` clause array.
If it comes before the array, every positional call `Dbc.Def(sel, c1, c2)` breaks.

## Options considered
1. **Fixed-count overloads, keeping `params`.** Every existing call compiles unchanged, but the API gains 376 generated
   overloads and calls with more than 8 clauses get no source text.
2. **A breaking signature (array without `params`, or a builder).** Fewer overloads, but every contract class, the
   analyzer, the code fix and the docs change.
3. **A source generator or interceptor.** Exact text without new overloads, but it ships a generator in the package and
   depends on an experimental compiler feature.

## Decision
Option 1. For each of the 47 `params` overloads, add overloads taking 1–8 clauses as ordinary parameters, followed by
optional `[CallerArgumentExpression]` strings. C# prefers a candidate applicable in its normal form to a `params`
candidate applicable only in its expanded form, so existing calls bind to the new overloads with no edits.
`tools/GenerateDefTextOverloads.cs` generates them from the `params` overloads. There is no 0-clause overload,
because it would make `Dbc.Def(sel, [c1, c2])` ambiguous: a collection expression also converts to `string`.

## Consequences
- Messages, definition errors and `Dbc.Clauses<T>()` quote clauses as written. `ExpressionPrinter` stays as the
  fallback (0 or more than 8 clauses, a clause passed as a variable, explicit `null` text).
- The assembly and IntelliSense lists grow. If 8 turns out too small, raise `MaxClauses` and regenerate.
- A change to a `params` overload must be followed by a run of the generator.
