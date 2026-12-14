namespace GameOffsets.Objects.Components
{
    using System.Runtime.InteropServices;

    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct QualityOffsets
    {
        public const int ValueOffset = 0x18;
        [FieldOffset(0x00)] public ComponentHeader Header;
        [FieldOffset(ValueOffset)] public int Value;
    }
}
