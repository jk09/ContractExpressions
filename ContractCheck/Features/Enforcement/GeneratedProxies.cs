using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ContractCheck.CompilerServices;

/// <summary>
/// The table of proxies the ContractCheck source generator emitted. Called by generated code only; keep it compatible across
/// versions, because generated code is compiled into the user's assembly.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedProxies
{
    /// <summary>Makes <c>Dbc.Make</c> use <paramref name="factory"/> for <typeparamref name="T"/>; the first registration wins.</summary>
    /// <typeparam name="T">The contract interface.</typeparam>
    /// <param name="factory">Creates a generated proxy, a <see cref="GeneratedProxy{T}"/>, around a target.</param>
    public static void Register<T>(Func<T, T> factory)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        Interlocked.CompareExchange(ref Table<T>.Factory, factory, null);
    }

    /// <summary>The generated factory for <typeparamref name="T"/>, or <see langword="null"/> when the generator emitted none.</summary>
    internal static Func<T, T>? Find<T>()
        where T : class
    {
        if (Volatile.Read(ref Table<T>.Factory) is null && !Volatile.Read(ref Table<T>.ModuleInitialized))
        {
            // The registration is in a module initializer of the interface's assembly (or of the calling one, which has run).
            // Runtimes may delay it until the module's code is first used, and naming the interface isn't such a use.
            RuntimeHelpers.RunModuleConstructor(typeof(T).Module.ModuleHandle);
            Volatile.Write(ref Table<T>.ModuleInitialized, true);
        }

        return Volatile.Read(ref Table<T>.Factory);
    }

    private static class Table<T>
        where T : class
    {
        public static Func<T, T>? Factory;
        public static bool ModuleInitialized;
    }
}

/// <summary>Base class of the proxies the ContractCheck source generator emits. Used by generated code only.</summary>
/// <typeparam name="T">The contract interface.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class GeneratedProxy<T>
    where T : class
{
    private readonly T target;

    /// <summary>Creates a proxy that forwards to <paramref name="target"/>.</summary>
    /// <param name="target">The implementation to check.</param>
    protected GeneratedProxy(T target) => this.target = target;

    /// <summary>Runs a call of <paramref name="member"/> with the contract checks around it.</summary>
    /// <param name="member">The called member.</param>
    /// <param name="arguments">The arguments, in declaration order.</param>
    /// <returns>The member's result; <see langword="null"/> for <see langword="void"/> members.</returns>
    protected object? Invoke(GeneratedProxyMember member, params object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(member);
        return ContractInvoker.Invoke(typeof(T), target, member.Method, arguments, member.Call);
    }
}

/// <summary>One interface member of a generated proxy: its identity and a direct call of it. Used by generated code only.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class GeneratedProxyMember
{
    /// <summary>Describes a member of a generated proxy.</summary>
    /// <param name="declaringType">The interface that declares the member.</param>
    /// <param name="name">The method's metadata name; <c>get_…</c> or <c>set_…</c> for property accessors.</param>
    /// <param name="parameterTypes">The parameter types.</param>
    /// <param name="call">Calls the member on a target with the given arguments.</param>
    /// <exception cref="MissingMethodException">The interface has no such public method.</exception>
    public GeneratedProxyMember(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type declaringType,
        string name,
        Type[] parameterTypes,
        Func<object, object?[], object?> call)
    {
        ArgumentNullException.ThrowIfNull(declaringType);
        ArgumentNullException.ThrowIfNull(call);
        Method = declaringType.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, binder: null, parameterTypes, modifiers: null)
            ?? throw new MissingMethodException(declaringType.FullName, name);
        Call = call;
    }

    internal MethodInfo Method { get; }

    internal Func<object, object?[], object?> Call { get; }
}
