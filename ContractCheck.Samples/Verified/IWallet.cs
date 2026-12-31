#define CONTRACTS_FULL

using System.Diagnostics.Contracts;

namespace ContractCheck.Samples.Verified;

/// <summary>A wallet of whole coins whose implementation is verified with z3, not only checked at run time.</summary>
[ContractClass(typeof(WalletContracts))]
public interface IWallet
{
    int Balance { get; }

    bool IsEmpty { get; }

    void Deposit(int amount);

    /// <summary>Takes the amount out if the balance covers it.</summary>
    bool TryWithdraw(int amount);

    /// <exception cref="InvalidOperationException">The balance doesn't cover the amount.</exception>
    void Withdraw(int amount);

    /// <summary>Deposits single coins, one at a time.</summary>
    void DepositCoins(int count);

    /// <summary>How many notes of ten the balance can be paid out in.</summary>
    int Tens();

    [Pure]
    int Largest(int[] payments);
}
