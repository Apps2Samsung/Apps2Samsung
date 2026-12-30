using System;

namespace Apps2Samsung.Services
{
    /// <summary>
    /// The line under the network card choice in the desktop's Settings: which address this machine
    /// has for the selected TV, in words. It is there so the choice can be checked at a glance: a
    /// tunnel or VPN address in it is the thing to look for.
    /// </summary>
    public static class NetworkCardHint
    {
        /// <param name="Picked">A card was picked in Settings (<see cref="NetworkCardChoice"/>).</param>
        /// <param name="PickedCardName">That card's name.</param>
        /// <param name="PickedAddress">Its address now; empty while the card is gone.</param>
        /// <param name="TvIp">The selected TV's address; empty when none is selected.</param>
        /// <param name="TvName">Its name, when it gave one.</param>
        /// <param name="AddressForTv">The address this machine has for that TV (<see cref="LocalAddress.ForTv"/>).</param>
        /// <param name="CardOfAddress">The name of the card that address is on, when it is on one.</param>
        /// <param name="TvOnPickedNetwork">False when the TV is on another network than the picked card.</param>
        public sealed record Input(
            bool Picked,
            string? PickedCardName,
            string? PickedAddress,
            string? TvIp,
            string? TvName,
            string? AddressForTv,
            string? CardOfAddress,
            bool TvOnPickedNetwork = true);

        /// <summary>The line, and whether it is a warning. <paramref name="localize"/> maps a key to its text.</summary>
        public static (string Text, bool Warn) Describe(Input input, Func<string, string> localize)
        {
            var hasTv = !string.IsNullOrWhiteSpace(input.TvIp);
            var tv = !hasTv ? string.Empty
                : string.IsNullOrWhiteSpace(input.TvName) ? input.TvIp!.Trim()
                : $"{input.TvName!.Trim()} ({input.TvIp!.Trim()})";
            var address = input.AddressForTv?.Trim() ?? string.Empty;
            var card = input.CardOfAddress?.Trim() ?? string.Empty;

            if (input.Picked && !string.IsNullOrWhiteSpace(input.PickedAddress))
            {
                var picked = input.PickedAddress!.Trim();
                return hasTv && !input.TvOnPickedNetwork
                    ? (string.Format(localize("hintLocalIpPickedOtherNetwork"), picked, tv), true)
                    : (string.Format(localize("hintLocalIpPicked"), picked), false);
            }

            // Automatic, or a picked card that is gone: the address is worked out per TV.
            var gone = input.Picked ? input.PickedCardName?.Trim() ?? string.Empty : string.Empty;
            if (!hasTv)
                return gone.Length > 0
                    ? (string.Format(localize("hintLocalIpGoneNoTv"), gone), true)
                    : (localize("hintLocalIpAutomaticNoTv"), false);
            if (address.Length == 0)
                return (localize("hintLocalIpNone"), true);

            if (gone.Length > 0)
                return (string.Format(localize(card.Length > 0 ? "hintLocalIpGone" : "hintLocalIpGoneNoCard"), gone, address, tv, card), true);
            return (string.Format(localize(card.Length > 0 ? "hintLocalIpAutomatic" : "hintLocalIpAutomaticNoCard"), tv, address, card), false);
        }
    }
}
