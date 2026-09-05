namespace GameOffsets.Objects.UiElement
{
    using System;
    using System.Runtime.InteropServices;
    using Natives;

    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct UiElementBaseOffset
    {
        // Named offs are the source of truth for plugins that still ReadProcessMemory by offset.
        public const int VtableOff = 0x000;
        public const int SelfOff = 0x008;
        public const int ChildrensPtrOff = 0x010;
        public const int ParentPtrOff = 0x0B8;
        public const int RelativePositionOff = 0x100;
        public const int PositionModifierOff = 0x108;
        public const int LocalScaleMultiplierOff = 0x118;
        public const int StringIdPtrOff = 0x128;
        public const int FlagsOff = 0x168;
        public const int ScaleIndexOff = 0x172;
        public const int UnscaledSizeOff = 0x270;
        public const int BackgroundColorOff = 0x28C;
        // Widget fields not in the base struct. Text: Yokken 0.5.5 (-0x30).
        // ItemPtr: live recover 2026-09-05, 0x4F8-0x18. 0x4A8 is a different field.
        public const int NameWStringOff = 0x360; // was 0x390
        public const int DisplayTextOff = 0x490; // was 0x4C0
        public const int ItemPtrOff = 0x4E0;

        [FieldOffset(VtableOff)] public IntPtr Vtable;
        [FieldOffset(SelfOff)] public IntPtr Self;

        [FieldOffset(ChildrensPtrOff)] public StdVector ChildrensPtr; // both points to same children UiElements.
        // 4 childrens are cached here
        // public StdVector ChildrensPtr; // both points to same children UiElements.
        // 4 childrens are cached here

        [FieldOffset(PositionModifierOff)] public StdTuple2D<float> PositionModifier;
        // Following Ptr is basically pointing to InGameState+0xXXX.
        // No idea what InGameState+0xXXX is pointing to
        // [FieldOffset(0x0C0)] public IntPtr UnknownPtr;

        [FieldOffset(ParentPtrOff)] public IntPtr ParentPtr; // UiElement.
        [FieldOffset(RelativePositionOff)] public StdTuple2D<float> RelativePosition; // variable
        [FieldOffset(LocalScaleMultiplierOff)] public float LocalScaleMultiplier;
        [FieldOffset(ScaleIndexOff)] public byte ScaleIndex; // root = 3, child of root = 3 and first child of that child = 2

        [FieldOffset(StringIdPtrOff)] public StdWString StringIdPtr;
        // TODO: 0x08 byte gap....not sure what's there
        // [FieldOffset(0x108)] public float Scale; // !!do not use this!!, this scale provided by game is wrong.
        [FieldOffset(FlagsOff)] public uint Flags; // variable

        [FieldOffset(UnscaledSizeOff)] public StdTuple2D<float> UnscaledSize; // variable

        // public uint BorderColor; // BackgroundColor - 0x04
        [FieldOffset(BackgroundColorOff)] public uint BackgroundColor;
    }

    public static class UiElementBaseFuncs
    {
        private const int SHOULD_MODIFY_BINARY_POS = 0x0A;
        private const int IS_VISIBLE_BINARY_POS = 0x0B;

        /// <summary>
        ///     This value is extracted from GGPK -> Metadata -> UI -> UISettings.xml
        /// </summary>
        public static readonly StdTuple2D<double> BaseResolution = new(2560, 1600);

        public static Func<uint, bool> IsVisibleChecker = param =>
        {
            return Util.isBitSetUint(param, IS_VISIBLE_BINARY_POS);
        };

        public static Func<uint, bool> ShouldModifyPos = param =>
        {
            return Util.isBitSetUint(param, SHOULD_MODIFY_BINARY_POS);
        };
    }
}
