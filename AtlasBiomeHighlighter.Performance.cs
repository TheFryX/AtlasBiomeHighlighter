using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using ExileCore2.PoEMemory.Elements.AtlasElements;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        
        private List<NodeRenderInfo> _visibleNodeInfos = new(256);

        
        
        private List<AtlasNodeDescription> _visibleNodesNext = new(256);
        private List<NodeRenderInfo> _visibleNodeInfosNext = new(256);
        private Dictionary<(int x, int y), NodeStatus> _statusByCoordNext = new(1024);
        private int _visibleCacheBuildIndex;
        private int _visibleCacheBuildAtlasLength = -1;
        private bool _visibleCacheBuildInProgress;
        private bool _skippedEmptyVisiblePass;
        private const int VisibleCacheBuildBudgetPerTick = 96;
        private const double VisibleCacheBuildTimeBudgetMs = 1.75;
        private const int VisibleCacheLowLatencyBuildBudgetPerTick = 512;
        private const double VisibleCacheLowLatencyTimeBudgetMs = 1.75;

        private readonly Dictionary<(int x, int y), DeliriumStatusCacheEntry> _deliriumStatusByCoordinate = new(1024);
        private const int DeliriumStatusRefreshMs = 5_000;
        private const int DeliriumStatusCacheMaxEntries = 8_192;

        private readonly struct DeliriumStatusCacheEntry
        {
            public DeliriumStatusCacheEntry(long elementAddress, bool hasDelirium, int percent, long refreshedAtMs)
            {
                ElementAddress = elementAddress;
                HasDelirium = hasDelirium;
                Percent = percent;
                RefreshedAtMs = refreshedAtMs;
            }

            public long ElementAddress { get; }
            public bool HasDelirium { get; }
            public int Percent { get; }
            public long RefreshedAtMs { get; }
        }

        
        private Dictionary<(int x, int y), NodeStatus> _statusByCoord = new(1024);

        
        
        
        private readonly List<ConnectionRenderSegment> _visibleConnectionSegments = new(768);

        private readonly struct ConnectionRenderSegment
        {
            public ConnectionRenderSegment(
                AtlasNodeDescription source,
                AtlasNodeDescription target,
                bool sourceUnlocked,
                bool targetUnlocked,
                bool sourceVisited,
                bool targetVisited)
            {
                Source = source;
                Target = target;
                SourceUnlocked = sourceUnlocked;
                TargetUnlocked = targetUnlocked;
                SourceVisited = sourceVisited;
                TargetVisited = targetVisited;
            }

            public AtlasNodeDescription Source { get; }
            public AtlasNodeDescription Target { get; }
            public bool SourceUnlocked { get; }
            public bool TargetUnlocked { get; }
            public bool SourceVisited { get; }
            public bool TargetVisited { get; }
        }

        private readonly struct NodeStatus
        {
            public NodeStatus(bool unlocked, bool visited, bool completed)
            {
                Unlocked = unlocked;
                Visited = visited;
                Completed = completed;
            }

            public bool Unlocked { get; }
            public bool Visited { get; }
            public bool Completed { get; }
        }

        private readonly struct NodeRenderInfo
        {
            public NodeRenderInfo(
                AtlasNodeDescription node,
                (int x, int y) coordinate,
                Biome biome,
                string biomeDisplay,
                Utility.SpecialFlags specialFlags,
                bool completed,
                bool attempted,
                bool locked,
                bool visited,
                bool unlocked,
                string? mapName,
                string? uniqueName,
                string nameToken,
                string idToken,
                string[] mechanicNames,
                string[] mechanicTokens,
                bool hasDelirium,
                int deliriumPercent,
                string? towerName,
                AreaBonus? bonus)
            {
                Node = node;
                Coordinate = coordinate;
                Biome = biome;
                BiomeDisplay = biomeDisplay;
                SpecialFlags = specialFlags;
                Completed = completed;
                Attempted = attempted;
                Locked = locked;
                Visited = visited;
                Unlocked = unlocked;
                MapName = mapName;
                UniqueName = uniqueName;
                NameToken = nameToken;
                IdToken = idToken;
                MechanicNames = mechanicNames ?? Array.Empty<string>();
                MechanicTokens = mechanicTokens ?? Array.Empty<string>();
                HasDelirium = hasDelirium;
                DeliriumPercent = deliriumPercent;
                TowerName = towerName;
                Bonus = bonus;
            }

            public AtlasNodeDescription Node { get; }
            public (int x, int y) Coordinate { get; }
            public Biome Biome { get; }
            public string BiomeDisplay { get; }
            public Utility.SpecialFlags SpecialFlags { get; }
            public bool Completed { get; }
            public bool Attempted { get; }
            public bool Locked { get; }
            public bool Visited { get; }
            public bool Unlocked { get; }
            public string? MapName { get; }
            public string? UniqueName { get; }
            public string NameToken { get; }
            public string IdToken { get; }
            public string[] MechanicNames { get; }
            public string[] MechanicTokens { get; }
            public bool HasDelirium { get; }
            public int DeliriumPercent { get; }
            public string? TowerName { get; }
            public AreaBonus? Bonus { get; }
        }

        
        
        
        
        
        
        private AtlasNodeDescription _motionAnchor;
        private Vector2 _motionCenter;
        private long _movingUntil;
        private long _lastMotionSample;
        private Vector2 _preloadAhead;
        private const int EdgeReadLimit = 80;
        private int _edgeCursor;
        private readonly HashSet<(int x, int y)> _edgeChecked = new(128);
        private readonly Dictionary<AtlasNodeDescription, CachedAtlasInfo> _recentAtlasInfo =
            new(512, ReferenceEqualityComparer.Instance);
        private readonly record struct CachedAtlasInfo(NodeRenderInfo Info, long ReadAtMs, bool Mechanics, bool Delirium, bool Bonuses, bool Towers);

        private bool TrackAtlasMotion(long now)
        {
            // Use one existing UI node, even when Rumours are disabled. Keep
            // sampling briefly after a stop to catch the last new screen edge.
            if (_motionAnchor == null || !TryGetRawNodeCenter(_motionAnchor, out var center))
            {
                _motionAnchor = _visibleNodes.Count > 0
                    ? _visibleNodes[_visibleNodes.Count / 2]
                    : _atlasNodes.Length > 0 ? _atlasNodes[_atlasNodes.Length / 2] : null;
                _preloadAhead = Vector2.Zero;
                if (_motionAnchor != null && !TryGetRawNodeCenter(_motionAnchor, out _motionCenter))
                    _motionAnchor = null;
            }
            else
            {
                var delta = center - _motionCenter;
                if (delta.LengthSquared() >= 1f)
                {
                    _movingUntil = now + 250;
                    // If the nodes move left, the next maps enter from the right.
                    // Look ahead at most a quarter screen, with no extra work at rest.
                    var limit = new Vector2(BorderX, BorderY) * 0.25f;
                    var ahead = -delta * (100f / Math.Max(1L, now - _lastMotionSample));
                    _preloadAhead = Vector2.Clamp(ahead, -limit, limit);
                }
                _motionCenter = center;
            }
            _lastMotionSample = now;
            if (now >= _movingUntil)
                _preloadAhead = Vector2.Zero;
            return now < _movingUntil;
        }

        private bool RebuildVisibleCaches()
        {
            if (_atlasNodes.Length == 0)
            {
                _visibleNodes.Clear();
                _visibleNodeInfos.Clear();
                _statusByCoord.Clear();
                _visibleConnectionSegments.Clear();
                ResetVisibleCacheBuild();
                return true;
            }

            if (!_visibleCacheBuildInProgress || _visibleCacheBuildAtlasLength != _atlasNodes.Length)
            {
                _visibleNodesNext.Clear();
                _visibleNodeInfosNext.Clear();
                _statusByCoordNext.Clear();
                _visibleCacheBuildIndex = 0;
                _visibleCacheBuildAtlasLength = _atlasNodes.Length;
                _visibleCacheBuildInProgress = true;
            }

            bool lowLatencyLabels = IsLowLatencyVisibleCacheEnabled();
            int buildBudget = lowLatencyLabels
                ? VisibleCacheLowLatencyBuildBudgetPerTick
                : VisibleCacheBuildBudgetPerTick;
            double timeBudgetMs = lowLatencyLabels
                ? VisibleCacheLowLatencyTimeBudgetMs
                : VisibleCacheBuildTimeBudgetMs;
            const int timeSliceMask = 3;
            bool needMechanicInfo =
                HasAnyMechanicHighlightEnabled() ||
                (Settings.HighlightPreferredMaps.Value && _preferredMechanicTokensExact.Count != 0);

            long now = Environment.TickCount64;
            bool moving = now < _movingUntil;
            bool needDelirium = Settings.ModernLabelCards.Value && Settings.ShowDeliriumStatus.Value;
            bool needBonus = Settings.ShowAreaBonuses.Value && Settings.ShowLabels.Value;
            bool needTowers = HasAnyTowerHighlightEnabled();
            long buildStartTimestamp = Stopwatch.GetTimestamp();
            int processed = 0;
            int i = _visibleCacheBuildIndex;

            // Look just beyond the current set on every drag tick, even when the
            // main pass has already scanned that part of the node array. Share
            // the tick budget and reserve time for unconnected nodes and jumps.
            if (moving && lowLatencyLabels && _neighborsByCoord.Count != 0)
            {
                _edgeChecked.Clear();
                int count = _visibleNodeInfos.Count;
                for (int n = 0; n < count && processed < EdgeReadLimit; n++)
                {
                    if (Stopwatch.GetElapsedTime(buildStartTimestamp).TotalMilliseconds >= timeBudgetMs * .32)
                        break;
                    if (_edgeCursor >= count) _edgeCursor = 0;
                    var coord = _visibleNodeInfos[_edgeCursor++].Coordinate;
                    if (!_neighborsByCoord.TryGetValue(coord, out var adjacent)) continue;
                    foreach (var key in adjacent)
                    {
                        if (_statusByCoord.ContainsKey(key) || !_edgeChecked.Add(key) ||
                            !_nodeByCoord.TryGetValue(key, out var neighbor)) continue;
                        processed++;
                        Visit(neighbor);
                        if (processed >= EdgeReadLimit || Stopwatch.GetElapsedTime(buildStartTimestamp).TotalMilliseconds >= timeBudgetMs * .32)
                            break;
                    }
                }
            }

            // Advance the main cursor at least once even after a slow edge read.
            while (i < _atlasNodes.Length && processed < buildBudget)
            {
                bool readMetadata = Visit(_atlasNodes[i++]);
                processed++;
                if ((readMetadata || (processed & timeSliceMask) == 0) &&
                    Stopwatch.GetElapsedTime(buildStartTimestamp).TotalMilliseconds >= timeBudgetMs)
                    break;
            }

            bool Visit(AtlasNodeDescription nd)
            {
                bool readMetadata = false;
                if (IsInVisibleCacheRange(nd, lowLatencyLabels))
                {
                    // Positions stay live. The graph and quest progress invalidate
                    // metadata separately. Retry incomplete map names on the next pass.
                    if (_recentAtlasInfo.TryGetValue(nd, out var cached) &&
                        now - cached.ReadAtMs < (moving ? 4500 : 2500) &&
                        cached.Mechanics == needMechanicInfo && cached.Delirium == needDelirium &&
                        cached.Bonuses == needBonus && cached.Towers == needTowers &&
                        !string.IsNullOrEmpty(cached.Info.MapName))
                    {
                        StageVisibleNode(cached.Info, moving || lowLatencyLabels);
                    }
                    else
                    {
                        readMetadata = true;
                        var info = ReadVisibleNode(nd, needMechanicInfo, needDelirium, needTowers);
                        _recentAtlasInfo[nd] = new CachedAtlasInfo(info, now, needMechanicInfo, needDelirium, needBonus, needTowers);
                        StageVisibleNode(info, moving || lowLatencyLabels);
                    }
                }

                return readMetadata;
            }

            _visibleCacheBuildIndex = i;
            if (_visibleCacheBuildIndex < _atlasNodes.Length)
                return false;

            // A node checked early can move back on screen before the last slice.
            // Keep it only if the most recent render saw it and the graph still
            // points at the very same node. Never carry metadata across a refresh.
            if (lowLatencyLabels && now - _lastAtlasFrameMs < 120)
            {
                foreach (var info in _visibleNodeInfos)
                    if (!_statusByCoordNext.ContainsKey(info.Coordinate) &&
                        _lastRawCenters.ContainsKey(info.Coordinate) &&
                        _recentAtlasInfo.ContainsKey(info.Node) &&
                        _nodeByCoord.TryGetValue(info.Coordinate, out var live) && ReferenceEquals(live, info.Node))
                        StageVisibleNode(info, false);
            }

            if (_visibleNodeInfosNext.Count == 0 && _visibleNodeInfos.Count != 0 && !_skippedEmptyVisiblePass)
            {
                _skippedEmptyVisiblePass = true;
                ResetVisibleCacheBuild();
                return false;
            }

            _skippedEmptyVisiblePass = false;
            PublishVisibleCaches();
            ResetVisibleCacheBuild();
            return true;
        }

        private void StageVisibleNode(NodeRenderInfo info, bool publishArrival)
        {
            var status = new NodeStatus(info.Unlocked, info.Visited, info.Completed);
            if (!_statusByCoordNext.TryAdd(info.Coordinate, status))
                return;
            _visibleNodesNext.Add(info.Node);
            _visibleNodeInfosNext.Add(info);

            // Publish only new arrivals immediately. Old entries are retired
            // atomically at the end of the pass, so a partial scan cannot flicker.
            if (publishArrival && _statusByCoord.TryAdd(info.Coordinate, status))
            {
                _visibleNodes.Add(info.Node);
                _visibleNodeInfos.Add(info);
            }
        }

        // Only retain immutable label data across graph refreshes. Do not retain
        // Core wrappers, screen positions, bonuses, mechanics or route state here.
        private readonly record struct LabelIdentity(string AreaId, bool Visited, bool Unlocked, bool Completed, bool Cleansed);
        private readonly record struct LabelData(LabelIdentity Key, long ReadAt, Biome Biome, Utility.SpecialFlags Flags,
            string Name, string Unique, string NameToken, string IdToken);
        private readonly Dictionary<(int x, int y), LabelData> _labelData = new(512);

        private LabelData GetLabelData(AtlasNodeDescription nd, (int x,int y) coord, bool visited, bool unlocked, bool completed)
        {
            long now = Environment.TickCount64;
            LabelIdentity key = default;
            try
            {
                var element = nd.Element;
                key = new(element.Area?.Id, visited, unlocked, completed, element.IsCleansed);
            }
            catch { }
            bool valid = !string.IsNullOrEmpty(key.AreaId);
            if (valid && _labelData.TryGetValue(coord, out var cached) &&
                cached.Key == key && now - cached.ReadAt < 30000) return cached;
            var biome = Utility.TryGetBiome(nd);
            var sflags = Utility.TryGetSpecialFlags(nd);

            string? mapName = null;
            string nameToken = string.Empty;
            if (Utility.TryGetAnyMapName(nd, sflags, out var mn) && !string.IsNullOrWhiteSpace(mn))
            {
                mapName = mn;
                nameToken = Utility.NormalizeToken(mn);
            }

            string idToken = string.Empty;
            if (Utility.TryGetNodeId(nd, out var nodeId) && !string.IsNullOrWhiteSpace(nodeId))
                idToken = Utility.NormalizeToken(nodeId);

            string? uniqueName = null;
            if ((sflags & Utility.SpecialFlags.UniqueMap) != 0 && Utility.TryGetUniqueNameFromId(nd, out var un) && !string.IsNullOrWhiteSpace(un))
                uniqueName = un;

            var data = new LabelData(key, now, biome, sflags, mapName, uniqueName, nameToken, idToken);
            if (valid && !string.IsNullOrWhiteSpace(mapName)) _labelData[coord] = data;
            return data;
        }

        private NodeRenderInfo ReadVisibleNode(AtlasNodeDescription nd, bool needMechanicInfo, bool needDelirium, bool needTowers)
        {
            bool unlocked = Utility.TryIsUnlocked(nd, out var uu) && uu;
            bool visited = Utility.TryIsVisited(nd, out var vv) && vv;
            bool completed = Utility.IsMapCompleted(nd);
            var c = nd.Coordinate;
            var label = GetLabelData(nd, (c.X, c.Y), visited, unlocked, completed);
            bool attempted = Utility.IsMapAttempted(nd);
            bool locked = Utility.IsMapLocked(nd);

            string[] mechanicArray = Array.Empty<string>();
            string[] mechanicTokenArray = Array.Empty<string>();
            bool hasDelirium = false;
            int deliriumPercent = 0;
            if (needDelirium)
                hasDelirium = TryGetCachedDeliriumStatus(nd, out deliriumPercent);

            if (needMechanicInfo)
            {
                var mechanics = GetNodeMechanics(nd);
                mechanicArray = mechanics.Names;
                mechanicTokenArray = mechanics.Tokens;
            }

            string? towerName = null;
            if (needTowers) Utility.TryGetTowerName(nd, out towerName);

            return new NodeRenderInfo(
                nd,
                (c.X, c.Y),
                label.Biome,
                BiomeUtils.Display(label.Biome),
                label.Flags,
                completed,
                attempted,
                locked,
                visited,
                unlocked,
                label.Name,
                label.Unique,
                label.NameToken,
                label.IdToken,
                mechanicArray,
                mechanicTokenArray,
                hasDelirium,
                deliriumPercent,
                towerName,
                Settings.ShowAreaBonuses.Value && Settings.ShowLabels.Value
                    ? ReadAreaBonus(nd, (c.X, c.Y)) : null);
        }

        private const int MechanicRefreshMs = 500;
        private readonly Dictionary<AtlasNodeDescription, NodeMechanics> _nodeMechanics = new(512, ReferenceEqualityComparer.Instance);
        private readonly record struct NodeMechanics(string[] Names, string[] Tokens, long ReadAtMs);

        private NodeMechanics GetNodeMechanics(AtlasNodeDescription node)
        {
            long now = Environment.TickCount64;
            if (_nodeMechanics.TryGetValue(node, out var cached) && now - cached.ReadAtMs < MechanicRefreshMs)
                return cached;

            var names = Utility.TryGetMechanicNames(node);
            var result = names.Count == 0
                ? new NodeMechanics(Array.Empty<string>(), Array.Empty<string>(), now)
                : new NodeMechanics(names.ToArray(), names.Select(Utility.NormalizeToken)
                    .Where(token => token.Length != 0).Distinct(StringComparer.Ordinal).ToArray(), now);
            _nodeMechanics[node] = result;
            return result;
        }

        private bool TryGetCachedDeliriumStatus(AtlasNodeDescription node, out int percent)
        {
            percent = 0;
            var element = node?.Element;
            if (element == null)
                return false;

            try
            {
                var coordinate = node.Coordinate;
                var key = (coordinate.X, coordinate.Y);
                long address = element.Address;
                long now = Environment.TickCount64;

                if (_deliriumStatusByCoordinate.TryGetValue(key, out var cached) &&
                    cached.ElementAddress == address &&
                    now - cached.RefreshedAtMs < DeliriumStatusRefreshMs)
                {
                    percent = cached.Percent;
                    return cached.HasDelirium;
                }

                bool hasDelirium = Utility.TryGetDeliriumStatus(node, out percent);
                if (_deliriumStatusByCoordinate.Count >= DeliriumStatusCacheMaxEntries &&
                    !_deliriumStatusByCoordinate.ContainsKey(key))
                {
                    _deliriumStatusByCoordinate.Clear();
                }

                _deliriumStatusByCoordinate[key] = new DeliriumStatusCacheEntry(
                    address,
                    hasDelirium,
                    percent,
                    now);
                return hasDelirium;
            }
            catch
            {
                percent = 0;
                return false;
            }
        }

        private bool IsLowLatencyVisibleCacheEnabled()
        {
            return Settings.ShowLabels.Value && Settings.ModernLabelCards.Value;
        }

        private bool IsInVisibleCacheRange(AtlasNodeDescription node, bool useModernLabelPreload)
        {
            try
            {
                if (!TryGetRawNodeCenter(node, out var center))
                    return false;
                int width = BorderX;
                int height = BorderY;

                float scale = useModernLabelPreload ? Math.Clamp(
                    Settings.ModernLabelPreloadViewportScale.Value,
                    Settings.ModernLabelPreloadViewportScale.Min,
                    Settings.ModernLabelPreloadViewportScale.Max) : 1f;
                float extraX = width * Math.Max(0f, scale - 1f) * 0.5f;
                float extraY = height * Math.Max(0f, scale - 1f) * 0.5f;

                return center.X > -extraX + Math.Min(0, _preloadAhead.X) &&
                       center.X < width + extraX + Math.Max(0, _preloadAhead.X) &&
                       center.Y > -extraY + Math.Min(0, _preloadAhead.Y) &&
                       center.Y < height + extraY + Math.Max(0, _preloadAhead.Y);
            }
            catch
            {
                return false;
            }
        }

        private void PublishVisibleCaches()
        {
            
            (_visibleNodes, _visibleNodesNext) = (_visibleNodesNext, _visibleNodes);
            (_visibleNodeInfos, _visibleNodeInfosNext) = (_visibleNodeInfosNext, _visibleNodeInfos);
            (_statusByCoord, _statusByCoordNext) = (_statusByCoordNext, _statusByCoord);

            RebuildVisibleConnectionSegments();
        }

        private void RebuildVisibleConnectionSegments()
        {
            _visibleConnectionSegments.Clear();

            if (!Settings.DrawMapConnections.Value || _neighborsByCoord.Count == 0 || _visibleNodeInfos.Count == 0)
                return;

            for (int i = 0; i < _visibleNodeInfos.Count; i++)
            {
                var info = _visibleNodeInfos[i];
                var nd = info.Node;
                if (nd?.Element is null)
                    continue;

                var srcKey = info.Coordinate;
                if (!_neighborsByCoord.TryGetValue(srcKey, out var neighbors))
                    continue;

                for (int j = 0; j < neighbors.Count; j++)
                {
                    var dstKey = neighbors[j];

                    
                    if (dstKey.x < srcKey.x || (dstKey.x == srcKey.x && dstKey.y <= srcKey.y))
                        continue;

                    if (!_nodeByCoord.TryGetValue(dstKey, out var dst) || dst?.Element is null)
                        continue;

                    if (!TryGetStatus(dstKey, out var dstUnlocked, out var dstVisited, out _))
                    {
                        dstUnlocked = Utility.TryIsUnlocked(dst, out var du) && du;
                        dstVisited = Utility.TryIsVisited(dst, out var dv) && dv;
                    }

                    _visibleConnectionSegments.Add(new ConnectionRenderSegment(
                        nd,
                        dst,
                        info.Unlocked,
                        dstUnlocked,
                        info.Visited,
                        dstVisited));
                }
            }
        }

        private void ResetVisibleCacheBuild()
        {
            _visibleNodesNext.Clear();
            _visibleNodeInfosNext.Clear();
            _statusByCoordNext.Clear();
            _visibleCacheBuildIndex = 0;
            _visibleCacheBuildAtlasLength = -1;
            _visibleCacheBuildInProgress = false;
        }

        private bool TryGetStatus((int x, int y) coord, out bool unlocked, out bool visited, out bool completed)
        {
            if (_statusByCoord.TryGetValue(coord, out var s))
            {
                unlocked = s.Unlocked;
                visited = s.Visited;
                completed = s.Completed;
                return true;
            }
            unlocked = visited = completed = false;
            return false;
        }
    }
}
