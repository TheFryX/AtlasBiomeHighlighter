using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using ExileCore2.PoEMemory.Elements.AtlasElements;
using Hexa.NET.ImGui;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private sealed record PlayerSite((int x, int y) Coord, bool Inert, bool Locked, bool Completed, bool Attempted, string Reward)
        {
            public string Badge => Inert ? "Inactive" : Reward.Length == 0 ? "Unknown" : Reward;
            public string Status => Completed ? "Completed" : Inert ? "Inactive" : Attempted ? "Attempted" : Locked ? "Locked" : "Unlocked";
        }

        private Dictionary<(int x, int y), PlayerSite> _playerSites = new();
        private Dictionary<(int x, int y), PlayerSite> _pendingSites = new();
        private readonly List<(int x, int y)> _siteKeys = new();
        private int _siteIndex = -1;
        private readonly List<PlayerSite> _siteRows = new();
        private bool _siteRefresh = true, _sitesReady, _sitesExpanded, _siteReadFailed, _sitePartial;
        private (int x, int y)? _guidedSite;

        private void ResetPlayerSites()
        {
            _playerSites.Clear();
            _pendingSites.Clear();
            _siteKeys.Clear();
            _siteRows.Clear();
            _sitesReady = _siteReadFailed = _sitePartial = false;
            _siteIndex = -1;
            _siteRefresh = true;
            _guidedSite = null;
        }

        // Do not match ordinary claimable hideouts or PlayerSubmittedHideoutMod on other maps.
        private static bool IsPlayerSiteId(string id) =>
            string.Equals(id, "PlayerAtlasHideout", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(id, "PlayerAtlasHideoutInert", StringComparison.OrdinalIgnoreCase);

        private static bool IsPlayerSiteIcon(string id) =>
            string.Equals(id, "PlayerSubmittedHideout", StringComparison.OrdinalIgnoreCase);

        private static PlayerSite ReadPlayerSite(AtlasPanelNode element, (int x, int y) coord)
        {
            string id = element.Area?.Id;
            bool known = IsPlayerSiteId(id);
            if (!known)
            {
                var mapped = element.Map?.Area?.Id;
                if (IsPlayerSiteId(mapped))
                {
                    id = mapped;
                    known = true;
                }
            }

            // An icon alone is not evidence that a reward has been revealed.
            if (!known && element.HideoutReward?.Id is { Length: > 0 } && element.ContentIdentity is { } icons)
            {
                foreach (var icon in icons)
                {
                    if (!IsPlayerSiteIcon(icon?.Id)) continue;
                    known = true;
                    break;
                }
            }
            if (!known) return null;
            bool inert = string.Equals(id, "PlayerAtlasHideoutInert", StringComparison.OrdinalIgnoreCase);
            string reward = "";
            if (!inert)
            {
                try { reward = element.HideoutReward?.Reward?.Trim() ?? ""; }
                catch { /* The reward record can load later than the area. */ }
            }
            bool locked = !element.IsUnlocked;
            return new PlayerSite(coord, inert, locked, element.IsCompleted, locked && element.IsVisited, reward);
        }

        private void UpdatePlayerSites(bool graphChanged)
        {
            if (!Settings.HighlightPlayerHideouts.Value)
            {
                if (_siteIndex >= 0 || _sitesReady) ResetPlayerSites();
                _sitesExpanded = false;
                return;
            }

            if (!Settings.ShowPlayerHideoutPanel.Value) _sitesExpanded = false;
            if (graphChanged) _siteRefresh = true;
            if (_siteIndex < 0 && _siteRefresh && _nodeByCoord.Count > 0)
            {
                _siteKeys.Clear();
                _siteKeys.AddRange(_nodeByCoord.Keys);
                _siteIndex = 0;
                _siteReadFailed = false;
                _siteRefresh = false;
                _pendingSites.Clear();
            }
            if (_siteIndex < 0) return;

            // Scan loaded coordinates independently of viewport, zoom, labels and lock filters.
            long start = Stopwatch.GetTimestamp();
            for (int n = 0; n < 48 && _siteIndex < _siteKeys.Count; n++)
            {
                if (n != 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 0.45) break;
                var coord = _siteKeys[_siteIndex++];
                try
                {
                    if (!_nodeByCoord.TryGetValue(coord, out var nd) || nd?.Element is not { } element)
                    {
                        _siteReadFailed = true;
                        continue;
                    }
                    var result = ReadPlayerSite(element, coord);
                    if (result != null) _pendingSites[coord] = result;
                }
                catch
                {
                    // A temporarily unreadable node must not cancel a selected guide.
                    _siteReadFailed = true;
                    if (_playerSites.TryGetValue(coord, out var previous)) _pendingSites[coord] = previous;
                }
            }
            if (_siteIndex < _siteKeys.Count) return;

            (_playerSites, _pendingSites) = (_pendingSites, _playerSites);
            _sitesReady = true;
            _sitePartial = _siteReadFailed;
            _siteRows.Clear();
            _siteRows.AddRange(_playerSites.Values);
            _siteRows.Sort(static (a, b) => a.Coord.CompareTo(b.Coord));
            _siteIndex = -1;
            if (_guidedSite is { } selected && !_playerSites.ContainsKey(selected)) _guidedSite = null;
        }

        private PlayerSite SiteAt((int x, int y) coord) =>
            Settings.HighlightPlayerHideouts.Value && !ResetOnly && _playerSites.TryGetValue(coord, out var site)
                ? site : null;

        private void DrawPlayerSiteSettings(AtlasBiomeSettings s)
        {
            DrawHighlightRow("Player Hideouts", s.HighlightPlayerHideouts.Value, v => s.HighlightPlayerHideouts.Value = v,
                "PlayerHideout", s.PlayerHideoutColor.Value, c => s.PlayerHideoutColor.Value = c);
            if (!s.HighlightPlayerHideouts.Value) return;
            ImGui.Indent();
            ArmySwitch("Show Player Hideout panel", s.ShowPlayerHideoutPanel);
            if (s.ShowPlayerHideoutPanel.Value)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Reset position##PlayerHideoutPanel"))
                    ResetSitePanelPosition();
                ImGui.TextDisabled("Drag the pink arrow or panel header to move it. Click to toggle.");
            }
            ArmySwitch("Guide to off-screen Player Hideouts", s.PlayerHideoutArrows);
            if (_guidedSite.HasValue && ImGui.SmallButton("Clear hideout guide")) _guidedSite = null;
            ImGui.Unindent();
        }

        private void RenderPlayerSiteGuides()
        {
            if (!Settings.HighlightPlayerHideouts.Value || ResetOnly || _playerSites.Count == 0 ||
                _guidedStory >= 0 || _armyTarget.HasValue) return;
            var origin = new Vector2(BorderX / 2f, BorderY / 2f);
            var color = Settings.PlayerHideoutColor.Value;
            foreach (var site in _playerSites.Values)
            {
                bool selected = _guidedSite == site.Coord;
                if (!selected && (_guidedSite.HasValue || !Settings.PlayerHideoutArrows.Value || site.Inert ||
                    (site.Completed && Settings.HideCompletedMaps.Value) || (site.Attempted && Settings.HideAttemptedMaps.Value))) continue;
                Vector2 pos;
                try
                {
                    if (!_nodeByCoord.TryGetValue(site.Coord, out var node) ||
                        !TryGetPreferredGuideTargetCenter(node, out pos) || !float.IsFinite(pos.X) || !float.IsFinite(pos.Y)) continue;
                }
                catch { continue; } // A map can disappear while the Atlas is being rebuilt.
                if (!selected && InAtlasView(pos)) continue;
                if (Vector2.DistanceSquared(origin, pos) <= 100f * 100f)
                    DrawPreferredGuideTargetPulse(pos, color);
                else
                    DrawPreferredGuideArrow(origin, pos, color, Settings.PreferredGuideThickness.Value,
                        Settings.PreferredArrowSize.Value, respectOffscreenSetting: false);
            }
        }
    }
}
