namespace CurrencyArbitrage
{
    using System;

    internal static class Format
    {
        public static string RatioRoute(RatioRoute route) =>
            $"{route.Buy}->{route.Sell} {route.BuyPrice.FloatTrim(4)}{route.Buy}买{route.BuyQuantity.FloatTrim(4)} {route.SellQuantity.FloatTrim(4)}卖{route.SellPrice.FloatTrim(4)}{route.Sell} {route.Roi:0.0}% {DPerMillion(route.DPerMillion, route.DPerMillionKnown, route.DPerMillionEstimated)}".TrimEnd();

        public static string Opportunity(Opportunity route) =>
            $"{route.Buy}->{route.Sell}  {Amount(route.Investment)}{route.Buy}->{route.Units}件->{Amount(route.SaleProceeds)}{route.Sell}->{Amount(route.Return)}{route.Buy}  {route.Roi:+0.0}% {DPerMillion(route.DPerMillion, route.DPerMillionKnown, route.DPerMillionEstimated)}".TrimEnd();

        public static string Favorite(Favorite favorite) =>
            favorite.RatioView
                ? RatioRoute(favorite.Route)
                : $"{favorite.Route.Buy}->{favorite.Route.Sell}  {Amount(favorite.Investment)}{favorite.Route.Buy}->{favorite.Units}件->{Amount(favorite.SaleProceeds)}{favorite.Route.Sell}->{Amount(favorite.Return)}{favorite.Route.Buy}  {favorite.Route.Roi:+0.0}% {DPerMillion(favorite.Route.DPerMillion, favorite.Route.DPerMillionKnown, favorite.Route.DPerMillionEstimated)}".TrimEnd();

        public static string Reference(ReferenceRate rate)
        {
            var pair = $"{rate.Left}:{rate.Right}";
            if (!rate.Known)
            {
                return $"{pair}  未獲取";
            }

            var prefix = rate.Estimated ? "~" : string.Empty;
            var age = rate.Estimated ? string.Empty : "  " + Age(rate.ObservedAt);
            return $"{pair}  {prefix}{rate.Ratio.FloatTrim(4)}:1{age}";
        }

        public static string Amount(long value) =>
            value < 1000 ? value.ToString() : $"{value / 1000.0:0.0}k";

        public static string Age(DateTime observedAt)
        {
            if (observedAt == default)
            {
                return "?";
            }

            var age = DateTime.UtcNow - observedAt;
            if (age < TimeSpan.FromMinutes(1))
            {
                return "now";
            }

            if (age < TimeSpan.FromHours(1))
            {
                return $"{(int)age.TotalMinutes}m";
            }

            if (age < TimeSpan.FromDays(1))
            {
                return $"{(int)age.TotalHours}h";
            }

            return $"{(int)age.TotalDays}d";
        }

        public static string DPerMillion(Frac? value, bool known, bool estimated)
        {
            if (value is null)
            {
                return known ? string.Empty : "?d/m";
            }

            return (estimated ? "~" : string.Empty) + value.Value.FloatTrim(1) + "d/m";
        }

        internal static void SelfCheck()
        {
            var route = new RatioRoute
            {
                Buy = ArbitrageEngine.Exalted,
                Sell = ArbitrageEngine.Divine,
                BuyQuantity = Frac.One,
                BuyPrice = Frac.Of(1000),
                SellQuantity = Frac.Of(1000),
                SellPrice = Frac.One,
                Roi = 17.6,
            };
            var got = RatioRoute(route);
            const string want = "E->D 1000E买1 1000卖1D 17.6% ?d/m";
            if (got != want)
            {
                throw new InvalidOperationException($"ratio format {got} != {want}");
            }

            if (DPerMillion(null, false, false) != "?d/m" ||
                DPerMillion(null, true, false) != string.Empty ||
                DPerMillion(new Frac(50000, 117), true, false) != "427.4d/m" ||
                DPerMillion(new Frac(625, 31), true, true) != "~20.2d/m")
            {
                throw new InvalidOperationException("d/m format");
            }
        }
    }
}
