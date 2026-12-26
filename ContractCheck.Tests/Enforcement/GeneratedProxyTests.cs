#define CONTRACTS_FULL

using System.Diagnostics.Contracts;
using System.Reflection;
using ContractCheck.CompilerServices;
using ContractCheck.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace ContractCheck.Tests.Enforcement.Generated;

/// <summary>
/// Which proxy <c>Dbc.Make</c> returns. The rest of the suite checks the behaviour and runs on both paths: with generated
/// proxies, and with <c>-p:ContractCheckGenerateProxies=false</c>.
/// </summary>
public class GeneratedProxyTests
{
#if DISPATCH_PROXIES_ONLY
    private const bool Generated = false;
#else
    private const bool Generated = true;
#endif

    private static void AssertPath<T>(object proxy, bool generated)
        where T : class
    {
        Assert.Equal(generated, proxy is GeneratedProxy<T>);
        Assert.Equal(!generated, proxy is DispatchProxy);
    }

    [Fact]
    public void Contract_interfaces_get_a_generated_proxy_on_every_way_to_make_one()
    {
        AssertPath<ILamp>(Dbc.Make<ILamp>(new Lamp()), Generated);
        AssertPath<ILamp>(Dbc.Make(typeof(ILamp), new Lamp()), Generated);

        using ServiceProvider provider = new ServiceCollection().AddTransient<ILamp, Lamp>().AddContractChecks().BuildServiceProvider();
        AssertPath<ILamp>(provider.GetRequiredService<ILamp>(), Generated);
    }

    [Fact]
    public void A_contract_interface_no_call_site_names_gets_a_generated_proxy() =>
        AssertPath<IUnnamed>(Dbc.Make(typeof(IUnnamed), new Unnamed()), Generated);

    [Fact]
    public void Proxies_are_generated_for_interfaces_of_other_assemblies()
    {
        AssertPath<IDisposable>(Dbc.Make<IDisposable>(new MemoryStream()), Generated);
        AssertPath<global::ContractCheck.Samples.CreditDebit.ISimpleAccount>(Dbc.Make(typeof(global::ContractCheck.Samples.CreditDebit.ISimpleAccount), new global::ContractCheck.Samples.CreditDebit.SimpleAccount(10)), Generated);
    }

    [Fact]
    public void Interfaces_with_other_members_fall_back_to_DispatchProxy()
    {
        AssertPath<IWithOut>(Dbc.Make<IWithOut>(new WithOut()), generated: false);
        AssertPath<IComparable<int>>(Dbc.Make<IComparable<int>>(1), generated: false);
    }

    [Fact]
    public void Same_named_members_of_several_interfaces_stay_distinct()
    {
        var target = new Both();
        IBoth proxy = Dbc.Make<IBoth>(target);

        AssertPath<IBoth>(proxy, Generated);
        Assert.Equal("left", ((ILeft)proxy).Name());
        Assert.Equal("right", ((IRight)proxy).Name());
        Assert.Equal("both", proxy.Name());
        Expect.Violation(ContractFailureKind.Precondition, () => ((IRight)proxy).Set(-1));
        ((ILeft)proxy).Set(-1);
        Assert.Equal(-1, target.LeftValue);
    }

    [Fact]
    public void Arrays_nulls_and_nullable_values_are_passed_through()
    {
        ICarrier proxy = Dbc.Make<ICarrier>(new Carrier());
        object?[] items = ["a", null];

        AssertPath<ICarrier>(proxy, Generated);
        Assert.Same(items, proxy.Items(items));
        Assert.Null(proxy.Items(null));
        Assert.Null(proxy.Number(null));
        Assert.Equal(3, proxy.Number(3));
        Assert.Equal((1, "x"), proxy.Pair((1, "x")));
        proxy.@event = "set";
        Assert.Equal("set", proxy.@event);
    }

    [Fact]
    public void A_checked_call_does_not_use_reflection()
    {
        ILamp proxy = Dbc.Make<ILamp>(new Lamp());

        string trace = Assert.Throws<InvalidOperationException>(proxy.Break).StackTrace!;

        Assert.Equal(!Generated, trace.Contains("System.Reflection", StringComparison.Ordinal) || trace.Contains("InvokeStub", StringComparison.Ordinal));
    }
}

[ContractClass(typeof(LampContracts))]
public interface ILamp
{
    int Level { get; set; }

    void Break();
}

public sealed class Lamp : ILamp
{
    public int Level { get; set; }

    public void Break() => throw new InvalidOperationException();
}

[ContractClassFor(typeof(ILamp))]
internal sealed class LampContracts
{
    public LampContracts() => Dbc.Def(static (ILamp x) => Contract.Invariant(x.Level >= 0));
}

[ContractClass(typeof(UnnamedContracts))]
internal interface IUnnamed
{
    Task<int> Run(int value);
}

internal sealed class Unnamed : IUnnamed
{
    public Task<int> Run(int value) => Task.FromResult(value);
}

[ContractClassFor(typeof(IUnnamed))]
internal sealed class UnnamedContracts
{
    public UnnamedContracts() => Dbc.Def(static (IUnnamed x, int value) => x.Run(value), static (IUnnamed x, int value) => Contract.Requires(value > 0));
}

public interface IWithOut
{
    void Read(out int value);

    int Simple();
}

public sealed class WithOut : IWithOut
{
    public void Read(out int value) => value = 1;

    public int Simple() => 1;
}

public interface ILeft
{
    string Name();

    void Set(int value);
}

[ContractClass(typeof(RightContracts))]
public interface IRight
{
    string Name();

    void Set(int value);
}

public interface IBoth : ILeft, IRight
{
    new string Name();
}

public sealed class Both : IBoth
{
    public int LeftValue { get; private set; }

    string ILeft.Name() => "left";

    string IRight.Name() => "right";

    string IBoth.Name() => "both";

    void ILeft.Set(int value) => LeftValue = value;

    void IRight.Set(int value)
    {
    }
}

[ContractClassFor(typeof(IRight))]
internal sealed class RightContracts
{
    public RightContracts() => Dbc.Def(static (IRight x, int value) => x.Set(value), static (IRight x, int value) => Contract.Requires(value >= 0));
}

public interface ICarrier
{
    string? @event { get; set; }

    object?[]? Items(object?[]? @params);

    int? Number(int? Member0);

    (int Id, string? Text) Pair((int Id, string? Text) pair);
}

public sealed class Carrier : ICarrier
{
    public string? @event { get; set; }

    public object?[]? Items(object?[]? @params) => @params;

    public int? Number(int? Member0) => Member0;

    public (int Id, string? Text) Pair((int Id, string? Text) pair) => pair;
}
