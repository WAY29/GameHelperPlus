namespace GameOffsets.Objects.States.InGameState
{
    using System;
    using System.Runtime.InteropServices;
    using Natives;

    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct ServerDataOffsets
    {
        // Layout not consumed yet; keep the recovered location without guessing its type.
        public const int AreaMarkersOffset = 0x21C8;
        public const int PlayerServerDataPtrOff = 0x48;
        [FieldOffset(PlayerServerDataPtrOff)] public StdVector PlayerServerDataPtr;
    }
    
    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct ServerDataStructure
    {
        public const int WornMtxSlotsOffset = 0x7B50;
        [FieldOffset(0x320)] public StdVector PlayerInventories; // InventoryArrayStruct
    }

    // Server records are distinct from the UI tab entries. The vector and add flag
    // are located by matching the visible tab names, not by assuming a fixed slot.
    public static class ServerStashTabOffsets
    {
        public const int EntrySize = 104;
        public const int ObjectScanStart = 0x2E0;
        public const int ObjectScanEnd = 0x360;
        public const int VectorScanStart = 0x80;
        public const int VectorScanEnd = 0x580;
        public const int FlagsScanStart = 0x20;
        public const uint CanAddMask = 2;
    }

    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct InventoryArrayStruct
    {
        [FieldOffset(0x00)] public int InventoryId;
        [FieldOffset(0x04)] public int PAD_0;
        [FieldOffset(0x08)] public IntPtr InventoryPtr0; // InventoryStruct
        [FieldOffset(0x10)] public IntPtr InventoryPtr1; // this points to 0x10 bytes before InventoryPtr0
    }
}
