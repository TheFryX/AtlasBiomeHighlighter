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
        private enum ArmyKind { None, Castle, Guards, Bonus, Outpost }

        private sealed record ArmyNode(
            (int x, int y) Coord, ArmyKind Kind, string Name, string Tag,
            int Steps, int Power, int Cost, bool Locked, bool Completed, bool Attempted)
        {
            public string Title { get; } = Kind == ArmyKind.Outpost
                ? (Steps == 0 ? "Ready" : Steps < 0 ? "Locked" : $"+{Steps}") + " - " + Name
                : Name;

            public string Summary { get; } = Kind == ArmyKind.Outpost
                ? $"{(Steps == 0 ? "READY" : Steps < 0 ? "LOCKED" : $"+{Steps}")}   {Name}   {Tag}"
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
            _armyCoords.Clear();
            _armyNodes.Clear();
            _armyNext.Clear();
            _armyList.Clear();
            _armyDistance.Clear();
            _armyCursor = -1;
            _armyRefresh = false;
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

        private bool ArmyEnabled => Settings.HighlightCastles.Value || Settings.HighlightCastleGuards.Value ||
                                    Settings.HighlightConquerorBonuses.Value || Settings.HighlightOutposts.Value;

        private void UpdateArmyNodes(bool graphChanged)
        {
            if (!ArmyEnabled)
            {
                if (_armyCursor >= 0 || _armyNodes.Count != 0) ResetArmyNodes();
                return;
            }

            // Refresh independently of the visible label cache. Keep the last complete
            // result on screen while reading the new one in small batches.
            // Very short graph refresh intervals must not restart an unfinished pass.
            if (graphChanged) _armyRefresh = true;
            if (_armyRefresh && _armyCursor < 0)
            {
                _armyRefresh = false;
                _armyCursor = 0;
                _armyNext.Clear();
                _armyCoords.Clear();
                _armyCoords.AddRange(_nodeByCoord.Keys);
                if (Settings.HighlightOutposts.Value) BuildArmyDistances();
            }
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
            if (_armyTarget.HasValue && !_armyNodes.ContainsKey(_armyTarget.Value)) _armyTarget = null;
        }

        private ArmyNode ReadArmyNode(AtlasPanelNode element, (int x, int y) coord)
        {
            var area = element.Area;
            var kind = ArmyAreaKind(area?.Id);
            string bonus = null;
            if (kind == ArmyKind.None && (Settings.HighlightCastleGuards.Value || Settings.HighlightConquerorBonuses.Value))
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

            if (kind == ArmyKind.None || (kind == ArmyKind.Outpost && !Settings.HighlightOutposts.Value))
                return null;
            string name = area?.Name;
            string tag = kind switch
            {
                ArmyKind.Castle => "CASTLE",
                ArmyKind.Guards => "GUARDS",
                ArmyKind.Bonus => string.IsNullOrWhiteSpace(bonus) ? "BONUS" : bonus,
                _ => "RECRUIT"
            };
            bool unlocked = element.IsUnlocked;
            bool visited = element.IsVisited;
            int steps = unlocked ? 0 : _armyDistance.GetValueOrDefault(coord, -1);
            if (!unlocked && steps == 0) steps = -1;
            int power = 0, cost = 0;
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
                int? remaining = null;
                try { remaining = RemainingRecruits(element.Stats); }
                catch { /* Missing stock must not hide a valid unit or imply zero. */ }
                tag = OutpostTag(power, cost, remaining);
            }
            return new ArmyNode(coord, kind, string.IsNullOrWhiteSpace(name) ? tag : name, tag, steps, power, cost,
                !unlocked, element.IsCompleted, visited && !unlocked);
        }

        private static bool MatchesArmyFilters(ArmyNode node, AtlasBiomeSettings s)
        {
            // Conquerors targets have their own reach filter, independent of Hide locked maps.
            if ((node.Completed && s.HideCompletedMaps.Value) || (node.Attempted && s.HideAttemptedMaps.Value)) return false;
            return node.Kind switch
            {
                ArmyKind.Castle => s.HighlightCastles.Value,
                ArmyKind.Guards => s.HighlightCastleGuards.Value,
                ArmyKind.Bonus => s.HighlightConquerorBonuses.Value,
                ArmyKind.Outpost => s.HighlightOutposts.Value &&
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
            ArmyKind.Bonus => Settings.ConquerorBonusColor.Value,
            _ => node.Steps == 0 ? Settings.OutpostColor.Value : Settings.LockedOutpostColor.Value
        };

        private void RenderArmyGuide()
        {
            if (_armyTarget is not { } coord || ArmyHighlight(coord) is not { } target ||
                !_nodeByCoord.TryGetValue(coord, out var node) ||
                !TryGetPreferredGuideTargetCenter(node, out var pos)) return;
            var origin = new Vector2(BorderX / 2f, BorderY / 2f);
            if (Vector2.DistanceSquared(origin, pos) <= 100f * 100f)
            {
                DrawPreferredGuideTargetPulse(pos, ArmyColor(target));
                return;
            }
            DrawPreferredGuideArrow(origin, pos, ArmyColor(target), Settings.PreferredGuideThickness.Value,
                Settings.PreferredArrowSize.Value);
        }
    }
}
