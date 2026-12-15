using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.Contracts;
using System.Linq.Expressions;
using System.Reflection;

namespace ContractCheck;

/// <summary>
/// The <see cref="ContractInvariantMethodAttribute">[ContractInvariantMethod]</see> methods of a proxy's target: class
/// invariants over the implementation's own state, run wherever the proxy checks interface invariants – at creation and
/// after every non-pure member (for async members, when the task succeeds). Failures inside them (<c>Dbc.Invariant</c>)
/// are reported against the proxied interface and member through <see cref="InvariantScope"/>.
/// </summary>
internal static class ImplementationInvariants
{
    private const BindingFlags DeclaredInstanceAndStatic =
        BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static readonly ConcurrentDictionary<Type, Lazy<Entry>> Cache = new();

    /// <summary>Throws <see cref="InvalidOperationException"/> when <paramref name="targetType"/> has an invalid invariant method.</summary>
    public static void Validate(Type targetType) => _ = For(targetType);

    /// <summary>Whether the target's invariant methods run after a call of <paramref name="member"/>.</summary>
    public static bool Apply(Type interfaceType, MethodInfo member, Type targetType) =>
        !For(targetType).IsEmpty
        && CheckingLevels.Includes(CheckingLevels.Current, ClauseKind.Invariant)
        && !ContractAttributes.IsPure(member)
        && !ContractAttributes.RuntimeCheckingDisabled(interfaceType, member);

    /// <summary>Runs the invariant methods for a new proxy, unless the level or a <c>[ContractOption]</c> leaves invariants out.</summary>
    public static void CheckCreation(Type interfaceType, object target)
    {
        if (!For(target.GetType()).IsEmpty
            && CheckingLevels.Includes(CheckingLevels.Current, ClauseKind.Invariant)
            && !ContractAttributes.RuntimeCheckingDisabled(interfaceType, member: null))
        {
            Check(target, interfaceType, member: null);
        }
    }

    /// <summary>Runs every invariant method of <paramref name="target"/>, base class first, reporting failures against the proxied call.</summary>
    public static void Check(object target, Type interfaceType, MethodInfo? member)
    {
        foreach (Invariant invariant in For(target.GetType()))
        {
            using (InvariantScope.Enter(interfaceType, member))
            {
                invariant.Run(target);
            }
        }
    }

    private static ImmutableArray<Invariant> For(Type targetType)
    {
        Entry entry = Cache.GetOrAdd(targetType, static t => new Lazy<Entry>(() => Build(t), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        return entry.Error is { } error ? throw new InvalidOperationException(error) : entry.Invariants;
    }

    private static Entry Build(Type targetType)
    {
        List<Type> hierarchy = [];
        for (Type? type = targetType; type is not null && type != typeof(object); type = type.BaseType)
        {
            hierarchy.Insert(0, type);
        }

        List<Invariant> invariants = [];
        foreach (Type type in hierarchy)
        {
            foreach (MethodInfo method in type.GetMethods(DeclaredInstanceAndStatic).Where(static m => m.IsDefined(typeof(ContractInvariantMethodAttribute), inherit: false)).OrderBy(static m => m.MetadataToken))
            {
                if (WhyInvalid(method) is { } reason)
                {
                    return new Entry([], $"Invalid contract invariant method {TypeNames.Format(type)}.{method.Name}: {reason}.");
                }

                ParameterExpression target = Expression.Parameter(typeof(object), "target");
                Action<object> run = Expression.Lambda<Action<object>>(Expression.Call(Expression.Convert(target, type), method), target).Compile();
                invariants.Add(new Invariant(method, run));
            }
        }

        return new Entry([.. invariants], null);
    }

    /// <summary>The CodeContracts rules for invariant methods; <c>CCK0011</c> reports the same reasons at compile time.</summary>
    internal static string? WhyInvalid(MethodInfo method) =>
        method.IsStatic ? "an invariant method must be an instance method"
        : method.ReturnType != typeof(void) ? "an invariant method must return void"
        : method.GetParameters().Length > 0 ? "an invariant method must not have parameters"
        : method.IsGenericMethodDefinition ? "an invariant method must not be generic"
        : null;

    private sealed record Invariant(MethodInfo Method, Action<object> Run);

    private sealed record Entry(ImmutableArray<Invariant> Invariants, string? Error);
}

/// <summary>
/// The proxied call an invariant method runs for, so inline checks inside it (<c>Dbc.Invariant</c>) report the interface,
/// the member and where the check came from. Restored on dispose, so nested proxies keep their own scope.
/// </summary>
internal sealed class InvariantScope : IDisposable
{
    [ThreadStatic]
    private static InvariantScope? current;

    private readonly InvariantScope? previous;

    private InvariantScope(Type interfaceType, MethodInfo? member, InvariantScope? previous)
    {
        InterfaceType = interfaceType;
        Member = member;
        this.previous = previous;
    }

    public static InvariantScope? Current => current;

    public Type InterfaceType { get; }

    /// <summary>The proxied member, or <see langword="null"/> for the check <see cref="Dbc.Make{T}(T)"/> makes at creation.</summary>
    public MethodInfo? Member { get; }

    public string Trigger => Member is null ? "checked by Dbc.Make" : $"checked after {TypeNames.Format(InterfaceType)}.{Member.Name}";

    public static InvariantScope Enter(Type interfaceType, MethodInfo? member) => current = new InvariantScope(interfaceType, member, current);

    public void Dispose() => current = previous;
}
