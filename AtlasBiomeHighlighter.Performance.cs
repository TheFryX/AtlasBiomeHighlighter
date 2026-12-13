using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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
        private const double VisibleCacheBuildTimeBudgetMs = 2.25;
        private const int VisibleCacheLowLatencyBuildBudgetPerTick = 512;
        private const double VisibleCacheLowLatencyTimeBudgetMs = 4.0;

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
                int deliriumPercent)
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
            const int timeSliceMask = 15;
            bool needMechanicInfo =
                HasAnyMechanicHighlightEnabled() ||
                (Settings.HighlightPreferredMaps.Value && _preferredMechanicTokensExact.Count != 0);

            long buildStartTimestamp = Stopwatch.GetTimestamp();
            int processed = 0;
            int i = _visibleCacheBuildIndex;

            while (i < _atlasNodes.Length && processed < buildBudget)
            {
                var nd = _atlasNodes[i];
                i++;
                processed++;

                if (nd?.Element is null)
                    continue;

                if (IsInVisibleCacheRange(nd, lowLatencyLabels))
                {
                    bool unlocked = Utility.TryIsUnlocked(nd, out var uu) && uu;
                    bool visited = Utility.TryIsVisited(nd, out var vv) && vv;
                    bool completed = Utility.IsMapCompleted(nd);

                    var c = nd.Coordinate;
                    _statusByCoordNext[(c.X, c.Y)] = new NodeStatus(unlocked, visited, completed);
                    _visibleNodesNext.Add(nd);

                    
                    var biome = Utility.TryGetBiome(nd);
                    var biomeDisplay = BiomeUtils.Display(biome);
                    var sflags = Utility.TryGetSpecialFlags(nd);

                    bool attempted = Utility.IsMapAttempted(nd);
                    bool locked = Utility.IsMapLocked(nd);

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

                    string[] mechanicArray = Array.Empty<string>();
                    string[] mechanicTokenArray = Array.Empty<string>();
                    bool hasDelirium = false;
                    int deliriumPercent = 0;
                    if (Settings.ModernLabelCards.Value && Settings.ShowDeliriumStatus.Value)
                        hasDelirium = TryGetCachedDeliriumStatus(nd, out deliriumPercent);

                    if (needMechanicInfo)
                    {
                        var mechanics = GetNodeMechanics(nd);
                        mechanicArray = mechanics.Names;
                        mechanicTokenArray = mechanics.Tokens;
                    }

                    _visibleNodeInfosNext.Add(new NodeRenderInfo(
                        nd,
                        (c.X, c.Y),
                        biome,
                        biomeDisplay,
                        sflags,
                        completed,
                        attempted,
                        locked,
                        visited,
                        unlocked,
                        mapName,
                        uniqueName,
                        nameToken,
                        idToken,
                        mechanicArray,
                        mechanicTokenArray,
                        hasDelirium,
                        deliriumPercent));
                }

                if ((processed & timeSliceMask) == 0)
                {
                    double elapsedMs = (Stopwatch.GetTimestamp() - buildStartTimestamp) * 1000.0 / Stopwatch.Frequency;
                    if (elapsedMs >= timeBudgetMs)
                        break;
                }
            }

            _visibleCacheBuildIndex = i;
            if (_visibleCacheBuildIndex < _atlasNodes.Length)
                return false;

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
                if (node?.Element is null)
                    return false;

                var center = node.Element.GetClientRect().Center;
                int width = BorderX;
                int height = BorderY;

                if (!useModernLabelPreload)
                    return center.X > 0 && center.X < width && center.Y > 0 && center.Y < height;

                float scale = Math.Clamp(
                    Settings.ModernLabelPreloadViewportScale.Value,
                    Settings.ModernLabelPreloadViewportScale.Min,
                    Settings.ModernLabelPreloadViewportScale.Max);
                float extraX = width * Math.Max(0f, scale - 1f) * 0.5f;
                float extraY = height * Math.Max(0f, scale - 1f) * 0.5f;

                return center.X > -extraX &&
                       center.X < width + extraX &&
                       center.Y > -extraY &&
                       center.Y < height + extraY;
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

            if (_neighborsByCoord.Count == 0 || _visibleNodeInfos.Count == 0)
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
