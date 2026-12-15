namespace ContractCheck;

/// <summary>Reports a failed inline contract (<c>Dbc.Requires</c>, <c>Dbc.Ensures</c>, …) through <see cref="FailureReporter"/>.</summary>
internal static class InlineContracts
{
    /// <summary>Whether <see cref="Dbc.CheckingLevel"/> includes clauses of <paramref name="kind"/>.</summary>
    public static bool Checked(ClauseKind kind) => CheckingLevels.Includes(CheckingLevels.Current, kind);

    /// <summary>
    /// Reports the failure if the checking level includes <paramref name="kind"/>. The condition was already evaluated (it is
    /// an argument), so the level only decides whether it is reported.
    /// </summary>
    public static void Fail(ClauseKind kind, string method, string conditionText, string? userMessage, string member, string file, int line, Type? exceptionType = null)
    {
        if (!Checked(kind))
        {
            return;
        }

        if (exceptionType is not null && TypedExceptionFactory.WhyNotConstructible(exceptionType) is { } reason)
        {
            throw new InvalidOperationException($"Dbc.{method} cannot throw: {reason}.");
        }

        string condition = SourceText.Normalize(conditionText) ?? "(condition)";
        string site = file.Length == 0 ? member : $"{member}, {Path.GetFileName(file)}:{line}";

        // Inside a [ContractInvariantMethod] run by a proxy, report against the proxied call.
        InvariantScope? scope = InvariantScope.Current;
        FailureReporter.Report(new ContractFailure(
            CompiledClause.FailureKindOf(kind),
            condition,
            userMessage,
            $"Dbc.{method}({condition})",
            InterfaceType: scope?.InterfaceType,
            Member: scope?.Member,
            TypedException: exceptionType,
            MethodName: scope is null ? member : scope.Member?.Name ?? ContractViolationException.CreationMethodName,
            Location: scope is null ? $"in {site}" : $"in {site}, {scope.Trigger}"));
    }
}
