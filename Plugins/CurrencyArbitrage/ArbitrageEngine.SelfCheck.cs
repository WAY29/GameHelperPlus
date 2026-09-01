namespace CurrencyArbitrage
{
    using System;
    using System.IO;

    internal sealed partial class ArbitrageEngine
    {
        internal static void SelfCheck()
        {
            ExchangeFees.SelfCheck();
            Format.SelfCheck();
            CheckDirectRoundTrip();
            CheckInvertSides();
            CheckPersist();
            CheckMissingLeg();
            CheckReference();
            CheckFallbackAfterExpiry();
            CheckNegativeRoute();
            CheckSlowSameBase();
            CheckRatioFirstLevel();
            CheckRatioSpreadNotWholeBook();
            CheckDPerMillion();
            CheckFavorites();
        }

        private static void CheckDirectRoundTrip()
        {
            var cache = new ArbitrageEngine();
            cache.Record(Snap("標的", "崇高石", [Lv("1:1", 57)], []));
            cache.Record(Snap("標的", "混沌石", [], [Lv("1:1.2", 100)]));
            cache.Record(Snap("崇高石", "混沌石", [Lv("1:1", 1)], []));
            var got = cache.Opportunities();
            if (got.Count != 1 || got[0].Buy != Exalted || got[0].Sell != Chaos)
            {
                throw new InvalidOperationException("round-trip route");
            }

            if (got[0].Units != 57 || got[0].SaleProceeds != 68 || got[0].Investment != 57 || got[0].Return != 68 || got[0].Profit != 11)
            {
                throw new InvalidOperationException($"round-trip amounts {got[0].Units}/{got[0].SaleProceeds}/{got[0].Profit}");
            }

            if (got[0].Roi < 19 || got[0].Roi > 20)
            {
                throw new InvalidOperationException($"round-trip roi {got[0].Roi}");
            }
        }

        private static void CheckInvertSides()
        {
            var cache = new ArbitrageEngine();
            cache.Record(Snap("崇高石", "標的", [], [Lv("1:1", 10)]));
            cache.Record(Snap("混沌石", "標的", [Lv("2:1", 100)], []));
            cache.Record(Snap("崇高石", "混沌石", [Lv("1:1", 1)], []));
            var routes = cache.RoutesFor("標的");
            if (routes.Count != 1 || routes[0].Buy != Exalted || routes[0].Sell != Chaos)
            {
                throw new InvalidOperationException("invert sides");
            }
        }

        private static void CheckPersist()
        {
            var cache = new ArbitrageEngine();
            cache.Record(Snap("標的", "崇高石", [Lv("1:1", 57)], []));
            cache.Record(Snap("標的", "混沌石", [], [Lv("1:1.2", 100)]));
            cache.Record(Snap("崇高石", "混沌石", [Lv("1:1", 1)], []));
            var path = Path.Combine(Path.GetTempPath(), "ca-cache-" + Guid.NewGuid().ToString("N") + ".json");
            cache.Save(path);
            try
            {
                var restored = Load(path);
                var got = restored.Opportunities();
                if (got.Count != 1 || got[0].Profit != 11)
                {
                    throw new InvalidOperationException("persist");
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static void CheckMissingLeg()
        {
            var cache = new ArbitrageEngine();
            cache.Record(Snap("標的", "崇高石", [Lv("1:1", 10)], []));
            if (cache.Opportunities().Count != 0)
            {
                throw new InvalidOperationException("missing leg");
            }
        }

        private static void CheckReference()
        {
            var cache = new ArbitrageEngine();
            cache.Record(Snap("崇高石", "混沌石", [Lv("1:19", 1)], []));
            var refs = cache.ReferenceRates();
            if (refs.Count != 3 || !refs[0].Known || refs[0].Left != Exalted || refs[0].Right != Chaos || refs[0].Ratio.RatString() != "1/19")
            {
                throw new InvalidOperationException("reference");
            }

            if (refs[1].Known || refs[2].Known)
            {
                throw new InvalidOperationException("extra reference");
            }
        }

        private static void CheckFallbackAfterExpiry()
        {
            var cache = new ArbitrageEngine();
            var observed = new DateTime(2026, 7, 19, 10, 0, 0, DateTimeKind.Utc);
            cache.RecordAt(Snap("崇高石", "混沌石", [Lv("1:19", 1)], []), observed);
            cache.SetFallbackRates(new Frac(1, 10), null, null);
            var expired = cache.ReferenceRatesAt(observed.AddMinutes(31))[0];
            if (!expired.Known || !expired.Estimated || expired.Ratio.RatString() != "1/10")
            {
                throw new InvalidOperationException("fallback after expiry");
            }

            var live = cache.ReferenceRatesAt(observed)[0];
            if (!live.Known || live.Estimated || live.Ratio.RatString() != "1/19")
            {
                throw new InvalidOperationException("live beats fallback");
            }
        }

        private static void CheckNegativeRoute()
        {
            var cache = new ArbitrageEngine();
            cache.Record(Snap("標的", "崇高石", [Lv("1:1", 10)], []));
            cache.Record(Snap("標的", "混沌石", [], [Lv("1:0.8", 10)]));
            cache.Record(Snap("崇高石", "混沌石", [Lv("1:1", 1)], []));
            if (cache.Opportunities().Count != 0)
            {
                throw new InvalidOperationException("negative as opportunity");
            }

            var routes = cache.Routes();
            if (routes.Count != 1 || routes[0].Profit >= 0)
            {
                throw new InvalidOperationException("negative display");
            }
        }

        private static void CheckSlowSameBase()
        {
            var cache = new ArbitrageEngine();
            cache.Record(Snap("標的", "混沌石", [Lv("1:100", 5)], [Lv("1:80", 400)]));
            if (cache.Opportunities().Count != 0)
            {
                throw new InvalidOperationException("normal same-base");
            }

            cache.SetMode(ModeSlow);
            var got = cache.Opportunities();
            if (got.Count != 1 || got[0].Buy != Chaos || got[0].Sell != Chaos)
            {
                throw new InvalidOperationException("slow route");
            }

            if (got[0].Investment != 400 || got[0].SaleProceeds != 500 || got[0].Profit != 100)
            {
                throw new InvalidOperationException($"slow amounts {got[0].Investment}/{got[0].SaleProceeds}/{got[0].Profit}");
            }
        }

        private static void CheckRatioFirstLevel()
        {
            var cache = new ArbitrageEngine();
            cache.Record(Snap("標的", "崇高石", [Lv("1:16.5", 1)], []));
            cache.Record(Snap("標的", "神聖石", [], [Lv("20:1", 20)]));
            cache.Record(Snap("崇高石", "神聖石", [Lv("1:1", 1)], []));
            var routes = cache.RatioRoutesFor("標的");
            if (routes.Count != 1 ||
                routes[0].BuyQuantity.RatString() != "1" ||
                routes[0].BuyPrice.RatString() != "33/2" ||
                routes[0].SellQuantity.RatString() != "20" ||
                routes[0].SellPrice.RatString() != "1")
            {
                throw new InvalidOperationException("ratio first level");
            }
        }

        private static void CheckRatioSpreadNotWholeBook()
        {
            var cache = new ArbitrageEngine();
            cache.SetMode(ModeSlow);
            cache.Record(Snap("標的", "神聖石", [Lv("46:1", 46)], [Lv("47:1", 1)]));
            var routes = cache.RatioRoutesFor("標的");
            if (routes.Count != 1 || Math.Abs(routes[0].Roi - (100.0 / 46.0)) > 0.001)
            {
                throw new InvalidOperationException($"ratio spread {routes[0].Roi}");
            }
        }

        private static void CheckDPerMillion()
        {
            var cache = new ArbitrageEngine();
            cache.Record(Snap("磨刀石", "崇高石", [Lv("1:1", 100), Lv("1:100", 100)], []));
            cache.Record(Snap("磨刀石", "神聖石", [], [Lv("1:2", 100), Lv("1:0.01", 100)]));
            cache.Record(Snap("崇高石", "神聖石", [Lv("1:1", 100)], []));
            var routes = cache.RatioRoutesFor("磨刀石");
            if (routes.Count != 1 || !routes[0].DPerMillionKnown || routes[0].DPerMillionEstimated)
            {
                throw new InvalidOperationException("d/m known");
            }

            if (routes[0].DPerMillion is not { } dm || dm.RatString() != "50000/117")
            {
                throw new InvalidOperationException($"d/m {routes[0].DPerMillion?.RatString()}");
            }

            var slow = new ArbitrageEngine();
            slow.SetMode(ModeSlow);
            slow.Record(Snap("磨刀石", "神聖石", [Lv("1:3", 100)], [Lv("1:1", 100)]));
            var same = slow.RatioRoutesFor("磨刀石");
            if (same.Count != 1 || same[0].DPerMillion?.RatString() != "20000/29")
            {
                throw new InvalidOperationException($"same-base d/m {same[0].DPerMillion?.RatString()}");
            }

            var missing = new ArbitrageEngine();
            missing.SetMode(ModeSlow);
            missing.Record(Snap("費用未知的標的", "神聖石", [Lv("1:3", 100)], [Lv("1:1", 100)]));
            var est = missing.RatioRoutesFor("費用未知的標的");
            if (est.Count != 1 || !est[0].DPerMillionKnown || !est[0].DPerMillionEstimated || est[0].DPerMillion?.RatString() != "2500/3")
            {
                throw new InvalidOperationException("estimated d/m");
            }
        }

        private static void CheckFavorites()
        {
            var cache = new ArbitrageEngine();
            cache.ToggleRatioView();
            RatioRoute[] quotes =
            [
                new() { Target = "標的", Buy = Exalted, Sell = Divine, BuyPrice = new Frac(33, 2), SellQuantity = Frac.Of(20), Roi = 65.5 },
                new() { Target = "標的", Buy = Chaos, Sell = Divine, BuyPrice = Frac.Of(5), SellQuantity = Frac.Of(3), Roi = 20 },
                new() { Target = "標的", Buy = Divine, Sell = Exalted, BuyPrice = Frac.Of(2), SellQuantity = Frac.Of(7), Roi = 10 },
            ];
            foreach (var quote in quotes)
            {
                if (!cache.ToggleFavorite(FromRatioRoute(quote), out var err))
                {
                    throw new InvalidOperationException("add favorite " + err);
                }
            }

            if (cache.ToggleFavorite(FromRatioRoute(new RatioRoute { Target = "標的", Buy = Exalted, Sell = Chaos, BuyPrice = Frac.One, SellQuantity = Frac.One }), out var full) || full != "full")
            {
                throw new InvalidOperationException("favorites full");
            }

            if (!cache.ToggleFavorite(FromRatioRoute(quotes[0]), out _))
            {
                throw new InvalidOperationException("unpin");
            }

            if (cache.FavoritesFor("標的").Count != 2)
            {
                throw new InvalidOperationException("favorite count");
            }
        }

        private static BookSnapshot Snap(string want, string have, BookLevel[] available, BookLevel[] competitive) =>
            new(want, have, available, competitive);

        private static BookLevel Lv(string ratio, long inventory)
        {
            if (!Frac.TryParseRatio(ratio, out var left, out var right))
            {
                throw new InvalidOperationException(ratio);
            }

            return new BookLevel(left, right, inventory);
        }
    }
}
