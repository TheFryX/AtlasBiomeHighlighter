using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Numerics;
using ExileCore2.PoEMemory.Elements.AtlasElements;
using ExileCore2.Shared.Enums;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private enum ArmyKind { None, Castle, Guards, Burning, Bonus, Outpost }

        private sealed record ArmyNode(
            (int x, int y) Coord, ArmyKind Kind, string Name, string Tag,
            int Steps, int Power, int Cost, bool Locked, bool Completed, bool Attempted, int? Remaining,
            int StoryIndex = -1, bool Traversable = false)
        {
            private static string StockLabel(int steps, int? remaining) =>
                steps < 0 ? "Locked" : steps > 0 ? $"+{steps}" :
                remaining switch { > 0 => "Ready", 0 => "Empty", _ => "Check" };

            public string Title { get; } = Kind == ArmyKind.Outpost
                ? StockLabel(Steps, Remaining) + " - " + Name
                : Name;

            public string Summary { get; } = Kind == ArmyKind.Outpost
                ? $"{StockLabel(Steps, Remaining).ToUpperInvariant()}   {Name}   {Tag}"
                : $"{Tag}   {Name}";
        }

        private static string OutpostTag(int power, int cost, int? remaining)
        {
            string stats = power > 0 && cost > 0 ? $"P{power} / {cost}g" : "RECRUIT";
            return remaining is >= 0 ? $"x{remaining}  {stats}" : stats;
        }

        private static int? RemainingRecruits(Dictionary<GameStat, int> stats) =>
            stats != null && stats.TryGetValue(GameStat.MapNumRecruitsRemaining, out int count) && count >= 0
                ? count : null;

        private const int AllOutposts = 7;
        private Dictionary<(int x, int y), ArmyNode> _armyNodes = new();
        private Dictionary<(int x, int y), ArmyNode> _armyNext = new();
        private readonly Dictionary<(int x, int y), int> _armyDistance = new();
        private readonly Queue<(int x, int y)> _armyQueue = new();
        private readonly List<ArmyNode> _armyList = new();
        private readonly List<(int x, int y)> _armyCoords = new();
        private int _armyCursor = -1;
        private bool _armyRefresh;
        private bool _hireWasOpen;
        private long _nextHireCheck;
        private (int x, int y)? _armyTarget;

        private static ArmyKind ArmyAreaKind(string id) => id switch
        {
            "Conquerors_Endgame_Recruit" => ArmyKind.Outpost,
            "Conquerors_Castle_Unclaimed" or "Conquerors_Castle_Maraketh" or
            "Conquerors_Castle_Karui" or "Conquerors_Castle_Ezomyte" or
            "Conquerors_Castle_MarakethPvP" or "Conquerors_Castle_KaruiPvP" or
            "Conquerors_Castle_EzomytePvP" or "Conquerors_Castle_Vampire" => ArmyKind.Castle,
            _ => ArmyKind.None
        };

        // EndgameMapAtlas -> EndgameMaps -> WorldAreas for the Conquerors_Defend pin.
        // CastleAttack content is independent. A defence map may also guard a castle.
        private static bool IsBurningArea(string id) => id is
            "Conquerors_Village_Defence_Endgame" or "Conquerors_WaterTemple_Endgame" or
            "Conquerors_Ziggurat_Endgame" or "Conquerors_Karui_Defence_Endgame";

        private static ArmyKind ResolveBurningKind(ArmyKind kind, string areaId, bool highlightBurning) =>
            highlightBurning && IsBurningArea(areaId) ? ArmyKind.Burning : kind;

        private static ArmyKind ArmyContentKind(string id)
        {
            if (string.IsNullOrEmpty(id) || !id.StartsWith("Conquerors", StringComparison.Ordinal))
                return ArmyKind.None;

            return id switch
            {
                "ConquerorsKaruiCastleAttack" or "ConquerorsEzomyteCastleAttack" or
                "ConquerorsMarakethCastleAttack" => ArmyKind.Guards,
                "ConquerorsKaruiCastle" or "ConquerorsEzomyteCastle" or
                "ConquerorsMarakethCastle" => ArmyKind.Castle,
                _ when id.StartsWith("ConquerorsGeneric", StringComparison.Ordinal) ||
                       id.StartsWith("ConquerorsAdditional", StringComparison.Ordinal) ||
                       id.StartsWith("ConquerorsSpecial", StringComparison.Ordinal) => ArmyKind.Bonus,
                _ => ArmyKind.None
            };
        }

        private void ResetArmyNodes()
        {
            Array.Clear(_story);
            _bestPost = null;
            _guidedStory = -1;
            _armyCoords.Clear();
            _armyNodes.Clear();
            _armyNext.Clear();
            _armyList.Clear();
            _armyDistance.Clear();
            _armyCursor = -1;
            _armyRefresh = false;
            _hireWasOpen = false;
            _nextHireCheck = 0;
            _armyTarget = null;
        }

        // Count extra clears from currently unlocked nodes. Never seed the search
        // from IsActive: even remote locked outposts report that flag.
        private void BuildArmyDistances()
        {
            _armyDistance.Clear();
            _armyQueue.Clear();
            foreach (var coord in _nodeByCoord.Keys)
            {
                if (!_pathGraphNodes.TryGetValue(coord, out var state) || !state.Unlocked || state.Visited)
                    continue;
                _armyDistance[coord] = 0;
                _armyQueue.Enqueue(coord);
            }
            while (_armyQueue.TryDequeue(out var coord))
            {
                int next = _armyDistance[coord] + 1;
                if (next >= AllOutposts || !_neighborsByCoord.TryGetValue(coord, out var neighbors))
                    continue;
                foreach (var other in neighbors)
                    if (_nodeByCoord.ContainsKey(other) && _armyDistance.TryAdd(other, next))
                        _armyQueue.Enqueue(other);
            }
        }

        private bool ResetOnly => Settings.HighlightBurningNodes.Value && Settings.BurningOnly.Value;
        private bool TrackStory => Settings.ShowConquerorsPanel.Value && (_castleExpanded || _guidedStory >= 0);
        private bool ArmyEnabled => Settings.HighlightCastles.Value || Settings.HighlightCastleGuards.Value ||
                                    Settings.HighlightConquerorBonuses.Value || Settings.HighlightOutposts.Value ||
                                    Settings.HighlightBurningNodes.Value;

        private void UpdateArmyNodes(bool graphChanged)
        {
            if (!ArmyEnabled && !TrackStory)
            {
                if (_armyCursor >= 0 || _armyNodes.Count != 0) ResetArmyNodes();
                return;
            }

            // Refresh independently of the visible label cache. Keep the last complete
            // result on screen while reading the new one in small batches.
            // Very short graph refresh intervals must not restart an unfinished pass.
            if (graphChanged) _armyRefresh = true;
            // A purchase need not change the Atlas graph. Refresh after closing Hire
            // without shortening the normal graph refresh interval.
            long now = Environment.TickCount64;
            if (!ResetOnly && Settings.HighlightOutposts.Value && now >= _nextHireCheck)
            {
                _nextHireCheck = now + 150;
                try
                {
                    bool open = GameController.IngameState.IngameUi.WorldMap?.Conquerors?.HireWindow?.IsVisible == true;
                    if (_hireWasOpen && !open) _armyRefresh = true;
                    _hireWasOpen = open;
                }
                catch { /* World map is being replaced. Retry on the next poll. */ }
            }
            if (_armyRefresh && _armyCursor < 0)
            {
                _armyRefresh = false;
                _armyCursor = 0;
                _armyNext.Clear();
                _armyCoords.Clear();
                _armyCoords.AddRange(_nodeByCoord.Keys);
                if (!ResetOnly && Settings.HighlightOutposts.Value) BuildArmyDistances();
            }
            UpdateValueFilter();
            if (_armyCursor < 0) return;

            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 48 && _armyCursor < _armyCoords.Count; i++)
            {
                if (i > 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 0.65) break;
                var coord = _armyCoords[_armyCursor++];
                try
                {
                    if (!_nodeByCoord.TryGetValue(coord, out var node) || node?.Element is not { } element) continue;
                    var result = ReadArmyNode(element, coord);
                    if (result != null) _armyNext[coord] = result;
                }
                catch { /* Atlas UI element expired. Recheck on the next refresh. */ }
            }
            if (_armyCursor < _armyCoords.Count) return;
            _armyCursor = -1;
            (_armyNodes, _armyNext) = (_armyNext, _armyNodes);
            _armyList.Clear();
            _armyList.AddRange(_armyNodes.Values);
            _armyList.Sort(static (a, b) =>
            {
                int order = a.Kind.CompareTo(b.Kind);
                if (order == 0) order = b.Power.CompareTo(a.Power);
                if (order == 0) order = a.Cost.CompareTo(b.Cost);
                return order != 0 ? order : a.Coord.CompareTo(b.Coord);
            });
            IndexStory();
            RankOutposts();
            if (_armyTarget is { } target && ArmyHighlight(target) == null) _armyTarget = null;
        }

        private ArmyNode ReadArmyNode(AtlasPanelNode element, (int x, int y) coord)
        {
            var area = element.Area;
            var idArea = area?.Id;
            var kind = ArmyAreaKind(idArea);
            int story = StorySlot(idArea);
            if (story < 0 && (ResetOnly ? !IsBurningArea(idArea) : !ArmyEnabled)) return null;
            string bonus = null;
            if (!ResetOnly && kind == ArmyKind.None && (Settings.HighlightCastleGuards.Value || Settings.HighlightConquerorBonuses.Value))
            {
                var content = element.Content;
                if (content != null)
                {
                    foreach (var item in content)
                    {
                        var found = ArmyContentKind(item?.Id);
                        if (found == ArmyKind.None) continue;
                        kind = found;
                        if (kind != ArmyKind.Bonus) break;
                        bonus = item.Name;
                    }
                }
            }

            var originalKind = kind;
            kind = ResolveBurningKind(originalKind, idArea, Settings.HighlightBurningNodes.Value);

            if (kind == ArmyKind.None || (kind == ArmyKind.Outpost && !Settings.HighlightOutposts.Value))
                return null;
            string name = area?.Name;
            string tag = kind switch
            {
                ArmyKind.Castle => "CASTLE",
                ArmyKind.Guards => "GUARDS",
                ArmyKind.Burning => originalKind == ArmyKind.Guards && Settings.HighlightCastleGuards.Value && !ResetOnly ? "BURNING - RESET + GUARDS" : "BURNING - RESET",
                ArmyKind.Bonus => string.IsNullOrWhiteSpace(bonus) ? "BONUS" : bonus,
                _ => "RECRUIT"
            };
            bool unlocked = element.IsUnlocked;
            bool visited = element.IsVisited;
            int steps = unlocked ? 0 : _armyDistance.GetValueOrDefault(coord, -1);
            if (!unlocked && steps == 0) steps = -1;
            int power = 0, cost = 0;
            int? remaining = null;
            if (kind == ArmyKind.Outpost)
            {
                try
                {
                    var recruit = element.ConquerorsRecruit;
                    if (recruit != null)
                    {
                        string unit = recruit.Name;
                        string id = recruit.Id;
                        if (!string.IsNullOrWhiteSpace(unit))
                        {
                            if (id?.EndsWith("Elite", StringComparison.Ordinal) == true && id != "Vampire/ChimeraElite") unit += " (Elite)";
                            else if (id?.EndsWith("Veteran", StringComparison.Ordinal) == true) unit += " (Veteran)";
                            name = unit;
                        }
                        power = recruit.TroopType?.Power ?? 0;
                        cost = recruit.Cost;
                    }
                }
                catch { /* Still show the outpost if troop data isn't loaded. */ }
                // Supply belongs to this Atlas node. Identical units can have different stock.
                try { remaining = RemainingRecruits(element.Stats); }
                catch { /* Missing stock must not hide a valid unit or imply zero. */ }
                tag = OutpostTag(power, cost, remaining);
            }
            return new ArmyNode(coord, kind, string.IsNullOrWhiteSpace(name) ? tag : name, tag, steps, power, cost,
                !unlocked, element.IsCompleted, visited && !unlocked, remaining, story, story >= 0 && element.CanTraverse);
        }

        private static bool MatchesArmyFilters(ArmyNode node, AtlasBiomeSettings s)
        {
            if (s.HighlightBurningNodes.Value && s.BurningOnly.Value && node.Kind != ArmyKind.Burning) return false;
            if (node.StoryIndex >= 0 && node.Completed && s.HideCompletedCastles.Value) return false;
            // Conquerors targets have their own reach filter, independent of Hide locked maps.
            if ((node.Completed && s.HideCompletedMaps.Value) || (node.Attempted && s.HideAttemptedMaps.Value)) return false;
            return node.Kind switch
            {
                ArmyKind.Castle => s.HighlightCastles.Value,
                ArmyKind.Guards => s.HighlightCastleGuards.Value,
                ArmyKind.Burning => s.HighlightBurningNodes.Value,
                ArmyKind.Bonus => s.HighlightConquerorBonuses.Value,
                ArmyKind.Outpost => s.HighlightOutposts.Value && node.Remaining != 0 &&
                    (s.OutpostMinUnits.Value == 0 || node.Remaining.GetValueOrDefault() >= s.OutpostMinUnits.Value) &&
                    (string.IsNullOrWhiteSpace(s.OutpostUnitName) || node.Name.Contains(s.OutpostUnitName, StringComparison.OrdinalIgnoreCase)) &&
                    (!node.Locked || s.OutpostMaxSteps.Value == AllOutposts ||
                     (node.Steps > 0 && node.Steps <= s.OutpostMaxSteps.Value)) &&
                    !node.Completed && node.Power >= s.OutpostMinPower.Value &&
                    (s.OutpostMaxCost.Value == 0 || (node.Cost > 0 && node.Cost <= s.OutpostMaxCost.Value)),
                _ => false
            };
        }

        private ArmyNode ArmyHighlight((int x, int y) coord) =>
            _armyNodes.TryGetValue(coord, out var node) && MatchesArmyFilters(node, Settings) ? node : null;

        private Color ArmyColor(ArmyNode node) => node.Kind switch
        {
            ArmyKind.Castle => Settings.CastleColor.Value,
            ArmyKind.Guards => Settings.CastleGuardColor.Value,
            ArmyKind.Burning => Settings.BurningNodeColor.Value,
            ArmyKind.Bonus => Settings.ConquerorBonusColor.Value,
            ArmyKind.Outpost when IsBestPost(node) => Settings.BestValueColor.Value,
            _ => node.Steps == 0 && node.Remaining > 0 ? Settings.OutpostColor.Value : Settings.LockedOutpostColor.Value
        };

        private ArmyNode _bestPost;
        private (int Steps, int Power, int Cost, int Units, string Name, bool HideAttempted, bool Best, bool Enabled, bool Only) _valueFilter;

        private void UpdateValueFilter()
        {
            var s = Settings;
            var filter = (s.OutpostMaxSteps.Value, s.OutpostMinPower.Value, s.OutpostMaxCost.Value,
                s.OutpostMinUnits.Value, s.OutpostUnitName, s.HideAttemptedMaps.Value, s.OutpostBestValue.Value,
                s.HighlightOutposts.Value, ResetOnly);
            if (filter == _valueFilter) return;
            _valueFilter = filter;
            RankOutposts();
        }

        // Restrict recommendations to known stock. Equal ratios across all offers
        // give no meaningful recommendation, so retain normal colours in that case.
        private static bool CanRank(ArmyNode n) => n.Kind == ArmyKind.Outpost && n.Steps == 0 &&
            n.Remaining > 0 && n.Cost > 0 && n.Power > 0;

        private static long CompareEfficiency(ArmyNode a, ArmyNode b) =>
            (long)a.Power * b.Cost - (long)b.Power * a.Cost;

        private static ArmyNode FindBestPost(List<ArmyNode> nodes, AtlasBiomeSettings s)
        {
            ArmyNode best = null;
            bool different = false;
            foreach (var n in nodes)
            {
                if (!CanRank(n) || !MatchesArmyFilters(n, s)) continue;
                if (best == null) { best = n; continue; }
                long diff = CompareEfficiency(n, best);
                if (diff != 0) different = true;
                if (diff > 0) best = n;
            }
            return different ? best : null;
        }

        private void RankOutposts() => _bestPost = Settings.OutpostBestValue.Value
            ? FindBestPost(_armyList, Settings) : null;

        private bool IsBestPost(ArmyNode n) => _bestPost != null && CanRank(n) && CompareEfficiency(n, _bestPost) == 0;

        private void RenderArmyGuide()
        {
            var target = _guidedStory >= 0 && Settings.ShowConquerorsPanel.Value
                ? _story[_guidedStory] : _armyTarget is { } coord ? ArmyHighlight(coord) : null;
            if (target == null || !_nodeByCoord.TryGetValue(target.Coord, out var node) ||
                !TryGetPreferredGuideTargetCenter(node, out var pos)) return;
            var origin = new Vector2(BorderX / 2f, BorderY / 2f);
            if (Vector2.DistanceSquared(origin, pos) <= 100f * 100f)
            {
                DrawPreferredGuideTargetPulse(pos, ArmyColor(target));
                return;
            }
            DrawPreferredGuideArrow(origin, pos, ArmyColor(target), Settings.PreferredGuideThickness.Value,
                Settings.PreferredArrowSize.Value, respectOffscreenSetting: false);
        }
    }
}
