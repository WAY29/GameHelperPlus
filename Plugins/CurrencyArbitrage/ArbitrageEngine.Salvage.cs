namespace CurrencyArbitrage
{
    using System;
    using System.Collections.Generic;
    using GameHelper.Data;

    internal sealed partial class ArbitrageEngine
    {
        internal void SetChaosEstimate(string id, Frac chaosPerUnit)
        {
            if (string.IsNullOrEmpty(id) || !chaosPerUnit.IsPositive)
            {
                return;
            }

            this.estimates[id] = chaosPerUnit;
        }

        internal static bool TrySalvageFamily(string target, out bool perfect, out string greater, out string normal)
        {
            perfect = false;
            greater = string.Empty;
            normal = string.Empty;
            if (string.IsNullOrEmpty(target) || TryBase(target, out _) || IsEssence(target))
            {
                return false;
            }

            if (target.Length >= 2 && target[^1] is '2' or '3' && char.IsLetter(target[^2]))
            {
                var stem = target[..^1];
                if (IsEssence(stem))
                {
                    return false;
                }

                perfect = target[^1] == '3';
                greater = perfect ? stem + "2" : target;
                normal = stem;
                return true;
            }

            if (!TryStripTier(target, out perfect, out var rest) || rest.Length == 0 || IsEssence(rest))
            {
                return false;
            }

            greater = perfect ? "Greater " + rest : target;
            normal = rest;
            return true;
        }

        private void AddSalvageOpportunities(
            List<Opportunity> list, string target, Dictionary<string, Book> quotes, DateTime now, string mode)
        {
            if (!TrySalvageFamily(target, out var perfect, out var greater, out var normal))
            {
                return;
            }

            foreach (var (label, sibling, mult) in Hops(perfect, greater, normal))
            {
                foreach (var (buy, buyBook) in quotes)
                {
                    var buyLevels = RouteBuy(buyBook, mode);
                    if (Expired(buyBook.ObservedAt, now) || buyLevels.Length == 0)
                    {
                        continue;
                    }

                    if (!this.TrySalvageHop(
                            sibling, buy, mult, now, mode,
                            out var output, out var estimated, out var sellBook, out var sellLevels,
                            out var conversion, out var conversionAt, out var unitReturn))
                    {
                        continue;
                    }

                    if (!TryFindSalvageRoute(
                            target, buy, label, output, buyBook, buyLevels, sellBook, sellLevels,
                            conversion, conversionAt, estimated, mult, mode, out var opportunity))
                    {
                        continue;
                    }

                    var (dm, known, dmEst) = this.SalvageDPerMillion(
                        target, buy, output, buyLevels[0], unitReturn, estimated, now);
                    opportunity.DPerMillion = dm;
                    opportunity.DPerMillionKnown = known;
                    opportunity.DPerMillionEstimated = dmEst || estimated;
                    list.Add(opportunity);
                }
            }
        }

        private void AddSalvageRatios(
            List<RatioRoute> list, string target, Dictionary<string, Book> quotes, DateTime now, string mode)
        {
            if (!TrySalvageFamily(target, out var perfect, out var greater, out var normal))
            {
                return;
            }

            foreach (var (label, sibling, mult) in Hops(perfect, greater, normal))
            {
                foreach (var (buy, buyBook) in quotes)
                {
                    var buyLevels = RouteBuy(buyBook, mode);
                    if (Expired(buyBook.ObservedAt, now) || buyLevels.Length == 0)
                    {
                        continue;
                    }

                    if (!this.TrySalvageHop(
                            sibling, buy, mult, now, mode,
                            out var output, out var estimated, out _, out _,
                            out _, out _, out var unitReturn))
                    {
                        continue;
                    }

                    var buyCost = buyLevels[0].Right / buyLevels[0].Left;
                    if (buyCost.Sign <= 0)
                    {
                        continue;
                    }

                    var roi = ((unitReturn / buyCost) - Frac.One).ToDouble() * 100;
                    var (dm, known, dmEst) = this.SalvageDPerMillion(
                        target, buy, output, buyLevels[0], unitReturn, estimated, now);
                    list.Add(new RatioRoute
                    {
                        Target = target,
                        Buy = buy,
                        Sell = label,
                        Output = output,
                        BuyQuantity = buyLevels[0].Left,
                        BuyPrice = buyLevels[0].Right,
                        SellQuantity = buyLevels[0].Left,
                        SellPrice = buyLevels[0].Left * Frac.Of(mult),
                        Roi = roi,
                        Estimated = estimated,
                        DPerMillion = dm,
                        DPerMillionKnown = known,
                        DPerMillionEstimated = dmEst || estimated,
                    });
                }
            }
        }

        private bool TrySalvageHop(
            string sibling, string buy, int mult, DateTime now, string mode,
            out string output, out bool estimated, out Book? sellBook, out BookLevel[] sellLevels,
            out Frac conversion, out DateTime conversionAt, out Frac unitReturn)
        {
            output = string.Empty;
            estimated = false;
            sellBook = null;
            sellLevels = [];
            conversion = Frac.One;
            conversionAt = now;
            unitReturn = default;

            if (TryBase(sibling, out var baseId))
            {
                if (!this.TryRate(baseId, buy, now, out conversion, out conversionAt, out _))
                {
                    return false;
                }

                output = baseId;
                unitReturn = Frac.Of(mult) * conversion;
                return unitReturn.IsPositive;
            }

            if (this.TryBestSiblingSell(sibling, buy, mult, now, mode, out sellBook, out sellLevels, out conversion, out conversionAt, out unitReturn))
            {
                output = HopOutput(sibling);
                return true;
            }

            if (!this.TryQuoteChaos(sibling, out var chaos) ||
                !this.TryRate(Chaos, buy, now, out var cRate, out conversionAt, out _))
            {
                return false;
            }

            output = HopOutput(sibling);
            estimated = true;
            conversion = chaos * cRate;
            unitReturn = conversion * Frac.Of(mult);
            return unitReturn.IsPositive;
        }

        private bool TryBestSiblingSell(
            string sibling, string buy, int mult, DateTime now, string mode,
            out Book? sellBook, out BookLevel[] sellLevels, out Frac conversion, out DateTime conversionAt,
            out Frac unitReturn)
        {
            sellBook = null;
            sellLevels = [];
            conversion = Frac.One;
            conversionAt = now;
            unitReturn = default;
            if (!this.TryQuotes(sibling, out var quotes))
            {
                return false;
            }

            var best = Frac.Zero;
            foreach (var (sellBase, book) in quotes)
            {
                var levels = RouteSell(book, mode);
                if (Expired(book.ObservedAt, now) || levels.Length == 0)
                {
                    continue;
                }

                if (!this.TryRate(sellBase, buy, now, out var conv, out var at, out _))
                {
                    continue;
                }

                var per = (levels[0].Right / levels[0].Left) * conv * Frac.Of(mult);
                if (per.CompareTo(best) <= 0)
                {
                    continue;
                }

                best = per;
                sellBook = book;
                sellLevels = levels;
                conversion = conv;
                conversionAt = Oldest(book.ObservedAt, at);
                unitReturn = per;
            }

            return sellBook != null && unitReturn.IsPositive;
        }

        private static bool TryFindSalvageRoute(
            string target, string buy, string label, string output,
            Book buyBook, BookLevel[] buyLevels, Book? sellBook, BookLevel[] sellLevels,
            Frac conversion, DateTime conversionAt, bool estimated, int mult, string mode,
            out Opportunity opportunity)
        {
            opportunity = new Opportunity();
            var maximum = TotalBuy(buyLevels, mode);
            if (sellBook != null)
            {
                maximum = Math.Min(maximum, TotalSell(sellLevels, mode) / mult);
            }

            if (maximum < 1)
            {
                return false;
            }

            Opportunity? best = null;
            long low = 1, high = maximum;
            while (low <= high)
            {
                var units = low + ((high - low) / 2);
                if (!TryEvaluateSalvage(
                        target, buy, label, output, buyBook, buyLevels, sellBook, sellLevels,
                        conversion, conversionAt, estimated, mult, mode, units, out var route))
                {
                    high = units - 1;
                    continue;
                }

                if (route.Profit > 0)
                {
                    best = route;
                    low = units + 1;
                }
                else
                {
                    high = units - 1;
                }
            }

            if (best is { Profit: > 0 })
            {
                opportunity = best;
                return true;
            }

            return TryEvaluateSalvage(
                target, buy, label, output, buyBook, buyLevels, sellBook, sellLevels,
                conversion, conversionAt, estimated, mult, mode, maximum, out opportunity);
        }

        private static bool TryEvaluateSalvage(
            string target, string buy, string label, string output,
            Book buyBook, BookLevel[] buyLevels, Book? sellBook, BookLevel[] sellLevels,
            Frac conversion, DateTime conversionAt, bool estimated, int mult, string mode, long units,
            out Opportunity opportunity)
        {
            opportunity = new Opportunity();
            if (!TryBuyCost(buyLevels, units, mode, out var investment))
            {
                return false;
            }

            var count = units * mult;
            long returned;
            if (sellBook != null)
            {
                if (!TrySellReturn(sellLevels, count, mode, out var proceeds))
                {
                    return false;
                }

                returned = (Frac.Of(proceeds) * conversion).Floor();
            }
            else
            {
                returned = (Frac.Of(count) * conversion).Floor();
            }

            var profit = returned - investment;
            opportunity = new Opportunity
            {
                Target = target,
                Buy = buy,
                Sell = label,
                Output = output,
                Units = units,
                Investment = investment,
                SaleProceeds = count,
                Return = returned,
                Profit = profit,
                Roi = investment == 0 ? 0 : (double)profit / investment * 100,
                Estimated = estimated,
                ObservedAt = sellBook == null
                    ? Oldest(buyBook.ObservedAt, conversionAt)
                    : Oldest(buyBook.ObservedAt, sellBook.ObservedAt, conversionAt),
            };
            return true;
        }

        private (Frac? Value, bool Known, bool Estimated) SalvageDPerMillion(
            string target, string buy, string output, BookLevel buyLevel, Frac unitReturn, bool estimated, DateTime now)
        {
            var targetFeeKnown = ExchangeFees.TryGet(target, out var targetFee);
            var settle = TryBase(output, out var baseId) ? baseId : estimated ? Chaos : buy;
            if (!ExchangeFeeForBase(buy, out var buyFee) && buy != settle)
            {
                return (null, false, false);
            }

            var buyCost = buyLevel.Right / buyLevel.Left;
            var goldCost = Frac.Of(targetFee);
            if (buy != settle)
            {
                goldCost += unitReturn * Frac.Of(buyFee);
            }

            if (goldCost.Sign <= 0)
            {
                return (null, false, false);
            }

            var profit = unitReturn - buyCost;
            if (profit.Sign <= 0)
            {
                return (null, true, estimated);
            }

            if (!this.TryRate(buy, Divine, now, out var toDivine, out _, out var stale))
            {
                return (null, false, false);
            }

            return ((profit / goldCost) * toDivine * Frac.Of(1_000_000), true, estimated || !targetFeeKnown || stale);
        }

        private bool TryQuotes(string id, out Dictionary<string, Book> quotes)
        {
            foreach (var key in this.Aliases(id))
            {
                if (this.books.TryGetValue(key, out quotes!))
                {
                    return true;
                }
            }

            quotes = [];
            return false;
        }

        private bool TryQuoteChaos(string id, out Frac chaos)
        {
            foreach (var key in this.Aliases(id))
            {
                if (this.estimates.TryGetValue(key, out chaos))
                {
                    return true;
                }
            }

            chaos = default;
            try
            {
                foreach (var key in this.Aliases(id))
                {
                    var price = MarketPrices.GetPrice(key, internalPathBasename: key);
                    if (price is { PriceChaos: > 0 })
                    {
                        chaos = Frac.FromDouble(price.PriceChaos);
                        return chaos.IsPositive;
                    }
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        private IEnumerable<string> Aliases(string id)
        {
            yield return id;
            if (TryBase(id, out var baseId))
            {
                yield return baseId;
                yield break;
            }

            CatalogItem? item = null;
            try
            {
                ItemCatalog.TryGet(id, out item);
            }
            catch
            {
                item = null;
            }

            if (item != null)
            {
                if (item.InternalName.Length > 0)
                {
                    yield return item.InternalName;
                }

                if (item.English.Length > 0)
                {
                    yield return item.English;
                }

                if (item.ZhCn.Length > 0)
                {
                    yield return item.ZhCn;
                }

                if (item.ZhTw.Length > 0)
                {
                    yield return item.ZhTw;
                }
            }

            if (id.StartsWith("Perfect ", StringComparison.Ordinal))
            {
                yield return "Greater " + id["Perfect ".Length..];
            }

            if (id.StartsWith("完美", StringComparison.Ordinal))
            {
                var rest = id[2..];
                yield return "高阶" + rest;
                yield return "高階" + rest;
                yield return "Greater " + rest;
            }
        }

        private static (string Label, string Sibling, int Mult)[] Hops(bool perfect, string greater, string normal) =>
            perfect
                ? [(SalvageGreater, greater, 3), (SalvageNormal, normal, 9)]
                : [(SalvageNormal, normal, 3)];

        private static string HopOutput(string sibling) =>
            TrySalvageFamily(sibling, out var perfect, out _, out _) && !perfect ? SalvageGreater : SalvageNormal;

        private static bool IsEssence(string name) =>
            name.Contains("Essence", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("精髓", StringComparison.Ordinal);

        private static bool TryStripTier(string target, out bool perfect, out string rest)
        {
            perfect = false;
            rest = string.Empty;
            string[] perfects = ["Perfect ", "完美"];
            string[] greaters = ["Greater ", "高阶", "高階"];
            foreach (var prefix in perfects)
            {
                if (target.StartsWith(prefix, StringComparison.Ordinal))
                {
                    perfect = true;
                    rest = target[prefix.Length..];
                    return rest.Length > 0;
                }
            }

            foreach (var prefix in greaters)
            {
                if (target.StartsWith(prefix, StringComparison.Ordinal))
                {
                    rest = target[prefix.Length..];
                    return rest.Length > 0;
                }
            }

            return false;
        }
    }
}
