#define CONTRACTS_FULL

using System.Diagnostics.Contracts;

namespace ContractCheck.Tests.Enforcement.ImplementationInvariants;

/// <summary>
/// <c>[ContractInvariantMethod]</c> methods of a proxy's target run wherever interface invariants are checked: at
/// creation and after non-pure members, async ones on completion (spec lichen-orbit-w8d3jf).
/// </summary>
public class ImplementationInvariantTests
{
    [Fact]
    public void Invariant_methods_run_at_creation_and_after_non_pure_members_only()
    {
        var counter = new Counter();
        ICounter proxy = Dbc.Make<ICounter>(counter);
        Assert.Equal(1, counter.Checks); // at creation

        proxy.Increment();
        Assert.Equal(2, counter.Checks);

        _ = proxy.Value;          // getter
        _ = proxy.Peek();         // [Pure]
        Assert.Equal(2, counter.Checks);

        Assert.Throws<InvalidOperationException>(() => proxy.Fail());
        Assert.Equal(2, counter.Checks); // not after a member that threw
    }

    [Fact]
    public void A_broken_implementation_invariant_reports_the_proxied_call()
    {
        ICounter proxy = Dbc.Make<ICounter>(new Counter());

        ContractViolationException exception = Expect.Violation(ContractFailureKind.Invariant, () => proxy.Corrupt());

        Assert.Equal("value >= 0", exception.Condition);
        Assert.Equal("Dbc.Invariant(value >= 0)", exception.ContractText);
        Assert.Equal(typeof(ICounter), exception.InterfaceType);
        Assert.Equal(nameof(ICounter.Corrupt), exception.Method);
        Assert.Equal(nameof(ICounter.Corrupt), exception.Member?.Name);
        Assert.Matches(@"^Invariant failed: value >= 0 \(in ObjectInvariant, ImplementationInvariantTests\.cs:\d+, checked after ICounter\.Corrupt\)$", exception.Message);
    }

    [Fact]
    public void A_target_that_breaks_its_invariant_from_the_start_is_rejected_by_Make()
    {
        ContractViolationException exception = Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Make<ICounter>(new Counter(start: -1)));

        Assert.Equal(ContractViolationException.CreationMethodName, exception.Method);
        Assert.Null(exception.Member);
        Assert.EndsWith(", checked by Dbc.Make)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Base_class_invariant_methods_run_first_and_all_methods_run()
    {
        var target = new DerivedCounter();
        Dbc.Make<IPlain>(target).Touch();

        Assert.Equal(["Base", "Derived1", "Derived2", "Base", "Derived1", "Derived2"], target.Log);
    }

    [Fact]
    public void Interfaces_without_contracts_still_check_implementation_invariants() =>
        Expect.Violation(ContractFailureKind.Invariant, () => Dbc.Make<IPlain>(new BrokenPlain()).Touch());

    [Fact]
    public async Task Async_members_check_the_invariant_when_the_task_succeeds()
    {
        var counter = new Counter();
        ICounter proxy = Dbc.Make<ICounter>(counter);

        await proxy.IncrementAsync();
        Assert.Equal(2, counter.Checks);

        await Expect.ViolationAsync(ContractFailureKind.Invariant, () => proxy.CorruptAsync());
    }

    [Fact]
    public void Runtime_checking_switched_off_skips_implementation_invariants()
    {
        var counter = new Counter();
        Dbc.Make<IUnchecked>(counter).Corrupt();

        Assert.Equal(0, counter.Checks);
    }

    [Theory]
    [InlineData(typeof(StaticInvariant), "StaticInvariant.Check: an invariant method must be an instance method")]
    [InlineData(typeof(ReturningInvariant), "ReturningInvariant.Check: an invariant method must return void")]
    [InlineData(typeof(ParameterInvariant), "ParameterInvariant.Check: an invariant method must not have parameters")]
    [InlineData(typeof(GenericInvariant), "GenericInvariant.Check: an invariant method must not be generic")]
    public void Invalid_invariant_methods_are_rejected_by_Make(Type targetType, string message)
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => Dbc.Make<IPlain>((IPlain)Activator.CreateInstance(targetType)!));

        Assert.Equal($"Invalid contract invariant method {message}.", exception.Message);
    }
}

[Collection(GlobalSettings.Name)]
public sealed class ImplementationInvariantLevelTests : IDisposable
{
    public void Dispose() => Dbc.CheckingLevel = ContractCheckingLevel.Full;

    [Theory]
    [InlineData(ContractCheckingLevel.PreAndPost)]
    [InlineData(ContractCheckingLevel.Preconditions)]
    [InlineData(ContractCheckingLevel.None)]
    public void Levels_below_Full_skip_implementation_invariants(ContractCheckingLevel level)
    {
        Dbc.CheckingLevel = level;
        var counter = new Counter();

        Dbc.Make<ICounter>(counter).Corrupt();

        Assert.Equal(0, counter.Checks);
    }
}

public interface ICounter
{
    int Value { get; }

    [Pure]
    int Peek();

    void Increment();

    void Corrupt();

    void Fail();

    Task IncrementAsync();

    Task CorruptAsync();
}

[ContractOption("runtime", "checking", false)]
public interface IUnchecked
{
    void Corrupt();
}

public interface IPlain
{
    void Touch();
}

public class Counter(int start = 0) : ICounter, IUnchecked
{
    private int value = start;

    public int Checks { get; private set; }

    public int Value => value;

    public int Peek() => value;

    public void Increment() => value++;

    public void Corrupt() => value = -1;

    public void Fail() => throw new InvalidOperationException("failed");

    public async Task IncrementAsync()
    {
        await Task.Yield();
        value++;
    }

    public async Task CorruptAsync()
    {
        await Task.Yield();
        value = -1;
    }

    [ContractInvariantMethod]
    private void ObjectInvariant()
    {
        Checks++;
        Dbc.Invariant(value >= 0);
    }
}

public class BaseCounter : IPlain
{
    public List<string> Log { get; } = [];

    public void Touch()
    {
    }

    [ContractInvariantMethod]
    private void BaseInvariant() => Log.Add("Base");
}

public sealed class DerivedCounter : BaseCounter
{
    [ContractInvariantMethod]
    private void Derived1() => Log.Add("Derived1");

    [ContractInvariantMethod]
    private void Derived2() => Log.Add("Derived2");
}

public sealed class BrokenPlain : IPlain
{
    private bool touched;

    public void Touch() => touched = true;

    [ContractInvariantMethod]
    private void ObjectInvariant() => Dbc.Invariant(!touched);
}

#pragma warning disable CA1822, IDE0060, IDE0051 // invalid on purpose
public sealed class StaticInvariant : IPlain
{
    public void Touch()
    {
    }

    [ContractInvariantMethod]
    private static void Check()
    {
    }
}

public sealed class ReturningInvariant : IPlain
{
    public void Touch()
    {
    }

    [ContractInvariantMethod]
    private bool Check() => true;
}

public sealed class ParameterInvariant : IPlain
{
    public void Touch()
    {
    }

    [ContractInvariantMethod]
    private void Check(int x)
    {
    }
}

public sealed class GenericInvariant : IPlain
{
    public void Touch()
    {
    }

    [ContractInvariantMethod]
    private void Check<T>()
    {
    }
}
#pragma warning restore CA1822, IDE0060, IDE0051
