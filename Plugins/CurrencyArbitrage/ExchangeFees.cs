namespace CurrencyArbitrage
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Reflection;
    using GameHelper.Data;

    internal static class ExchangeFees
    {
        private static readonly Dictionary<string, long> Fees = Load();

        public static bool TryGet(string name, out long fee)
        {
            fee = 0;
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            if (Fees.TryGetValue(name, out fee))
            {
                return true;
            }

            try
            {
                if (ItemCatalog.TryGet(name, out var item) && item != null && TryNames(item.English, item.ZhCn, item.ZhTw, out fee))
                {
                    return true;
                }

                var english = ItemCatalog.ResolveEnglish(name);
                return english != name && Fees.TryGetValue(english, out fee);
            }
            catch
            {
                fee = 0;
                return false;
            }
        }

        internal static void SelfCheck()
        {
            if (!TryGet("磨刀石", out var whet) || whet != 500)
            {
                throw new InvalidOperationException($"whetstone fee {whet}");
            }

            if (!TryGet("崇高石", out var exalted) || exalted != 120)
            {
                throw new InvalidOperationException($"exalted fee {exalted}");
            }

            if (!TryGet("CurrencyAddModToRare", out var exaltedId) || exaltedId != 120)
            {
                throw new InvalidOperationException($"exalted id fee {exaltedId}");
            }

            if (TryGet("費用未知的標的", out _))
            {
                throw new InvalidOperationException("unknown fee should miss");
            }
        }

        private static bool TryNames(string en, string zhCn, string zhTw, out long fee)
        {
            fee = 0;
            return (!string.IsNullOrEmpty(en) && Fees.TryGetValue(en, out fee))
                || (!string.IsNullOrEmpty(zhTw) && Fees.TryGetValue(zhTw, out fee))
                || (!string.IsNullOrEmpty(zhCn) && Fees.TryGetValue(zhCn, out fee));
        }

        private static Dictionary<string, long> Load()
        {
            var fees = new Dictionary<string, long>(StringComparer.Ordinal);
            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream("CurrencyArbitrage.resources.fees-tw.txt")
                ?? throw new InvalidOperationException("missing fee table");
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                var tab = line.IndexOf('\t');
                if (tab <= 0)
                {
                    continue;
                }

                if (long.TryParse(line[(tab + 1)..], out var fee) && fee >= 1)
                {
                    fees[line[..tab]] = fee;
                }
            }

            fees["CurrencyAddModToRare"] = fees.GetValueOrDefault("崇高石", 120);
            fees["CurrencyRerollRare"] = fees.GetValueOrDefault("混沌石", 160);
            fees["DivineOrb"] = fees.GetValueOrDefault("神聖石", 800);
            fees["Exalted Orb"] = fees.GetValueOrDefault("崇高石", 120);
            fees["Chaos Orb"] = fees.GetValueOrDefault("混沌石", 160);
            fees["Divine Orb"] = fees.GetValueOrDefault("神聖石", 800);
            return fees;
        }
    }
}
