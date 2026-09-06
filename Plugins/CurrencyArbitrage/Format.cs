namespace CurrencyArbitrage
{
    using System;

    internal static class Format
    {
        public static string RatioRoute(RatioRoute route) =>
            $"{route.Buy}->{route.Sell} {route.BuyPrice.FloatTrim(4)}{route.Buy}买{route.BuyQuantity.FloatTrim(4)} {route.SellQuantity.FloatTrim(4)}卖{route.SellPrice.FloatTrim(4)}{Unit(route.Output, route.Sell)} {Roi(route.Roi, route.Estimated)} {DPerMillion(route.DPerMillion, route.DPerMillionKnown, route.DPerMillionEstimated)}".TrimEnd();

        public static string Opportunity(Opportunity route) =>
            $"{route.Buy}->{route.Sell}  {Amount(route.Investment)}{route.Buy}->{route.Units}件->{Amount(route.SaleProceeds)}{Unit(route.Output, route.Sell)}->{Amount(route.Return)}{route.Buy}  {Roi(route.Roi, route.Estimated, plus: true)} {DPerMillion(route.DPerMillion, route.DPerMillionKnown, route.DPerMillionEstimated)}".TrimEnd();

        public static string Favorite(Favorite favorite) =>
            favorite.RatioView
                ? RatioRoute(favorite.Route)
                : $"{favorite.Route.Buy}->{favorite.Route.Sell}  {Amount(favorite.Investment)}{favorite.Route.Buy}->{favorite.Units}件->{Amount(favorite.SaleProceeds)}{Unit(favorite.Route.Output, favorite.Route.Sell)}->{Amount(favorite.Return)}{favorite.Route.Buy}  {Roi(favorite.Route.Roi, favorite.Route.Estimated, plus: true)} {DPerMillion(favorite.Route.DPerMillion, favorite.Route.DPerMillionKnown, favorite.Route.DPerMillionEstimated)}".TrimEnd();

        public static string Unit(string output, string sell) =>
            string.IsNullOrEmpty(output) ? sell : output;

        public static string Roi(double roi, bool estimated, bool plus = false) =>
            (estimated ? "~" : string.Empty) + (plus ? $"{roi:+0.0}%" : $"{roi:0.0}%");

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

            var salvage = new Opportunity
            {
                Buy = ArbitrageEngine.Exalted,
                Sell = ArbitrageEngine.SalvageNormal,
                Output = ArbitrageEngine.Chaos,
                Units = 1,
                Investment = 70,
                SaleProceeds = 3,
                Return = 105,
                Roi = 50,
            };
            const string salvageWant = "E->普通  70E->1件->3C->105E  +50.0% ?d/m";
            var salvageGot = Opportunity(salvage);
            if (salvageGot != salvageWant)
            {
                throw new InvalidOperationException($"salvage format {salvageGot} != {salvageWant}");
            }

            var estimated = new RatioRoute
            {
                Buy = ArbitrageEngine.Exalted,
                Sell = ArbitrageEngine.SalvageNormal,
                Output = ArbitrageEngine.SalvageNormal,
                BuyQuantity = Frac.One,
                BuyPrice = Frac.Of(20),
                SellQuantity = Frac.One,
                SellPrice = Frac.Of(3),
                Roi = 50,
                Estimated = true,
            };
            const string estimatedWant = "E->普通 20E买1 1卖3普通 ~50.0% ?d/m";
            var estimatedGot = RatioRoute(estimated);
            if (estimatedGot != estimatedWant)
            {
                throw new InvalidOperationException($"estimated format {estimatedGot} != {estimatedWant}");
            }
        }
    }
}
