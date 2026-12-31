using System;
using System.Numerics;
using Hexa.NET.ImGui;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private Vector4 _castlePanelBounds;
        private static readonly Vector4 SitePink = new(1f, .43f, .77f, 1f);

        private static Vector2 SitePanelOrigin(Vector2 viewport, Vector2 size, float handle, Vector4 castle)
        {
            var home = DefaultCastleHandle(viewport.X, viewport.Y, handle);
            float maxX = Math.Max(0, viewport.X - size.X);
            float maxY = Math.Max(0, viewport.Y - size.Y);
            var pos = new Vector2(Math.Min(home.X + handle + 5, maxX), Math.Min(home.Y, maxY));
            if (castle.Z <= castle.X || castle.W <= castle.Y || pos.X >= castle.Z + 5 ||
                pos.X + size.X + 5 <= castle.X || pos.Y >= castle.W + 5 || pos.Y + size.Y + 5 <= castle.Y)
                return pos;

            if (castle.Z + 5 <= maxX) pos.X = castle.Z + 5;
            else if (castle.X >= size.X + 5) pos.X = castle.X - size.X - 5;
            else pos.Y = Math.Min(maxY, castle.W + 5);
            return pos;
        }

        private void RenderPlayerSitePanel()
        {
            float font = ImGui.GetFontSize();
            float handle = Math.Max(30, MathF.Ceiling(font * 1.85f));
            var viewport = new Vector2(_atlasClipRight, _atlasClipBottom);
            float width = Math.Min(viewport.X, MathF.Ceiling(Math.Max(430f, font * 31f)));
            float line = ImGui.GetFrameHeightWithSpacing();
            bool expanded = _sitesExpanded;
            int lines = _siteRows.Count == 0 ? 1 : Math.Min(7, _siteRows.Count) + 1;
            var size = expanded
                ? new Vector2(width, Math.Min(viewport.Y, handle + lines * line + 16))
                : new Vector2(handle);
            if (size.X < handle || size.Y < handle || viewport.X < handle || viewport.Y < handle) return;
            var pos = SitePanelOrigin(viewport, size, handle, _castlePanelBounds);
            ImGui.SetNextWindowPos(pos, ImGuiCond.Always);
            ImGui.SetNextWindowSize(size, ImGuiCond.Always);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6f);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(.07f, .045f, .08f, .97f));
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(.88f, .34f, .64f, .85f));
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove |
                ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing |
                ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoScrollWithMouse;
            bool visible = ImGui.Begin("###ABHPlayerSites", flags);
            try
            {
                if (!visible) return;
                var dl = ImGui.GetWindowDrawList();
                var start = ImGui.GetWindowPos();
                ImGui.SetCursorPos(Vector2.Zero);
                if (ImGui.InvisibleButton("##SiteHandle", new Vector2(size.X, handle)))
                    _sitesExpanded = !expanded;
                bool hover = ImGui.IsItemHovered();
                if (hover) ImGui.SetTooltip("Player Hideouts   /   Click to toggle");
                uint tint = ImGui.GetColorU32(hover ? Vector4.One : SitePink);
                Vector2 c = start + new Vector2(handle / 2);
                float rise = expanded ? -3 : 3;
                dl.AddLine(c + new Vector2(-6, -rise), c + new Vector2(0, rise), tint, 2.2f);
                dl.AddLine(c + new Vector2(0, rise), c + new Vector2(6, -rise), tint, 2.2f);
                if (!expanded) return;
                string count = !_sitesReady ? "..." : _siteRows.Count.ToString();
                dl.AddText(start + new Vector2(handle + 4, (handle - font) / 2), tint,
                    $"PLAYER HIDEOUTS  /  {count}" + (_sitePartial ? "  (partial)" : ""));
                dl.AddLine(start + new Vector2(9, handle), start + new Vector2(width - 9, handle), tint, 1);
                ImGui.SetCursorPos(new Vector2(9, handle + 6));
                if (_siteRows.Count == 0)
                {
                    ImGui.TextDisabled(!_sitesReady ? "Reading Atlas..." : _sitePartial ?
                        "Some nodes could not be read." : "No Player Hideouts reported by ExileCore.");
                    return;
                }
                RenderSiteTable(new Vector2(Math.Max(1, width - 18), Math.Max(1, size.Y - handle - 10)), font);
            }
            finally
            {
                ImGui.End();
                ImGui.PopStyleColor(2);
                ImGui.PopStyleVar(3);
            }
        }

        private void RenderSiteTable(Vector2 size, float font)
        {
            const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY |
                ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings;
            if (!ImGui.BeginTable("##PlayerHideoutRows", 5, flags, size)) return;
            try
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Atlas", ImGuiTableColumnFlags.WidthFixed, font * 6f);
                ImGui.TableSetupColumn("Reward", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("State", ImGuiTableColumnFlags.WidthFixed, font * 5.7f);
                ImGui.TableSetupColumn("Guide", ImGuiTableColumnFlags.WidthFixed, font * 3.8f);
                ImGui.TableSetupColumn("Jump", ImGuiTableColumnFlags.WidthFixed, font * 3.4f);
                ImGui.TableHeadersRow();
                foreach (var site in _siteRows)
                {
                    var (x, y) = site.Coord;
                    bool selected = _guidedSite == site.Coord;
                    ImGui.PushID(x);
                    ImGui.PushID(y);
                    try
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        bool toggle = ImGui.Selectable($"{x}, {y}", selected);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(site.Badge);
                        if (ImGui.IsItemHovered())
                        {
                            ImGui.BeginTooltip();
                            ImGui.TextUnformatted(site.Badge);
                            ImGui.EndTooltip();
                        }
                        ImGui.TableNextColumn();
                        ImGui.TextColored(site.Completed || site.Inert || site.Locked ? CastleGrey : CastleMint, site.Status);
                        ImGui.TableNextColumn();
                        if (ImGui.SmallButton(selected ? "Clear" : "Guide") || toggle)
                        {
                            _guidedStory = -1;
                            _armyTarget = null;
                            _guidedSite = selected ? null : site.Coord;
                        }
                        ImGui.TableNextColumn();
                        if (!Settings.WaypointJumpEnabled.Value) ImGui.TextDisabled("Off");
                        else if (ImGui.SmallButton("Jump"))
                            QueueWaypointJumpToCoord(x, y);
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Settings.WaypointJumpEnabled.Value
                            ? "Center the Atlas on this hideout." : "Enable waypoint Jump first.");
                    }
                    finally { ImGui.PopID(); ImGui.PopID(); }
                }
            }
            finally { ImGui.EndTable(); }
        }
    }
}
