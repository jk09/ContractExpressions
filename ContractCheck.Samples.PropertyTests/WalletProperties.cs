using ContractCheck.Samples.Verified;

namespace ContractCheck.Samples.PropertyTests;

/// <summary>Random calls agree with the proof that <c>Verify_Wallet.smt2</c> gives for the same contracts; an uncovered withdrawal
/// throws the documented <see cref="InvalidOperationException"/>.</summary>
public class WalletProperties
{
    [Property]
    public Property Any_calls_keep_the_contracts() =>
        DbcPropertyTest.CheckCalls(() => Dbc.Make<IWallet>(new Wallet()), new CallOptions { ExpectedExceptions = [typeof(InvalidOperationException)] });
}
