namespace CurrencyArbitrage
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using Newtonsoft.Json;

    internal readonly record struct BookLevel(Frac Left, Frac Right, long Inventory);

    internal readonly record struct BookSnapshot(string Want, string Have, BookLevel[] Available, BookLevel[] Competitive);

    internal sealed class Opportunity
    {
        public string Target = string.Empty;
        public string Buy = string.Empty;
        public string Sell = string.Empty;
        public string Output = string.Empty;
        public long Units;
        public long Investment;
        public long SaleProceeds;
        public long Return;
        public long Profit;
        public double Roi;
        public bool Estimated;
        public Frac? DPerMillion;
        public bool DPerMillionKnown;
        public bool DPerMillionEstimated;
        public DateTime ObservedAt;
    }

    internal sealed class RatioRoute
    {
        public string Target = string.Empty;
        public string Buy = string.Empty;
        public string Sell = string.Empty;
        public string Output = string.Empty;
        public Frac BuyQuantity = Frac.One;
        public Frac BuyPrice = Frac.One;
        public Frac SellQuantity = Frac.One;
        public Frac SellPrice = Frac.One;
        public double Roi;
        public bool Estimated;
        public Frac? DPerMillion;
        public bool DPerMillionKnown;
        public bool DPerMillionEstimated;
    }

    internal sealed class Favorite
    {
        public bool RatioView;
        public RatioRoute Route = new();
        public long Investment;
        public long Units;
        public long SaleProceeds;
        public long Return;
    }

    internal sealed class ReferenceRate
    {
        public string Left = string.Empty;
        public string Right = string.Empty;
        public Frac Ratio;
        public bool Known;
        public bool Estimated;
        public DateTime ObservedAt;
    }

    internal sealed partial class ArbitrageEngine
    {
        public const string Exalted = "E";
        public const string Chaos = "C";
        public const string Divine = "D";
        public const string SalvageGreater = "高阶";
        public const string SalvageNormal = "普通";
        public const string ModeNormal = "normal";
        public const string ModeSlow = "slow";
        public const int FavoritesPerTarget = 3;
        public static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);

        private readonly Dictionary<(string From, string To), (Frac Value, DateTime At)> rates = new();
        private readonly Dictionary<(string From, string To), Frac> fallback = new();
        private readonly Dictionary<string, Dictionary<string, Book>> books = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Favorite>> favorites = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Frac> estimates = new(StringComparer.Ordinal);

        private sealed class Book
        {
            public BookLevel[] Buy = [];
            public BookLevel[] Sell = [];
            public DateTime ObservedAt;
        }

        public string Mode { get; private set; } = ModeNormal;

        public bool RatioView { get; private set; }

        public bool AnalysisEnabled { get; set; } = true;

        public bool SetMode(string mode)
        {
            mode = mode == ModeSlow ? ModeSlow : ModeNormal;
            if (this.Mode == mode)
            {
                return false;
            }

            this.Mode = mode;
            return true;
        }

        public string ToggleMode()
        {
            this.SetMode(this.Mode == ModeSlow ? ModeNormal : ModeSlow);
            return this.Mode;
        }

        public bool ToggleRatioView()
        {
            this.RatioView = !this.RatioView;
            return this.RatioView;
        }

        public void SetFallbackRates(Frac? ePerC, Frac? ePerD, Frac? cPerD)
        {
            this.fallback.Clear();
            if (ePerC is { IsPositive: true } ec)
            {
                this.fallback[(Chaos, Exalted)] = ec;
            }

            if (ePerD is { IsPositive: true } ed)
            {
                this.fallback[(Divine, Exalted)] = ed;
            }

            if (cPerD is { IsPositive: true } cd)
            {
                this.fallback[(Divine, Chaos)] = cd;
            }
        }

        public bool Record(BookSnapshot snapshot) => this.RecordAt(snapshot, DateTime.UtcNow);

        public bool RecordAt(BookSnapshot snapshot, DateTime observedAt)
        {
            var wantBase = TryBase(snapshot.Want, out var want);
            var haveBase = TryBase(snapshot.Have, out var have);
            if (wantBase && haveBase && want != have)
            {
                var changed = false;
                if (snapshot.Available.Length > 0)
                {
                    changed = this.SetRate((have, want), RatioValue(snapshot.Available[0]), observedAt) || changed;
                }

                if (snapshot.Competitive.Length > 0)
                {
                    changed = this.SetRate((want, have), InverseRatio(snapshot.Competitive[0]), observedAt) || changed;
                }

                return changed;
            }

            if (!wantBase && haveBase)
            {
                return this.SetBook(snapshot.Want, have, new Book
                {
                    Buy = snapshot.Available,
                    Sell = snapshot.Competitive,
                    ObservedAt = observedAt,
                });
            }

            if (wantBase && !haveBase)
            {
                return this.SetBook(snapshot.Have, want, new Book
                {
                    Buy = Invert(snapshot.Competitive),
                    Sell = Invert(snapshot.Available),
                    ObservedAt = observedAt,
                });
            }

            return false;
        }

        public static string TargetName(string want, string have)
        {
            var wantBase = TryBase(want, out _);
            var haveBase = TryBase(have, out _);
            if (wantBase && !haveBase)
            {
                return have;
            }

            if (!wantBase && haveBase)
            {
                return want;
            }

            return string.Empty;
        }

        public static bool TryBase(string name, out string id)
        {
            switch (name)
            {
                case Exalted:
                case "崇高石":
                case "Exalted Orb":
                case "CurrencyAddModToRare":
                    id = Exalted;
                    return true;
                case Chaos:
                case "混沌石":
                case "Chaos Orb":
                case "CurrencyRerollRare":
                    id = Chaos;
                    return true;
                case Divine:
                case "神聖石":
                case "神圣石":
                case "Divine Orb":
                case "DivineOrb":
                    id = Divine;
                    return true;
                default:
                    id = string.Empty;
                    return false;
            }
        }

        public IReadOnlyList<Opportunity> Opportunities() => this.Routes().FindAll(r => r.Profit > 0);

        public List<Opportunity> Routes() => this.RoutesAt(DateTime.UtcNow);

        public List<Opportunity> RoutesFor(string target)
        {
            var all = this.Routes();
            all.RemoveAll(r => r.Target != target);
            return all;
        }

        public List<Opportunity> RoutesAt(DateTime now)
        {
            var mode = this.Mode;
            var list = new List<Opportunity>();
            foreach (var (target, quotes) in this.books)
            {
                foreach (var (buy, buyBook) in quotes)
                {
                    var buyLevels = RouteBuy(buyBook, mode);
                    if (Expired(buyBook.ObservedAt, now) || buyLevels.Length == 0)
                    {
                        continue;
                    }

                    foreach (var (sell, sellBook) in quotes)
                    {
                        var sellLevels = RouteSell(sellBook, mode);
                        if (Expired(sellBook.ObservedAt, now) || sellLevels.Length == 0)
                        {
                            continue;
                        }

                        Frac conversion;
                        DateTime conversionAt;
                        if (buy == sell)
                        {
                            if (mode != ModeSlow)
                            {
                                continue;
                            }

                            conversion = Frac.One;
                            conversionAt = Oldest(buyBook.ObservedAt, sellBook.ObservedAt);
                        }
                        else if (!this.TryRate(sell, buy, now, out conversion, out conversionAt, out _))
                        {
                            continue;
                        }

                        if (!TryFindRoute(target, buy, sell, buyBook, sellBook, conversion, conversionAt, mode, out var opportunity))
                        {
                            continue;
                        }

                        var (dm, known, estimated) = this.DPerMillionAt(target, buy, sell, buyLevels[0], sellLevels[0], now);
                        opportunity.DPerMillion = dm;
                        opportunity.DPerMillionKnown = known;
                        opportunity.DPerMillionEstimated = estimated;
                        list.Add(opportunity);
                    }
                }

                this.AddSalvageOpportunities(list, target, quotes, now, mode);
            }

            list.Sort(CompareOpportunity);
            return list;
        }

        public List<RatioRoute> RatioRoutesFor(string target)
        {
            if (string.IsNullOrEmpty(target))
            {
                return [];
            }

            var mode = this.Mode;
            var now = DateTime.UtcNow;
            if (!this.books.TryGetValue(target, out var quotes))
            {
                return [];
            }

            var list = new List<RatioRoute>();
            foreach (var (buy, buyBook) in quotes)
            {
                var buyLevels = RouteBuy(buyBook, mode);
                if (Expired(buyBook.ObservedAt, now) || buyLevels.Length == 0)
                {
                    continue;
                }

                foreach (var (sell, sellBook) in quotes)
                {
                    if (buy == sell && mode != ModeSlow)
                    {
                        continue;
                    }

                    var sellLevels = RouteSell(sellBook, mode);
                    if (Expired(sellBook.ObservedAt, now) || sellLevels.Length == 0)
                    {
                        continue;
                    }

                    if (!this.TryFirstRoi(buy, sell, buyLevels[0], sellLevels[0], now, out var roi))
                    {
                        continue;
                    }

                    var (dm, known, estimated) = this.DPerMillionAt(target, buy, sell, buyLevels[0], sellLevels[0], now);
                    list.Add(new RatioRoute
                    {
                        Target = target,
                        Buy = buy,
                        Sell = sell,
                        BuyQuantity = buyLevels[0].Left,
                        BuyPrice = buyLevels[0].Right,
                        SellQuantity = sellLevels[0].Left,
                        SellPrice = sellLevels[0].Right,
                        Roi = roi,
                        DPerMillion = dm,
                        DPerMillionKnown = known,
                        DPerMillionEstimated = estimated,
                    });
                }
            }

            this.AddSalvageRatios(list, target, quotes, now, mode);

            list.Sort((a, b) =>
            {
                var c = b.Roi.CompareTo(a.Roi);
                if (c != 0)
                {
                    return c;
                }

                c = string.CompareOrdinal(a.Buy, b.Buy);
                return c != 0 ? c : string.CompareOrdinal(a.Sell, b.Sell);
            });
            return list;
        }

        public List<ReferenceRate> ReferenceRates() => this.ReferenceRatesAt(DateTime.UtcNow);

        public List<ReferenceRate> ReferenceRatesAt(DateTime now)
        {
            (string L, string R)[] pairs = [(Exalted, Chaos), (Exalted, Divine), (Chaos, Divine)];
            var list = new List<ReferenceRate>(pairs.Length);
            foreach (var (left, right) in pairs)
            {
                var row = new ReferenceRate { Left = left, Right = right };
                if (this.TryRate(right, left, now, out var value, out var at, out var estimated))
                {
                    row.Ratio = value;
                    row.Known = true;
                    row.Estimated = estimated;
                    row.ObservedAt = at;
                }

                list.Add(row);
            }

            return list;
        }

        public List<Favorite> FavoritesFor(string target)
        {
            if (!this.favorites.TryGetValue(target, out var list))
            {
                return [];
            }

            return list.ConvertAll(CloneFavorite);
        }

        public static Favorite FromOpportunity(Opportunity route) => new()
        {
            RatioView = false,
            Route = new RatioRoute
            {
                Target = route.Target,
                Buy = route.Buy,
                Sell = route.Sell,
                Output = route.Output,
                Roi = route.Roi,
                Estimated = route.Estimated,
                DPerMillion = route.DPerMillion,
                DPerMillionKnown = route.DPerMillionKnown,
                DPerMillionEstimated = route.DPerMillionEstimated,
            },
            Investment = route.Investment,
            Units = route.Units,
            SaleProceeds = route.SaleProceeds,
            Return = route.Return,
        };

        public static Favorite FromRatioRoute(RatioRoute route) => new()
        {
            RatioView = true,
            Route = CloneRatio(route),
        };

        public bool ToggleFavorite(Favorite favorite, out string error)
        {
            error = string.Empty;
            if (!ValidFavorite(favorite))
            {
                error = "invalid favorite";
                return false;
            }

            if (!this.favorites.TryGetValue(favorite.Route.Target, out var list))
            {
                list = [];
                this.favorites[favorite.Route.Target] = list;
            }

            for (var i = 0; i < list.Count; i++)
            {
                if (SameFavorite(list[i], favorite))
                {
                    list.RemoveAt(i);
                    if (list.Count == 0)
                    {
                        this.favorites.Remove(favorite.Route.Target);
                    }

                    return true;
                }
            }

            if (list.Count >= FavoritesPerTarget)
            {
                error = "full";
                return false;
            }

            list.Add(CloneFavorite(favorite));
            return true;
        }

        public bool RemoveFavorite(string target, int index)
        {
            if (!this.favorites.TryGetValue(target, out var list) || index < 0 || index >= list.Count)
            {
                return false;
            }

            list.RemoveAt(index);
            if (list.Count == 0)
            {
                this.favorites.Remove(target);
            }

            return true;
        }

        public void Save(string path)
        {
            var stored = new PersistedCache
            {
                Mode = this.Mode,
                RatioView = this.RatioView,
                AnalysisEnabled = this.AnalysisEnabled,
            };
            foreach (var (key, value) in this.rates)
            {
                stored.Rates.Add(new PersistedRate
                {
                    From = key.From,
                    To = key.To,
                    Numerator = value.Value.N.ToString(),
                    Denominator = value.Value.D.ToString(),
                    ObservedAt = value.At,
                });
            }

            foreach (var (target, quotes) in this.books)
            {
                foreach (var (baseId, book) in quotes)
                {
                    stored.Books.Add(new PersistedBook
                    {
                        Target = target,
                        Base = baseId,
                        Buy = PersistRows(book.Buy),
                        Sell = PersistRows(book.Sell),
                        ObservedAt = book.ObservedAt,
                    });
                }
            }

            foreach (var (target, list) in this.favorites)
            {
                foreach (var favorite in list)
                {
                    stored.Favorites.Add(PersistFavorite(favorite));
                }
            }

            stored.Rates.Sort((a, b) => string.CompareOrdinal(a.From + a.To, b.From + b.To));
            stored.Books.Sort((a, b) => string.CompareOrdinal(a.Target + a.Base, b.Target + b.Base));
            stored.Favorites.Sort((a, b) => string.CompareOrdinal(a.Target, b.Target));
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, JsonConvert.SerializeObject(stored, Formatting.Indented));
        }

        public static ArbitrageEngine Load(string path)
        {
            if (!File.Exists(path))
            {
                return new ArbitrageEngine();
            }

            var stored = JsonConvert.DeserializeObject<PersistedCache>(File.ReadAllText(path)) ?? new PersistedCache();
            var cache = new ArbitrageEngine
            {
                Mode = stored.Mode == ModeSlow ? ModeSlow : ModeNormal,
                RatioView = stored.RatioView,
                AnalysisEnabled = stored.AnalysisEnabled,
            };
            foreach (var rate in stored.Rates)
            {
                if (!TryRat(rate.Numerator, rate.Denominator, out var value))
                {
                    continue;
                }

                cache.rates[(rate.From, rate.To)] = (value, rate.ObservedAt);
            }

            foreach (var book in stored.Books)
            {
                if (!cache.books.TryGetValue(book.Target, out var quotes))
                {
                    quotes = new Dictionary<string, Book>(StringComparer.Ordinal);
                    cache.books[book.Target] = quotes;
                }

                quotes[book.Base] = new Book
                {
                    Buy = RestoreRows(book.Buy),
                    Sell = RestoreRows(book.Sell),
                    ObservedAt = book.ObservedAt,
                };
            }

            foreach (var row in stored.Favorites)
            {
                if (!TryRestoreFavorite(row, out var favorite) || !ValidFavorite(favorite))
                {
                    continue;
                }

                if (!cache.favorites.TryGetValue(favorite.Route.Target, out var list))
                {
                    list = [];
                    cache.favorites[favorite.Route.Target] = list;
                }

                if (list.Count < FavoritesPerTarget)
                {
                    list.Add(favorite);
                }
            }

            return cache;
        }

        internal (Frac? Value, bool Known, bool Estimated) DPerMillionAt(
            string target, string buy, string sell, BookLevel buyLevel, BookLevel sellLevel, DateTime now)
        {
            var targetFeeKnown = ExchangeFees.TryGet(target, out var targetFee);
            if (!ExchangeFeeForBase(sell, out var sellFee))
            {
                return (null, false, false);
            }

            var buyCost = buyLevel.Right / buyLevel.Left;
            var saleProceeds = sellLevel.Right / sellLevel.Left;
            var closedReturn = saleProceeds;
            var goldCost = Frac.Of(targetFee) + (saleProceeds * Frac.Of(sellFee));
            if (buy != sell)
            {
                if (!this.TryRate(sell, buy, now, out var conversion, out _, out _))
                {
                    return (null, false, false);
                }

                if (!ExchangeFeeForBase(buy, out var buyFee))
                {
                    return (null, false, false);
                }

                closedReturn *= conversion;
                goldCost += closedReturn * Frac.Of(buyFee);
            }

            if (goldCost.Sign <= 0)
            {
                return (null, false, false);
            }

            var profit = closedReturn - buyCost;
            if (profit.Sign <= 0)
            {
                return (null, true, false);
            }

            if (!this.TryRate(buy, Divine, now, out var toDivine, out _, out var stale))
            {
                return (null, false, false);
            }

            return ((profit / goldCost) * toDivine * Frac.Of(1_000_000), true, !targetFeeKnown || stale);
        }

        private bool TryFirstRoi(string buy, string sell, BookLevel buyLevel, BookLevel sellLevel, DateTime now, out double roi)
        {
            roi = 0;
            var buyCost = buyLevel.Right / buyLevel.Left;
            var saleProceeds = sellLevel.Right / sellLevel.Left;
            if (!this.TryRate(sell, buy, now, out var conversion, out _, out _) || buyCost.Sign <= 0)
            {
                return false;
            }

            roi = ((saleProceeds * conversion / buyCost) - Frac.One).ToDouble() * 100;
            return true;
        }

        private bool TryRate(string from, string to, DateTime now, out Frac value, out DateTime at, out bool estimated)
        {
            value = Frac.One;
            at = now;
            estimated = false;
            if (from == to)
            {
                return true;
            }

            if (this.rates.TryGetValue((from, to), out var direct) && !Expired(direct.At, now))
            {
                value = direct.Value;
                at = direct.At;
                return true;
            }

            if (this.rates.TryGetValue((to, from), out var reverse) && !Expired(reverse.At, now))
            {
                value = reverse.Value.Reciprocal();
                at = reverse.At;
                return true;
            }

            if (this.fallback.TryGetValue((from, to), out var fb))
            {
                value = fb;
                estimated = true;
                at = default;
                return true;
            }

            if (this.fallback.TryGetValue((to, from), out var fbi))
            {
                value = fbi.Reciprocal();
                estimated = true;
                at = default;
                return true;
            }

            return false;
        }

        private bool SetRate((string From, string To) key, Frac value, DateTime observedAt)
        {
            if (this.rates.TryGetValue(key, out var previous) && previous.Value == value)
            {
                return false;
            }

            this.rates[key] = (value, observedAt);
            return true;
        }

        private bool SetBook(string target, string baseId, Book next)
        {
            if (string.IsNullOrEmpty(target))
            {
                return false;
            }

            if (!this.books.TryGetValue(target, out var quotes))
            {
                quotes = new Dictionary<string, Book>(StringComparer.Ordinal);
                this.books[target] = quotes;
            }

            if (quotes.TryGetValue(baseId, out var previous))
            {
                if (SameBook(previous, next))
                {
                    return false;
                }

                if (next.Buy.Length + next.Sell.Length < previous.Buy.Length + previous.Sell.Length)
                {
                    return false;
                }
            }

            quotes[baseId] = next;
            return true;
        }

        private static bool TryFindRoute(
            string target, string buy, string sell, Book buyBook, Book sellBook,
            Frac conversion, DateTime conversionAt, string mode, out Opportunity opportunity)
        {
            var buyLevels = RouteBuy(buyBook, mode);
            var sellLevels = RouteSell(sellBook, mode);
            var maximum = Math.Min(TotalBuy(buyLevels, mode), TotalSell(sellLevels, mode));
            opportunity = new Opportunity();
            if (maximum < 1)
            {
                return false;
            }

            Opportunity? best = null;
            long low = 1, high = maximum;
            while (low <= high)
            {
                var units = low + ((high - low) / 2);
                if (!TryEvaluate(target, buy, sell, buyBook, sellBook, buyLevels, sellLevels, conversion, conversionAt, mode, units, out var route))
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

            return TryEvaluate(target, buy, sell, buyBook, sellBook, buyLevels, sellLevels, conversion, conversionAt, mode, maximum, out opportunity);
        }

        private static bool TryEvaluate(
            string target, string buy, string sell, Book buyBook, Book sellBook,
            BookLevel[] buyLevels, BookLevel[] sellLevels, Frac conversion, DateTime conversionAt,
            string mode, long units, out Opportunity opportunity)
        {
            opportunity = new Opportunity();
            if (!TryBuyCost(buyLevels, units, mode, out var investment) ||
                !TrySellReturn(sellLevels, units, mode, out var proceeds))
            {
                return false;
            }

            var returned = (Frac.Of(proceeds) * conversion).Floor();
            var profit = returned - investment;
            opportunity = new Opportunity
            {
                Target = target,
                Buy = buy,
                Sell = sell,
                Units = units,
                Investment = investment,
                SaleProceeds = proceeds,
                Return = returned,
                Profit = profit,
                Roi = investment == 0 ? 0 : (double)profit / investment * 100,
                ObservedAt = Oldest(buyBook.ObservedAt, sellBook.ObservedAt, conversionAt),
            };
            return true;
        }

        private static BookLevel[] RouteBuy(Book quote, string mode) => mode == ModeSlow ? quote.Sell : quote.Buy;

        private static BookLevel[] RouteSell(Book quote, string mode) => mode == ModeSlow ? quote.Buy : quote.Sell;

        private static bool TryBuyCost(BookLevel[] levels, long units, string mode, out long total)
        {
            total = 0;
            var remaining = units;
            foreach (var level in levels)
            {
                var take = Math.Min(remaining, LevelBuyUnits(level, mode));
                if (take == 0)
                {
                    continue;
                }

                var cost = level.Right / level.Left;
                total += (Frac.Of(take) * cost).Ceil();
                remaining -= take;
                if (remaining == 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TrySellReturn(BookLevel[] levels, long units, string mode, out long total)
        {
            total = 0;
            var remaining = units;
            foreach (var level in levels)
            {
                var take = Math.Min(remaining, LevelSellUnits(level, mode));
                if (take == 0)
                {
                    continue;
                }

                var proceeds = level.Right / level.Left;
                total += (Frac.Of(take) * proceeds).Floor();
                remaining -= take;
                if (remaining == 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static long TotalBuy(BookLevel[] levels, string mode)
        {
            long total = 0;
            foreach (var level in levels)
            {
                total += LevelBuyUnits(level, mode);
            }

            return total;
        }

        private static long TotalSell(BookLevel[] levels, string mode)
        {
            long total = 0;
            foreach (var level in levels)
            {
                total += LevelSellUnits(level, mode);
            }

            return total;
        }

        private static long LevelBuyUnits(BookLevel level, string mode)
        {
            if (mode == ModeSlow)
            {
                return (Frac.Of(level.Inventory) * (level.Left / level.Right)).Floor();
            }

            return level.Inventory;
        }

        private static long LevelSellUnits(BookLevel level, string mode)
        {
            if (mode == ModeSlow)
            {
                return level.Inventory;
            }

            return (Frac.Of(level.Inventory) * (level.Left / level.Right)).Floor();
        }

        private static Frac RatioValue(BookLevel level) => level.Left / level.Right;

        private static Frac InverseRatio(BookLevel level) => level.Right / level.Left;

        private static BookLevel[] Invert(BookLevel[] levels)
        {
            var inverted = new BookLevel[levels.Length];
            for (var i = 0; i < levels.Length; i++)
            {
                inverted[i] = new BookLevel(levels[i].Right, levels[i].Left, levels[i].Inventory);
            }

            return inverted;
        }

        private static bool SameBook(Book left, Book right) => SameLevels(left.Buy, right.Buy) && SameLevels(left.Sell, right.Sell);

        private static bool SameLevels(BookLevel[] left, BookLevel[] right)
        {
            if (left.Length != right.Length)
            {
                return false;
            }

            for (var i = 0; i < left.Length; i++)
            {
                if (left[i].Inventory != right[i].Inventory || left[i].Left != right[i].Left || left[i].Right != right[i].Right)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool Expired(DateTime observedAt, DateTime now) =>
            observedAt == default || now - observedAt > CacheTtl;

        private static DateTime Oldest(params DateTime[] values)
        {
            var oldest = DateTime.MaxValue;
            foreach (var value in values)
            {
                if (value == default)
                {
                    return default;
                }

                if (value < oldest)
                {
                    oldest = value;
                }
            }

            return oldest;
        }

        private static bool ExchangeFeeForBase(string baseId, out long fee)
        {
            fee = 0;
            var name = baseId switch
            {
                Exalted => "崇高石",
                Chaos => "混沌石",
                Divine => "神聖石",
                _ => string.Empty,
            };
            return name.Length > 0 && ExchangeFees.TryGet(name, out fee);
        }

        private static int CompareOpportunity(Opportunity a, Opportunity b)
        {
            var ap = a.Profit > 0;
            var bp = b.Profit > 0;
            if (ap != bp)
            {
                return ap ? -1 : 1;
            }

            var c = b.Roi.CompareTo(a.Roi);
            if (c != 0)
            {
                return c;
            }

            c = b.Profit.CompareTo(a.Profit);
            if (c != 0)
            {
                return c;
            }

            c = string.CompareOrdinal(a.Target, b.Target);
            if (c != 0)
            {
                return c;
            }

            c = string.CompareOrdinal(a.Buy, b.Buy);
            return c != 0 ? c : string.CompareOrdinal(a.Sell, b.Sell);
        }

        private static bool ValidFavorite(Favorite favorite)
        {
            if (string.IsNullOrEmpty(favorite.Route.Target) ||
                string.IsNullOrEmpty(favorite.Route.Buy) ||
                string.IsNullOrEmpty(favorite.Route.Sell))
            {
                return false;
            }

            if (favorite.RatioView)
            {
                return favorite.Route.BuyQuantity.IsPositive && favorite.Route.BuyPrice.IsPositive &&
                       favorite.Route.SellQuantity.IsPositive && favorite.Route.SellPrice.IsPositive;
            }

            return favorite.Investment > 0 && favorite.Units > 0 && favorite.SaleProceeds >= 0 && favorite.Return >= 0;
        }

        private static bool SameFavorite(Favorite left, Favorite right)
        {
            if (left.RatioView != right.RatioView ||
                left.Route.Target != right.Route.Target ||
                left.Route.Buy != right.Route.Buy ||
                left.Route.Sell != right.Route.Sell ||
                left.Route.Output != right.Route.Output ||
                left.Route.Estimated != right.Route.Estimated ||
                Math.Abs(left.Route.Roi - right.Route.Roi) > 1e-9 ||
                left.Route.DPerMillionKnown != right.Route.DPerMillionKnown ||
                left.Route.DPerMillionEstimated != right.Route.DPerMillionEstimated ||
                !SameOpt(left.Route.DPerMillion, right.Route.DPerMillion))
            {
                return false;
            }

            if (left.RatioView)
            {
                return left.Route.BuyQuantity == right.Route.BuyQuantity &&
                       left.Route.BuyPrice == right.Route.BuyPrice &&
                       left.Route.SellQuantity == right.Route.SellQuantity &&
                       left.Route.SellPrice == right.Route.SellPrice;
            }

            return left.Investment == right.Investment && left.Units == right.Units &&
                   left.SaleProceeds == right.SaleProceeds && left.Return == right.Return;
        }

        private static bool SameOpt(Frac? left, Frac? right)
        {
            if (left is null || right is null)
            {
                return left is null && right is null;
            }

            return left.Value == right.Value;
        }

        private static RatioRoute CloneRatio(RatioRoute route) => new()
        {
            Target = route.Target,
            Buy = route.Buy,
            Sell = route.Sell,
            Output = route.Output,
            BuyQuantity = route.BuyQuantity.IsPositive ? route.BuyQuantity : Frac.One,
            BuyPrice = route.BuyPrice,
            SellQuantity = route.SellQuantity,
            SellPrice = route.SellPrice.IsPositive ? route.SellPrice : Frac.One,
            Roi = route.Roi,
            Estimated = route.Estimated,
            DPerMillion = route.DPerMillion,
            DPerMillionKnown = route.DPerMillionKnown,
            DPerMillionEstimated = route.DPerMillionEstimated,
        };

        private static Favorite CloneFavorite(Favorite favorite) => new()
        {
            RatioView = favorite.RatioView,
            Route = favorite.RatioView ? CloneRatio(favorite.Route) : new RatioRoute
            {
                Target = favorite.Route.Target,
                Buy = favorite.Route.Buy,
                Sell = favorite.Route.Sell,
                Output = favorite.Route.Output,
                Roi = favorite.Route.Roi,
                Estimated = favorite.Route.Estimated,
                DPerMillion = favorite.Route.DPerMillion,
                DPerMillionKnown = favorite.Route.DPerMillionKnown,
                DPerMillionEstimated = favorite.Route.DPerMillionEstimated,
            },
            Investment = favorite.Investment,
            Units = favorite.Units,
            SaleProceeds = favorite.SaleProceeds,
            Return = favorite.Return,
        };

        private static List<PersistedRow> PersistRows(BookLevel[] levels)
        {
            var rows = new List<PersistedRow>(levels.Length);
            foreach (var level in levels)
            {
                rows.Add(new PersistedRow
                {
                    LeftN = level.Left.N.ToString(),
                    LeftD = level.Left.D.ToString(),
                    RightN = level.Right.N.ToString(),
                    RightD = level.Right.D.ToString(),
                    Inventory = level.Inventory,
                });
            }

            return rows;
        }

        private static BookLevel[] RestoreRows(List<PersistedRow> rows)
        {
            var levels = new List<BookLevel>(rows.Count);
            foreach (var row in rows)
            {
                if (row.Inventory < 1 ||
                    !TryRat(row.LeftN, row.LeftD, out var left) ||
                    !TryRat(row.RightN, row.RightD, out var right))
                {
                    continue;
                }

                levels.Add(new BookLevel(left, right, row.Inventory));
            }

            return [.. levels];
        }

        private static PersistedFavorite PersistFavorite(Favorite favorite)
        {
            var row = new PersistedFavorite
            {
                RatioView = favorite.RatioView,
                Target = favorite.Route.Target,
                Buy = favorite.Route.Buy,
                Sell = favorite.Route.Sell,
                Output = favorite.Route.Output,
                Roi = favorite.Route.Roi,
                Estimated = favorite.Route.Estimated,
                DPerMillionKnown = favorite.Route.DPerMillionKnown,
                DPerMillionEstimated = favorite.Route.DPerMillionEstimated,
                Investment = favorite.Investment,
                Units = favorite.Units,
                SaleProceeds = favorite.SaleProceeds,
                Return = favorite.Return,
            };
            if (favorite.Route.DPerMillion is { } dm)
            {
                row.DmN = dm.N.ToString();
                row.DmD = dm.D.ToString();
            }

            if (favorite.RatioView)
            {
                row.BuyQN = favorite.Route.BuyQuantity.N.ToString();
                row.BuyQD = favorite.Route.BuyQuantity.D.ToString();
                row.BuyPN = favorite.Route.BuyPrice.N.ToString();
                row.BuyPD = favorite.Route.BuyPrice.D.ToString();
                row.SellQN = favorite.Route.SellQuantity.N.ToString();
                row.SellQD = favorite.Route.SellQuantity.D.ToString();
                row.SellPN = favorite.Route.SellPrice.N.ToString();
                row.SellPD = favorite.Route.SellPrice.D.ToString();
            }

            return row;
        }

        private static bool TryRestoreFavorite(PersistedFavorite row, out Favorite favorite)
        {
            favorite = new Favorite
            {
                RatioView = row.RatioView,
                Route =
                {
                    Target = row.Target,
                    Buy = row.Buy,
                    Sell = row.Sell,
                    Output = row.Output ?? string.Empty,
                    Roi = row.Roi,
                    Estimated = row.Estimated,
                    DPerMillionKnown = row.DPerMillionKnown,
                    DPerMillionEstimated = row.DPerMillionEstimated,
                },
                Investment = row.Investment,
                Units = row.Units,
                SaleProceeds = row.SaleProceeds,
                Return = row.Return,
            };
            if (!string.IsNullOrEmpty(row.DmN) && TryRat(row.DmN, row.DmD, out var dm))
            {
                favorite.Route.DPerMillion = dm;
            }

            if (!favorite.RatioView && favorite.Investment == 0 && favorite.Units == 0)
            {
                favorite.RatioView = true;
            }

            if (!favorite.RatioView)
            {
                return true;
            }

            favorite.Route.BuyQuantity = TryRat(row.BuyQN, row.BuyQD, out var bq) ? bq : Frac.One;
            if (!TryRat(row.BuyPN, row.BuyPD, out var bp))
            {
                return false;
            }

            favorite.Route.BuyPrice = bp;
            if (!TryRat(row.SellQN, row.SellQD, out var sq))
            {
                return false;
            }

            favorite.Route.SellQuantity = sq;
            favorite.Route.SellPrice = TryRat(row.SellPN, row.SellPD, out var sp) ? sp : Frac.One;
            return true;
        }

        private static bool TryRat(string? n, string? d, out Frac value)
        {
            value = default;
            return System.Numerics.BigInteger.TryParse(n, out var num)
                && System.Numerics.BigInteger.TryParse(d, out var den)
                && den.Sign > 0
                && num.Sign > 0
                && (value = new Frac(num, den)).IsPositive;
        }

        private sealed class PersistedCache
        {
            public string Mode { get; set; } = ModeNormal;
            public bool RatioView { get; set; }
            public bool AnalysisEnabled { get; set; } = true;
            public List<PersistedRate> Rates { get; set; } = [];
            public List<PersistedBook> Books { get; set; } = [];
            public List<PersistedFavorite> Favorites { get; set; } = [];
        }

        private sealed class PersistedRate
        {
            public string From { get; set; } = string.Empty;
            public string To { get; set; } = string.Empty;
            public string Numerator { get; set; } = string.Empty;
            public string Denominator { get; set; } = string.Empty;
            public DateTime ObservedAt { get; set; }
        }

        private sealed class PersistedBook
        {
            public string Target { get; set; } = string.Empty;
            public string Base { get; set; } = string.Empty;
            public List<PersistedRow> Buy { get; set; } = [];
            public List<PersistedRow> Sell { get; set; } = [];
            public DateTime ObservedAt { get; set; }
        }

        private sealed class PersistedRow
        {
            public string LeftN { get; set; } = string.Empty;
            public string LeftD { get; set; } = string.Empty;
            public string RightN { get; set; } = string.Empty;
            public string RightD { get; set; } = string.Empty;
            public long Inventory { get; set; }
        }

        private sealed class PersistedFavorite
        {
            public bool RatioView { get; set; }
            public string Target { get; set; } = string.Empty;
            public string Buy { get; set; } = string.Empty;
            public string Sell { get; set; } = string.Empty;
            public string Output { get; set; } = string.Empty;
            public bool Estimated { get; set; }
            public string BuyQN { get; set; } = string.Empty;
            public string BuyQD { get; set; } = string.Empty;
            public string BuyPN { get; set; } = string.Empty;
            public string BuyPD { get; set; } = string.Empty;
            public string SellQN { get; set; } = string.Empty;
            public string SellQD { get; set; } = string.Empty;
            public string SellPN { get; set; } = string.Empty;
            public string SellPD { get; set; } = string.Empty;
            public double Roi { get; set; }
            public string DmN { get; set; } = string.Empty;
            public string DmD { get; set; } = string.Empty;
            public bool DPerMillionKnown { get; set; }
            public bool DPerMillionEstimated { get; set; }
            public long Investment { get; set; }
            public long Units { get; set; }
            public long SaleProceeds { get; set; }
            public long Return { get; set; }
        }
    }
}
