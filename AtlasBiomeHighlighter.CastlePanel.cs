using System;
using System.Numerics;
using Hexa.NET.ImGui;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private static readonly string[] StoryNames = { "Rathmire", "Morukoa", "Lazarin" };
        private static readonly Vector4 CastleGold = new(1f, .81f, .42f, 1f);
        private static readonly Vector4 CastleMint = new(.42f, .95f, .72f, 1f);
        private static readonly Vector4 CastleGrey = new(.67f, .73f, .8f, 1f);
        private static readonly Vector4 CastleRed = new(1f, .52f, .44f, 1f);
        private readonly ArmyNode[] _story = new ArmyNode[3];
        private int _guidedStory = -1;
        private bool _castleExpanded, _castleDragged;
        private Vector2 _castleDragOffset;
        private bool _anchorLeft;

        private static int StorySlot(string id) => id switch
        {
            "Conquerors_Castle_Ezomyte" => 0,
            "Conquerors_Castle_Karui" => 1,
            "Conquerors_Castle_Maraketh" => 2,
            _ => -1
        };

        private static string StoryStatus(ArmyNode node) => node switch
        {
            null => "Unknown",
            { Completed: true } => "Completed",
            { Locked: true } => "Locked",
            { Traversable: true } => "Available",
            _ => "Blocked"
        };

        private void IndexStory()
        {
            Array.Clear(_story);
            foreach (var n in _armyList)
                if (n.StoryIndex >= 0) _story[n.StoryIndex] = n;
            if (_guidedStory >= 0 && (_story[_guidedStory] == null ||
                (Settings.HideCompletedCastles.Value && _story[_guidedStory].Completed))) _guidedStory = -1;
        }

        // Anchor by the right edge so opening the panel leaves the handle under the cursor.
        private static Vector2 CastleOrigin(float right, float bottom, Vector2 size, float inset, float top) =>
            new(Math.Max(0, right - size.X - Math.Max(0, inset)), Math.Clamp(top, 0, Math.Max(0, bottom - size.Y)));

        // Place the default handle next to the top-left Atlas controls.
        // Manual placement keeps the original right-inset coordinate system.
        private static Vector2 DefaultCastleHandle(float screenWidth, float screenHeight, float button)
        {
            float scale = Math.Clamp(screenHeight / 1440f, .65f, 2.5f);
            return new(Math.Min(MathF.Round(124f * scale), Math.Max(0, screenWidth - button)),
                Math.Max(0, MathF.Round(29f * scale - button * .5f)));
        }

        private void RenderCastlePanel()
        {
            float line = ImGui.GetTextLineHeightWithSpacing();
            float font = ImGui.GetFontSize();
            bool expanded = _castleExpanded;
            bool factions = expanded && Settings.ShowFactionOverview.Value;
            if (factions) UpdateFactionTable();
            int rows = 0, available = 0;
            foreach (var n in _story)
            {
                if (n?.Completed == true && Settings.HideCompletedCastles.Value) continue;
                if (StoryStatus(n) == "Available") available++;
                rows++;
            }
            float button = Math.Max(30, MathF.Ceiling(font * 1.85f));
            float width = expanded ? MathF.Ceiling(Math.Max(298f, font * 20.5f)) : button;
            int extraLines = factions ? (_totals == null ? 3 : 6) : 0;
            float height = expanded ? button + (Math.Max(1, rows) + 1 + extraLines) * line + 16 : button;
            var size = new Vector2(width, height);
            if (width > _atlasClipRight || height > _atlasClipBottom)
            {
                if (expanded) _castleExpanded = false;
                return;
            }
            bool useDefault = !Settings.CastlePanelMoved;
            var home = DefaultCastleHandle(_atlasClipRight, _currentRenderDisplaySize.Y, button);
            float inset = useDefault ? _atlasClipRight - home.X - button : Settings.CastlePanelRight.Value;
            var pos = CastleOrigin(_atlasClipRight, _atlasClipBottom, size,
                inset, useDefault ? home.Y : Settings.CastlePanelTop.Value);
            float handleX = Math.Max(0, _atlasClipRight - inset - button);
            if (!expanded || useDefault) _anchorLeft = useDefault || handleX < Math.Max(298f, font * 20.5f) - button;
            if (expanded && _anchorLeft) pos.X = Math.Min(handleX, _atlasClipRight - width);
            _castlePanelBounds = new Vector4(pos.X, pos.Y, pos.X + width, pos.Y + height);
            ImGui.SetNextWindowPos(pos, ImGuiCond.Always);
            ImGui.SetNextWindowSize(size, ImGuiCond.Always);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(1, 1));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6f);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(.04f, .059f, .08f, .97f));
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(.68f, .54f, .3f, .85f));
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove |
                ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing |
                ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoScrollWithMouse;
            bool visible = ImGui.Begin("###ABHCastlePanel", flags);
            try
            {
                if (!visible) return;
                var dl = ImGui.GetWindowDrawList();
                var start = ImGui.GetWindowPos();
                ImGui.SetCursorPos(Vector2.Zero);
                bool clicked = ImGui.InvisibleButton("##CastleHandle", new Vector2(width, button));
                var mouse = ImGui.GetIO().MousePos;
                if (ImGui.IsItemActivated())
                {
                    _castleDragged = false;
                    _castleDragOffset = mouse - start;
                }
                if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                {
                    _castleDragged = true;
                    var point = mouse - _castleDragOffset;
                    float left = Math.Clamp(point.X, 0, _atlasClipRight - width);
                    Settings.CastlePanelMoved = true;
                    Settings.CastlePanelRight.Value = (int)(_atlasClipRight - left - (_anchorLeft ? button : width));
                    Settings.CastlePanelTop.Value = (int)Math.Clamp(point.Y, 0, _atlasClipBottom - height);
                }
                if (clicked && !_castleDragged)
                {
                    _castleExpanded = !expanded;
                    if (_castleExpanded) { _armyRefresh = true; _pollLeagueAt = 0; }
                }
                bool hover = ImGui.IsItemHovered();
                if (!ImGui.IsItemActive()) _castleDragged = false;
                if (hover && !_castleDragged) ImGui.SetTooltip("Conquerors   /   Click to toggle, drag to move");
                uint tint = ImGui.GetColorU32(hover ? CastleMint : CastleGold);
                Vector2 c = start + new Vector2(_anchorLeft ? button / 2 : width - button / 2, button / 2);
                float rise = expanded ? -3 : 3;
                dl.AddLine(c + new Vector2(-6, -rise), c + new Vector2(0, rise), tint, 2.2f);
                dl.AddLine(c + new Vector2(0, rise), c + new Vector2(6, -rise), tint, 2.2f);
                if (!expanded) return;
                dl.AddText(start + new Vector2(_anchorLeft ? button + 4 : 11, (button - font) / 2), tint, "CONQUERORS");
                dl.AddLine(start + new Vector2(10, button), start + new Vector2(width - 10, button),
                    ImGui.GetColorU32(new Vector4(.75f, .59f, .31f, .55f)), 1f);
                float y = button + 7;
                void Text(float x, Vector4 colour, string label) =>
                    dl.AddText(start + new Vector2(x, y), ImGui.GetColorU32(colour), label);
                Text(11, CastleGold, "Story castles");
                bool pending = _armyCursor >= 0 && _story[0] == null && _story[1] == null && _story[2] == null;
                Text(width * .55f, pending ? CastleGrey : CastleMint, pending ? "Loading..." : $"{available}/3 available");
                y += line;
                if (rows == 0) Text(11, CastleGrey, "All castles completed");
                for (int i = 0; i < _story.Length; i++)
                {
                    var n = _story[i];
                    if (n?.Completed == true && Settings.HideCompletedCastles.Value) continue;
                    bool selected = i == _guidedStory;
                    bool hot = false;
                    if (n != null)
                    {
                        ImGui.SetCursorPos(new Vector2(6, y - 1));
                        if (ImGui.InvisibleButton(StoryNames[i], new Vector2(width - 12, line)))
                        {
                            _guidedStory = selected ? -1 : i;
                            _armyTarget = null;
                            _guidedSite = null;
                        }
                        hot = ImGui.IsItemHovered();
                        if (hot) ImGui.SetTooltip($"{n.Name}  {n.Coord}  /  Toggle guide");
                    }
                    var state = StoryStatus(n);
                    Text(11, selected || hot ? CastleGold : CastleGrey, selected ? "> " + StoryNames[i] : StoryNames[i]);
                    Text(width * .55f, state == "Available" ? CastleMint : CastleGrey, state);
                    y += line;
                }
                if (rows == 0) y += line;
                if (!factions) return;
                y += line * .45f;
                Text(11, CastleGold, "Faction");
                Text(width * .41f, CastleGrey, "Held");
                Text(width * .57f, CastleGrey, "Rarity");
                Text(width * .80f, CastleGrey, "Diff");
                y += line;
                if (_totals == null)
                {
                    Text(11, CastleGrey, _factionError ?? (_factionRequest != null ? "Updating..." :
                        string.IsNullOrEmpty(_league) ? "Waiting for league" : "League unavailable"));
                    return;
                }
                void Faction(string name, int count, int? previous)
                {
                    int? diff = count - previous;
                    Text(11, CastleGrey, name);
                    Text(width * .41f, Vector4.One, count.ToString());
                    Text(width * .57f, CastleGold, $"+{count}%");
                    Text(width * .80f, diff > 0 ? CastleMint : diff < 0 ? CastleRed : CastleGrey,
                        diff?.ToString("+0;-0;0") ?? "--");
                    y += line;
                }
                Faction("Ezomyte", _totals.Ezomyte, _previousTotals?.Ezomyte);
                Faction("Karui", _totals.Karui, _previousTotals?.Karui);
                Faction("Maraketh", _totals.Maraketh, _previousTotals?.Maraketh);
                string updated = _totals.Updated?.ToLocalTime().ToString("HH:mm") ?? "--";
                Text(11, _factionError == null ? CastleGrey : CastleRed, _factionError == null
                    ? $"Held {_totals.Total}   /   Data {updated}" : $"Stale {updated}   /   {_factionError}");
            }
            finally
            {
                ImGui.End();
                ImGui.PopStyleColor(2);
                ImGui.PopStyleVar(3);
            }
        }
    }
}
