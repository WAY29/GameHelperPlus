namespace StashUtilityPlus
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using System.Reflection;
    using System.Text;
    using System.Text.RegularExpressions;
    using GameHelper;
    using GameHelper.Data;
    using GameHelper.Localization;
    using GameHelper.Plugin;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using GameHelper.Utils;
    using GameOffsets.Natives;
    using GameOffsets.Objects.Components;
    using GameOffsets.Objects.UiElement;
    using ImGuiNET;
    using Newtonsoft.Json;

    public sealed class StashUtilityPlusCore : PCore<StashUtilityPlusSettings>
    {
        private const float BorderMargin = 4f;

        private static readonly FieldInfo? CompAddrs =
            typeof(Entity).GetField("componentAddresses", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly Dictionary<string, int> NoStats = new();
        private static readonly string[] StatIds =
            ["tier", "revives", "rarity", "pack", "monsterrarity", "effect", "drop", "explicits"];
        private static readonly Regex WaystoneTierRx = new(
            @"(?:MapKeyTier|Waystone(?:Tier)?|Tier|階級|阶级)\s*(\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex LegacyWayId = new(
            @"Delve|Synthesis|Labyrinth|MapWorlds|Maven|UniqueMap|Cortex|Simulacrum|Tempest|PathOfEndurance|Synthesised|Atlas|Mission|Heist|Harvest|Blight|Legion|Incursion|Sanctum|Ultimatum|Crucible|Necropolis",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private object? handle;
        private MethodInfo? readPtr;
        private MethodInfo? readUi;
        private MethodInfo? readVec;
        private MethodInfo? readModsOff;
        private MethodInfo? readStatVec;
        private MethodInfo? readInt;

        private readonly List<Slot> slots = new();
        private readonly Dictionary<IntPtr, CachedMods> modsCache = new();
        private readonly HashSet<IntPtr> seenEls = new();
        private List<HighlightRule>? dragList;
        private int dragRule = -1;
        private int openAdded = -1;
        private string modComboFilter = string.Empty;
        private bool genericScan;
        private int scanIntervalMs;
        private long scanNow;

        private sealed class CachedMods
        {
            public IntPtr ItemAddr;
            public int Kind;
            public string TypeId = string.Empty;
            public List<string> ModNames = [];
            public Dictionary<string, int> Stats = NoStats;
            public long ReadAt;
        }
        private string SettingPath => Path.Join(this.DllDirectory, "config", "settings.txt");

        private sealed class Slot
        {
            public required Vector2 Pos;
            public required Vector2 Size;
            public required int Kind;
            public required string TypeId;
            public required List<string> ModNames;
            public Dictionary<string, int> Stats = NoStats;
        }

        private readonly record struct ModInfo(string Id, string English, string ZhCN, string ZhTW);

        private static ModInfo[] Mods { get; set; } = [];
        private static ModInfo[] WayMods { get; set; } = [];
        private static ModInfo[] WayCatalog { get; set; } = [];
        private static ModInfo[] Tablets { get; set; } = [];

        [Flags]
        private enum HighSlot
        {
            None = 0,
            Border = 1,
            TL = 2,
            TR = 4,
            BL = 8,
            BR = 16,
            All = Border | TL | TR | BL | BR,
        }

        public override void OnEnable(bool isGameOpened)
        {
            LoadMods(this.DllDirectory);
            SelfCheck();
            if (!File.Exists(this.SettingPath))
            {
                return;
            }

            try
            {
                this.Settings = JsonConvert.DeserializeObject<StashUtilityPlusSettings>(
                    File.ReadAllText(this.SettingPath),
                    new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })
                    ?? new StashUtilityPlusSettings();
            }
            catch
            {
                this.Settings = new StashUtilityPlusSettings();
            }

            this.Settings.Rules ??= new List<HighlightRule>();
            foreach (var rule in this.Settings.Rules)
            {
                rule.When ??= new RuleExpr();
                rule.When.Items ??= new List<RuleExpr>();
                rule.When.Stat ??= string.Empty;
                rule.TabletTypes ??= new List<string>();
                rule.Kind = Math.Clamp(rule.Kind, 0, 2);
                rule.Action = Math.Clamp(rule.Action, 0, 4);
            }

            this.Settings.GenericScanMs = SnapScanMs(this.Settings.GenericScanMs);
        }

        public override void OnDisable()
        {
        }

        public override void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(this.SettingPath)!);
                File.WriteAllText(this.SettingPath, JsonConvert.SerializeObject(this.Settings, Formatting.Indented));
            }
            catch
            {
            }
        }

        public override void DrawSettings()
        {
            OverlayFromItemCatalog();
            var scanMs = SnapScanMs(this.Settings.GenericScanMs);
            ImGui.SetNextItemWidth(180);
            if (ImGui.SliderInt(this.PluginText.T("settings.generic_scan_ms", "Generic scan interval (ms)"), ref scanMs, 0, 2000))
            {
                this.Settings.GenericScanMs = SnapScanMs(scanMs);
            }

            var affixLang = Math.Clamp(this.Settings.AffixLanguage, 0, 3);
            var names = new[]
            {
                this.PluginText.T("settings.affix_lang_overlay", "Follow overlay"),
                "English",
                "简体中文",
                "繁體中文",
            };
            if (ImGui.Combo(this.PluginText.T("settings.affix_lang", "Name language"), ref affixLang, names, names.Length))
            {
                this.Settings.AffixLanguage = affixLang;
            }

            if (ImGui.SmallButton(this.PluginText.T("settings.add_tablet", "Add tablet")))
            {
                this.Settings.Rules.Add(this.NewRule(0));
                this.openAdded = this.Settings.Rules.Count - 1;
            }

            ImGui.SameLine();
            if (ImGui.SmallButton(this.PluginText.T("settings.add_waystone", "Add waystone")))
            {
                this.Settings.Rules.Add(this.NewRule(1));
                this.openAdded = this.Settings.Rules.Count - 1;
            }

            ImGui.SameLine();
            if (ImGui.SmallButton(this.PluginText.T("settings.add_generic", "Add generic")))
            {
                this.Settings.Rules.Add(this.NewRule(2));
                this.openAdded = this.Settings.Rules.Count - 1;
            }

            for (var i = 0; i < this.Settings.Rules.Count; i++)
            {
                var rule = this.Settings.Rules[i];
                ImGui.PushID(i);
                this.DrawGrip(i, rule.Name);
                ImGui.SameLine();
                ImGui.Checkbox("##on", ref rule.Enabled);
                ImGui.SameLine();
                ImGui.ColorEdit4("##hc", ref rule.Color, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar);
                ImGui.SameLine();
                if (i == this.openAdded)
                {
                    ImGui.SetNextItemOpen(true);
                    this.openAdded = -1;
                }

                var open = ImGui.TreeNodeEx(
                    "##rule",
                    ImGuiTreeNodeFlags.AllowOverlap,
                    this.RuleHeader(rule).Replace("%", "%%"));
                ImGui.SameLine();
                if (this.IconButton("##del", DrawXIcon))
                {
                    if (open)
                    {
                        ImGui.TreePop();
                    }

                    this.Settings.Rules.RemoveAt(i);
                    ImGui.PopID();
                    break;
                }

                if (!open)
                {
                    ImGui.PopID();
                    continue;
                }

                ImGui.SetNextItemWidth(180);
                ImGui.InputText("##name", ref rule.Name, 64);
                this.DrawJoin(rule.When);
                this.DrawGroupItems(rule.When, rule.Kind);
                if (rule.Kind == 0)
                {
                    this.DrawTypeRow(rule);
                }

                this.DrawHighlightRow(rule);
                ImGui.TreePop();
                ImGui.PopID();
            }
        }

        public override void DrawUI()
        {
            if (Core.States.GameCurrentState != GameStateTypes.InGameState ||
                !Core.Process.Foreground)
            {
                return;
            }

            this.genericScan = false;
            var any = false;
            foreach (var rule in this.Settings.Rules)
            {
                if (!rule.Enabled)
                {
                    continue;
                }

                any = true;
                if (rule.Kind == 2)
                {
                    this.genericScan = true;
                }
            }

            if (!any)
            {
                this.modsCache.Clear();
                return;
            }

            if (!this.genericScan)
            {
                this.modsCache.Clear();
            }

            this.scanNow = Environment.TickCount64;
            this.scanIntervalMs = this.genericScan ? SnapScanMs(this.Settings.GenericScanMs) : 0;
            this.seenEls.Clear();
            this.slots.Clear();
            this.ScanStash();
            this.ScanInv();
            if (this.genericScan)
            {
                this.PruneModsCache();
            }

            foreach (var slot in this.slots)
            {
                this.DrawSlot(slot);
            }
        }

        private HighlightRule NewRule(int kind) => new()
        {
            Name = this.PluginText.T("settings.new_rule", "新规则"),
            Kind = kind,
            When = { Items = { new RuleExpr() } },
        };

        private void DrawTypeRow(HighlightRule rule)
        {
            if (this.Chip("all", this.TypeLabel("all", "全"), rule.TabletTypes.Count == 0))
            {
                rule.TabletTypes.Clear();
            }

            foreach (var tablet in Tablets)
            {
                ImGui.SameLine();
                var on = ContainsType(rule.TabletTypes, tablet.Id);
                if (!this.Chip(tablet.Id, this.TypeLabel(tablet.Id, tablet.English), on))
                {
                    continue;
                }

                if (on)
                {
                    rule.TabletTypes.RemoveAll(t => t.Equals(tablet.Id, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    rule.TabletTypes.Add(tablet.Id);
                }
            }
        }

        private string RuleHeader(HighlightRule rule)
        {
            var kind = this.PluginText.T(
                rule.Kind == 2 ? "settings.kind_generic" : rule.Kind == 1 ? "settings.kind_waystone" : "settings.kind_tablet",
                rule.Kind == 2 ? "通用" : rule.Kind == 1 ? "换界石" : "石碑");
            var name = string.IsNullOrWhiteSpace(rule.Name)
                ? this.PluginText.T("settings.new_rule", "新规则")
                : rule.Name;
            var sum = BuildSummary(
                rule.When,
                rule.Kind == 0 ? rule.TabletTypes : null,
                rule.Action,
                this.ShortMod,
                id => this.TypeLabel(id, id),
                this.ActionLabel,
                this.StatLabel);
            return string.IsNullOrEmpty(sum) ? kind + "  " + name : kind + "  " + name + "  " + sum;
        }

        private string StatLabel(string id) => id switch
        {
            "tier" => this.PluginText.T("settings.stat_tier", "换界石阶级"),
            "revives" => this.PluginText.T("settings.stat_revives", "复活数"),
            "rarity" => this.PluginText.T("settings.stat_rarity", "换界石物品稀有度"),
            "pack" => this.PluginText.T("settings.stat_pack", "怪物群大小"),
            "monsterrarity" => this.PluginText.T("settings.stat_monster_rarity", "怪物稀有度"),
            "effect" => this.PluginText.T("settings.stat_effect", "怪物效用"),
            "drop" => this.PluginText.T("settings.stat_drop", "换界石掉落几率"),
            "explicits" => this.PluginText.T("settings.stat_explicits", "词缀数"),
            _ => id,
        };

        private string ShortMod(string id)
        {
            var s = this.ModPreview(id);
            return s.Length <= 14 ? s : s[..14] + "…";
        }

        private string ActionLabel(int a) => a switch
        {
            1 => this.PluginText.T("settings.arrow_tl", "左上"),
            2 => this.PluginText.T("settings.arrow_tr", "右上"),
            3 => this.PluginText.T("settings.arrow_bl", "左下"),
            4 => this.PluginText.T("settings.arrow_br", "右下"),
            _ => this.PluginText.T("settings.border", "边框"),
        };

        internal static string BuildSummary(
            RuleExpr? when,
            List<string>? types,
            int action,
            Func<string, string> modName,
            Func<string, string> typeName,
            Func<int, string> actionName,
            Func<string, string>? statName = null)
        {
            var parts = new List<string>();
            AppendConds(when, parts, modName, statName);
            if (types != null)
            {
                foreach (var t in types)
                {
                    if (!string.IsNullOrWhiteSpace(t))
                    {
                        parts.Add(typeName(t));
                    }
                }
            }

            parts.Add(actionName(action));
            return string.Join(" · ", parts);
        }

        private static void AppendConds(
            RuleExpr? expr,
            List<string> parts,
            Func<string, string> modName,
            Func<string, string>? statName)
        {
            if (expr == null)
            {
                return;
            }

            if (expr.Items is { Count: > 0 })
            {
                foreach (var child in expr.Items)
                {
                    AppendConds(child, parts, modName, statName);
                }

                return;
            }

            if (!string.IsNullOrWhiteSpace(expr.Stat))
            {
                var name = (statName ?? (s => s))(expr.Stat);
                var range = (expr.CountMin, expr.CountMax) switch
                {
                    (int a, int b) => $"{a}-{b}",
                    (int a, null) => $"≥{a}",
                    (null, int b) => $"≤{b}",
                    _ => string.Empty,
                };
                parts.Add((expr.Not ? "!" : string.Empty) + name + range);
                return;
            }

            if (string.IsNullOrWhiteSpace(expr.Mod))
            {
                return;
            }

            var affix = modName(expr.Mod);
            parts.Add(expr.Not ? "!" + affix : affix);
        }

        private void DrawHighlightRow(HighlightRule rule)
        {
            for (var a = 0; a < 5; a++)
            {
                if (a > 0)
                {
                    ImGui.SameLine();
                }

                if (this.Chip("act" + a, this.ActionLabel(a), rule.Action == a))
                {
                    rule.Action = a;
                }
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(80);
            if (rule.Action == 0)
            {
                var thickness = (int)Math.Round(rule.Thickness);
                if (ImGui.SliderInt("##thick", ref thickness, 1, 10))
                {
                    rule.Thickness = thickness;
                }
            }
            else
            {
                var size = (int)Math.Round(rule.ArrowSize);
                if (ImGui.SliderInt("##thick", ref size, 5, 40))
                {
                    rule.ArrowSize = size;
                }
            }
        }

        private bool Chip(string id, string label, bool on)
        {
            ImGui.PushID(id);
            if (on)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.32f, 0.42f, 0.72f, 1f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.40f, 0.50f, 0.82f, 1f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.28f, 0.38f, 0.68f, 1f));
            }

            var hit = ImGui.SmallButton(label);
            if (on)
            {
                ImGui.PopStyleColor(3);
            }

            ImGui.PopID();
            return hit;
        }

        private string TypeLabel(string id, string fallback)
        {
            if (id == "all")
            {
                return this.PluginText.T("type.all", "全");
            }

            var overlay = OverlayLocalization.CurrentLanguage;
            foreach (var tablet in Tablets)
            {
                if (tablet.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                {
                    return PickName(
                        tablet.English,
                        tablet.ZhCN,
                        tablet.ZhTW,
                        this.Settings.AffixLanguage,
                        overlay == OverlayLanguage.ChineseTraditional,
                        overlay == OverlayLanguage.ChineseSimplified);
                }
            }

            return fallback;
        }

        private void DrawJoin(RuleExpr expr)
        {
            ImGui.SetNextItemWidth(96);
            var join = expr.All ? 0 : 1;
            if (ImGui.Combo("##join", ref join, [this.PluginText.T("settings.and", "AND"), this.PluginText.T("settings.count", "Count")], 2))
            {
                expr.All = join == 0;
            }

            if (expr.All)
            {
                return;
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.Text(this.PluginText.T("settings.min", "min"));
            ImGui.SameLine();
            var minActive = DrawOptInt("##cmin", ref expr.CountMin);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.Text(this.PluginText.T("settings.max", "max"));
            ImGui.SameLine();
            var maxActive = DrawOptInt("##cmax", ref expr.CountMax);
            if (!minActive && !maxActive && expr.CountMin is int min && expr.CountMax is int max && max < min)
            {
                expr.CountMax = min;
            }
        }

        private static bool DrawOptInt(string id, ref int? value, int maxVal = 99)
        {
            var buf = value is int n ? n.ToString() : string.Empty;
            ImGui.SetNextItemWidth(maxVal > 99 ? 44 : 36);
            ImGui.InputText(id, ref buf, maxVal > 99 ? 5u : 4u);
            var active = ImGui.IsItemActive();
            if (string.IsNullOrWhiteSpace(buf))
            {
                value = null;
            }
            else if (int.TryParse(buf, out var parsed) && parsed >= 0)
            {
                value = active ? parsed : Math.Clamp(parsed, 0, maxVal);
            }

            return active;
        }

        private void DrawGroupItems(RuleExpr group, int kind)
        {
            group.Items ??= new List<RuleExpr>();
            var waystone = kind == 1;
            for (var i = 0; i < group.Items.Count; i++)
            {
                var item = group.Items[i];
                ImGui.PushID(i);
                if (item.Items.Count > 0)
                {
                    this.DrawJoin(item);
                    ImGui.SameLine();
                    if (this.IconButton("##delGrp", DrawXIcon))
                    {
                        group.Items.RemoveAt(i);
                        ImGui.PopID();
                        break;
                    }

                    ImGui.Indent();
                    this.DrawGroupItems(item, kind);
                    ImGui.Unindent();
                }
                else
                {
                    this.DrawCondOp(item, waystone);
                    if (string.IsNullOrEmpty(item.Stat))
                    {
                        ImGui.SameLine();
                        this.DrawModCombo(ref item.Mod, kind);
                    }
                    else
                    {
                        ImGui.SameLine();
                        ImGui.AlignTextToFramePadding();
                        ImGui.Text(this.PluginText.T("settings.min", "min"));
                        ImGui.SameLine();
                        var minActive = DrawOptInt("##smin", ref item.CountMin, 999);
                        ImGui.SameLine();
                        ImGui.AlignTextToFramePadding();
                        ImGui.Text(this.PluginText.T("settings.max", "max"));
                        ImGui.SameLine();
                        var maxActive = DrawOptInt("##smax", ref item.CountMax, 999);
                        if (!minActive && !maxActive && item.CountMin is int min && item.CountMax is int max && max < min)
                        {
                            item.CountMax = min;
                        }
                    }

                    ImGui.SameLine();
                    if (this.IconButton("##delCond", DrawXIcon))
                    {
                        group.Items.RemoveAt(i);
                        ImGui.PopID();
                        break;
                    }
                }

                ImGui.PopID();
            }

            if (ImGui.SmallButton(this.PluginText.T("settings.add_cond", "Add condition")))
            {
                group.Items.Add(new RuleExpr());
            }

            ImGui.SameLine();
            if (ImGui.SmallButton(this.PluginText.T("settings.add_group", "( )")))
            {
                group.Items.Add(new RuleExpr { All = false, Items = { new RuleExpr() } });
            }
        }

        private void DrawCondOp(RuleExpr item, bool waystone)
        {
            var labels = waystone
                ? new[]
                {
                    this.PluginText.T("settings.cond_has", "Has affix"),
                    this.PluginText.T("settings.cond_not", "Lacks affix"),
                    this.StatLabel("tier"),
                    this.StatLabel("revives"),
                    this.StatLabel("rarity"),
                    this.StatLabel("pack"),
                    this.StatLabel("monsterrarity"),
                    this.StatLabel("effect"),
                    this.StatLabel("drop"),
                    this.StatLabel("explicits"),
                }
                : new[]
                {
                    this.PluginText.T("settings.cond_has", "Has affix"),
                    this.PluginText.T("settings.cond_not", "Lacks affix"),
                };
            var op = 0;
            if (!string.IsNullOrEmpty(item.Stat))
            {
                var idx = Array.IndexOf(StatIds, item.Stat);
                op = idx >= 0 ? idx + 2 : 0;
            }
            else if (item.Not)
            {
                op = 1;
            }

            ImGui.SetNextItemWidth(waystone ? 220 : 88);
            if (!ImGui.Combo("##condOp", ref op, labels, labels.Length))
            {
                return;
            }

            if (op <= 1)
            {
                item.Stat = string.Empty;
                item.Not = op == 1;
                return;
            }

            item.Not = false;
            item.Mod = string.Empty;
            item.Stat = StatIds[op - 2];
        }

        private void DrawModCombo(ref string id, int kind)
        {
            var hint = this.PluginText.T("settings.mod_hint", "contains affix");
            var text = string.IsNullOrEmpty(id) ? string.Empty : this.ModPreview(id);
            var bad = !string.IsNullOrWhiteSpace(id) && CompileRx(id) == null;
            if (bad)
            {
                ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.35f, 0.12f, 0.12f, 1f));
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.45f, 0.45f, 1f));
            }

            ImGui.SetNextItemWidth(240);
            if (ImGui.InputTextWithHint("##modText", hint, ref text, 128))
            {
                id = text.Trim();
            }

            if (bad)
            {
                ImGui.PopStyleColor(2);
            }

            ImGui.SameLine(0, 4);
            ImGui.SetNextItemWidth(ImGui.GetFrameHeight());
            if (!ImGui.BeginCombo("##modPick", string.Empty, ImGuiComboFlags.NoPreview | ImGuiComboFlags.HeightLarge))
            {
                return;
            }

            if (ImGui.IsWindowAppearing())
            {
                this.modComboFilter = string.Empty;
                ImGui.SetKeyboardFocusHere();
            }

            ImGui.SetNextItemWidth(240f);
            ImGui.InputTextWithHint("##filter", hint, ref this.modComboFilter, 128);
            foreach (var mod in FilterMods(this.modComboFilter, kind))
            {
                var selected = mod.Id.Equals(id, StringComparison.OrdinalIgnoreCase);
                if (ImGui.Selectable($"{this.ModPreview(mod.Id)}##{mod.Id}", selected))
                {
                    id = mod.Id;
                }

                if (selected)
                {
                    ImGui.SetItemDefaultFocus();
                }
            }

            ImGui.EndCombo();
        }

        private string ModPreview(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return this.PluginText.T("settings.mod_hint", "contains affix");
            }

            if (TryCatalog(id, out var hit))
            {
                var overlay = OverlayLocalization.CurrentLanguage;
                return PickName(
                    hit.English,
                    hit.ZhCN,
                    hit.ZhTW,
                    this.Settings.AffixLanguage,
                    overlay == OverlayLanguage.ChineseTraditional,
                    overlay == OverlayLanguage.ChineseSimplified);
            }

            return id;
        }

        private void DrawGrip(int i, string dragLabel)
        {
            this.IconButton("##grip", DrawGripIcon);
            if (ImGui.BeginDragDropSource())
            {
                this.dragList = this.Settings.Rules;
                this.dragRule = i;
                ImGui.SetDragDropPayload("SUPRule", IntPtr.Zero, 0);
                ImGui.Text(dragLabel);
                ImGui.EndDragDropSource();
            }

            if (!ImGui.BeginDragDropTarget())
            {
                return;
            }

            ImGui.AcceptDragDropPayload("SUPRule");
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left) &&
                this.dragList == this.Settings.Rules &&
                this.dragRule >= 0 &&
                this.dragRule != i)
            {
                var list = this.Settings.Rules;
                var item = list[this.dragRule];
                list.RemoveAt(this.dragRule);
                list.Insert(i, item);
                this.dragRule = -1;
                this.dragList = null;
            }

            ImGui.EndDragDropTarget();
        }

        private bool IconButton(string id, Action<ImDrawListPtr, Vector2, Vector2, uint> draw)
        {
            var size = ImGui.GetFrameHeight();
            var pressed = ImGui.Button(id, new Vector2(size, size));
            draw(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), ImGui.GetColorU32(ImGuiCol.Text));
            return pressed;
        }

        private static void DrawXIcon(ImDrawListPtr dl, Vector2 min, Vector2 max, uint col)
        {
            var pad = (max.X - min.X) * 0.28f;
            dl.AddLine(min + new Vector2(pad, pad), max - new Vector2(pad, pad), col, 2f);
            dl.AddLine(new Vector2(max.X - pad, min.Y + pad), new Vector2(min.X + pad, max.Y - pad), col, 2f);
        }

        private static void DrawGripIcon(ImDrawListPtr dl, Vector2 min, Vector2 max, uint col)
        {
            var c = (min + max) * 0.5f;
            var w = (max.X - min.X) * 0.22f;
            for (var i = -1; i <= 1; i++)
            {
                var y = c.Y + (i * 4f);
                dl.AddLine(new Vector2(c.X - w, y), new Vector2(c.X + w, y), col, 1.5f);
            }
        }

        private void DrawSlot(Slot slot)
        {
            var claimed = HighSlot.None;
            float borderPad = 0f;
            var scale = slot.Size.X / 52f;
            var margin = BorderMargin * scale;
            var dl = ImGui.GetBackgroundDrawList();
            foreach (var rule in this.Settings.Rules)
            {
                if (!rule.Enabled ||
                    (rule.Kind != 2 && slot.Kind != rule.Kind) ||
                    (rule.Kind == 0 && !TypeMatch(rule.TabletTypes, slot.TypeId)) ||
                    !Match(rule.When, slot.ModNames, slot.Stats))
                {
                    continue;
                }

                var flag = ActionFlag(rule.Action);
                if ((claimed & flag) != 0)
                {
                    continue;
                }

                claimed |= flag;
                if (flag == HighSlot.Border)
                {
                    var thickness = Math.Max(1f, rule.Thickness);
                    borderPad = thickness;
                    var inset = margin + (thickness / 2f);
                    dl.AddRect(
                        slot.Pos + new Vector2(inset, inset),
                        slot.Pos + slot.Size - new Vector2(inset, inset),
                        ImGuiHelper.Color(rule.Color),
                        3f,
                        ImDrawFlags.RoundCornersAll,
                        thickness);
                }
                else
                {
                    this.DrawArrow(dl, slot, rule.Color, rule.ArrowSize, scale, margin, borderPad, rule.Action - 1);
                }
                if (claimed == HighSlot.All)
                {
                    return;
                }
            }
        }

        private static HighSlot ActionFlag(int action) => action switch
        {
            1 => HighSlot.TL,
            2 => HighSlot.TR,
            3 => HighSlot.BL,
            4 => HighSlot.BR,
            _ => HighSlot.Border,
        };

        private void DrawArrow(
            ImDrawListPtr dl,
            Slot slot,
            Vector4 color,
            float size,
            float scale,
            float margin,
            float borderPad,
            int pos)
        {
            var arrowSize = Math.Max(4f, size) * scale;
            var pad = margin + borderPad + (4f * scale);
            var tip = pos switch
            {
                1 => slot.Pos + new Vector2(slot.Size.X - pad - (arrowSize / 2f), pad),
                2 => slot.Pos + new Vector2(pad + (arrowSize / 2f), slot.Size.Y - pad - arrowSize),
                3 => slot.Pos + new Vector2(slot.Size.X - pad - (arrowSize / 2f), slot.Size.Y - pad - arrowSize),
                _ => slot.Pos + new Vector2(pad + (arrowSize / 2f), pad),
            };
            dl.AddTriangleFilled(
                tip,
                tip + new Vector2(-arrowSize / 2f, arrowSize),
                tip + new Vector2(arrowSize / 2f, arrowSize),
                ImGuiHelper.Color(color));
            dl.AddTriangle(
                tip,
                tip + new Vector2(-arrowSize / 2f, arrowSize),
                tip + new Vector2(arrowSize / 2f, arrowSize),
                0xFF000000,
                Math.Max(1f, 1.5f * scale));
        }

        internal static bool Match(RuleExpr expr, IReadOnlyList<string> names, IReadOnlyDictionary<string, int>? stats = null)
        {
            if (expr.Items.Count > 0)
            {
                if (expr.All)
                {
                    foreach (var child in expr.Items)
                    {
                        if (!Match(child, names, stats))
                        {
                            return false;
                        }
                    }

                    return true;
                }

                var n = 0;
                foreach (var child in expr.Items)
                {
                    if (Match(child, names, stats))
                    {
                        n++;
                    }
                }

                return n >= (expr.CountMin ?? 1) && (expr.CountMax is not int max || n <= max);
            }

            if (!string.IsNullOrWhiteSpace(expr.Stat))
            {
                var v = 0;
                _ = stats != null && stats.TryGetValue(expr.Stat, out v);
                var ok = (expr.CountMin is not int min || v >= min) && (expr.CountMax is not int max || v <= max);
                return expr.Not ? !ok : ok;
            }

            if (!TryHasMod(names, expr.Mod, out var has))
            {
                return false;
            }

            return expr.Not ? !has : has;
        }

        private static bool TryHasMod(IReadOnlyList<string> names, string needle, out bool has)
        {
            has = false;
            if (string.IsNullOrWhiteSpace(needle))
            {
                return true;
            }

            foreach (var name in names)
            {
                if (FamilyId(name).Equals(needle, StringComparison.OrdinalIgnoreCase))
                {
                    has = true;
                    return true;
                }
            }

            if (FindMod(Mods, needle, out var preset) || FindMod(WayMods, needle, out preset))
            {
                foreach (var name in names)
                {
                    if (TryCatalog(name, out var itemMod) && SameLabel(preset, itemMod))
                    {
                        has = true;
                        return true;
                    }
                }
            }

            var rx = CompileRx(needle);
            if (rx == null)
            {
                return false;
            }

            foreach (var name in names)
            {
                var family = FamilyId(name);
                if (rx.IsMatch(name) || rx.IsMatch(family))
                {
                    has = true;
                    return true;
                }

                if (TryCatalog(name, out var mod) &&
                    (rx.IsMatch(mod.English) || rx.IsMatch(mod.ZhCN) || rx.IsMatch(mod.ZhTW)))
                {
                    has = true;
                    return true;
                }
            }

            return true;
        }

        private static readonly Dictionary<string, Regex?> RxCache = new(StringComparer.Ordinal);

        private static Regex? CompileRx(string pattern)
        {
            if (RxCache.TryGetValue(pattern, out var cached))
            {
                return cached;
            }

            try
            {
                cached = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (ArgumentException)
            {
                cached = null;
            }

            RxCache[pattern] = cached;
            return cached;
        }

        private static bool TryCatalog(string itemName, out ModInfo mod)
        {
            var id = FamilyId(itemName);
            if (FindMod(Mods, id, out mod) || FindMod(WayMods, id, out mod) || FindMod(WayCatalog, id, out mod))
            {
                return true;
            }

            mod = default;
            return false;
        }

        private static bool FindMod(ModInfo[] rows, string id, out ModInfo mod)
        {
            foreach (var row in rows)
            {
                if (row.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                {
                    mod = row;
                    return true;
                }
            }

            mod = default;
            return false;
        }

        private static string FamilyId(string name)
        {
            while (name.Length > 0 && char.IsDigit(name[^1]))
            {
                name = name[..^1];
            }

            return name;
        }

        internal static bool TypeMatch(List<string> types, string typeId) =>
            types == null || types.Count == 0 || ContainsType(types, typeId);

        private static bool ContainsType(List<string> types, string typeId)
        {
            foreach (var t in types)
            {
                if (t.Equals(typeId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        internal static void SelfCheck()
        {
            var saved = Mods;
            Mods =
            [
                new ModInfo("TowerDroppedItemRarityIncrease", "% increased Rarity of Items found in Map", "稀有度", "稀有度"),
                new ModInfo("TowerMonsterEffectiveness", "Monsters have % increased Effectiveness", "效用", "效用"),
            ];
            try
            {
                CheckMatchRules();
            }
            finally
            {
                Mods = saved;
            }

            if (!TypeMatch(new List<string>(), "BreachAugment") ||
                !TypeMatch(new List<string> { "BreachAugment", "AbyssAugment" }, "AbyssAugment") ||
                TypeMatch(new List<string> { "BreachAugment" }, "AbyssAugment"))
            {
                throw new InvalidOperationException("type");
            }

            CheckSummary();
            CheckWaystone();
            CheckCollapse();
            CheckLiveWay();
            if (SnapScanMs(0) != 0 ||
                SnapScanMs(4) != 0 ||
                SnapScanMs(5) != 10 ||
                SnapScanMs(500) != 500 ||
                SnapScanMs(1996) != 2000 ||
                SnapScanMs(-20) != 0)
            {
                throw new InvalidOperationException("scan-ms");
            }
        }

        private static void CheckSummary()
        {
            var when = new RuleExpr
            {
                Items =
                {
                    new RuleExpr { Mod = "A" },
                    new RuleExpr { Mod = "B", Not = true },
                    new RuleExpr { Items = { new RuleExpr { Mod = "C" } } },
                    new RuleExpr(),
                },
            };
            var text = BuildSummary(when, ["BreachAugment"], 1, m => m, t => t, a => a.ToString());
            if (text != "A · !B · C · BreachAugment · 1")
            {
                throw new InvalidOperationException("summary");
            }

            var empty = BuildSummary(new RuleExpr { Items = { new RuleExpr() } }, [], 0, m => m, t => t, a => "border");
            if (empty != "border")
            {
                throw new InvalidOperationException("summary");
            }

            var stats = BuildSummary(
                new RuleExpr { Items = { new RuleExpr { Stat = "tier", CountMin = 15 }, new RuleExpr { Stat = "rarity", CountMin = 30, CountMax = 80 } } },
                null,
                0,
                m => m,
                t => t,
                a => "border");
            if (stats != "tier≥15 · rarity30-80 · border")
            {
                throw new InvalidOperationException("summary");
            }
        }

        private static void CheckWaystone()
        {
            if (!IsWaystone("Metadata/Items/Maps/MapKeyTier15", "MapKeyTier15") ||
                !IsWaystone("Metadata/Items/Waystones/Waystone11", "Waystone11") ||
                IsWaystone("Metadata/Items/TowerAugment/BreachAugment", "BreachAugment") ||
                ParseWaystoneTier(string.Empty, "Metadata/Items/Maps/MapKeyTier15", "MapKeyTier15") != 15 ||
                ParseWaystoneTier("Waystone 11", string.Empty, "Waystone11") != 11)
            {
                throw new InvalidOperationException("waystone");
            }

            var stats = new Dictionary<string, int> { ["tier"] = 15 };
            ApplyWaystoneStats(stats, new Dictionary<GameStats, int>
            {
                [GameStats.map_item_drop_rarity_positive_percentage_final_from_map] = 40,
                [GameStats.map_pack_size_positive_percentage_final_from_map] = 12,
                [GameStats.map_number_of_magic_and_rare_packs_positive_percentage_final_and_rare_monster_modifiers_chance_positive_percentage_final_from_map] = 23,
                [GameStats.map_monster_potency_positive_percentage_final_from_map] = 17,
                [GameStats.map_map_item_drop_chance_positive_percentage_final_from_map] = 30,
            }, quality: 5);
            if (stats["rarity"] != 40 || stats["pack"] != 12 || stats["monsterrarity"] != 23 ||
                stats["effect"] != 17 || stats["drop"] != 35)
            {
                throw new InvalidOperationException("waystone stat mapping");
            }

            if (!Match(new RuleExpr { Stat = "tier", CountMin = 15 }, [], stats) ||
                Match(new RuleExpr { Stat = "tier", CountMin = 16 }, [], stats) ||
                !Match(new RuleExpr { Stat = "rarity", CountMin = 30, CountMax = 50 }, [], stats) ||
                Match(new RuleExpr { Stat = "rarity", CountMin = 50 }, [], stats) ||
                !Match(
                    new RuleExpr { Items = { new RuleExpr { Mod = "A" }, new RuleExpr { Stat = "tier", CountMin = 15 } } },
                    ["A"],
                    stats) ||
                Match(
                    new RuleExpr { Items = { new RuleExpr { Mod = "A" }, new RuleExpr { Stat = "tier", CountMin = 16 } } },
                    ["A"],
                    stats))
            {
                throw new InvalidOperationException("waystone-match");
            }
        }

        private static void CheckMatchRules()
        {
            string[] a = ["A"];
            string[] ab = ["A", "B"];
            string[] rarity = ["TowerDroppedItemRarityIncrease3"];
            string[] essenceChance = ["TowerAdditionalEssenceChance"];
            string[] effect = ["TowerMonsterEffectiveness"];
            if (Match(new RuleExpr(), a) ||
                !Match(new RuleExpr { Mod = "A" }, a) ||
                Match(new RuleExpr { Mod = "B" }, a) ||
                !Match(new RuleExpr { Mod = "A", Not = true }, ["B"]) ||
                Match(new RuleExpr { Mod = "A", Not = true }, a) ||
                Match(new RuleExpr { All = true, Items = { new RuleExpr { Mod = "A" }, new RuleExpr { Mod = "B" } } }, a) ||
                !Match(new RuleExpr { All = true, Items = { new RuleExpr { Mod = "A" }, new RuleExpr { Mod = "B" } } }, ab) ||
                !Match(new RuleExpr { All = false, Items = { new RuleExpr { Mod = "A" }, new RuleExpr { Mod = "B" } } }, a) ||
                Match(new RuleExpr { All = false, CountMax = 1, Items = { new RuleExpr { Mod = "A" }, new RuleExpr { Mod = "B" } } }, ab) ||
                !Match(new RuleExpr { All = false, CountMin = 2, Items = { new RuleExpr { Mod = "A" }, new RuleExpr { Mod = "B" } } }, ab) ||
                Match(new RuleExpr { All = false, CountMin = 2, Items = { new RuleExpr { Mod = "A" }, new RuleExpr { Mod = "B" } } }, a) ||
                !Match(new RuleExpr { All = false, CountMin = 0, CountMax = 0, Items = { new RuleExpr { Mod = "A" } } }, ["B"]) ||
                !Match(new RuleExpr { All = true, CountMax = 1, Items = { new RuleExpr { Mod = "A" }, new RuleExpr { Mod = "B" } } }, ab) ||
                Match(new RuleExpr { Items = { new RuleExpr() } }, a) ||
                !Match(new RuleExpr { Mod = "TowerDroppedItemRarityIncrease" }, rarity) ||
                !Match(new RuleExpr { Mod = "TowerAdditionalEssence" }, essenceChance) ||
                !Match(new RuleExpr { Mod = "稀有度" }, rarity) ||
                !Match(new RuleExpr { Mod = "效用" }, effect) ||
                !Match(new RuleExpr { Mod = "TowerDropped" }, rarity) ||
                !Match(new RuleExpr { Mod = "AA" }, ["AABBCC"]) ||
                Match(new RuleExpr { Mod = "AABB" }, ["AA"]) ||
                Match(new RuleExpr { Mod = "[" }, a) ||
                Match(new RuleExpr { Mod = "[", Not = true }, a) ||
                !Match(new RuleExpr { Mod = "稀有" }, rarity))
            {
                throw new InvalidOperationException("match");
            }
        }

        private void ScanStash()
        {
            if (!this.EnsureMem())
            {
                return;
            }

            var ui = Core.States.InGameStateObject.GameUi;
            if (ui == null || !ui.LeftPanel.IsVisible)
            {
                return;
            }

            foreach (var path in ItemUiPaths.StashTabs)
            {
                var tabs = this.ResolvePath(ui.LeftPanel.Address, path);
                if (tabs == IntPtr.Zero)
                {
                    continue;
                }

                var active = this.PickActiveTab(this.ReadVec(this.ReadUi(tabs).ChildrensPtr));
                if (active == IntPtr.Zero)
                {
                    continue;
                }

                this.ProcessStashTabs(tabs);
                return;
            }
        }

        private void ScanInv()
        {
            if (!this.EnsureMem())
            {
                return;
            }

            var ui = Core.States.InGameStateObject.GameUi;
            if (ui == null || !ui.RightPanel.IsVisible)
            {
                return;
            }

            this.ProcessGrid(this.ResolvePath(ui.RightPanel.Address, ItemUiPaths.Inventory));
        }

        private void ProcessStashTabs(IntPtr stashTabsContainer)
        {
            var active = this.PickActiveTab(this.ReadVec(this.ReadUi(stashTabsContainer).ChildrensPtr));
            if (active == IntPtr.Zero)
            {
                return;
            }

            var before = this.slots.Count;
            var waystoneRoot = this.ResolvePath(active, ItemUiPaths.WaystoneTiers);
            if (waystoneRoot != IntPtr.Zero)
            {
                var kids = this.ReadVec(this.ReadUi(waystoneRoot).ChildrensPtr);
                if (kids.Length == ItemUiPaths.WaystoneTierCount)
                {
                    this.ProcessWaystoneTab(kids);
                    if (this.slots.Count > before)
                    {
                        return;
                    }
                }
            }

            var normal = this.ResolvePath(active, ItemUiPaths.NormalGrid);
            if (this.HasSize(normal))
            {
                this.ProcessGrid(normal);
                if (this.slots.Count > before)
                {
                    return;
                }
            }

            var flat = this.ResolvePath(active, ItemUiPaths.FlatGrid);
            if (this.HasSize(flat))
            {
                this.ProcessGrid(flat);
                if (this.slots.Count > before)
                {
                    return;
                }
            }

            var fragmentRoot = this.ResolvePath(active, ItemUiPaths.FragmentPages);
            if (fragmentRoot != IntPtr.Zero)
            {
                var pages = this.ReadVec(this.ReadUi(fragmentRoot).ChildrensPtr);
                if (pages.Length == ItemUiPaths.FragmentPageCount)
                {
                    this.ProcessFragmentTabletsTab(pages);
                    if (this.slots.Count > before)
                    {
                        return;
                    }
                }
            }

            this.CollectWellGroups(active);
        }

        private IntPtr PickActiveTab(IntPtr[] tabs)
        {
            foreach (var tab in tabs)
            {
                if (this.HasTabContent(tab))
                {
                    return tab;
                }
            }

            foreach (var tab in tabs)
            {
                if (tab != IntPtr.Zero && this.IsVisible(tab))
                {
                    return tab;
                }
            }

            return IntPtr.Zero;
        }

        private bool HasTabContent(IntPtr tab)
        {
            if (tab == IntPtr.Zero || !this.IsVisible(tab))
            {
                return false;
            }

            var waystone = this.ResolvePath(tab, ItemUiPaths.WaystoneTiers);
            if (waystone != IntPtr.Zero && this.ReadVec(this.ReadUi(waystone).ChildrensPtr).Length == ItemUiPaths.WaystoneTierCount)
            {
                return true;
            }

            var fragment = this.ResolvePath(tab, ItemUiPaths.FragmentPages);
            if (fragment != IntPtr.Zero && this.ReadVec(this.ReadUi(fragment).ChildrensPtr).Length == ItemUiPaths.FragmentPageCount)
            {
                return true;
            }

            return this.HasSize(this.ResolvePath(tab, ItemUiPaths.NormalGrid)) || this.HasSize(this.ResolvePath(tab, ItemUiPaths.FlatGrid));
        }

        private bool HasSize(IntPtr el) =>
            el != IntPtr.Zero && this.IsVisible(el) && this.ReadUi(el).UnscaledSize.X > 0f;

        private void ProcessFragmentTabletsTab(IntPtr[] pages)
        {
            foreach (var page in pages)
            {
                if (page == IntPtr.Zero || !this.IsVisible(page))
                {
                    continue;
                }

                this.ProcessGrid(this.ResolvePath(page, ItemUiPaths.FragmentGrid));
                return;
            }
        }

        private void ProcessWaystoneTab(IntPtr[] tiers)
        {
            foreach (var tier in tiers)
            {
                if (tier == IntPtr.Zero || !this.IsVisible(tier))
                {
                    continue;
                }

                var t0 = this.ReadVec(this.ReadUi(tier).ChildrensPtr);
                if (t0.Length == 0 || t0[0] == IntPtr.Zero)
                {
                    continue;
                }

                var c0 = this.ReadVec(this.ReadUi(t0[0]).ChildrensPtr);
                if (c0.Length <= 1 || c0[1] == IntPtr.Zero)
                {
                    continue;
                }

                foreach (var page in this.ReadVec(this.ReadUi(c0[1]).ChildrensPtr))
                {
                    if (page == IntPtr.Zero || !this.IsVisible(page))
                    {
                        continue;
                    }

                    var pageKids = this.ReadVec(this.ReadUi(page).ChildrensPtr);
                    if (pageKids.Length == 0 || pageKids[0] == IntPtr.Zero)
                    {
                        continue;
                    }

                    this.ProcessGrid(pageKids[0]);
                }
            }
        }

        private void ProcessGrid(IntPtr gridRoot)
        {
            if (gridRoot == IntPtr.Zero)
            {
                return;
            }

            foreach (var slot in this.ReadVec(this.ReadUi(gridRoot).ChildrensPtr))
            {
                this.TryAddSlot(slot);
            }
        }

        private void CollectWellGroups(IntPtr panel)
        {
            if (panel == IntPtr.Zero ||
                !PluginUiElementReflection.TryGetAbsoluteRect(panel, out var clipPos, out var clipSize) ||
                clipSize.X < 200f || clipSize.Y < 200f)
            {
                return;
            }

            this.WalkWellGroups(panel, 0, clipPos, clipSize);
            this.WalkIsolatedWells(panel, 0, clipPos, clipSize);
        }

        private void WalkWellGroups(IntPtr el, int depth, Vector2 clipPos, Vector2 clipSize)
        {
            if (el == IntPtr.Zero || depth > 10 || !this.IsVisible(el))
            {
                return;
            }

            var kids = this.ReadVec(this.ReadUi(el).ChildrensPtr);
            var wells = 0;
            foreach (var kid in kids)
            {
                if (this.IsWellInClip(kid, clipPos, clipSize))
                {
                    wells++;
                }
            }

            if (wells >= 2)
            {
                foreach (var kid in kids)
                {
                    this.TryAddWell(kid, clipPos, clipSize);
                }
            }

            foreach (var kid in kids)
            {
                this.WalkWellGroups(kid, depth + 1, clipPos, clipSize);
            }
        }

        private void WalkIsolatedWells(IntPtr el, int depth, Vector2 clipPos, Vector2 clipSize)
        {
            if (el == IntPtr.Zero || depth > 10 || !this.IsVisible(el))
            {
                return;
            }

            this.TryAddWell(el, clipPos, clipSize);
            foreach (var kid in this.ReadVec(this.ReadUi(el).ChildrensPtr))
            {
                this.WalkIsolatedWells(kid, depth + 1, clipPos, clipSize);
            }
        }

        private bool IsWellInClip(IntPtr el, Vector2 clipPos, Vector2 clipSize)
        {
            return this.IsVisible(el) &&
                   PluginUiElementReflection.TryGetAbsoluteRect(el, out var pos, out var size) &&
                   size.X >= 32f && size.Y >= 32f && size.X <= 220f && size.Y <= 420f &&
                   pos.X + (size.X * 0.5f) >= clipPos.X && pos.Y + (size.Y * 0.5f) >= clipPos.Y &&
                   pos.X + (size.X * 0.5f) <= clipPos.X + clipSize.X && pos.Y + (size.Y * 0.5f) <= clipPos.Y + clipSize.Y;
        }

        private void TryAddWell(IntPtr el, Vector2 clipPos, Vector2 clipSize)
        {
            if (!this.IsWellInClip(el, clipPos, clipSize))
            {
                return;
            }

            this.TryAddSlot(el);
        }

        private void TryAddSlot(IntPtr slot)
        {
            if (slot == IntPtr.Zero || !this.IsVisible(slot))
            {
                return;
            }

            var itemAddr = this.FindItemPtr(slot, 2);
            if (itemAddr == IntPtr.Zero ||
                !PluginUiElementReflection.TryValidateItemAddress(itemAddr, out var path, out _))
            {
                return;
            }

            if (!PluginUiElementReflection.TryGetAbsoluteRect(slot, out var pos, out var size) ||
                size.X < 8f || size.Y < 8f)
            {
                return;
            }

            int kind;
            string typeId;
            List<string> modNames;
            Dictionary<string, int> stats;
            if (this.genericScan &&
                this.scanIntervalMs > 0 &&
                this.modsCache.TryGetValue(slot, out var cached) &&
                cached.ItemAddr == itemAddr &&
                this.scanNow - cached.ReadAt < this.scanIntervalMs)
            {
                kind = cached.Kind;
                typeId = cached.TypeId;
                modNames = cached.ModNames;
                stats = cached.Stats;
            }
            else
            {
                var item = ReadItem(itemAddr);
                if (item == null)
                {
                    return;
                }

                var internalName = item.TryGetComponent<Base>(out var b) ? b.InternalName ?? string.Empty : string.Empty;
                var waystone = IsWaystone(path, internalName);
                var tablet = IsTablet(path, internalName);
                var hasMods = item.TryGetComponent<Mods>(out var mods, shouldCache: false);
                if (this.genericScan)
                {
                    if (!hasMods)
                    {
                        return;
                    }
                }
                else if (!waystone && !tablet)
                {
                    return;
                }

                kind = waystone ? 1 : tablet ? 0 : 2;
                typeId = waystone ? "waystone" : tablet ? TabletType(path, internalName) : internalName;
                modNames = hasMods && mods != null ? ReadModNames(mods) : [];
                stats = waystone ? this.ReadWayStats(item, path, internalName) : NoStats;
                if (this.genericScan)
                {
                    this.modsCache[slot] = new CachedMods
                    {
                        ItemAddr = itemAddr,
                        Kind = kind,
                        TypeId = typeId,
                        ModNames = modNames,
                        Stats = stats,
                        ReadAt = this.scanNow,
                    };
                }
            }

            this.seenEls.Add(slot);
            this.slots.Add(new Slot
            {
                Pos = pos,
                Size = size,
                Kind = kind,
                TypeId = typeId,
                ModNames = modNames,
                Stats = stats,
            });
        }

        private void PruneModsCache()
        {
            List<IntPtr>? dead = null;
            foreach (var key in this.modsCache.Keys)
            {
                if (this.seenEls.Contains(key))
                {
                    continue;
                }

                dead ??= [];
                dead.Add(key);
            }

            if (dead == null)
            {
                return;
            }

            foreach (var key in dead)
            {
                this.modsCache.Remove(key);
            }
        }

        private static int SnapScanMs(int ms) => Math.Clamp((ms + 5) / 10 * 10, 0, 2000);

        internal static bool IsWaystone(string path, string internalName) =>
            path.Contains("Waystone", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("MapKey", StringComparison.OrdinalIgnoreCase) ||
            internalName.Contains("Waystone", StringComparison.OrdinalIgnoreCase);

        private static bool IsTablet(string path, string internalName) =>
            !string.IsNullOrEmpty(TabletType(path, internalName)) ||
            path.Contains("TowerAugment", StringComparison.OrdinalIgnoreCase) ||
            internalName.Contains("TowerAugment", StringComparison.OrdinalIgnoreCase);

        private static string TabletType(string path, string internalName)
        {
            foreach (var tablet in Tablets)
            {
                if (internalName.Equals(tablet.Id, StringComparison.OrdinalIgnoreCase) ||
                    path.Contains(tablet.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return tablet.Id;
                }
            }

            var slash = path.LastIndexOf('/');
            return slash >= 0 ? path[(slash + 1)..] : internalName;
        }

        private static List<string> ReadModNames(Item item) =>
            item.TryGetComponent<Mods>(out var mods, shouldCache: false) ? ReadModNames(mods) : [];

        private static List<string> ReadModNames(Mods mods)
        {
            var names = new List<string>();
            AddMods(names, mods.ImplicitMods);
            AddMods(names, mods.ExplicitMods);
            AddMods(names, mods.EnchantMods);
            return names;
        }

        private static void AddMods(List<string> dest, List<(string name, (float value0, float value1) values)> mods)
        {
            foreach (var mod in mods)
            {
                if (!string.IsNullOrEmpty(mod.name))
                {
                    dest.Add(mod.name);
                }
            }
        }

        private IntPtr FindItemPtr(IntPtr el, int depth)
        {
            var item = this.ItemPtr(el);
            if (item != IntPtr.Zero)
            {
                return item;
            }

            if (depth <= 0)
            {
                return IntPtr.Zero;
            }

            foreach (var kid in this.ReadVec(this.ReadUi(el).ChildrensPtr))
            {
                item = this.FindItemPtr(kid, depth - 1);
                if (item != IntPtr.Zero)
                {
                    return item;
                }
            }

            return IntPtr.Zero;
        }

        private IntPtr ItemPtr(IntPtr el) =>
            PluginUiElementReflection.TryFindItemPtr(el, out var p) ? p : IntPtr.Zero;

        private IntPtr ResolvePath(IntPtr root, int[] path)
        {
            var cur = root;
            foreach (var idx in path)
            {
                if (cur == IntPtr.Zero)
                {
                    return IntPtr.Zero;
                }

                var kids = this.ReadVec(this.ReadUi(cur).ChildrensPtr);
                if (idx < 0 || idx >= kids.Length)
                {
                    return IntPtr.Zero;
                }

                cur = kids[idx];
            }

            return cur;
        }

        private bool IsVisible(IntPtr addr)
        {
            var cur = addr;
            for (var i = 0; i < 20 && cur != IntPtr.Zero; i++)
            {
                var off = this.ReadUi(cur);
                if ((off.Self != IntPtr.Zero && off.Self != cur) ||
                    !UiElementBaseFuncs.IsVisibleChecker(off.Flags))
                {
                    return false;
                }

                cur = off.ParentPtr;
            }

            return true;
        }

        private bool EnsureMem()
        {
            if (this.handle != null)
            {
                return true;
            }

            var prop = typeof(GameProcess).GetProperty("Handle", BindingFlags.Instance | BindingFlags.NonPublic);
            this.handle = prop?.GetValue(Core.Process);
            if (this.handle == null)
            {
                return false;
            }

            var methods = this.handle.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo? genericRead = null;
            MethodInfo? genericVec = null;
            foreach (var m in methods)
            {
                if (m.Name == "ReadMemory" && m.IsGenericMethod && m.GetParameters().Length == 1)
                {
                    genericRead = m;
                }

                if (m.Name == "ReadStdVector" && m.IsGenericMethod)
                {
                    genericVec = m;
                }
            }

            if (genericRead == null || genericVec == null)
            {
                return false;
            }

            this.readPtr = genericRead.MakeGenericMethod(typeof(IntPtr));
            this.readUi = genericRead.MakeGenericMethod(typeof(UiElementBaseOffset));
            this.readModsOff = genericRead.MakeGenericMethod(typeof(ModsOffsets));
            this.readInt = genericRead.MakeGenericMethod(typeof(int));
            this.readVec = genericVec.MakeGenericMethod(typeof(IntPtr));
            this.readStatVec = genericVec.MakeGenericMethod(typeof(StatArrayStruct));
            return true;
        }

        private IntPtr ReadPtr(IntPtr addr) =>
            this.readPtr!.Invoke(this.handle, new object[] { addr }) is IntPtr p ? p : IntPtr.Zero;

        private UiElementBaseOffset ReadUi(IntPtr addr) =>
            this.readUi!.Invoke(this.handle, new object[] { addr }) is UiElementBaseOffset u ? u : default;

        private IntPtr[] ReadVec(StdVector v) =>
            this.readVec!.Invoke(this.handle, new object[] { v }) as IntPtr[] ?? Array.Empty<IntPtr>();

        private int ReadInt(IntPtr addr) =>
            this.readInt!.Invoke(this.handle, new object[] { addr }) is int n ? n : 0;

        private Dictionary<string, int> ReadWayStats(Item item, string path, string internalName)
        {
            var name = item.TryGetComponent<Base>(out var b) ? b.BaseItemName ?? string.Empty : string.Empty;
            var stats = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["tier"] = ParseWaystoneTier(name, path, internalName),
            };
            if (!item.TryGetComponent<Mods>(out var mods, shouldCache: false) || mods.Address == IntPtr.Zero)
            {
                return stats;
            }

            var explicitCount = mods.ExplicitMods.Count;
            stats["explicits"] = explicitCount;
            var revives = Math.Max(0, Math.Min(5, 6 - explicitCount));
            ReadRevive(mods.ImplicitMods, ref revives);
            ReadRevive(mods.ExplicitMods, ref revives);
            ReadRevive(mods.EnchantMods, ref revives);
            stats["revives"] = revives;

            ApplyWaystoneStats(stats, this.ReadModStats(mods), this.ReadQuality(item));
            return stats;
        }

        private static void ApplyWaystoneStats(Dictionary<string, int> stats, Dictionary<GameStats, int> fromMods, int quality)
        {
            stats["rarity"] = fromMods.GetValueOrDefault(GameStats.map_item_drop_rarity_positive_percentage_final_from_map);
            stats["pack"] = fromMods.GetValueOrDefault(GameStats.map_pack_size_positive_percentage_final_from_map);
            stats["monsterrarity"] = fromMods.GetValueOrDefault(
                GameStats.map_number_of_magic_and_rare_packs_positive_percentage_final_and_rare_monster_modifiers_chance_positive_percentage_final_from_map);
            stats["effect"] = fromMods.GetValueOrDefault(GameStats.map_monster_potency_positive_percentage_final_from_map);
            stats["drop"] = fromMods.GetValueOrDefault(GameStats.map_map_item_drop_chance_positive_percentage_final_from_map) + quality;
        }

        private static void ReadRevive(List<(string name, (float value0, float value1) values)> mods, ref int revives)
        {
            foreach (var mod in mods)
            {
                if (string.IsNullOrEmpty(mod.name) ||
                    !mod.name.Contains("revive", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var raw = float.IsNaN(mod.values.value0) ? mod.values.value1 : mod.values.value0;
                if (!float.IsNaN(raw))
                {
                    revives = (int)raw;
                }
            }
        }

        private Dictionary<GameStats, int> ReadModStats(Mods mods)
        {
            var stats = new Dictionary<GameStats, int>();
            if (this.readModsOff == null || this.readStatVec == null || mods.Address == IntPtr.Zero)
            {
                return stats;
            }

            try
            {
                if (this.readModsOff.Invoke(this.handle, new object[] { mods.Address }) is not ModsOffsets data)
                {
                    return stats;
                }

                if (this.readStatVec.Invoke(this.handle, new object[] { data.Details0.StatsFromMods }) is not StatArrayStruct[] rows)
                {
                    return stats;
                }

                foreach (var row in rows)
                {
                    stats[(GameStats)row.key] = row.value;
                }
            }
            catch
            {
            }

            return stats;
        }

        private int ReadQuality(Item item)
        {
            if (this.readInt == null ||
                CompAddrs?.GetValue(item) is not ConcurrentDictionary<string, IntPtr> dict ||
                !dict.TryGetValue("Quality", out var addr) ||
                addr == IntPtr.Zero)
            {
                return 0;
            }

            try
            {
                return this.ReadInt(addr + QualityOffsets.ValueOffset);
            }
            catch
            {
                return 0;
            }
        }

        internal static int ParseWaystoneTier(string name, string path, string internalName)
        {
            foreach (var text in new[] { internalName, path, name })
            {
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var match = WaystoneTierRx.Match(text);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var tier))
                {
                    return tier;
                }
            }

            return 0;
        }

        private static Item? ReadItem(IntPtr addr)
        {
            try
            {
                return Activator.CreateInstance(
                    typeof(Item),
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    null,
                    new object[] { addr },
                    null) as Item;
            }
            catch
            {
                return null;
            }
        }

        private static void LoadMods(string directory)
        {
            OverlayFromItemCatalog();
        }

        private static DateTime loadedExtracted;
        private static DateTime loadedNames;

        private static void OverlayFromItemCatalog()
        {
            ItemCatalog.Touch();
            if (loadedExtracted == ItemCatalog.ExtractedUtc &&
                loadedNames == ItemCatalog.NamesUtc &&
                Mods.Length > 0)
            {
                return;
            }

            loadedExtracted = ItemCatalog.ExtractedUtc;
            loadedNames = ItemCatalog.NamesUtc;
            var named = new List<ModInfo>();
            var ways = new List<ModInfo>();
            foreach (var row in ItemCatalog.SnapshotMods())
            {
                if (string.IsNullOrEmpty(row.Id) ||
                    row.Id.Contains("Implicit", StringComparison.Ordinal) ||
                    string.IsNullOrEmpty(row.English))
                {
                    continue;
                }

                var info = new ModInfo(
                    row.Id,
                    row.English,
                    string.IsNullOrEmpty(row.ZhCn) ? row.English : row.ZhCn,
                    string.IsNullOrEmpty(row.ZhTw) ? row.English : row.ZhTw);
                if (row.Id.StartsWith("Tower", StringComparison.Ordinal))
                {
                    named.Add(info);
                }
                else if (IsLiveWaystone(row))
                {
                    ways.Add(info);
                }
            }

            Mods = CollapseLabels(CollapseFamilies(named));
            WayCatalog = CollapseFamilies(ways);
            WayMods = CollapseLabels(WayCatalog);

            var tablets = new List<ModInfo>();
            foreach (var row in ItemCatalog.ItemsWherePathContains("/TowerAugment/"))
            {
                if (string.IsNullOrEmpty(row.InternalName) || string.IsNullOrEmpty(row.English))
                {
                    continue;
                }

                tablets.Add(new ModInfo(
                    row.InternalName,
                    row.English,
                    string.IsNullOrEmpty(row.ZhCn) ? row.English : row.ZhCn,
                    string.IsNullOrEmpty(row.ZhTw) ? row.English : row.ZhTw));
            }

            Tablets = tablets.ToArray();
        }

        private static string PickName(string en, string zhcn, string zhtw, int language, bool overlayZhHant, bool overlayZh) =>
            language switch
            {
                1 => en,
                2 => zhcn,
                3 => zhtw,
                _ => overlayZhHant ? zhtw : overlayZh ? zhcn : en,
            };

        private static bool IsLiveWaystone(CatalogMod row)
        {
            var id = row.Id;
            if (string.IsNullOrEmpty(id) ||
                !id.StartsWith("Map", StringComparison.Ordinal) ||
                string.IsNullOrEmpty(row.English) ||
                row.English.Contains('{'))
            {
                return false;
            }

            if (row.Domain is 10 or 11)
            {
                return true;
            }

            if (row.Domain != 0)
            {
                return false;
            }

            if (!id.StartsWith("MapMonster", StringComparison.Ordinal) &&
                !id.StartsWith("MapPlayer", StringComparison.Ordinal) &&
                !id.StartsWith("MapSpread", StringComparison.Ordinal))
            {
                return false;
            }

            if (LegacyWayId.IsMatch(id) ||
                id.Contains("AdditionalPack", StringComparison.Ordinal) ||
                id.Contains("Lethal", StringComparison.Ordinal) ||
                id.Contains("NoProjectile", StringComparison.Ordinal))
            {
                return false;
            }

            return !row.English.Contains("increased Quantity of Items found in Map", StringComparison.OrdinalIgnoreCase) &&
                   !row.ZhCn.Contains("地图内找到的物品数量", StringComparison.Ordinal) &&
                   !row.ZhTw.Contains("地圖內找到的物品數量", StringComparison.Ordinal);
        }

        private static void CheckLiveWay()
        {
            var live = new CatalogMod { Id = "MapMonsterDamageAsFire", English = "Monsters deal % of Damage as Extra Fire", Domain = 10 };
            var suffix = new CatalogMod { Id = "MapPlayerRecoveryRate", English = "Players have less Recovery Rate", Domain = 11 };
            var qty = new CatalogMod { Id = "MapDroppedItemQuantityIncrease", English = "% increased Quantity of Items found in Map", Domain = 10 };
            var delve = new CatalogMod { Id = "MapMonsterChainDelve", English = "chain", Domain = 23 };
            var oldLive = new CatalogMod { Id = "MapMonsterDamageAsFire", English = "Monsters deal % of Damage as Extra Fire" };
            var oldQty = new CatalogMod { Id = "MapDroppedItemQuantityIncrease", English = "% increased Quantity of Items found in Map" };
            if (!IsLiveWaystone(live) ||
                !IsLiveWaystone(suffix) ||
                !IsLiveWaystone(qty) ||
                IsLiveWaystone(delve) ||
                !IsLiveWaystone(oldLive) ||
                IsLiveWaystone(oldQty))
            {
                throw new InvalidOperationException("live-way");
            }
        }

        private static ModInfo[] CollapseFamilies(List<ModInfo> rows)
        {
            var dest = new List<ModInfo>();
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (string.IsNullOrEmpty(row.Id))
                {
                    continue;
                }

                var family = FamilyId(row.Id);
                if (family.Length == 0)
                {
                    continue;
                }

                var info = row with { Id = family };
                if (!index.TryGetValue(family, out var i))
                {
                    index[family] = dest.Count;
                    dest.Add(info);
                    continue;
                }

                if (BetterPreset(info, dest[i]))
                {
                    dest[i] = info;
                }
            }

            dest.RemoveAll(HasPlaceholder);
            return dest.ToArray();
        }

        private static ModInfo[] CollapseLabels(ModInfo[] rows)
        {
            var dest = new List<ModInfo>();
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                var hit = -1;
                foreach (var key in LabelKeys(row))
                {
                    if (index.TryGetValue(key, out var i))
                    {
                        hit = i;
                        break;
                    }
                }

                if (hit < 0)
                {
                    foreach (var key in LabelKeys(row))
                    {
                        index.TryAdd(key, dest.Count);
                    }

                    dest.Add(row);
                    continue;
                }

                if (BetterPreset(row, dest[hit]))
                {
                    dest[hit] = row;
                }
            }

            return dest.ToArray();
        }

        private static bool SameLabel(ModInfo a, ModInfo b)
        {
            foreach (var left in LabelKeys(a))
            {
                foreach (var right in LabelKeys(b))
                {
                    if (left == right)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static List<string> LabelKeys(ModInfo mod)
        {
            var keys = new List<string>(3);
            AddNormKey(keys, mod.English);
            AddNormKey(keys, mod.ZhCN);
            AddNormKey(keys, mod.ZhTW);
            return keys;
        }

        private static void AddNormKey(List<string> keys, string text)
        {
            var n = NormLabel(text);
            if (n.Length >= 4 && !keys.Contains(n))
            {
                keys.Add(n);
            }
        }

        private static string NormLabel(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '{')
                {
                    while (i + 1 < text.Length && text[i] != '}')
                    {
                        i++;
                    }

                    continue;
                }

                if (c == '(' && IsRoll(text, i, out var close))
                {
                    i = close;
                    continue;
                }

                if (c is >= '0' and <= '9' || char.IsWhiteSpace(c))
                {
                    continue;
                }

                sb.Append(char.ToLowerInvariant(c));
            }

            return sb.ToString();
        }

        private static bool IsRoll(string text, int open, out int close)
        {
            close = open;
            var anyDigit = false;
            for (var i = open + 1; i < text.Length; i++)
            {
                var c = text[i];
                if (c == ')')
                {
                    if (!anyDigit)
                    {
                        return false;
                    }

                    close = i;
                    return true;
                }

                if (c is >= '0' and <= '9')
                {
                    anyDigit = true;
                    continue;
                }

                if (c is ' ' or '—' or '–' or '-' or ',')
                {
                    continue;
                }

                return false;
            }

            return false;
        }

        private static bool HasPlaceholder(ModInfo mod) =>
            mod.English.Contains('{') || mod.ZhCN.Contains('{') || mod.ZhTW.Contains('{');

        private static bool HasRange(ModInfo mod) =>
            mod.English.Contains('—') || mod.ZhCN.Contains('—') || mod.ZhTW.Contains('—');

        private static bool BetterPreset(ModInfo a, ModInfo b)
        {
            var ap = HasPlaceholder(a);
            var bp = HasPlaceholder(b);
            if (ap != bp)
            {
                return !ap;
            }

            var ar = HasRange(a);
            var br = HasRange(b);
            return ar != br ? ar : a.English.Length > b.English.Length;
        }

        private static void CheckCollapse()
        {
            var got = CollapseFamilies(
            [
                new ModInfo("MapQty1", "qty (8)%", "增加(8)%", "增加(8)%"),
                new ModInfo("MapQty2", "qty (12)%", "增加(12)%", "增加(12)%"),
                new ModInfo("MapQty", "{0}% qty", "{0}%", "{0}%"),
                new ModInfo("MapQty3", "qty (8—12)%", "增加(8—12)%", "增加(8—12)%"),
                new ModInfo("MapStun", "cannot be stunned", "不會被暈眩", "不會被暈眩"),
                new ModInfo("MapOnly", "{0}% only", "{0}%", "{0}%"),
            ]);
            if (got.Length != 2 ||
                got[0].Id != "MapQty" ||
                !got[0].English.Contains('—') ||
                got[1].Id != "MapStun")
            {
                throw new InvalidOperationException("collapse");
            }

            var labels = CollapseLabels(
            [
                new ModInfo("MapA", "qty (18)%", "增加(18)%數量", "增加(18)%數量"),
                new ModInfo("MapB", "qty (30)%", "增加(30)%數量", "增加(30)%數量"),
                new ModInfo("MapStun", "cannot be stunned", "不會被暈眩", "不會被暈眩"),
            ]);
            if (labels.Length != 2)
            {
                throw new InvalidOperationException("collapse-label");
            }

            var savedWays = WayMods;
            var savedCat = WayCatalog;
            WayCatalog =
            [
                new ModInfo("MapA", "qty (18)%", "增加(18)%數量", "增加(18)%數量"),
                new ModInfo("MapB", "qty (30)%", "增加(30)%數量", "增加(30)%數量"),
            ];
            WayMods = CollapseLabels(WayCatalog);
            try
            {
                if (!Match(new RuleExpr { Mod = "MapA" }, ["MapB3"]))
                {
                    throw new InvalidOperationException("collapse-match");
                }
            }
            finally
            {
                WayMods = savedWays;
                WayCatalog = savedCat;
            }
        }

        private static List<ModInfo> FilterMods(string query, int kind)
        {
            var q = query.Trim();
            var hits = new List<ModInfo>();
            if (kind != 1)
            {
                AddFiltered(hits, Mods, q);
            }

            if (kind != 0)
            {
                AddFiltered(hits, WayMods, q);
            }

            return hits;
        }

        private static void AddFiltered(List<ModInfo> hits, ModInfo[] rows, string q)
        {
            foreach (var mod in rows)
            {
                if (q.Length == 0 ||
                    Contains(mod.Id, q) ||
                    Contains(mod.English, q) ||
                    Contains(mod.ZhCN, q) ||
                    Contains(mod.ZhTW, q))
                {
                    hits.Add(mod);
                }
            }
        }

        private static bool Contains(string value, string q) =>
            !string.IsNullOrEmpty(value) &&
            !string.IsNullOrEmpty(q) &&
            value.Contains(q, StringComparison.OrdinalIgnoreCase);
    }
}
