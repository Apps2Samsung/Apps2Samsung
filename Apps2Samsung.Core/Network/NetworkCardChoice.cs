using System;
using System.Collections.Generic;
using System.Linq;
using Apps2Samsung.Models;

namespace Apps2Samsung.Services
{
    /// <summary>
    /// The desktop's Settings choice for this machine's address: automatic (the address this machine
    /// reaches each TV from, <see cref="LocalAddress.ForTv"/>) or one network card, remembered by
    /// name. The desktop keeps it in <c>settings.json</c> (<c>LocalIpPicked</c> and
    /// <c>SavedNetworkInterfaceName</c>) and the CLI reads it from there.
    /// </summary>
    public static class NetworkCardChoice
    {
        /// <param name="Picked">True: a card was picked. False: automatic. Null: a settings file from
        /// before the choice existed whose card is not there right now, so it cannot be told yet;
        /// automatic until it can.</param>
        /// <param name="Card">The picked card as it is on this machine now; null when automatic, and
        /// while a picked card is gone (unplugged, Wi-Fi off).</param>
        public sealed record Result(bool? Picked, NetworkInterfaceOption? Card)
        {
            /// <summary>The address that goes before every other, or empty.</summary>
            public string Address => Picked == true && Card is not null ? Card.IpAddress : string.Empty;
        }

        /// <summary>
        /// Reads the choice against the cards this machine has now.
        /// </summary>
        /// <remarks>
        /// A settings file from before the choice existed has only a card name, and the old Settings
        /// wrote that name down for the first card of the list too when nobody picked one. So a
        /// remembered card that is the first of the list cannot be told from "never picked" and reads
        /// as automatic; a remembered card that is not the first was picked by someone.
        /// </remarks>
        public static Result Resolve(bool? picked, string? savedName, IReadOnlyList<NetworkInterfaceOption>? cards)
        {
            cards ??= Array.Empty<NetworkInterfaceOption>();
            var name = savedName?.Trim() ?? string.Empty;
            if (picked == false || name.Length == 0)
                return new Result(false, null);

            var card = cards.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
            if (picked == true)
                return new Result(true, card);
            if (card is null)
                return new Result(null, null);
            return string.Equals(cards[0].Name, name, StringComparison.Ordinal)
                ? new Result(false, null)
                : new Result(true, card);
        }
    }
}
