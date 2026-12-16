using System;
using System.Collections.Generic;

namespace GilDelta.Wallet;

/// <summary>
/// One wallet row plus where the figure came from, so a breakdown can say more than
/// "this number exists": which character it belongs to, and whether it was read just
/// now or is the last thing we saw.
/// </summary>
/// <param name="Wallet">The wallet itself. <c>Amount</c> is null when it could not be read.</param>
/// <param name="ContentId">The character this reading was taken from. 0 = not attributed.</param>
/// <param name="At">
/// When the reading was taken, or null when that is not known either. 🔴 Null here is
/// "we do not know when", not "just now" - the view prints "?" rather than a time.
/// </param>
/// <param name="IsLive">
/// True when the game answered for this exact wallet on the frame the row was built.
/// 🔴 This is NOT "belongs to the character being played": a retainer row can belong
/// to the character on screen and still be a figure from an hour ago.
/// </param>
public readonly record struct WalletOrigin(
    Wallet Wallet,
    ulong ContentId,
    DateTimeOffset? At,
    bool IsLive = false)
{
    /// <summary>Stamps a flat wallet list with the character and reading time it came from.</summary>
    public static List<WalletOrigin> Attribute(IReadOnlyList<Wallet> wallets, ulong contentId, DateTimeOffset? at)
    {
        var origins = new List<WalletOrigin>(wallets.Count);
        foreach (var wallet in wallets) origins.Add(new WalletOrigin(wallet, contentId, at));
        return origins;
    }

    /// <summary>The wallets behind the rows, in row order.</summary>
    public static List<Wallet> WalletsOf(IReadOnlyList<WalletOrigin> origins)
    {
        var wallets = new List<Wallet>(origins.Count);
        foreach (var o in origins) wallets.Add(o.Wallet);
        return wallets;
    }
}
