using GameOffsets.Natives;
using GameOffsets.Objects.UiElement;
using System;
using System.Runtime.InteropServices;

namespace Atlas
{
    /// <summary>
    ///     Struct UiElement — thin wrapper over UiElementBaseOffset with helpers to walk
    ///     children and reinterpret a child as an AtlasNode.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Pack = 1)]
    public struct UiElement
    {
        [FieldOffset(0x000)] public UiElementBaseOffset UiElementBase;

        private static readonly Func<uint, bool> IsVisibleBit = UiElementBaseFuncs.IsVisibleChecker;
        private const int MaxChildren = 10000;

        private static int CountFromSnapshot(in StdVector vector)
        {
            if (vector.First == IntPtr.Zero || vector.Last == IntPtr.Zero)
                return 0;

            long bytes = vector.Last.ToInt64() - vector.First.ToInt64();
            if (bytes <= 0)
                return 0;

            int stride = IntPtr.Size;
            if ((bytes % stride) != 0)
                return 0;

            long count = bytes / stride;
            if (count <= 0 || count > MaxChildren)
                return 0;

            return (int)count;
        }

        public readonly int Length
        {
            get
            {
                var vector = UiElementBase.ChildrensPtr;
                return CountFromSnapshot(vector);
            }
        }

        public readonly bool IsVisible => IsVisibleBit(UiElementBase.Flags);

        public readonly UiElement GetChild(int index)
        {
            var address = GetChildAddress(index);
            return address == IntPtr.Zero ? default : Atlas.Read<UiElement>(address);
        }

        public readonly IntPtr GetChildAddress(int index)
        {
            var vector = UiElementBase.ChildrensPtr;
            int count = CountFromSnapshot(in vector);
            if ((uint)index >= (uint)count)
                return IntPtr.Zero;

            int stride = IntPtr.Size;
            var slot = IntPtr.Add(vector.First, index * stride);

            return Atlas.Read<IntPtr>(slot);
        }

        public readonly AtlasNode GetAtlasNode(int index)
        {
            var address = GetChildAddress(index);
            return address == IntPtr.Zero ? default : AtlasNode.Load(address);
        }

        public readonly uint Flags => UiElementBase.Flags;
    }

    /// <summary>
    ///     Snapshot of an endgame atlas node. In PoE2 1.0 the map data is inline in the widget.
    /// </summary>
    public struct AtlasNode
    {
        public IntPtr Address;
        public UiElementBaseOffset UiElementBase;
        public string MapId;
        public byte BiomeId;
        public AtlasNodeState State;
        public StdTuple2D<int> GridPosition;

        public readonly bool IsAccessible => State == AtlasNodeState.AccessibleNow || State == AtlasNodeState.CompletedBase;
        public readonly bool IsNotAccessible => !IsAccessible;
        public readonly bool IsCompleted => State == AtlasNodeState.CompletedBase;
        public static bool IsFailedAttempt => false;

        /// <summary>
        ///     The map identifier — currently the internal MapId (e.g. "MapBurialBog"). The
        ///     player-facing display name with spaces lives in a localization layer not reachable
        ///     from the atlas-node UI tree; joining with maps.json by MapId yields it.
        /// </summary>
        public readonly string MapName => MapId ?? string.Empty;

        private const byte AccessibleBit = 0x01;      // bit 0 = unlocked / accessible (also set on completed)
        private const byte CompletedBit = 0x02;       // bit 1 = completed at least once

        public static AtlasNode Load(IntPtr nodeAddr)
        {
            var node = new AtlasNode { Address = nodeAddr };
            if (nodeAddr == IntPtr.Zero)
                return node;

            node.UiElementBase = Atlas.Read<UiElementBaseOffset>(nodeAddr);

            node.GridPosition = Atlas.Read<StdTuple2D<int>>(nodeAddr + AtlasNodeOffsets.GridPositionOffset);
            var b = nodeAddr + AtlasNodeOffsets.DataOffset;
            node.BiomeId = Atlas.Read<byte>(b + AtlasNodeDataOffsets.BiomeIdOffset);

            // Both node states come from the status byte, each bit found via Research's
            // --status-scan (bit-scan over labelled nodes for the bit that perfectly separates the
            // groups — avoids the per-sample overfit that sank earlier guesses):
            //   bit 0x02 (completed)  : 11 known-completed vs 27 not — sole separating bit.
            //   bit 0x01 (accessible) : 2 accessible vs 14 not — sole separating bit; set on
            //                           accessible AND completed nodes.
            // Accessible-bit replaces the old "lock (B+0x2DC) == -1" test, which missed Breach-
            // region nodes (gated in-game yet lock != -1, so they wrongly showed as accessible).
            // TODO: a "failed" state exists (accessible map the player failed) — sample it to see
            // whether another bit of this byte encodes it.
            byte status = Atlas.Read<byte>(b + AtlasNodeDataOffsets.StatusBitsOffset);
            bool completed = (status & CompletedBit) != 0;
            bool accessible = (status & AccessibleBit) != 0;

            var c = Atlas.Read<IntPtr>(b + AtlasNodeDataOffsets.MapDataOffset);
            if (c != IntPtr.Zero)
            {
                // wrapper +0x00 → wstring header; header +0x00 → null-terminated UTF-16 buffer
                var hdr = Atlas.Read<IntPtr>(c);
                if (hdr != IntPtr.Zero)
                {
                    var buf = Atlas.Read<IntPtr>(hdr);
                    if (buf != IntPtr.Zero)
                        node.MapId = Atlas.ReadWideString(buf, 64);
                }
            }

            // Completed takes priority (a finished map reads as completed even though its
            // accessible bit is also set); then accessible → AccessibleNow; else not accessible.
            node.State = completed
                ? AtlasNodeState.CompletedBase
                : accessible
                    ? AtlasNodeState.AccessibleNow
                    : AtlasNodeState.None;

            return node;
        }
    }

    /// <summary>
    ///     Enum AtlasNodeState — encodes the three observable states a node can have on the
    ///     endgame atlas overlay.
    /// </summary>
    [Flags]
    public enum AtlasNodeState : ushort
    {
        /// <summary>Not unlocked yet (path not cleared, behind a quest / gate).</summary>
        None                = 0x0000,

        /// <summary>Unlocked but not completed.</summary>
        AccessibleNow       = 0x0001,

        /// <summary>Completed at least once.</summary>
        CompletedBase       = 0x0002,

        /// <summary>Attempted and failed — map can no longer be re-run (impassable for routing).</summary>
        Failed              = 0x0004,
    }
}
