namespace StashUtilityPlus
{
    using System.Collections.Generic;
    using System.Numerics;
    using GameHelper.Plugin;

    public sealed class RuleExpr
    {
        public string Mod = string.Empty;
        /// <summary>Empty = affix condition. Else a waystone stat id.</summary>
        public string Stat = string.Empty;
        public bool Not;
        public bool All = true;
        public int? CountMin;
        public int? CountMax;
        public List<RuleExpr> Items = new();
    }

    public sealed class HighlightRule
    {
        public string Name = "新规则";
        public bool Enabled = true;
        /// <summary>0 tablet, 1 waystone, 2 generic.</summary>
        public int Kind;
        public RuleExpr When = new();
        /// <summary>Empty = all tablet types.</summary>
        public List<string> TabletTypes = new();
        /// <summary>0 border, 1 TL, 2 TR, 3 BL, 4 BR.</summary>
        public int Action;
        public Vector4 Color = new(0f, 0.85f, 1f, 1f);
        public float Thickness = 3f;
        public float ArrowSize = 20f;
    }

    public sealed class StashUtilityPlusSettings : IPSettings
    {
        /// <summary>0 overlay, 1 English, 2 zh-CN, 3 zh-Hant.</summary>
        public int AffixLanguage;
        /// <summary>Mod reread interval while a generic rule is enabled. 0 = every frame.</summary>
        public int GenericScanMs = 500;
        public List<HighlightRule> Rules = new();
    }
}
