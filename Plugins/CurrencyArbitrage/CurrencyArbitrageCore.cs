namespace CurrencyArbitrage
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using System.Text;
    using GameHelper;
    using GameHelper.Data;
    using GameHelper.Localization;
    using GameHelper.Plugin;
    using ImGuiNET;
    using Newtonsoft.Json;

    public sealed class CurrencyArbitrageCore : PCore<CurrencyArbitrageSettings>
    {
        private static readonly Vector4 Green = new(35 / 255f, 220 / 255f, 75 / 255f, 1);
        private static readonly Vector4 Red = new(230 / 255f, 40 / 255f, 35 / 255f, 1);
        private static readonly Vector4 Amber = new(230 / 255f, 180 / 255f, 35 / 255f, 1);
        private static readonly Vector4 Gold = new(1f, 220 / 255f, 80 / 255f, 1);
        private static readonly Vector4 Gray = new(145 / 255f, 145 / 255f, 145 / 255f, 1);
        private static readonly TimeSpan FlickerHold = TimeSpan.FromMilliseconds(750);
        private static readonly TimeSpan ScanPeriod = TimeSpan.FromMilliseconds(200);

        private readonly ExchangeReader reader = new();
        private ArbitrageEngine engine = new();
        private string selfCheck = "ok";
        private DateTime nextScan;
        private DateTime lastPanelUtc;
        private string gateKey = string.Empty;
        private int gateCount;
        private string toast = string.Empty;
        private DateTime toastUntil;
        private ExchangeRead lastRead = new();
        private string cachedWant = string.Empty;
        private string cachedHave = string.Empty;
        private BookLevel[] cachedAsk = [];
        private BookLevel[] cachedBid = [];
        private string currentTarget = string.Empty;
        private readonly Dictionary<string, RoutePin> pins = new(StringComparer.Ordinal);
        private bool freezeDump;

        private sealed class RoutePin
        {
            public Opportunity[] Opps = [];
            public RatioRoute[] Ratios = [];
        }

        private string SettingsPath => Path.Join(this.DllDirectory, "config", "settings.txt");
        private string CachePath => Path.Join(this.DllDirectory, "config", "arbitrage-cache.json");

        public override void OnEnable(bool isGameOpened)
        {
            try
            {
                ArbitrageEngine.SelfCheck();
            }
            catch (Exception ex)
            {
                this.selfCheck = ex.Message;
            }

            if (File.Exists(this.SettingsPath))
            {
                try
                {
                    this.Settings = JsonConvert.DeserializeObject<CurrencyArbitrageSettings>(File.ReadAllText(this.SettingsPath))
                        ?? new CurrencyArbitrageSettings();
                }
                catch
                {
                    this.Settings = new CurrencyArbitrageSettings();
                }
            }

            this.engine = ArbitrageEngine.Load(this.CachePath);
            this.engine.AnalysisEnabled = this.Settings.AnalysisEnabled;
        }

        public override void OnDisable()
        {
            this.SaveSettings();
            this.SaveCache();
        }

        public override void SaveSettings()
        {
            var dir = Path.GetDirectoryName(this.SettingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            this.Settings.AnalysisEnabled = this.engine.AnalysisEnabled;
            File.WriteAllText(this.SettingsPath, JsonConvert.SerializeObject(this.Settings, Formatting.Indented));
        }

        public override void DrawSettings()
        {
            ImGui.TextWrapped(this.PluginText.T("plugin.description", "Watches Currency Exchange books and shows arbitrage routes."));
            if (this.selfCheck != "ok")
            {
                ImGui.TextColored(Red, "SelfCheck: " + this.selfCheck);
            }

            ImGui.Checkbox(this.PluginText.Label("settings.show_overlay", "Show overlay", "CAShowOverlay"), ref this.Settings.ShowOverlay);
            ImGui.Checkbox(this.PluginText.Label("settings.show_debug", "Show debug window", "CAShowDebug"), ref this.Settings.ShowDebugWindow);
            var analysis = this.engine.AnalysisEnabled;
            if (ImGui.Checkbox(this.PluginText.Label("settings.analysis", "Record books", "CAAnalysis"), ref analysis))
            {
                this.engine.AnalysisEnabled = analysis;
                this.Settings.AnalysisEnabled = analysis;
            }

            ImGui.SliderFloat(this.PluginText.Label("settings.scale", "Overlay scale", "CAScale"), ref this.Settings.OverlayScale, 0.8f, 1.6f);
            var slow = this.engine.Mode == ArbitrageEngine.ModeSlow;
            if (ImGui.Checkbox(this.PluginText.Label("mode.slow", "慢速", "CASlow"), ref slow))
            {
                this.engine.SetMode(slow ? ArbitrageEngine.ModeSlow : ArbitrageEngine.ModeNormal);
                this.SaveCache();
            }

            var ratio = this.engine.RatioView;
            if (ImGui.Checkbox(this.PluginText.Label("mode.ratio", "比例", "CARatio"), ref ratio) &&
                ratio != this.engine.RatioView)
            {
                this.engine.ToggleRatioView();
                this.SaveCache();
            }
        }

        public override void DrawUI()
        {
            this.Tick();
            if (this.Settings.ShowOverlay)
            {
                this.DrawOverlay();
            }

            if (this.Settings.ShowDebugWindow)
            {
                this.DrawDebug();
            }
        }

        private void Tick()
        {
            this.ApplyFallbackRates();
            var watching = this.Settings.ShowOverlay || this.Settings.ShowDebugWindow;
            if (!watching || DateTime.UtcNow < this.nextScan)
            {
                return;
            }

            this.nextScan = DateTime.UtcNow.Add(ScanPeriod);
            if (this.freezeDump && this.lastRead.Dump.Count > 0)
            {
                return;
            }

            var read = this.reader.Read(this.Settings.ShowDebugWindow);
            NormalizeIds(read);
            this.KeepBook(read);
            this.lastRead = read;
            if (read.PanelOpen)
            {
                this.lastPanelUtc = DateTime.UtcNow;
            }

            var target = ArbitrageEngine.TargetName(read.WantId, read.HaveId);
            if (target.Length > 0)
            {
                this.currentTarget = target;
            }

            if (!this.engine.AnalysisEnabled || read.WantId.Length == 0 || read.HaveId.Length == 0)
            {
                this.gateKey = string.Empty;
                this.gateCount = 0;
                return;
            }

            if (read.Available.Length == 0 && read.Competitive.Length == 0)
            {
                return;
            }

            var key = SnapshotKey(read);
            if (key != this.gateKey)
            {
                this.gateKey = key;
                this.gateCount = 1;
                return;
            }

            this.gateCount++;
            if (this.gateCount < 2)
            {
                return;
            }

            if (this.engine.Record(new BookSnapshot(read.WantId, read.HaveId, read.Available, read.Competitive)))
            {
                this.SaveCache();
            }
        }

        private static void NormalizeIds(ExchangeRead read)
        {
            if (ArbitrageEngine.TryBase(read.WantId, out var want) || ArbitrageEngine.TryBase(read.WantText, out want))
            {
                read.WantId = want;
            }

            if (ArbitrageEngine.TryBase(read.HaveId, out var have) || ArbitrageEngine.TryBase(read.HaveText, out have))
            {
                read.HaveId = have;
            }
        }

        private void KeepBook(ExchangeRead read)
        {
            if (read.WantId.Length == 0 || read.HaveId.Length == 0)
            {
                return;
            }

            if (read.Available.Length > 0 || read.Competitive.Length > 0)
            {
                this.cachedWant = read.WantId;
                this.cachedHave = read.HaveId;
                this.cachedAsk = read.Available;
                this.cachedBid = read.Competitive;
                return;
            }

            if (read.WantId != this.cachedWant || read.HaveId != this.cachedHave ||
                (this.cachedAsk.Length == 0 && this.cachedBid.Length == 0))
            {
                return;
            }

            read.Available = this.cachedAsk;
            read.Competitive = this.cachedBid;
            read.AvailableTopValid = this.cachedAsk.Length > 0;
            read.CompetitiveTopValid = this.cachedBid.Length > 0;
            read.Note = (read.Note.Length > 0 ? read.Note + " " : string.Empty) + "cached";
        }

        private void ApplyFallbackRates()
        {
            var cPerD = MarketPrices.GetChaosPerDivine();
            var ePerD = MarketPrices.DivineToExaltedRate;
            if (cPerD <= 0 || ePerD <= 0)
            {
                this.engine.SetFallbackRates(null, null, null);
                return;
            }

            this.engine.SetFallbackRates(
                Frac.FromDouble(ePerD / cPerD),
                Frac.FromDouble(ePerD),
                Frac.FromDouble(cPerD));
        }

        private void DrawOverlay()
        {
            if (!this.lastRead.PanelOpen)
            {
                return;
            }

            var target = this.currentTarget;
            this.PinRoutes(target);
            var draw = ImGui.GetForegroundDrawList();
            var font = ImGui.GetFont();
            var size = ImGui.GetFontSize() * this.Settings.OverlayScale;
            var step = size + 2f;
            if (this.lastRead.WantSize.X > 1f)
            {
                var pos = this.lastRead.WantPos + new Vector2(0, this.lastRead.WantSize.Y + 2f);
                foreach (var rate in this.engine.ReferenceRates())
                {
                    var color = !rate.Known ? Red : rate.Estimated ? Amber : Green;
                    draw.AddText(font, size, pos, Color(color), Format.Reference(rate));
                    pos.Y += step;
                }
            }

            this.DrawFavorites(target);
            this.DrawRoutes(target);
            this.DrawToggles();
        }

        private static ImGuiWindowFlags OverlayFlags =>
            ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoTitleBar
            | ImGuiWindowFlags.NoCollapse
            | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoResize;

        private void DrawFavorites(string target)
        {
            if (this.lastRead.HavePos == default)
            {
                return;
            }

            var favs = this.engine.FavoritesFor(target);
            if (favs.Count == 0)
            {
                return;
            }

            var y = this.lastRead.PanelPos == default
                ? this.lastRead.HavePos.Y - 96
                : this.lastRead.PanelPos.Y + 8;
            ImGui.SetNextWindowPos(new Vector2(this.lastRead.HavePos.X, y), ImGuiCond.Always);
            ImGui.SetNextWindowBgAlpha(0.2f);
            if (!ImGui.Begin("##CAFavs", OverlayFlags))
            {
                ImGui.End();
                return;
            }

            ImGui.SetWindowFontScale(this.Settings.OverlayScale);
            for (var i = 0; i < favs.Count && i < 3; i++)
            {
                ImGui.PushID("f" + i);
                if (ImGui.SmallButton(this.PluginText.T("button.delete", "删除")))
                {
                    this.engine.RemoveFavorite(target, i);
                    this.SaveCache();
                }

                ImGui.SameLine();
                ImGui.TextColored(Gold, Esc(Format.Favorite(favs[i])));
                ImGui.PopID();
            }

            ImGui.SetWindowFontScale(1f);
            ImGui.End();
        }

        private void DrawRoutes(string target)
        {
            if (this.lastRead.HavePos == default)
            {
                return;
            }

            ImGui.SetNextWindowPos(
                this.lastRead.HavePos + new Vector2(0, this.lastRead.HaveSize.Y + 2f),
                ImGuiCond.Always);
            ImGui.SetNextWindowBgAlpha(0.15f);
            if (!ImGui.Begin("##CARoutes", OverlayFlags))
            {
                ImGui.End();
                return;
            }

            ImGui.SetWindowFontScale(this.Settings.OverlayScale);
            if (!this.pins.TryGetValue(this.PinKey(target), out var pin) ||
                (this.engine.RatioView ? pin.Ratios.Length : pin.Opps.Length) == 0)
            {
                var hint = this.NeedBasesText(target);
                if (hint.Length > 0)
                {
                    ImGui.TextColored(Amber, Esc(hint));
                }
            }
            else if (this.engine.RatioView)
            {
                for (var i = 0; i < pin.Ratios.Length && i < 3; i++)
                {
                    ImGui.PushID("r" + i);
                    if (ImGui.SmallButton(this.PluginText.T("button.star", "收藏")))
                    {
                        this.Star(ArbitrageEngine.FromRatioRoute(pin.Ratios[i]));
                    }

                    ImGui.SameLine();
                    ImGui.TextColored(pin.Ratios[i].Roi > 0 ? Green : Red, Esc(Format.RatioRoute(pin.Ratios[i])));
                    ImGui.PopID();
                }
            }
            else
            {
                for (var i = 0; i < pin.Opps.Length && i < 3; i++)
                {
                    ImGui.PushID("o" + i);
                    if (i < pin.Ratios.Length && ImGui.SmallButton(this.PluginText.T("button.star", "收藏")))
                    {
                        this.Star(ArbitrageEngine.FromOpportunity(pin.Opps[i]));
                    }

                    if (i < pin.Ratios.Length)
                    {
                        ImGui.SameLine();
                    }

                    ImGui.TextColored(pin.Opps[i].Profit > 0 ? Green : Red, Esc(Format.Opportunity(pin.Opps[i])));
                    ImGui.PopID();
                }
            }

            if (this.toast.Length > 0 && DateTime.UtcNow < this.toastUntil)
            {
                ImGui.TextColored(Red, Esc(this.toast));
            }

            ImGui.SetWindowFontScale(1f);
            ImGui.End();
        }

        private void DrawToggles()
        {
            if (this.lastRead.WantPos != default)
            {
                var step = (ImGui.GetFontSize() * this.Settings.OverlayScale) + 2f;
                ImGui.SetNextWindowPos(
                    this.lastRead.WantPos + new Vector2(0, this.lastRead.WantSize.Y + (step * 3f) + 8f),
                    ImGuiCond.Always);
            }

            ImGui.SetNextWindowBgAlpha(0.2f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.AlwaysAutoResize
                | ImGuiWindowFlags.NoTitleBar
                | ImGuiWindowFlags.NoCollapse
                | ImGuiWindowFlags.NoSavedSettings
                | ImGuiWindowFlags.NoResize;
            if (!ImGui.Begin("##CAToggles", flags))
            {
                ImGui.End();
                return;
            }

            var slow = this.engine.Mode == ArbitrageEngine.ModeSlow;
            ImGui.PushStyleColor(ImGuiCol.Text, slow ? Amber : Green);
            if (ImGui.Button(slow ? this.PluginText.T("mode.slow", "慢速") : this.PluginText.T("mode.normal", "正常")))
            {
                this.engine.ToggleMode();
                this.SaveCache();
            }

            ImGui.PopStyleColor();
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, this.engine.RatioView ? Green : Gray);
            if (ImGui.Button(this.PluginText.T("mode.ratio", "比例")))
            {
                this.engine.ToggleRatioView();
                this.SaveCache();
            }

            ImGui.PopStyleColor();
            ImGui.End();
        }

        private static string PinKey(string target, string mode) => target + "\0" + mode;

        private string PinKey(string target) => PinKey(target, this.engine.Mode);

        private void PinRoutes(string target)
        {
            if (target.Length == 0)
            {
                return;
            }

            var opps = this.engine.RoutesFor(target);
            var ratios = this.engine.RatioRoutesFor(target);
            if (opps.Count == 0 && ratios.Count == 0)
            {
                return;
            }

            var pin = new RoutePin
            {
                Opps = Take3(opps),
                Ratios = Take3(ratios),
            };
            this.pins[this.PinKey(target)] = pin;
        }

        private static Opportunity[] Take3(List<Opportunity> list)
        {
            var n = Math.Min(3, list.Count);
            var arr = new Opportunity[n];
            for (var i = 0; i < n; i++)
            {
                arr[i] = list[i];
            }

            return arr;
        }

        private static RatioRoute[] Take3(List<RatioRoute> list)
        {
            var n = Math.Min(3, list.Count);
            var arr = new RatioRoute[n];
            for (var i = 0; i < n; i++)
            {
                arr[i] = list[i];
            }

            return arr;
        }

        private string NeedBasesText(string target)
        {
            var have = this.engine.RecordedBases(target);
            if (have.Length == 0)
            {
                return "展开订单簿并停一下才会记录";
            }

            if (this.engine.Mode == ArbitrageEngine.ModeSlow)
            {
                return string.Empty;
            }

            var missing = new List<string>();
            foreach (var id in new[] { ArbitrageEngine.Exalted, ArbitrageEngine.Chaos, ArbitrageEngine.Divine })
            {
                if (!ContainsBase(have, id))
                {
                    missing.Add(BaseLabel(id));
                }
            }

            if (missing.Count == 0)
            {
                return string.Empty;
            }

            var got = new List<string>();
            foreach (var id in have)
            {
                got.Add(BaseLabel(id));
            }

            return "已记录 " + string.Join("、", got) + "，再扫" + string.Join("、", missing);
        }

        private static uint Color(Vector4 value) => ImGui.ColorConvertFloat4ToU32(value);

        private static string Esc(string text) => text.Replace("%", "%%", StringComparison.Ordinal);

        private static bool ContainsBase(string[] have, string id)
        {
            foreach (var item in have)
            {
                if (item == id)
                {
                    return true;
                }
            }

            return false;
        }

        private static string BaseLabel(string id) => id switch
        {
            ArbitrageEngine.Exalted => "崇高",
            ArbitrageEngine.Chaos => "混沌",
            ArbitrageEngine.Divine => "神圣",
            _ => id,
        };

        private void Star(Favorite favorite)
        {
            var before = this.engine.FavoritesFor(favorite.Route.Target).Count;
            if (!this.engine.ToggleFavorite(favorite, out var error))
            {
                this.Toast(error == "full"
                    ? this.PluginText.T("toast.full", "收藏已满，请先删除一条")
                    : error);
                return;
            }

            this.Toast(this.engine.FavoritesFor(favorite.Route.Target).Count > before
                ? this.PluginText.T("toast.added", "已收藏比例")
                : this.PluginText.T("toast.removed", "已取消收藏"));
            this.SaveCache();
        }

        private void DrawDebug()
        {
            ImGui.SetNextWindowSize(new Vector2(520, 480), ImGuiCond.FirstUseEver);
            if (!ImGui.Begin(this.PluginText.Title("window.debug", "Currency Arbitrage Debug", "CADbg"), ref this.Settings.ShowDebugWindow))
            {
                ImGui.End();
                return;
            }

            ImGui.Text("SelfCheck: " + this.selfCheck);
            ImGui.Checkbox("Freeze dump", ref this.freezeDump);
            ImGui.Text($"panel={this.lastRead.PanelOpen} want={this.lastRead.WantId} ({this.lastRead.WantText})");
            ImGui.Text($"have={this.lastRead.HaveId} ({this.lastRead.HaveText}) target={this.currentTarget}");
            ImGui.Text($"ask={this.lastRead.Available.Length} bid={this.lastRead.Competitive.Length} {this.lastRead.Note}");
            ImGui.Separator();
            ImGui.BeginChild("cadump", new Vector2(0, 0), ImGuiChildFlags.None);
            foreach (var line in this.lastRead.Dump)
            {
                ImGui.TextUnformatted(line);
            }

            ImGui.EndChild();
            ImGui.End();
        }

        private string DisplayName(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return this.lastRead.WantText.Length > 0
                    ? $"{this.lastRead.WantText} / {this.lastRead.HaveText}"
                    : this.PluginText.T("overlay.no_target", "基准对");
            }

            if (ItemCatalog.TryGet(id, out var item) && item != null)
            {
                return OverlayLocalization.CurrentLanguage switch
                {
                    OverlayLanguage.ChineseSimplified when item.ZhCn.Length > 0 => item.ZhCn,
                    OverlayLanguage.ChineseTraditional when item.ZhTw.Length > 0 => item.ZhTw,
                    _ when item.English.Length > 0 => item.English,
                    _ => id,
                };
            }

            return id;
        }

        private void Toast(string text)
        {
            this.toast = text;
            this.toastUntil = DateTime.UtcNow.AddSeconds(2.5);
        }

        private void SaveCache()
        {
            try
            {
                this.engine.Save(this.CachePath);
            }
            catch
            {
                // Keep the overlay alive if the cache file is locked.
            }
        }

        private static string SnapshotKey(ExchangeRead read)
        {
            var sb = new StringBuilder();
            sb.Append(read.WantId).Append('\0').Append(read.HaveId);
            AppendBook(sb, read.Available);
            AppendBook(sb, read.Competitive);
            return sb.ToString();
        }

        private static void AppendBook(StringBuilder sb, BookLevel[] levels)
        {
            sb.Append('\0');
            foreach (var level in levels)
            {
                sb.Append(level.Left.RatString()).Append(':')
                    .Append(level.Right.RatString()).Append(':')
                    .Append(level.Inventory).Append('\0');
            }
        }
    }
}
