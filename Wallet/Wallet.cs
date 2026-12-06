using System;

namespace GilDelta.Wallet;

/// <summary>
/// One wallet and what it last read.
/// 🔴 <see cref="Amount"/> is nullable on purpose: <c>null</c> means <b>this wallet
/// could not be read</b>, which is a different claim from "this wallet holds 0".
/// </summary>
public readonly record struct Wallet(WalletId Id, long? Amount)
{
    /// <summary>False when this reading is "unknown" rather than a real balance.</summary>
    public bool IsKnown => Amount.HasValue;

    /// <summary>
    /// Set when <see cref="Amount"/> is not this reading's figure but the last one read for
    /// the same wallet, carried over because the game could not answer this time; holds
    /// when that figure was read (no later than). Null = the figure is this reading's own.
    /// Views show such a figure faded: it may have moved since.
    /// </summary>
    public DateTimeOffset? LastKnownAt { get; init; }
}
