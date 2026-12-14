// <copyright file="WorldAreaDat.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.RemoteObjects.FilesStructures
{
    using System;
    using GameOffsets.Objects.FilesStructures;
    using ImGuiNET;
    using States;

    /// <summary>
    ///     Points to a row in WorldArea.dat file.
    /// </summary>
    public class WorldAreaDat : RemoteObjectBase
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="WorldAreaDat" /> class.
        /// </summary>
        /// <param name="address">address of the remote memory object.</param>
        internal WorldAreaDat(IntPtr address)
            : base(address) { }

        /// <summary>
        ///     Gets the Area Id string.
        /// </summary>
        public string Id { get; private set; } = string.Empty;

        /// <summary>
        ///     Gets the Area name.
        ///     The value is same as in <see cref="AreaLoadingState.CurrentAreaName" />.
        /// </summary>
        public string Name { get; private set; } = string.Empty;

        /// <summary>
        ///     Gets the area Act number.
        /// </summary>
        public int Act { get; private set; }

        /// <summary>
        ///     Gets a value indicating whether the area is town or not.
        /// </summary>
        public bool IsTown { get; private set; }

        /// <summary>
        ///     Gets a value indicating whether area is hideout or not.
        /// </summary>
        public bool IsHideout { get; private set; }

        /// <summary>
        ///     Gets a value indicating whether player is in Battle Royale or not.
        /// </summary>
        public bool IsBattleRoyale { get; private set; }

        /// <summary>
        ///     Gets a value indicating whether area has a waypoint or not.
        /// </summary>
        public bool HasWaypoint { get; private set; }

        /// <summary>
        ///     Converts the <see cref="WorldAreaDat" /> class data to ImGui.
        /// </summary>
        internal override void ToImGui()
        {
            base.ToImGui();
            ImGui.Text($"Id: {this.Id}");
            ImGui.Text($"Name: {this.Name}");
            ImGui.Text($"Is Town: {this.IsTown}");
            ImGui.Text($"Is Hideout: {this.IsHideout}");
            ImGui.Text($"Is BattleRoyale: {this.IsBattleRoyale}");
            ImGui.Text($"Has Waypoint: {this.HasWaypoint}");
        }

        /// <inheritdoc />
        protected override void CleanUpData()
        {
            this.Id = string.Empty;
            this.Name = string.Empty;
            this.Act = 0x00;
            this.IsTown = false;
            this.IsHideout = false;
            this.IsBattleRoyale = false;
            this.HasWaypoint = false;
        }

        /// <summary>
        ///     True when <paramref name="id" /> looks like a WorldAreas row id
        ///     (HideoutCanal, MapHiddenGrotto, G1_1), not a dat path or other garbage.
        /// </summary>
        internal static bool IsWorldAreaId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length < 3 || id.Length > 80)
            {
                return false;
            }

            if (id.IndexOfAny(['/', '\\', '.', ' ']) >= 0)
            {
                return false;
            }

            if (id[0] is < 'A' or > 'Z')
            {
                return false;
            }

            foreach (var ch in id)
            {
                if (ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')
                {
                    continue;
                }

                return false;
            }

            return true;
        }

        /// <inheritdoc />
        protected override void UpdateData(bool hasAddressChanged)
        {
            var reader = Core.Process.Handle;
            var data = reader.ReadMemory<WorldAreaDatOffsets>(this.Address);
            var id = reader.ReadUnicodeString(data.IdPtr);
            var name = reader.ReadUnicodeString(data.NamePtr);
            if (!IsWorldAreaId(id))
            {
                if (hasAddressChanged)
                {
                    Console.WriteLine(
                        $"[WorldAreaDat] rejected row 0x{this.Address.ToInt64():X} id='{id}' name='{name}'");
                }

                this.CleanUpData();
                return;
            }

            this.Id = id;
            this.Name = name;
            this.Act = data.Act;
            this.IsTown = data.IsTown || this.Id == "HeistHub" || this.Id == "KalguuranSettlersLeague";
            this.HasWaypoint = data.HasWaypoint || this.Id == "HeistHub";
            this.IsHideout = this.Id.Contains("Hideout", StringComparison.OrdinalIgnoreCase) &&
                             !this.Id.Contains("Map", StringComparison.OrdinalIgnoreCase);
            this.IsBattleRoyale = this.Id.Contains("exileroyale", StringComparison.OrdinalIgnoreCase);
        }
    }
}