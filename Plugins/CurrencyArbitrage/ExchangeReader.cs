namespace CurrencyArbitrage
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Numerics;
    using System.Reflection;
    using System.Text.RegularExpressions;
    using GameHelper;
    using GameHelper.Data;
    using GameHelper.Plugin;
    using GameOffsets.Natives;
    using GameOffsets.Objects.UiElement;

    internal sealed class ExchangeRead
    {
        public bool PanelOpen;
        public string WantId = string.Empty;
        public string HaveId = string.Empty;
        public string WantText = string.Empty;
        public string HaveText = string.Empty;
        public string MarketRatio = string.Empty;
        public string UserRatio = string.Empty;
        public BookLevel[] Available = [];
        public BookLevel[] Competitive = [];
        public bool AvailableTopValid;
        public bool CompetitiveTopValid;
        public string Note = string.Empty;
        public Vector2 PanelPos;
        public Vector2 PanelSize;
        public Vector2 WantPos;
        public Vector2 WantSize;
        public Vector2 HavePos;
        public Vector2 HaveSize;
        public readonly List<string> Dump = new();
    }

    internal sealed class ExchangeReader
    {
        private static readonly int[] PanelPath = { 114 };
        private static readonly int[] WantQtyPath = { 114, 5 };
        private static readonly int[] WantNamePath = { 114, 7 };
        private static readonly int[] HaveQtyPath = { 114, 8 };
        private static readonly int[] HaveNamePath = { 114, 10 };
        private static readonly int[] UserRatioPath = { 114, 12 };
        private static readonly int[] MarketRatioA = { 114, 13 };
        private static readonly int[] MarketRatioB = { 114, 14 };
        private static readonly int[] BookPath = { 123, 0, 0 };
        private static readonly string[] PanelMarkers =
        {
            "通货交换", "通貨交換", "Currency Exchange",
            "我需要的", "I Want", "我擁有的", "我拥有的", "I Have",
        };
        private static readonly string[] BookMarkers =
        {
            "可用交易", "競爭交易", "竞争交易", "Available", "Competitive",
        };
        private const int BookFirstRow = 6;
        private const int BookCompetitiveStart = 18;
        private static readonly Regex RatioText = new(@"(\d+(?:\.\d+)?)\s*[:：∶]\s*(\d+(?:\.\d+)?)", RegexOptions.Compiled);
        private static readonly Regex BraceNum = new(@"\{(\d+(?:\.\d+)?)\}", RegexOptions.Compiled);
        private static readonly Regex OverflowRow = new(@"^\s*[<>]\s*\d", RegexOptions.Compiled);
        private static readonly int[] TextOffsets =
        {
            UiElementBaseOffset.NameWStringOff,
            UiElementBaseOffset.DisplayTextOff,
            UiElementBaseOffset.StringIdPtrOff,
        };
        private const int TextOff = UiElementBaseOffset.NameWStringOff;
        private const int ItemOff = UiElementBaseOffset.ItemPtrOff;

        private object? handle;
        private MethodInfo? readUi;
        private MethodInfo? readVec;
        private MethodInfo? readWs;
        private MethodInfo? readStr;
        private MethodInfo? readPtr;
        private readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
        private DateTime namesUtc;

        public void Ensure()
        {
            if (this.handle != null)
            {
                return;
            }

            this.handle = typeof(GameProcess).GetProperty("Handle", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(Core.Process);
            if (this.handle == null)
            {
                return;
            }

            var methods = this.handle.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            MethodInfo? readMem = null;
            MethodInfo? readVecGen = null;
            foreach (var method in methods)
            {
                if (method.Name == "ReadMemory" && method.IsGenericMethod && method.GetParameters().Length == 1)
                {
                    readMem = method;
                }

                if (method.Name == "ReadStdVector" && method.IsGenericMethod)
                {
                    readVecGen = method;
                }

                if (method.Name == "ReadStdWString" && method.GetParameters().Length == 1)
                {
                    this.readStr = method;
                }
            }

            if (readMem == null || readVecGen == null || this.readStr == null)
            {
                this.handle = null;
                return;
            }

            this.readUi = readMem.MakeGenericMethod(typeof(UiElementBaseOffset));
            this.readVec = readVecGen.MakeGenericMethod(typeof(IntPtr));
            this.readWs = readMem.MakeGenericMethod(typeof(StdWString));
            this.readPtr = readMem.MakeGenericMethod(typeof(IntPtr));
        }

        public ExchangeRead Read(bool dump)
        {
            this.Ensure();
            var result = new ExchangeRead();
            var ui = Core.States.InGameStateObject.GameUi;
            if (this.handle == null || ui == null)
            {
                result.Note = "memory handle missing";
                return result;
            }

            var inner = this.FindLayout(ui.Address, out var panelPath);
            if (inner == IntPtr.Zero)
            {
                result.Note = "exchange panel missing";
                this.ReadBook(ui.Address, result);
                if (dump)
                {
                    this.DumpBook(ui.Address, result);
                }

                return result;
            }

            this.FillLayout(inner, result);
            result.PanelOpen = this.SelfVisible(inner);
            this.ReadBook(ui.Address, result);
            if (dump)
            {
                result.Dump.Add("panel " + panelPath + " shown=" + result.PanelOpen);
                this.DumpGameUi(ui.Address, inner, result);
                this.DumpPanel(panelPath, inner, result);
                this.DumpBook(ui.Address, result);
                result.Dump.Insert(0, $"want={result.WantId} ({result.WantText}) have={result.HaveId} ({result.HaveText}) market={result.MarketRatio} user={result.UserRatio} ask={result.Available.Length} bid={result.Competitive.Length}");
            }

            return result;
        }

        private void ReadBook(IntPtr gameUi, ExchangeRead result)
        {
            var root = this.FindBookRoot(gameUi, out var path);
            if (root == IntPtr.Zero || !this.TryChildren(root, requireVisible: false, out var kids, out var vis))
            {
                result.Note = "book missing";
                return;
            }

            var splitY = this.CompetitiveY(kids);
            var available = new List<BookLevel>();
            var competitive = new List<BookLevel>();
            for (var i = BookFirstRow; i + 1 < kids.Length; i += 2)
            {
                var raw = this.ReadAnyText(kids[i]);
                if (OverflowRow.IsMatch(raw))
                {
                    continue;
                }

                var ratio = ExtractRatio(raw);
                var stockText = ExtractStock(this.ReadAnyText(kids[i + 1]));
                if (!Frac.TryParseRatio(NormalizeRatio(ratio), out var left, out var right))
                {
                    continue;
                }

                if (!Frac.TryParseInventory(stockText, out var inventory))
                {
                    inventory = 1;
                }

                var level = new BookLevel(left, right, inventory);
                PluginUiElementReflection.TryGetAbsoluteRect(kids[i], out var pos, out _, requireVisible: false);
                var bid = splitY < float.MaxValue ? pos.Y >= splitY : i >= BookCompetitiveStart;
                if (!bid)
                {
                    if (available.Count < 5)
                    {
                        available.Add(level);
                    }
                }
                else if (competitive.Count < 5)
                {
                    competitive.Add(level);
                }
            }

            result.Available = [.. available];
            result.Competitive = [.. competitive];
            result.AvailableTopValid = available.Count > 0;
            result.CompetitiveTopValid = competitive.Count > 0;
            result.Note = $"book {path} vis={vis} kids={kids.Length} ask={available.Count} bid={competitive.Count}";
        }

        private float CompetitiveY(IntPtr[] kids)
        {
            var n = Math.Min(kids.Length, BookFirstRow);
            for (var i = 0; i < n; i++)
            {
                var text = this.ReadAnyText(kids[i]);
                if (text.Contains("競爭", StringComparison.Ordinal) ||
                    text.Contains("竞争", StringComparison.Ordinal) ||
                    text.Contains("Competitive", StringComparison.OrdinalIgnoreCase))
                {
                    PluginUiElementReflection.TryGetAbsoluteRect(kids[i], out var pos, out _, requireVisible: false);
                    return pos.Y;
                }
            }

            return float.MaxValue;
        }

        private IntPtr FindLayout(IntPtr gameUi, out string path)
        {
            path = string.Empty;
            if (!this.TryChildren(gameUi, requireVisible: false, out var top, out _))
            {
                return IntPtr.Zero;
            }

            for (var i = 0; i < top.Length; i++)
            {
                if (this.IsLayout(top[i]))
                {
                    path = "[" + i + "]";
                    return top[i];
                }

                if (!this.TryChildren(top[i], requireVisible: false, out var kids, out var vis) || !vis)
                {
                    continue;
                }

                for (var j = 0; j < kids.Length; j++)
                {
                    if (this.IsLayout(kids[j]))
                    {
                        path = "[" + i + "][" + j + "]";
                        return kids[j];
                    }
                }
            }

            return IntPtr.Zero;
        }

        private bool IsLayout(IntPtr node)
        {
            if (!this.TryChildren(node, requireVisible: false, out var kids, out _) || kids.Length < 11)
            {
                return false;
            }

            var want = this.IndexOfLabel(kids, WantLabels);
            var have = this.IndexOfLabel(kids, HaveLabels);
            if (want < 0 || have < 0 || want + 1 >= kids.Length || have + 1 >= kids.Length)
            {
                return false;
            }

            return (this.SlotVisible(kids[want + 1]) || this.SlotVisible(kids[have + 1])) &&
                   this.HasShownChrome(kids);
        }

        private static readonly string[] OrderLabels = { "下訂單", "下订单", "Place Order" };

        private bool HasShownChrome(IntPtr[] kids)
        {
            var button = false;
            var backdrop = false;
            foreach (var kid in kids)
            {
                if (!this.TryChildren(kid, requireVisible: false, out _, out var vis) || !vis)
                {
                    continue;
                }

                PluginUiElementReflection.TryGetAbsoluteRect(kid, out _, out var size, requireVisible: false);
                if (size.X > 800 && size.Y > 600)
                {
                    backdrop = true;
                }

                var text = this.ReadAnyText(kid);
                foreach (var label in OrderLabels)
                {
                    if (text.Contains(label, StringComparison.OrdinalIgnoreCase))
                    {
                        button = true;
                        break;
                    }
                }
            }

            return button || backdrop;
        }

        private bool SlotVisible(IntPtr addr)
        {
            if (addr == IntPtr.Zero || !this.TryChildren(addr, requireVisible: false, out _, out var vis) || !vis)
            {
                return false;
            }

            PluginUiElementReflection.TryGetAbsoluteRect(addr, out _, out var size, requireVisible: false);
            return size.X > 80 && size.Y > 20;
        }

        private void FillLayout(IntPtr inner, ExchangeRead result)
        {
            PluginUiElementReflection.TryGetAbsoluteRect(inner, out result.PanelPos, out result.PanelSize, requireVisible: false);
            if (!this.TryChildren(inner, requireVisible: false, out var kids, out _))
            {
                return;
            }

            var want = this.IndexOfLabel(kids, WantLabels);
            var have = this.IndexOfLabel(kids, HaveLabels);
            var wantEl = want >= 0 && want + 1 < kids.Length ? kids[want + 1] : IntPtr.Zero;
            var haveEl = have >= 0 && have + 1 < kids.Length ? kids[have + 1] : IntPtr.Zero;
            this.ReadNameAt(wantEl, out result.WantId, out result.WantText);
            this.ReadNameAt(haveEl, out result.HaveId, out result.HaveText);
            PluginUiElementReflection.TryGetAbsoluteRect(wantEl, out result.WantPos, out result.WantSize, requireVisible: false);
            PluginUiElementReflection.TryGetAbsoluteRect(haveEl, out result.HavePos, out result.HaveSize, requireVisible: false);
            result.PanelOpen = (this.SlotVisible(wantEl) || this.SlotVisible(haveEl)) && this.HasShownChrome(kids);
            if (kids.Length > 12)
            {
                result.UserRatio = this.FirstRatio(kids[12]);
            }

            var market = this.IndexOfLabel(kids, MarketLabels);
            if (market >= 0)
            {
                result.MarketRatio = this.FirstRatio(kids[market]);
                if (result.MarketRatio.Length == 0 && market + 1 < kids.Length)
                {
                    result.MarketRatio = this.FirstRatio(kids[market + 1]);
                }
            }
        }

        private static readonly string[] WantLabels = { "我需要的", "I Want" };
        private static readonly string[] HaveLabels = { "我擁有的", "我拥有的", "I Have" };
        private static readonly string[] MarketLabels = { "市場比率", "市场比率", "Market Ratio" };

        private int IndexOfLabel(IntPtr[] kids, string[] labels)
        {
            var best = -1;
            var bestArea = float.MaxValue;
            for (var i = 0; i < kids.Length; i++)
            {
                var text = this.ReadText(kids[i]);
                var hit = false;
                foreach (var label in labels)
                {
                    if (text.Contains(label, StringComparison.OrdinalIgnoreCase))
                    {
                        hit = true;
                        break;
                    }
                }

                if (!hit)
                {
                    continue;
                }

                PluginUiElementReflection.TryGetAbsoluteRect(kids[i], out _, out var size, requireVisible: false);
                var area = size.X * size.Y;
                if (area > 0 && area < bestArea)
                {
                    best = i;
                    bestArea = area;
                }
            }

            return best;
        }

        private void ReadNameAt(IntPtr addr, out string id, out string text)
        {
            id = string.Empty;
            text = string.Empty;
            if (addr == IntPtr.Zero)
            {
                return;
            }

            text = this.ReadText(addr).Split('\n')[0].Trim();
            id = this.ReadItemId(addr);
            if (this.TryChildren(addr, requireVisible: false, out var kids, out _))
            {
                foreach (var kid in kids)
                {
                    if (id.Length == 0)
                    {
                        id = this.ReadItemId(kid);
                    }

                    if (text.Length == 0)
                    {
                        text = this.ReadText(kid).Split('\n')[0].Trim();
                    }
                }
            }

            if (id.Length == 0 && text.Length > 0)
            {
                id = this.ResolveId(string.Empty, text);
            }
        }

        private IntPtr FindBookRoot(IntPtr gameUi, out string path)
        {
            path = string.Empty;
            if (!this.TryChildren(gameUi, requireVisible: false, out var top, out _))
            {
                return IntPtr.Zero;
            }

            for (var i = 0; i < top.Length; i++)
            {
                if (this.FindList(top[i], "[" + i + "]", 0, out var found, out path))
                {
                    return found;
                }
            }

            return IntPtr.Zero;
        }

        private bool FindList(IntPtr address, string prefix, int depth, out IntPtr found, out string path)
        {
            found = IntPtr.Zero;
            path = prefix;
            if (address == IntPtr.Zero || depth > 4)
            {
                return false;
            }

            if (this.IsBookList(address))
            {
                found = address;
                return true;
            }

            if (!this.TryChildren(address, requireVisible: false, out var kids, out _))
            {
                return false;
            }

            var n = Math.Min(kids.Length, 24);
            for (var i = 0; i < n; i++)
            {
                if (this.FindList(kids[i], $"{prefix}[{i}]", depth + 1, out found, out path))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsBookList(IntPtr address)
        {
            if (!this.TryChildren(address, requireVisible: false, out var kids, out _) || kids.Length < BookFirstRow + 2)
            {
                return false;
            }

            var header = false;
            var n = Math.Min(kids.Length, BookFirstRow);
            for (var i = 0; i < n; i++)
            {
                var text = this.ReadAnyText(kids[i]);
                foreach (var marker in BookMarkers)
                {
                    if (text.Contains(marker, StringComparison.OrdinalIgnoreCase))
                    {
                        header = true;
                        break;
                    }
                }
            }

            if (!header)
            {
                return false;
            }

            PluginUiElementReflection.TryGetAbsoluteRect(kids[BookFirstRow], out _, out var size, requireVisible: false);
            return size.X is >= 120 and <= 200 && size.Y is >= 30 and <= 70;
        }

        private void DumpBook(IntPtr gameUi, ExchangeRead result)
        {
            var list = this.FindBookRoot(gameUi, out var path);
            if (list == IntPtr.Zero)
            {
                result.Dump.Add("book missing");
                return;
            }

            result.Dump.Add("list " + path);
            this.DumpTree(path, list, 0, 1, result);
        }

        private void DumpTree(string prefix, IntPtr address, int depth, int maxDepth, ExchangeRead result)
        {
            this.TryChildren(address, requireVisible: false, out var kids, out var vis);
            PluginUiElementReflection.TryGetAbsoluteRect(address, out var pos, out var size, requireVisible: false);
            result.Dump.Add($"{prefix} vis={vis} {pos.X:0},{pos.Y:0} {size.X:0}x{size.Y:0} kids={kids.Length} {TrimDump(this.ReadAnyText(address))}");
            if (depth >= maxDepth)
            {
                return;
            }

            for (var i = 0; i < kids.Length; i++)
            {
                this.DumpTree($"{prefix}[{i}]", kids[i], depth + 1, maxDepth, result);
            }
        }

        private bool IsPanelShown(IntPtr gameUi, IntPtr panel)
        {
            if (this.SelfVisible(panel))
            {
                return true;
            }

            if (!this.TryChildren(gameUi, requireVisible: false, out var top, out _))
            {
                return false;
            }

            for (var i = 0; i < top.Length; i++)
            {
                if (top[i] == panel || !this.SelfVisible(top[i]))
                {
                    continue;
                }

                PluginUiElementReflection.TryGetAbsoluteRect(top[i], out _, out var size, requireVisible: false);
                if (size.X > 1000 && size.Y > 700)
                {
                    return true;
                }
            }

            return false;
        }

        private bool SelfVisible(IntPtr addr) =>
            addr != IntPtr.Zero && this.TryChildren(addr, requireVisible: false, out _, out var vis) && vis;

        private uint ReadFlags(IntPtr addr)
        {
            if (addr == IntPtr.Zero || this.readUi == null)
            {
                return 0;
            }

            return this.readUi.Invoke(this.handle, [addr]) is UiElementBaseOffset off ? off.Flags : 0;
        }

        private void DumpGameUi(IntPtr gameUi, IntPtr panel, ExchangeRead result)
        {
            if (!this.TryChildren(gameUi, requireVisible: false, out var top, out _))
            {
                result.Dump.Add("GameUi missing");
                return;
            }

            var parts = new List<string>();
            for (var i = 0; i < top.Length; i++)
            {
                this.TryChildren(top[i], requireVisible: false, out _, out var vis);
                PluginUiElementReflection.TryGetAbsoluteRect(top[i], out _, out var size, requireVisible: false);
                if (size.X < 400 && !vis)
                {
                    continue;
                }

                var mark = top[i] == panel ? "*" : string.Empty;
                parts.Add($"[{i}]{mark} vis={vis} {size.X:0}x{size.Y:0}");
            }

            result.Dump.Add("GameUi n=" + top.Length + " " + string.Join(" ", parts));
        }

        private void DumpPanel(string prefix, IntPtr panel, ExchangeRead result)
        {
            PluginUiElementReflection.TryGetAbsoluteRect(panel, out var pos, out var size, requireVisible: false);
            this.TryChildren(panel, requireVisible: false, out var kids, out var vis);
            result.Dump.Add($"{prefix} vis={vis} flags=0x{this.ReadFlags(panel):X8} pos={pos.X:0},{pos.Y:0} {size.X:0}x{size.Y:0} kids={kids.Length}");
            for (var i = 0; i < kids.Length; i++)
            {
                this.TryChildren(kids[i], requireVisible: false, out var grand, out var kidVis);
                PluginUiElementReflection.TryGetAbsoluteRect(kids[i], out _, out var kidSize, requireVisible: false);
                var text = this.FirstRatio(kids[i]);
                if (text.Length == 0)
                {
                    text = this.ReadText(kids[i]);
                }

                var item = this.ReadItemId(kids[i]);
                if (item.Length == 0 && grand.Length > 0)
                {
                    item = this.ReadItemId(grand[0]);
                }

                result.Dump.Add($"  [{i}] vis={kidVis} {kidSize.X:0}x{kidSize.Y:0} kids={grand.Length} item={item} {TrimDump(text)}");
            }
        }

        private void ReadName(IntPtr gameUi, int[] path, out string id, out string text)
        {
            id = string.Empty;
            text = string.Empty;
            var addr = this.Resolve(gameUi, path);
            if (addr == IntPtr.Zero)
            {
                return;
            }

            text = this.ReadText(addr).Split('\n')[0].Trim();
            id = this.ReadItemId(addr);
            if (this.TryChildren(addr, requireVisible: false, out var kids, out _))
            {
                foreach (var kid in kids)
                {
                    if (id.Length == 0)
                    {
                        id = this.ReadItemId(kid);
                    }

                    if (text.Length == 0)
                    {
                        text = this.ReadText(kid).Split('\n')[0].Trim();
                    }
                }
            }

            if (id.Length == 0 && text.Length > 0)
            {
                id = this.ResolveId(string.Empty, text);
            }
        }

        private string FirstRatio(IntPtr address)
        {
            return this.FirstRatio(address, 0);
        }

        private string FirstRatio(IntPtr address, int depth)
        {
            if (address == IntPtr.Zero || depth > 4)
            {
                return string.Empty;
            }

            var text = this.ReadAnyText(address).Replace('\n', ' ').Trim();
            var extracted = ExtractRatio(text);
            if (extracted.Length > 0)
            {
                return extracted;
            }

            if (!this.TryChildren(address, requireVisible: false, out var kids, out _))
            {
                return string.Empty;
            }

            foreach (var kid in kids)
            {
                var found = this.FirstRatio(kid, depth + 1);
                if (found.Length > 0)
                {
                    return found;
                }
            }

            return string.Empty;
        }

        private static string StripSep(string text) =>
            text.Replace(",", string.Empty).Replace("，", string.Empty);

        private static string ExtractRatio(string text)
        {
            text = StripSep(text);
            var braces = BraceNum.Matches(text);
            if (braces.Count >= 2)
            {
                return braces[0].Groups[1].Value + ":" + braces[1].Groups[1].Value;
            }

            var match = RatioText.Match(text);
            return match.Success ? NormalizeRatio(match.Value) : string.Empty;
        }

        private static string ExtractStock(string text)
        {
            text = StripSep(text);
            var brace = BraceNum.Match(text);
            if (brace.Success)
            {
                return brace.Groups[1].Value;
            }

            var digits = new System.Text.StringBuilder();
            foreach (var ch in text)
            {
                if (ch is >= '0' and <= '9')
                {
                    digits.Append(ch);
                }
            }

            return digits.ToString();
        }

        private static string NormalizeRatio(string value) =>
            value.Replace(" ", string.Empty).Replace('：', ':').Replace('∶', ':');

        private string ReadAnyText(IntPtr element)
        {
            foreach (var offset in TextOffsets)
            {
                var text = this.ReadAt(element, offset);
                if (text.Length > 0)
                {
                    return text;
                }
            }

            return string.Empty;
        }

        private string ReadAt(IntPtr element, int offset)
        {
            try
            {
                var ws = this.readWs!.Invoke(this.handle, [element + offset]);
                if (ws == null)
                {
                    return string.Empty;
                }

                return this.readStr!.Invoke(this.handle, [ws]) as string ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private IntPtr Resolve(IntPtr root, IReadOnlyList<int> path)
        {
            var current = root;
            foreach (var index in path)
            {
                if (!this.TryChildren(current, requireVisible: false, out var kids, out _) ||
                    index < 0 || index >= kids.Length)
                {
                    return IntPtr.Zero;
                }

                current = kids[index];
            }

            return current;
        }

        private bool TryChildren(IntPtr address, bool requireVisible, out IntPtr[] children, out bool visible)
        {
            children = [];
            visible = false;
            if (address == IntPtr.Zero || this.readUi == null || this.readVec == null)
            {
                return false;
            }

            if (this.readUi.Invoke(this.handle, [address]) is not UiElementBaseOffset offset)
            {
                return false;
            }

            visible = UiElementBaseFuncs.IsVisibleChecker(offset.Flags);
            if (requireVisible && !visible)
            {
                return false;
            }

            children = this.readVec.Invoke(this.handle, [offset.ChildrensPtr]) as IntPtr[] ?? [];
            return true;
        }

        private string ReadText(IntPtr element)
        {
            try
            {
                var ws = this.readWs!.Invoke(this.handle, [element + TextOff]);
                if (ws == null)
                {
                    return string.Empty;
                }

                return this.readStr!.Invoke(this.handle, [ws]) as string ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private string ReadItemId(IntPtr element)
        {
            try
            {
                if (this.readPtr!.Invoke(this.handle, [element + ItemOff]) is not IntPtr item ||
                    !PluginUiElementReflection.TryValidateItemAddress(item, out var path, out _))
                {
                    return string.Empty;
                }

                return this.ResolveId(path, string.Empty);
            }
            catch
            {
                return string.Empty;
            }
        }

        private string ResolveId(string path, string text)
        {
            if (!string.IsNullOrEmpty(path))
            {
                var normalized = path.Replace('\\', '/');
                var slash = normalized.LastIndexOf('/');
                return slash >= 0 ? normalized[(slash + 1)..] : normalized;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            if (ArbitrageEngine.TryBase(text, out var baseId))
            {
                return baseId;
            }

            this.RefreshNames();
            return this.names.TryGetValue(text.Trim(), out var id) ? id : text.Trim();
        }

        private void RefreshNames()
        {
            if (this.namesUtc == ItemCatalog.NamesUtc && this.names.Count > 0)
            {
                return;
            }

            this.names.Clear();
            foreach (var item in ItemCatalog.ItemsWherePathContains("Metadata/Items"))
            {
                if (string.IsNullOrEmpty(item.InternalName))
                {
                    continue;
                }

                this.names[item.InternalName] = item.InternalName;
                Index(this.names, item.English, item.InternalName);
                Index(this.names, item.ZhCn, item.InternalName);
                Index(this.names, item.ZhTw, item.InternalName);
            }

            this.namesUtc = ItemCatalog.NamesUtc;
        }

        private static void Index(Dictionary<string, string> names, string key, string id)
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                names.TryAdd(key.Trim(), id);
            }
        }

        private static string TrimDump(string text)
        {
            text = text.Replace('\n', ' ');
            return text.Length <= 80 ? text : text[..80];
        }
    }
}
