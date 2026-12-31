#define CONTRACTS_FULL

using System.Diagnostics.Contracts;

namespace ContractCheck.Samples.Verified;

/// <summary>
/// The class is opted in, so the build generates <c>Verify_Wallet.smt2</c>: one query per obligation of every member,
/// which z3 answers with <c>unsat</c> when the obligation always holds.
/// </summary>
[DecidableContracts]
public sealed class Wallet : IWallet
{
    private int deposited;
    private int withdrawn;

    public int Balance => deposited - withdrawn;

    public bool IsEmpty => deposited == withdrawn;

    public void Deposit(int amount) => deposited += amount;

    public bool TryWithdraw(int amount)
    {
        if (amount > Balance)
        {
            return false;
        }

        withdrawn += amount;
        return true;
    }

    public void Withdraw(int amount)
    {
        // Verified against the contract of TryWithdraw, not its body.
        bool covered = TryWithdraw(amount);
        if (!covered)
        {
            throw new InvalidOperationException("The balance doesn't cover the amount.");
        }
    }

    public void DepositCoins(int count)
    {
        int start = Balance;
        int coins = 0;
        LoopContract loop = Dbc.Loop()
            .Invariant(() => 0 <= coins && coins <= count, "in_range")
            .Invariant(() => Balance == start + coins, "deposited_so_far")
            .Invariant(() => 0 <= withdrawn && withdrawn <= deposited, "object_invariant") // Deposit needs it in every iteration
            .Variant(() => count - coins)
            .Start();
        while (coins < count)
        {
            Deposit(1);
            coins++;
            loop.Step();
        }
    }

    public int Tens()
    {
        int tens = 0;
        int rest = Balance;
        LoopContract loop = Dbc.Loop()
            .Invariant(() => rest >= 0 && Balance == (10 * tens) + rest, "split")
            .Variant(() => rest)
            .Start();
        while (rest >= 10)
        {
            rest -= 10;
            tens++;
            loop.Step();
        }

        return tens;
    }

    public int Largest(int[] payments)
    {
        int i = 0;
        int largest = 0;
        Dbc.Loop()
            .From(() =>
            {
                i = 1;
                largest = payments[0];
            })
            .Invariant(() => 1 <= i && i <= payments.Length, "in_range")
            .Invariant(() => Contract.ForAll(0, i, j => payments[j] <= largest), "largest_so_far")
            .Invariant(() => Contract.Exists(0, i, j => payments[j] == largest), "largest_present")
            .Until(() => i == payments.Length)
            .Body(() =>
            {
                if (payments[i] > largest)
                {
                    largest = payments[i];
                }

                i++;
            })
            .Variant(() => payments.Length - i)
            .Run();
        return largest;
    }

    /// <summary>The class invariant over the wallet's own fields; every member that changes them is verified to keep it.</summary>
    [ContractInvariantMethod]
    private void ObjectInvariant()
    {
        Dbc.Invariant(0 <= withdrawn && withdrawn <= deposited);
    }
}
