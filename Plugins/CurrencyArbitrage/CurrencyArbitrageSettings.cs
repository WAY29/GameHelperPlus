namespace CurrencyArbitrage
{
    using GameHelper.Plugin;

    public sealed class CurrencyArbitrageSettings : IPSettings
    {
        public bool ShowOverlay = true;
        public bool ShowDebugWindow;
        public bool AnalysisEnabled = true;
        public float OverlayScale = 1f;
    }
}
