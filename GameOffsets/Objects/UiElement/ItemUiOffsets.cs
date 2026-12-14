namespace GameOffsets.Objects.UiElement
{
    using System;
    using System.Runtime.InteropServices;
    using GameOffsets.Natives;

    // Child indices are relative to RightPanel for inventory, LeftPanel for stash,
    // and the active tab for the individual grid layouts.
    public static class ItemUiPaths
    {
        public static readonly int[] Inventory = { 5, 36 };
        public static readonly int[][] StashFrames = { [2, 0, 0, 0], [2] };
        public static readonly int[][] StashTabs = { [2, 0, 0, 0, 1, 1], [2, 0, 0, 0, 0, 1, 1] };
        public static readonly int[] NormalGrid = { 0, 0 };
        public static readonly int[] FlatGrid = { 0 };
        public static readonly int[] WaystoneTiers = { 0, 1 };
        public static readonly int[] FragmentPages = { 0, 0, 0, 1 };
        public static readonly int[] FragmentGrid = { 0, 0 };
        public const int WaystoneTierCount = 16;
        public const int FragmentPageCount = 6;
    }

    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct StashTabContainerOffsets
    {
        // A candidate can be the container itself or hold a pointer to it.
        public const int ContainerPtrOff = 0x458;
        public const int TabsOffset = 0x358;
        public const int VisibleIndexOffset = 0x370;
        public const int EntryStride = 0x90;
        public const int EntryInventoryOffset = 0x80;
        [FieldOffset(TabsOffset)] public StdVector StashTabs;
        [FieldOffset(VisibleIndexOffset)] public int VisibleIndex;

        public static int TabCount(IntPtr first, IntPtr last, int visibleIndex)
        {
            var span = last.ToInt64() - first.ToInt64();
            if (first == IntPtr.Zero || span <= 0 || span % EntryStride != 0)
                return 0;

            var count = span / EntryStride;
            return count <= 400 && visibleIndex >= 0 && visibleIndex < count ? (int)count : 0;
        }
    }

    public static class ReforgeUiPaths
    {
        public const int PanelIndex = 113;
        public static readonly int[] Row = { 3, 1 };
        public static readonly int[] ButtonParent = [.. Row, 0, 0];
        public static readonly int[] Button = [.. ButtonParent, 1];
        public static readonly int[] ButtonText = [.. ButtonParent, 0];
        public static readonly int[] OutputParent = [.. Row, 1];
        public static readonly int[] Output = [.. OutputParent, 0];
        public static readonly int[] InnerWell = { 0 };
    }

    public static class CurrencyExchangeUiOffsets
    {
        public const int UserRatioIndex = 12;
        public const int BookFirstRow = 6;
        public const int BookRowStride = 2;
        public const int BookCompetitiveStart = 18;
    }
}
