namespace GameOffsets.Objects.Components
{
    using System.Runtime.InteropServices;

    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct ToggleableOffsets
    {
        public const int FlagsOffset = 0x18;
        public const byte EnabledMask = 0x01;
        [FieldOffset(0x00)] public ComponentHeader Header;
        [FieldOffset(FlagsOffset)] public byte Flags;
    }
}
