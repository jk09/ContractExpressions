#define CONTRACTS_FULL

using System.Diagnostics.Contracts;

namespace ContractCheck.Samples.Verified;

[ContractClassFor(typeof(IWallet))]
[DecidableContracts]
internal sealed class WalletContracts
{
    public WalletContracts()
    {
        Dbc.Def(static (IWallet w) => Contract.Invariant(w.Balance >= 0),
            static (IWallet w) => Contract.Invariant(w.IsEmpty == (w.Balance == 0)));

        Dbc.Def(static (IWallet w, int amount) => w.Deposit(amount),
            static (IWallet w, int amount) => Contract.Requires(amount > 0),
            static (IWallet w, int amount) => Contract.Ensures(w.Balance == Contract.OldValue(w.Balance) + amount));

        Dbc.Def(static (IWallet w, int amount) => w.TryWithdraw(amount),
            static (IWallet w, int amount) => Contract.Requires(amount > 0),
            static (IWallet w, int amount) => Contract.Ensures(Contract.Result<bool>() == (amount <= Contract.OldValue(w.Balance))),
            static (IWallet w, int amount) => Contract.Ensures(w.Balance == Contract.OldValue(w.Balance) - (Contract.Result<bool>() ? amount : 0)));

        Dbc.Def(static (IWallet w, int amount) => w.Withdraw(amount),
            static (IWallet w, int amount) => Contract.Requires(amount > 0),
            static (IWallet w, int amount) => Contract.Ensures(w.Balance == Contract.OldValue(w.Balance) - amount),
            static (IWallet w, int amount) => Contract.EnsuresOnThrow<InvalidOperationException>(w.Balance == Contract.OldValue(w.Balance)));

        Dbc.Def(static (IWallet w, int count) => w.DepositCoins(count),
            static (IWallet w, int count) => Contract.Requires(count >= 0),
            static (IWallet w, int count) => Contract.Ensures(w.Balance == Contract.OldValue(w.Balance) + count));

        Dbc.Def(static (IWallet w) => w.Tens(),
            static (IWallet w) => Contract.Ensures(10 * Contract.Result<int>() <= w.Balance && w.Balance < 10 * Contract.Result<int>() + 10));

        Dbc.Def(static (IWallet w, int[] payments) => w.Largest(payments),
            static (IWallet w, int[] payments) => Contract.Requires(payments != null && payments.Length > 0),
            static (IWallet w, int[] payments) => Contract.Ensures(Contract.ForAll(0, payments.Length, i => payments[i] <= Contract.Result<int>())),
            static (IWallet w, int[] payments) => Contract.Ensures(Contract.Exists(0, payments.Length, i => payments[i] == Contract.Result<int>())));
    }
}
