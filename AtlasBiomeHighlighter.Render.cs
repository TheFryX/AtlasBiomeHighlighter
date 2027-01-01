using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Numerics;
using ExileCore2;
using ExileCore2.PoEMemory;
using ExileCore2.PoEMemory.Elements.AtlasElements;
using Hexa.NET.ImGui;
using CameraFrame = ExileCore2.PoEMemory.MemoryObjects.Camera.CameraSnapshot;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private const int NodeCircleSegments = 12;
        private const int MechanicCircleSegments = 8;
        private const int WaypointCircleSegments = 20;
        private const float RingViewportPadding = 80f;
        private Vector2 _currentRenderDisplaySize;
        private readonly Dictionary<string, Vector2> _labelSizeCache = new(StringComparer.Ordinal);
        private const int LabelSizeCacheMaxEntries = 2048;

        
        
        private readonly Dictionary<int, uint> _imguiColorCache = new(128);
        private const int ImGuiColorCacheMaxEntries = 512;

        
        
        
        private readonly Dictionary<AtlasNodeDescription, Vector2> _frameCenters = new(512, ReferenceEqualityComparer.Instance);
        private readonly HashSet<(int x, int y)> _drawnNodeCoordinates = new(256);
        private readonly Dictionary<(int x, int y), Vector2> _shortestPathStableScreenByCoord = new(2048);
        private const float ConnectionViewportPadding = 96f;
        private const float MinConnectionLengthSquared = 4f;
        private long _lastConnectionDiagnosticLogMs;

        private readonly Dictionary<(int x, int y), Vector2> _lastAtlasCenters = new(512);
        private readonly HashSet<(int x, int y)> _correctedCenters = new();
        private long _lastAtlasFrameMs;
        private Vector2 _lastAtlasSize;

        private static bool TryFitZoom(ReadOnlySpan<Vector2> before, ReadOnlySpan<Vector2> after,
            out float scale, out Vector2 shift)
        {
            scale = 1;
            shift = default;
            int n = before.Length;
            if (n < 5 || after.Length != n) return false;

            // Test widely separated reference pairs. Only accept a model when
            // at least 80% of the current readings agree within three pixels.
            for (int i = 0; i < n; i++)
            {
                int j = 0;
                float span = 0;
                for (int k = 0; k < n; k++)
                {
                    float distance = Vector2.DistanceSquared(before[i], before[k]);
                    if (distance > span) { span = distance; j = k; }
                }
                if (span < 300f * 300f) continue;
                float ratio = Vector2.Dot(after[j] - after[i], before[j] - before[i]) / span;
                if (ratio < .70f || ratio > 1.4f) continue;
                var offset = after[i] - before[i] * ratio;
                int hits = 0;
                for (int k = 0; k < n; k++)
                    if (Vector2.DistanceSquared(before[k] * ratio + offset, after[k]) <= 9f) hits++;
                if (hits * 5 < n * 4) continue;
                scale = ratio;
                shift = offset;
                return true;
            }
            return false;
        }

        private bool CanSampleMap(NodeRenderInfo info) =>
            info.Node != null && !(Settings.HideCompletedMaps.Value && info.Completed) &&
            !(Settings.HideAttemptedMaps.Value && info.Attempted) &&
            (!(ResetOnly || (Settings.HideLockedMaps.Value && info.Locked)) || ArmyHighlight(info.Coordinate) != null || SiteAt(info.Coordinate) != null);

        private readonly Dictionary<(int x, int y), Vector2> _lastRawCenters = new(256);
        private int _partialZoomFrames;
        private long _lastScaleStepMs;
        private const int CameraSettleLimitMs = 300;
        private readonly record struct WorldAnchor(long Address, Vector3 Position, long RetryAt);
        private readonly Dictionary<(int x, int y), WorldAnchor> _worldAnchors = new(1024);
        private readonly HashSet<AtlasNodeDescription> _projectedNodes = new(512, ReferenceEqualityComparer.Instance);

        private CameraFrame ReadAtlasCamera()
        {
            try
            {
                var frame = _atlasPanel?.Camera?.Snapshot;
                if (frame == null || frame.Width <= 0 || frame.Height <= 0 ||
                    MathF.Abs(frame.Width - _currentRenderDisplaySize.X) > 1 ||
                    MathF.Abs(frame.Height - _currentRenderDisplaySize.Y) > 1 ||
                    frame.Matrix == default) return null;
                return frame;
            }
            catch { return null; }
        }

        // Validate the 3D anchor against the UI before trusting it. Some icons
        // intentionally sit away from the terrain point. Keep those on the UI path.
        private bool TryProjectMap(CameraFrame frame, in NodeRenderInfo info, long now,
            ref int budget, out Vector2 point)
        {
            point = default;
            var key = info.Coordinate;
            long address = info.Node.Address;
            bool known = _worldAnchors.TryGetValue(key, out var anchor) && anchor.Address == address;
            if (known && anchor.RetryAt > now) return false;
            if (!known || anchor.RetryAt != 0)
            {
                if (budget <= 0 || !TryGetFrameCenter(info.Node, out var live))
                    return false;
                budget--;
                try
                {
                    var world = info.Node.Description3D?.Position;
                    if (world.HasValue && world.Value != default)
                    {
                        point = frame.WorldToScreen(world.Value);
                        if (point != default && Vector2.DistanceSquared(point, live) <= 1f)
                        {
                            _worldAnchors[key] = new(address, world.Value, 0);
                            return true;
                        }
                    }
                }
                catch { }
                _worldAnchors[key] = new(address, default, now + (_partialZoomFrames > 0 ? 120 : 500));
                return false;
            }
            point = frame.WorldToScreen(anchor.Position);
            return float.IsFinite(point.X) && float.IsFinite(point.Y) && point != default;
        }

        // A wheel step can reach the UI scale before the camera origin. In that
        // intermediate state nodes scale exactly about (0,0), even when the
        // mouse is near the middle of the screen. A pan does not have this signature.
        private static bool IsScaleOnlyStep(Vector2 from, Vector2 to, out float ratio)
        {
            ratio = 1f;
            float lengthSq = from.LengthSquared();
            if (lengthSq < 30f * 30f || Vector2.DistanceSquared(from, to) < 1f) return false;
            ratio = Vector2.Dot(from, to) / lengthSq;
            float change = MathF.Abs(ratio - 1f);
            // A sequence of wheel steps can span much more than one notch.
            return change > .02f && ratio > .1f && ratio < 10f &&
                   Vector2.DistanceSquared(from * ratio, to) < .19f * .19f;
        }

        private void CheckZoomReadings()
        {
            long now = Environment.TickCount64;
            bool consecutive = now - _lastAtlasFrameMs < 120 && _lastAtlasSize == _currentRenderDisplaySize;
            if (!consecutive)
            {
                _lastRawCenters.Clear();
                _lastAtlasCenters.Clear();
                _partialZoomFrames = 0;
            }
            int scaleHits = 0, pending = 0, comparable = 0;
            float firstRatio = 0;
            int oneIndex = -1;
            _lastAtlasFrameMs = now;
            _lastAtlasSize = _currentRenderDisplaySize;
            Span<Vector2> before = stackalloc Vector2[20];
            Span<Vector2> after = stackalloc Vector2[20];
            int count = 0;
            int stride = Math.Max(1, _visibleNodeInfos.Count / before.Length);
            int nextSample = 0;
            var camera = ReadAtlasCamera();
            int anchorBudget = 24;
            _projectedNodes.Clear();
            for (int i = 0; i < _visibleNodeInfos.Count; i++)
            {
                var info = _visibleNodeInfos[i];
                if (!CanSampleMap(info)) continue;
                if (camera != null && TryProjectMap(camera, info, now, ref anchorBudget, out var projected))
                {
                    _frameCenters[info.Node] = projected;
                    _projectedNodes.Add(info.Node);
                    continue;
                }
                if (!TryGetFrameCenter(info.Node, out var live)) continue;
                if (consecutive && NearOverlayViewport(live) &&
                    _lastRawCenters.TryGetValue(info.Coordinate, out var raw) &&
                    IsScaleOnlyStep(raw, live, out float ratio))
                {
                    if (scaleHits == 0) { firstRatio = ratio; oneIndex = i; }
                    if (MathF.Abs(ratio - firstRatio) < .001f) scaleHits++;
                }
                if (_partialZoomFrames != 0 && _lastAtlasCenters.TryGetValue(info.Coordinate, out var shown))
                {
                    comparable++;
                    if (IsScaleOnlyStep(shown, live, out _)) pending++;
                }
                if (consecutive && i >= nextSample && count < before.Length && InAtlasView(live) &&
                    _lastAtlasCenters.TryGetValue(info.Coordinate, out var old) && InAtlasView(old))
                {
                    before[count] = old;
                    after[count++] = live;
                    nextSample += stride;
                }
            }

            // Keep the unmodified readings separate: the next complete frame
            // must be accepted immediately, even during rapid wheel scrolling.
            _lastRawCenters.Clear();
            foreach (var info in _visibleNodeInfos)
                if (info.Node != null && _frameCenters.TryGetValue(info.Node, out var raw) && NearOverlayViewport(raw))
                    _lastRawCenters[info.Coordinate] = raw;

            // The camera can commit once for an entire wheel burst. Measure the
            // safety timeout from the last actual step, never from a repeated read.
            // One or two late elements must not block an otherwise fresh camera.
            bool newStep = scaleHits >= 2 || (scaleHits == 1 &&
                (_partialZoomFrames != 0 || _projectedNodes.Count > 0));
            if (newStep) _lastScaleStepMs = now;
            bool waiting = pending > 0 && pending * 10 >= comparable;
            if (newStep || (waiting && now - _lastScaleStepMs < CameraSettleLimitMs))
            {
                _partialZoomFrames++;
                foreach (var info in _visibleNodeInfos)
                {
                    if (info.Node == null || !_frameCenters.ContainsKey(info.Node)) continue;
                    if (_projectedNodes.Contains(info.Node))
                    {
                        var current = _frameCenters[info.Node];
                        if (NearOverlayViewport(current)) _lastAtlasCenters[info.Coordinate] = current;
                        else _lastAtlasCenters.Remove(info.Coordinate);
                        continue;
                    }
                    // Raw positions can cross either viewport edge during a step.
                    // Only draw points from the same committed camera snapshot.
                    _frameCenters[info.Node] = _lastAtlasCenters.TryGetValue(info.Coordinate, out var previous)
                        ? previous : new Vector2(float.NaN);
                }
                _correctedCenters.Clear();
                return;
            }
            _partialZoomFrames = 0;
            // A single node can straddle the scale change at the end of a read.
            // Check it against the actual scale step to avoid interrupting a drag.
            if (scaleHits == 1 && _atlasPanel != null)
            {
                var info = _visibleNodeInfos[oneIndex];
                float step;
                try { step = MathF.Abs(firstRatio - 1f) * _atlasPanel.Scale; }
                catch { step = 0f; }
                if ((MathF.Abs(step - .05f) < .004f || MathF.Abs(step - .1f) < .012f) &&
                    _lastAtlasCenters.TryGetValue(info.Coordinate, out var previous))
                    _frameCenters[info.Node] = previous;
            }

            // Always read every drawable node live. Only repair an isolated bad
            // sample for one frame. A persistent change wins on the next frame.
            if (_projectedNodes.Count == 0 &&
                TryFitZoom(before[..count], after[..count], out float scale, out var shift) &&
                !(MathF.Abs(scale - 1f) > .02f && shift.LengthSquared() < 1f))
            {
                int checkedCount = 0, mismatches = 0, fixCount = 0;
                Span<int> fixes = stackalloc int[4];
                for (int i = 0; i < _visibleNodeInfos.Count; i++)
                {
                    var info = _visibleNodeInfos[i];
                    if (info.Node == null || !_frameCenters.TryGetValue(info.Node, out var live) ||
                        !_lastAtlasCenters.TryGetValue(info.Coordinate, out var old) || !InAtlasView(live)) continue;
                    var expected = old * scale + shift;
                    float error = Vector2.DistanceSquared(live, expected);
                    checkedCount++;
                    if (error > 6f * 6f) mismatches++;
                    if (error >= 16f * 16f && error <= 110f * 110f && InAtlasView(expected) &&
                        !_correctedCenters.Contains(info.Coordinate) && fixCount < fixes.Length)
                        fixes[fixCount++] = i;
                }
                _correctedCenters.Clear();
                if (mismatches <= fixes.Length && mismatches * 5 <= checkedCount)
                {
                    for (int k = 0; k < fixCount; k++)
                    {
                        var info = _visibleNodeInfos[fixes[k]];
                        _frameCenters[info.Node] = _lastAtlasCenters[info.Coordinate] * scale + shift;
                        _correctedCenters.Add(info.Coordinate);
                    }
                }
            }
            else _correctedCenters.Clear();

            _lastAtlasCenters.Clear();
            foreach (var info in _visibleNodeInfos)
                if (info.Node != null && _frameCenters.TryGetValue(info.Node, out var live) && NearOverlayViewport(live))
                    _lastAtlasCenters[info.Coordinate] = live;
        }

        private bool TryGetFrameCenter(AtlasNodeDescription node, out Vector2 center)
        {
            if (!_frameCenters.TryGetValue(node, out center))
            {
                if (!TryGetRawNodeCenter(node, out center))
                    center = new Vector2(float.NaN);
                _frameCenters[node] = center;
            }
            return float.IsFinite(center.X) && float.IsFinite(center.Y);
        }

        public override void Render()
        {
            using var renderProfile = ProfileScope("Render total");
            if (!Settings.Enable.Value) return;
            if (_atlasPanel == null || !_atlasPanel.IsVisible) return;

            
            UpdateViewportSize();
            _currentRenderDisplaySize = ImGui.GetIO().DisplaySize;
            _frameCenters.Clear();
            _drawnNodeCoordinates.Clear();
            _islandRumourRenderCandidates.Clear();

            UpdateAtlasClip();
            if (_atlasClipRight <= _atlasClipLeft || _atlasClipBottom <= 0)
                return;
            if (_visibleNodeInfos.Count > 0)
                using (ProfileScope("Render frame centers")) CheckZoomReadings();
            _castlePanelBounds = default;
            if (Settings.ShowConquerorsPanel.Value)
            {
                using (ProfileScope("Conquerors panel")) RenderCastlePanel();
            }
            if (!ResetOnly && Settings.HighlightPlayerHideouts.Value && Settings.ShowPlayerHideoutPanel.Value)
            {
                using (ProfileScope("Player Hideouts panel")) RenderPlayerSitePanel();
            }
            if (!HasAtlasClip)
            {
                RenderAtlasOverlays();
                return;
            }

            var drawList = ImGui.GetBackgroundDrawList();
            drawList.PushClipRect(new Vector2(_atlasClipLeft, 0), new Vector2(_atlasClipRight, _atlasClipBottom), true);
            try
            {
                RenderAtlasOverlays();
            }
            finally
            {
                drawList.PopClipRect();
            }
        }

        private float _atlasClipLeft;
        private float _atlasClipRight;
        private float _atlasClipBottom;
        private bool HasSideClip => _atlasClipLeft > 0 || _atlasClipRight < _currentRenderDisplaySize.X;
        private bool HasAtlasClip => HasDeviceClip || HasSideClip || _atlasClipBottom < _currentRenderDisplaySize.Y;

        // Floating windows have their own ImGui draw lists. Keep their screen anchors
        // independent of side panels and only expose buttons inside the free strip.
        private bool FitsAtlasPanel(Vector2 pos, Vector2 size) =>
            pos.X >= _atlasClipLeft && pos.X + size.X <= _atlasClipRight &&
            pos.Y >= 0 && pos.Y + size.Y <= _atlasClipBottom &&
            (!HasDeviceClip || !_deviceBounds.IntersectsWith(new RectangleF(pos.X,pos.Y,size.X,size.Y)));

        private Vector2 ClampAtlasPanelDrag(Vector2 pos, Vector2 size) =>
            Vector2.Clamp(pos, new Vector2(_atlasClipLeft, 0), new Vector2(_atlasClipRight, _atlasClipBottom) - size);

        // A covered map is still on-screen. Keep its label placement, zoom
        // samples and off-screen guides stable while the device is open.
        private bool InAtlasView(Vector2 point) =>
            point.X >= _atlasClipLeft && point.X < _atlasClipRight &&
            point.Y >= 0 && point.Y < _atlasClipBottom;

        private bool CanHoverAtlas(Vector2 point) => InAtlasView(point) &&
            (!HasDeviceClip || !_deviceBounds.Contains(point.X,point.Y));

        private bool NearOverlayViewport(Vector2 center) =>
            center.X >= -96f && center.Y >= -96f &&
            center.X <= _currentRenderDisplaySize.X + 96f && center.Y <= _currentRenderDisplaySize.Y + 96f;

        private void UpdateAtlasClip()
        {
            _deviceBounds = default;
            _deviceAddress = 0;
            _atlasClipLeft = 0;
            _atlasClipRight = _currentRenderDisplaySize.X;
            _atlasClipBottom = _currentRenderDisplaySize.Y;
            if (!Settings.RespectGamePanels.Value)
                return;

            var ui = GameController?.IngameState?.IngameUi;
            if (ui == null)
                return;

            // The waystone/tablet window floats inside the still-visible Atlas.
            try
            {
                if (ui.WorldMap?.MapDeviceElement is { IsVisible: true } device)
                    ReadDeviceBounds(device);
            }
            catch { }

            try
            {
                if (ui.ConquerorsArmyWindow?.IsVisible == true)
                {
                    _atlasClipRight = 0;
                    return;
                }
            }
            catch { }

            try
            {
                var army = ui.WorldMap?.Conquerors?.Army;
                if (army?.IsVisible == true)
                {
                    ClipArmyBar(army);
                    // The resource row sits above the troop slots and the banner.
                    if (army.Resources is { IsVisible: true } resources)
                        ClipArmyBar(resources);
                }
            }
            catch { }

            // Either side may change while the atlas is open, independently of its graph.
            long worldMap = 0;
            try { worldMap = ui.WorldMap?.Address ?? 0; } catch { }
            try { ClipGamePanel(ui.OpenLeftPanel, -1, worldMap); } catch { }
            try { ClipGamePanel(ui.OpenRightPanel, 1, worldMap); } catch { }
            try { ClipGamePanel(ui.InventoryPanel, 1, worldMap); } catch { }
            try { ClipGamePanel(ui.StashElement, -1, worldMap); } catch { }
            try
            {
                foreach (var panel in ui.LargePanels)
                    ClipGamePanel(panel, 0, worldMap);
            }
            catch { }
        }

        private void ClipArmyBar(Element panel)
        {
            var rect = panel.GetClientRect();
            // Ignore empty, offscreen and full-screen layout parents.
            if (rect.Width > 0 && rect.Right > 0 && rect.Left < _currentRenderDisplaySize.X &&
                rect.Height > 0 && rect.Top >= _currentRenderDisplaySize.Y * 0.5f && rect.Top < _currentRenderDisplaySize.Y)
                _atlasClipBottom = Math.Min(_atlasClipBottom, MathF.Floor(rect.Top) - 4f);
        }

        private void ClipGamePanel(Element panel, int side, long worldMap)
        {
            if (panel == null || panel.Address == 0 || panel.Address == worldMap ||
                panel.Address == _atlasPanel?.Address || panel.Address == _deviceAddress || !panel.IsVisible)
                return;
            var rect = panel.GetClientRect();
            float width = _currentRenderDisplaySize.X;
            if (!(rect.Width > 0 && rect.Height > 0 && rect.Right > 0 && rect.Left < width &&
                  rect.Bottom > 0 && rect.Top < _currentRenderDisplaySize.Y))
                return;

            if (side == 0)
            {
                // Screen-wide containers can include the world map itself.
                if (rect.Width >= width * 0.9f)
                    return;
                if (rect.Left <= width * 0.1f) side = -1;
                else if (rect.Right >= width * 0.9f) side = 1;
                else
                {
                    // A centred dialog leaves no single unobstructed atlas strip.
                    _atlasClipRight = 0;
                    return;
                }
            }

            const float edgePadding = 4;
            if (side < 0)
                _atlasClipLeft = Math.Max(_atlasClipLeft, MathF.Ceiling(rect.Right) + edgePadding);
            else
                _atlasClipRight = Math.Min(_atlasClipRight, MathF.Floor(rect.Left) - edgePadding);
        }

        // Core can use separate draw lists for text and shapes. While clipped,
        // route legacy labels and navigation lines through the same scissor.
        private void DrawAtlasLine(Vector2 from, Vector2 to, float thickness, Color color)
        {
            if (HasAtlasClip)
                AtlasBackground().AddLine(from, to, GetCachedImGuiColor(color), thickness);
            else
                Graphics.DrawLine(from, to, thickness, color);
        }

        private void DrawAtlasText(string text, Vector2 position, Color color)
        {
            if (HasAtlasClip)
                AtlasBackground().AddText(position, GetCachedImGuiColor(color), text);
            else
                Graphics.DrawText(text, position, color);
        }

        private void RenderAtlasOverlays()
        {

            
            try
            {
                if (!ResetOnly && Settings.DrawMapConnections.Value)
                    using (ProfileScope("Render map connections"))
                    {
                        RenderMapConnections();
                    }
            }
            catch { }

            
            try
            {
                if (!ResetOnly && Settings.WaypointsEnabled.Value)
                {
                    using (ProfileScope("Render waypoints"))
                    {
                        RenderWaypoints();
                        RenderWaypointArrows();
                    }
                }
                if (!ResetOnly && Settings.DrawShortestPath.Value)
                    using (ProfileScope("Render shortest path"))
                    {
                        RenderShortestPath();
                    }
                if (!ResetOnly && Settings.DrawTowerRange.Value)
                    using (ProfileScope("Render tower range"))
                    {
                        RenderTowerRange();
                    }
            }
            catch { }

            bool profileRenderSections = Settings.DebugMode.Value && Settings.PerformanceProfiling.Value;
            long renderNodeFilterTicks = 0;
            long renderNodeRingsTicks = 0;
            long renderNodeLabelsTicks = 0;
            long renderNodeTotalTicks = 0;

            if (Settings.HighlightPreferredMaps.Value)
                EnsurePreferredCacheUpToDate();

            bool anyMechanicHighlightsEnabled = HasAnyMechanicHighlightEnabled();
            bool anyTowerHighlightsEnabled = HasAnyTowerHighlightEnabled();
            AtlasDrawList modernLabelDrawList = default;
            if (Settings.ShowLabels.Value && Settings.ModernLabelCards.Value)
            {
                modernLabelDrawList = AtlasBackground();
                BeginModernNodeLabels();
                PrepareAtlasSignalOriginCollisionGuard();
            }

            using (ProfileScope("Render node overlays"))
            {
            foreach (var info in _visibleNodeInfos)
            {
                long __nodeStart = profileRenderSections ? Stopwatch.GetTimestamp() : 0;
                long __filterStart = __nodeStart;
                var nd = info.Node;
                if (nd == null) continue;

                
                if (Settings.HideCompletedMaps.Value && info.Completed) continue;
                if (Settings.HideAttemptedMaps.Value && info.Attempted) continue;
                var site = SiteAt(info.Coordinate);
                var army = ArmyHighlight(info.Coordinate);
                bool armyOnly = ResetOnly || (Settings.HideLockedMaps.Value && info.Locked);
                if (armyOnly && army == null && site == null) continue;
                if (!TryGetFrameCenter(nd, out var center) || (HasAtlasClip && !InAtlasView(center)) ||
                    (Settings.ModernLabelCards.Value && !NearOverlayViewport(center)))
                    continue;

                var biome = info.Biome;

                
                bool biomeVisible = !armyOnly && biome != Biome.Unknown && Settings.Visible.TryGetValue(biome, out var on) && on.Value;
                var sflags = armyOnly ? default : info.SpecialFlags;
                var mechanicNames = info.MechanicNames;
                bool mechanicWanted = !armyOnly && anyMechanicHighlightsEnabled && IsAnyMechanicHighlightEnabled(mechanicNames);
                string? highlightedTowerName = null;
                bool towerWanted = !armyOnly && anyTowerHighlightsEnabled && TryGetHighlightedTowerName(info.TowerName, out highlightedTowerName);
                bool standardSpecialWanted =
                    mechanicWanted ||
                    towerWanted ||
                    ((sflags & Utility.SpecialFlags.UniqueMap) != 0 && Settings.HighlightUniqueMaps.Value) ||
                    ((sflags & Utility.SpecialFlags.DeadlyBoss) != 0 && Settings.HighlightDeadlyBoss.Value) ||
                    ((sflags & Utility.SpecialFlags.MomentofZen) != 0 && Settings.HighlightMomentofZen.Value) ||
                    ((sflags & Utility.SpecialFlags.CorruptedNexus) != 0 && Settings.HighlightCorruptedNexus.Value) ||
                    ((sflags & Utility.SpecialFlags.Cleansed) != 0 && Settings.HighlightCleansed.Value) ||
                    ((sflags & Utility.SpecialFlags.AreaContainsAbyss) != 0 && Settings.HighlightAreaContainsAbyss.Value) ||
                    ((sflags & Utility.SpecialFlags.AreaContainsExpedition) != 0 && Settings.HighlightAreaContainsExpedition.Value);
                bool deliriumWanted = !armyOnly && Settings.ModernLabelCards.Value &&
                                      Settings.ShowDeliriumStatus.Value &&
                                      info.HasDelirium;
                bool bonusWanted = !armyOnly && Settings.ShowLabels.Value && Settings.ShowAreaBonuses.Value && info.Bonus.HasValue;
                bool specialWanted = site != null || standardSpecialWanted || deliriumWanted || army != null || bonusWanted;

                
                bool preferredWanted = false;
                string? preferredMatchedToken = null;
                if (!armyOnly && Settings.HighlightPreferredMaps.Value)
                {
                    
                    
                    if (info.NameToken.Length != 0 && _preferredTokensExact.Contains(info.NameToken))
                    {
                        preferredWanted = true;
                        preferredMatchedToken = info.NameToken;
                    }
                    else if (info.IdToken.Length != 0 && _preferredTokensExact.Contains(info.IdToken))
                    {
                        preferredWanted = true;
                        preferredMatchedToken = info.IdToken;
                    }
                    else if (_preferredMechanicTokensExact.Count != 0)
                    {
                        var mechanicTokens = info.MechanicTokens;
                        for (int mt = 0; mt < mechanicTokens.Length; mt++)
                        {
                            var token = mechanicTokens[mt];
                            if (token.Length != 0 && _preferredMechanicTokensExact.Contains(token))
                            {
                                preferredWanted = true;
                                preferredMatchedToken = token;
                                break;
                            }
                        }
                    }
                }

                string preferredDisplayName = preferredWanted ? GetPreferredDisplayName(preferredMatchedToken) : string.Empty;

                if (preferredWanted)
                    DebugPreferredMapHit(nd, preferredMatchedToken ?? string.Empty, preferredMatchedToken == null ? null : GetPreferredTag(preferredMatchedToken), info.MapName, biome, sflags);

                bool renderOverlay = biomeVisible || specialWanted || preferredWanted;
                bool renderMapNameLabelOnly =
                    Settings.ShowLabels.Value &&
                    Settings.ShowMapNames.Value &&
                    !string.IsNullOrWhiteSpace(info.MapName);

                
                
                
                if (!renderOverlay && !renderMapNameLabelOnly)
                    continue;

                Settings.Colors.TryGetValue(biome, out var colorNode);

                if (profileRenderSections)
                    renderNodeFilterTicks += Stopwatch.GetTimestamp() - __filterStart;

                long __ringsStart = profileRenderSections ? Stopwatch.GetTimestamp() : 0;
                var baseColor = colorNode?.Value ?? Settings.LabelTextColor.Value;
                var ringColor = Utility.WithOpacity(baseColor, Settings.Opacity.Value);
                

                if (Settings.ShowLabels.Value && Settings.ModernLabelCards.Value)
                {
                    string? placeholderReason = IsInvalidAtlasSignalPlaceholder(info, center)
                        ? "known-placeholder-geometry"
                        : IsAtlasSignalOriginCollision(info, center)
                            ? "origin-collision"
                            : null;
                    if (placeholderReason != null)
                    {
                        RecordFilteredAtlasSignalPlaceholder(info, center, placeholderReason);
                        continue;
                    }
                }
                var radius = Settings.NodeRadius.Value;
                var thickness = Settings.RingThickness.Value;

                
                
                
                if (renderOverlay && !NearOverlayViewport(center))
                    renderOverlay = false;

                bool modernLabelAnchorVisible = !Settings.ModernLabelCards.Value || IsModernLabelAnchorInsideViewport(center);
                if (!modernLabelAnchorVisible)
                    renderMapNameLabelOnly = false;

                if (!renderOverlay && !renderMapNameLabelOnly)
                    continue;

                if (!_drawnNodeCoordinates.Add(info.Coordinate))
                    continue;

                int extra = 0;
                bool nonMechanicSpecialWanted = standardSpecialWanted && !mechanicWanted && !towerWanted;
                bool drawBaseRing = renderOverlay && (biomeVisible || preferredWanted || nonMechanicSpecialWanted);

                
                
                
                if (drawBaseRing)
                    DrawCircleFast(center, radius, ringColor, thickness, NodeCircleSegments);

                if (renderOverlay && army != null)
                {
                    var color = Utility.WithOpacity(ArmyColor(army), Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    extra++;
                    int ringSize = army.Kind == ArmyKind.Burning ? Settings.BurningRadius.Value : radius + extra * 2;
                    DrawCircleFast(center, ringSize, color, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }

                if (renderOverlay && deliriumWanted)
                {
                    var c = Utility.WithOpacity(
                        Settings.DeliriumStatusColor.Value,
                        Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, c, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }


                if (renderOverlay && preferredWanted)
                {
                    var c = Utility.WithOpacity(Settings.PreferredMapRingColor.Value, Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, c, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }

                if (renderOverlay && (sflags & Utility.SpecialFlags.UniqueMap) != 0 && Settings.HighlightUniqueMaps.Value)
                {
                    var c = Utility.WithOpacity(Settings.UniqueMapRingColor.Value, Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, c, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }
                if (renderOverlay && (sflags & Utility.SpecialFlags.DeadlyBoss) != 0 && Settings.HighlightDeadlyBoss.Value)
                {
                    var c = Utility.WithOpacity(Settings.DeadlyBossRingColor.Value, Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, c, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }
                if (renderOverlay && (sflags & Utility.SpecialFlags.MomentofZen) != 0 && Settings.HighlightMomentofZen.Value)
                {
                    var c = Utility.WithOpacity(Settings.MomentofZenRingColor.Value, Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, c, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }
                if (renderOverlay && (sflags & Utility.SpecialFlags.CorruptedNexus) != 0 && Settings.HighlightCorruptedNexus.Value)
                {
                    var c = Utility.WithOpacity(Settings.CorruptedNexusRingColor.Value, Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, c, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }
                if (renderOverlay && (sflags & Utility.SpecialFlags.Cleansed) != 0 && Settings.HighlightCleansed.Value)
                {
                    var c = Utility.WithOpacity(Settings.CleansedRingColor.Value, Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, c, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }

                if (renderOverlay && (sflags & Utility.SpecialFlags.AreaContainsAbyss) != 0 && Settings.HighlightAreaContainsAbyss.Value)
                {
                    var c = Utility.WithOpacity(Settings.AreaContainsAbyssRingColor.Value, Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, c, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }

                if (renderOverlay && (sflags & Utility.SpecialFlags.AreaContainsExpedition) != 0 && Settings.HighlightAreaContainsExpedition.Value)
                {
                    var c = Utility.WithOpacity(Settings.AreaContainsExpeditionRingColor.Value, Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, c, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }

                if (renderOverlay && mechanicWanted)
                {
                    var c = Utility.WithOpacity(Settings.MechanicHighlightRingColor.Value, Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, c, Settings.SpecialRingThickness.Value, MechanicCircleSegments);
                }

                if (renderOverlay && towerWanted && !string.IsNullOrWhiteSpace(highlightedTowerName))
                {
                    var towerColor = GetTowerHighlightColor(highlightedTowerName);
                    var c = Utility.WithOpacity(towerColor, Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, c, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }

                if (renderOverlay && site != null)
                {
                    var color = Utility.WithOpacity(Settings.PlayerHideoutColor.Value, Settings.Opacity.Value * Settings.SpecialAlphaMultiplier.Value);
                    DrawCircleFast(center, radius + (++extra) * 2, color, Settings.SpecialRingThickness.Value, NodeCircleSegments);
                }

                if (profileRenderSections)
                    renderNodeRingsTicks += Stopwatch.GetTimestamp() - __ringsStart;

                if (Settings.ShowLabels.Value)
                {
                    if (army?.Kind == ArmyKind.Burning) radius = Math.Max(radius, Settings.BurningRadius.Value);
                    long __labelsStart = profileRenderSections ? Stopwatch.GetTimestamp() : 0;

                    if (Settings.ModernLabelCards.Value)
                    {
                        QueueModernNodeLabel(
                            info,
                            center,
                            radius,
                            baseColor,
                            biomeVisible,
                            preferredWanted,
                            preferredMatchedToken,
                            preferredDisplayName,
                            mechanicWanted,
                            towerWanted,
                            highlightedTowerName,
                            army);
                    }
                    else
                    {
                        string text;
                        bool labelContainsMapName = false;
                        bool hasMapName = !string.IsNullOrWhiteSpace(info.MapName);

                        if (site != null)
                        {
                            text = $"Player Hideout  [{site.Badge}]";
                            labelContainsMapName = true;
                        }
                        else if (armyOnly)
                        {
                            text = army.Kind == ArmyKind.Outpost ? string.Empty : info.MapName ?? army.Name;
                            labelContainsMapName = army.Kind != ArmyKind.Outpost;
                        }
                        else if (biomeVisible && hasMapName)
                        {
                        
                        
                            var mapNameText = Settings.ShowMapStatus.Value && Settings.ShowMapNames.Value
                                ? $"{GetMapStatusPrefix(info.Completed, info.Attempted, info.Locked, info.Visited, info.Unlocked)} - {info.MapName}"
                                : info.MapName;
                            text = $"{mapNameText} - {info.BiomeDisplay}";
                            labelContainsMapName = true;
                        }
                        else if (Settings.PreferMapNameForDeadly.Value &&
                            (sflags & Utility.SpecialFlags.DeadlyBoss) != 0 &&
                            hasMapName)
                        {
                            text = info.MapName!;
                            labelContainsMapName = true;
                        }
                        else if (preferredWanted && !string.IsNullOrWhiteSpace(preferredDisplayName) && !hasMapName)
                        {
                            text = preferredDisplayName;
                            labelContainsMapName = true;
                        }
                        else if (Settings.ShowUniqueNameOnLabel.Value &&
                                 (sflags & Utility.SpecialFlags.UniqueMap) != 0 &&
                                 !string.IsNullOrWhiteSpace(info.UniqueName))
                        {
                            text = info.UniqueName!;
                        }
                        else
                        {
                            if (Settings.ShowMapNames.Value && hasMapName)
                            {
                            
                            
                                var mapNameText = info.MapName!;
                                text = Settings.ShowMapStatus.Value
                                    ? $"{GetMapStatusPrefix(info.Completed, info.Attempted, info.Locked, info.Visited, info.Unlocked)} - {mapNameText}"
                                    : mapNameText;
                                labelContainsMapName = true;
                            }
                            else
                            {
                                text = info.BiomeDisplay;
                            }
                        }

                    
                    
                    
                    

                        if (!armyOnly && Settings.ShowSpecialTag.Value)
                        {
                            if ((sflags & Utility.SpecialFlags.DeadlyBoss) != 0) text += " [Deadly]";
                            if ((sflags & Utility.SpecialFlags.MomentofZen) != 0) text += " [Moment Of Zen]";
                            if ((sflags & Utility.SpecialFlags.Cleansed) != 0) text += " [Cleansed]";
                            if ((sflags & Utility.SpecialFlags.CorruptedNexus) != 0) text += " [Corrupted]";
                            if ((sflags & Utility.SpecialFlags.AreaContainsAbyss) != 0) text += " [Abyss]";
                            if ((sflags & Utility.SpecialFlags.AreaContainsExpedition) != 0) text += " [Expedition]";
                            foreach (var mechanicName in mechanicNames)
                            {
                                if (IsMechanicHighlightEnabled(mechanicName))
                                    text += " [" + mechanicName + "]";
                            }
                            if (towerWanted && !string.IsNullOrWhiteSpace(highlightedTowerName)) text += " [" + highlightedTowerName + "]";
                            if ((sflags & Utility.SpecialFlags.UniqueMap) != 0 && !(Settings.ShowUniqueNameOnLabel.Value)) text += " [Unique]";
                            if (preferredWanted) text += " " + GetPreferredTag(preferredMatchedToken);
                        }


                        if (army != null)
                            text += army.Kind == ArmyKind.Outpost ? $"  [{army.Summary}]" : $"  [{army.Tag}]";

                        if (bonusWanted) text += $"  [{info.Bonus.Value.Text}]";
                        var size = MeasureTextCached(text);
                        var offsetY = labelContainsMapName ? Settings.MapNameOffsetY.Value : Settings.LabelOffset.Value;
                        var pos = new Vector2(center.X - size.X / 2f, center.Y - (radius + offsetY));

                    
                        var textColor = site != null ? Settings.PlayerHideoutColor.Value : armyOnly ? ArmyColor(army) : Settings.LabelUseBiomeColor.Value ? ringColor : Settings.LabelTextColor.Value;

                    
                        if (!armyOnly && labelContainsMapName && !(info.Visited || info.Unlocked))
                        {
                            textColor = System.Drawing.Color.FromArgb(
                                textColor.A,
                                (int)(textColor.R * 0.55f),
                                (int)(textColor.G * 0.55f),
                                (int)(textColor.B * 0.55f));
                        }

                    
                    
                    
                        DrawTextWithLabelSettings(text, pos, textColor);
                    }

                    if (profileRenderSections)
                        renderNodeLabelsTicks += Stopwatch.GetTimestamp() - __labelsStart;
                }

                if (profileRenderSections)
                    renderNodeTotalTicks += Stopwatch.GetTimestamp() - __nodeStart;
            }
            }

            if (Settings.ShowLabels.Value && Settings.ModernLabelCards.Value)
            {
                long __modernLabelsStart = profileRenderSections ? Stopwatch.GetTimestamp() : 0;
                RenderQueuedModernNodeLabels(modernLabelDrawList);
                if (profileRenderSections)
                    renderNodeLabelsTicks += Stopwatch.GetTimestamp() - __modernLabelsStart;
            }

            if (profileRenderSections)
            {
                ReportProfileElapsedTicks("Render node filter/match", renderNodeFilterTicks);
                ReportProfileElapsedTicks("Render node rings", renderNodeRingsTicks);
                ReportProfileElapsedTicks("Render node labels", renderNodeLabelsTicks);
                ReportProfileElapsedTicks("Render node loop total", renderNodeTotalTicks);
            }

            try
            {
                using (ProfileScope("Render Island Rumours"))
                {
                    if (!ResetOnly) RenderIslandRumourLabels();
                }
            }
            catch { }

            try
            {
                using (ProfileScope("Render preferred guides"))
                {
                    if (!ResetOnly) RenderPreferredGuides();
                    RenderArmyGuide();
                }
            }
            catch {  }

            using (ProfileScope("Player Hideout guides")) RenderPlayerSiteGuides();

            try
            {
                using (ProfileScope("Render waypoint panel"))
                {
                    RenderWaypointPanel();
                }
            }
            catch { }
        }

        

        private void RenderMapConnections()
        {
            if (_visibleConnectionSegments.Count == 0) return;

            bool diagnostics = Settings.DebugMode.Value && Settings.PerformanceProfiling.Value;
            long totalStart = diagnostics ? Stopwatch.GetTimestamp() : 0;
            long setupTicks = 0;
            long loopTicks = 0;
            long cullTicks = 0;
            long drawTicks = 0;
            int visitedSkipped = 0;
            int offscreenSkipped = 0;
            int tinySkipped = 0;
            int staleSkipped = 0;
            int drawnConnections = 0;

            long setupStart = diagnostics ? Stopwatch.GetTimestamp() : 0;

            int thickness = Settings.ConnectionThickness.Value;
            bool drawVisitedConnections = Settings.DrawVisitedConnections.Value;
            var unlockedColor = Settings.ConnectionColor.Value;
            var lockedColor = Settings.ConnectionColorLocked.Value;

            var displaySize = ImGui.GetIO().DisplaySize;
            var drawList = AtlasBackground();
            uint unlockedPackedColor = GetCachedImGuiColor(unlockedColor);
            uint lockedPackedColor = GetCachedImGuiColor(lockedColor);

            float minX = -ConnectionViewportPadding;
            float minY = -ConnectionViewportPadding;
            float maxX = displaySize.X + ConnectionViewportPadding;
            float maxY = displaySize.Y + ConnectionViewportPadding;

            if (diagnostics) setupTicks = Stopwatch.GetTimestamp() - setupStart;
            long loopStart = diagnostics ? Stopwatch.GetTimestamp() : 0;

            
            
            for (int i = 0; i < _visibleConnectionSegments.Count; i++)
            {
                var segment = _visibleConnectionSegments[i];
                if (!drawVisitedConnections && (segment.SourceVisited || segment.TargetVisited))
                {
                    visitedSkipped++;
                    continue;
                }

                if (!TryGetFrameCenter(segment.Source, out var a) || !TryGetFrameCenter(segment.Target, out var b))
                {
                    staleSkipped++;
                    continue;
                }

                long cullStart = diagnostics ? Stopwatch.GetTimestamp() : 0;

                if ((a.X < minX && b.X < minX) ||
                    (a.X > maxX && b.X > maxX) ||
                    (a.Y < minY && b.Y < minY) ||
                    (a.Y > maxY && b.Y > maxY))
                {
                    if (diagnostics) cullTicks += Stopwatch.GetTimestamp() - cullStart;
                    offscreenSkipped++;
                    continue;
                }

                if (Vector2.DistanceSquared(a, b) <= MinConnectionLengthSquared)
                {
                    if (diagnostics) cullTicks += Stopwatch.GetTimestamp() - cullStart;
                    tinySkipped++;
                    continue;
                }

                if (diagnostics) cullTicks += Stopwatch.GetTimestamp() - cullStart;

                long drawStart = diagnostics ? Stopwatch.GetTimestamp() : 0;
                drawList.AddLine(a, b, (segment.SourceUnlocked && segment.TargetUnlocked) ? unlockedPackedColor : lockedPackedColor, thickness);
                if (diagnostics) drawTicks += Stopwatch.GetTimestamp() - drawStart;
                drawnConnections++;
            }

            if (!diagnostics)
                return;

            loopTicks = Stopwatch.GetTimestamp() - loopStart;
            long totalTicks = Stopwatch.GetTimestamp() - totalStart;

            ReportProfileElapsedTicks("Connections setup", setupTicks);
            ReportProfileElapsedTicks("Connections loop total", loopTicks);
            ReportProfileElapsedTicks("Connections culling", cullTicks);
            ReportProfileElapsedTicks("Connections draw AddLine", drawTicks);

            double totalMs = totalTicks * 1000.0 / Stopwatch.Frequency;
            if (totalMs >= Settings.PerformanceSpikeThresholdMs.Value)
                ReportConnectionDiagnosticSummary(totalMs, _visibleConnectionSegments.Count, drawnConnections, visitedSkipped, offscreenSkipped, tinySkipped, staleSkipped);
        }

        private void ReportConnectionDiagnosticSummary(
            double totalMs,
            int preparedSegments,
            int drawnConnections,
            int visitedSkipped,
            int offscreenSkipped,
            int tinySkipped,
            int staleSkipped)
        {
            if (!Settings.DebugMode.Value || !Settings.PerformanceProfiling.Value)
                return;

            long now = Environment.TickCount64;
            if (now - _lastConnectionDiagnosticLogMs < 500)
                return;

            _lastConnectionDiagnosticLogMs = now;
            WritePerformanceSpikeDetails(
                "Connections diagnostics",
                totalMs,
                $"prepared={preparedSegments}, drawn={drawnConnections}, visitedSkip={visitedSkipped}, offscreenSkip={offscreenSkipped}, tinySkip={tinySkipped}, staleSkip={staleSkipped}");
        }

        private void RenderWaypoints()
        {
            if (!Settings.ShowWaypointsOnAtlas.Value) return;
            var wps = Settings.Waypoints;
            if (wps is null || wps.Count == 0) return;

            for (int i = 0; i < wps.Count; i++)
            {
                var wp = wps[i];
                if (!wp.Enabled) continue;
                var key = (wp.X, wp.Y);
                if (!_nodeByCoord.TryGetValue(key, out var nd) || nd?.Element is null) continue;
                if (!TryGetFrameCenter(nd, out var center) || (HasAtlasClip && !InAtlasView(center))) continue;
                var color = Color.FromArgb(wp.ColorArgb);
                var thickness = Settings.WaypointRingThickness.Value + (wp.Selected ? 1 : 0);
                DrawCircleFast(center, Settings.WaypointRingRadius.Value, color, thickness, WaypointCircleSegments);

                
                var top = center + new Vector2(0, -Settings.WaypointRingRadius.Value - 6);
                var left = top + new Vector2(-6, 12);
                var right = top + new Vector2(6, 12);
                DrawTriangleFilled(top, left, right, color);
            }
        }

        private void RenderWaypointArrows()
        {
            if (!Settings.ShowWaypointArrowsOnAtlas.Value) return;
            var wps = Settings.Waypoints;
            if (wps is null || wps.Count == 0) return;
            var ds = ImGui.GetIO().DisplaySize;
            var w = ds.X;
            var h = ds.Y;

            for (int wi = 0; wi < wps.Count; wi++)
            {
                var wp = wps[wi];
                if (!wp.Enabled) continue;

                var coordinate = (wp.X, wp.Y);
                _nodeByCoord.TryGetValue(coordinate, out var liveNode);

                if (!TryGetCalibratedNavigationTargetCenter(
                        wp.X,
                        wp.Y,
                        liveNode,
                        out var target,
                        allowRawOnScreen: true,
                        forceTransformRebuild: false,
                        allowFarOffscreen: true))
                {
                    continue;
                }

                var colorArrow = Color.FromArgb(wp.ColorArgb);
                var debugOrigin = new Vector2(w * 0.5f, h * 0.5f);
                bool debugOnScreen = target.X > 0 && target.X < w && target.Y > 0 && target.Y < h;
                if (liveNode != null && (!debugOnScreen || IsNavigationTargetSuspicious(target)))
                    AppendNavigationDebug("WaypointArrow", liveNode, debugOrigin, target, debugOnScreen ? "suspicious on-screen waypoint target" : $"off-screen waypoint target wp={wp.Name} coord={wp.X},{wp.Y}");

                
                if (target.X > 0 && target.X < w && target.Y > 0 && target.Y < h)
                {
                    
                    
                    
                    
                    if (!wp.ShowLabel || liveNode?.Element is null)
                        continue;

                    var mapLabel = liveNode.Element.Area?.Name;
                    if (string.IsNullOrWhiteSpace(mapLabel) && Utility.TryGetAnyMapName(liveNode, out var nm))
                        mapLabel = nm;

                    var waypointLabel = wp.Name?.Trim();
                    var hasCustomWaypointLabel = !string.IsNullOrWhiteSpace(waypointLabel) &&
                        !string.Equals(waypointLabel, mapLabel, StringComparison.OrdinalIgnoreCase);

                    if (!hasCustomWaypointLabel && WouldMainOverlayRenderMapNameLabel(liveNode))
                        continue;

                    var label = hasCustomWaypointLabel ? waypointLabel : mapLabel;
                    if (string.IsNullOrWhiteSpace(label))
                        label = waypointLabel;

                    if (!string.IsNullOrWhiteSpace(label))
                    {
                        var textColor = Settings.LabelUseBiomeColor.Value ? colorArrow : Settings.LabelTextColor.Value;
                        DrawCenteredLabelWithSettings(
                            label!,
                            target,
                            Settings.WaypointRingRadius.Value,
                            Settings.MapNameOffsetY.Value,
                            textColor);
                    }
                    continue;
                }

                
                var centerScreen = new Vector2(w * 0.5f, h * 0.5f);
                var dir = target - centerScreen;
                if (dir.LengthSquared() < 0.001f) continue;
                dir = Vector2.Normalize(dir);

                float margin = 30f;
                var edge = new Vector2(
                    Clamp(centerScreen.X + dir.X * 99999f, margin, w - margin),
                    Clamp(centerScreen.Y + dir.Y * 99999f, margin, h - margin));

                
                float t = float.PositiveInfinity;
                if (Math.Abs(dir.X) > 1e-5f)
                {
                    var tx1 = (margin - centerScreen.X) / dir.X;
                    var tx2 = ((w - margin) - centerScreen.X) / dir.X;
                    if (tx1 > 0) t = Math.Min(t, tx1);
                    if (tx2 > 0) t = Math.Min(t, tx2);
                }
                if (Math.Abs(dir.Y) > 1e-5f)
                {
                    var ty1 = (margin - centerScreen.Y) / dir.Y;
                    var ty2 = ((h - margin) - centerScreen.Y) / dir.Y;
                    if (ty1 > 0) t = Math.Min(t, ty1);
                    if (ty2 > 0) t = Math.Min(t, ty2);
                }
                if (float.IsFinite(t)) edge = centerScreen + dir * t;

                var back = edge - dir * 24f;
                var perp = new Vector2(-dir.Y, dir.X);
                var p1 = edge;
                var p2 = back + perp * 12f;
                var p3 = back - perp * 12f;

                DrawTriangleFilled(p1, p2, p3, colorArrow);
			}
		}

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        private void DrawTriangleFilled(Vector2 p1, Vector2 p2, Vector2 p3, Color color)
        {
            
            
            var dl = AtlasBackground();
            var col = ToImGuiColor(color);
            dl.AddTriangleFilled(p1, p2, p3, col);
        }

        private static uint ToImGuiColor(Color color)
        {
            return ImGui.ColorConvertFloat4ToU32(new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f));
        }

        private void DrawCircleFast(Vector2 center, float radius, Color color, float thickness, int segments)
        {
            
            
            
            
            
            if (radius <= 0f || thickness <= 0f || color.A <= 0)
                return;

            var displaySize = _currentRenderDisplaySize;
            if (displaySize.X <= 0f || displaySize.Y <= 0f)
                displaySize = ImGui.GetIO().DisplaySize;

            var pad = radius + RingViewportPadding;
            if (center.X < -pad || center.Y < -pad || center.X > displaySize.X + pad || center.Y > displaySize.Y + pad)
                return;

            if (Settings.FastRingRendering.Value)
                segments = GetAdaptiveRingSegments(radius, thickness, segments);

            if (segments < 5)
                segments = 5;

            var dl = AtlasBackground();
            dl.AddCircle(center, radius, GetCachedImGuiColor(color), segments, thickness);
        }

        private int GetAdaptiveRingSegments(float radius, float thickness, int requestedSegments)
        {
            
            
            
            int maxSegments = Settings.FastRingMaxSegments.Value;
            if (maxSegments < 5) maxSegments = 5;
            if (maxSegments > 32) maxSegments = 32;

            int adaptive;
            if (radius <= 14f) adaptive = 5;
            else if (radius <= 22f) adaptive = 6;
            else if (radius <= 30f) adaptive = 7;
            else if (radius <= 42f) adaptive = 8;
            else adaptive = 10;

            if (thickness >= 5f && adaptive > 8)
                adaptive = 8;

            int result = requestedSegments;
            if (result > adaptive) result = adaptive;
            if (result > maxSegments) result = maxSegments;
            return result;
        }

        private uint GetCachedImGuiColor(Color color)
        {
            int key = color.ToArgb();
            if (_imguiColorCache.TryGetValue(key, out var packed))
                return packed;

            packed = ToImGuiColor(color);
            if (_imguiColorCache.Count >= ImGuiColorCacheMaxEntries)
                _imguiColorCache.Clear();

            _imguiColorCache[key] = packed;
            return packed;
        }

        private Vector2 MeasureTextCached(string text)
        {
            if (string.IsNullOrEmpty(text))
                return Vector2.Zero;

            if (_labelSizeCache.TryGetValue(text, out var size))
                return size;

            size = Graphics.MeasureText(text);
            if (_labelSizeCache.Count >= LabelSizeCacheMaxEntries)
                _labelSizeCache.Clear();

            _labelSizeCache[text] = size;
            return size;
        }

        private void DrawCenteredLabelWithSettings(string text, Vector2 center, float radius, int offsetY, Color textColor)
        {
            
            
            var size = MeasureTextCached(text);
            var pos = new Vector2(center.X - size.X / 2f, center.Y - (radius + offsetY));
            DrawTextWithLabelSettings(text, pos, textColor);
        }

        private static Vector2 SnapTextPos(Vector2 pos)
        {
            return new Vector2((float)Math.Round(pos.X), (float)Math.Round(pos.Y));
        }

        private void DrawTextWithLabelSettings(string text, Vector2 pos, Color textColor)
        {
            
            
            pos = SnapTextPos(pos);

            if (Settings.LabelOutline.Value)
            {
                
                
                
                int t = Math.Max(1, Settings.LabelOutlineThickness.Value);
                for (int d = 1; d <= t; d++)
                {
                    DrawAtlasText(text, new Vector2(pos.X - d, pos.Y), Color.Black);
                    DrawAtlasText(text, new Vector2(pos.X + d, pos.Y), Color.Black);
                    DrawAtlasText(text, new Vector2(pos.X, pos.Y - d), Color.Black);
                    DrawAtlasText(text, new Vector2(pos.X, pos.Y + d), Color.Black);
                    DrawAtlasText(text, new Vector2(pos.X - d, pos.Y - d), Color.Black);
                    DrawAtlasText(text, new Vector2(pos.X + d, pos.Y - d), Color.Black);
                    DrawAtlasText(text, new Vector2(pos.X - d, pos.Y + d), Color.Black);
                    DrawAtlasText(text, new Vector2(pos.X + d, pos.Y + d), Color.Black);
                }
            }

            if (Settings.LabelBold.Value)
            {
                
                
                DrawAtlasText(text, new Vector2(pos.X, pos.Y + 1), textColor);
            }

            DrawAtlasText(text, pos, textColor);
        }

        private void RenderShortestPath()
        {
            if (_shortestPaths.Count == 0) return;

            int thickness = Settings.ShortestPathThickness.Value;
            var io = ImGui.GetIO();
            float viewportDiagonal = MathF.Sqrt(io.DisplaySize.X * io.DisplaySize.X + io.DisplaySize.Y * io.DisplaySize.Y);

            
            
            
            float maxSegmentLength = MathF.Max(520f, viewportDiagonal * 0.42f);
            float maxSegmentLengthSq = maxSegmentLength * maxSegmentLength;
            float maxSaneCoordinate = MathF.Max(io.DisplaySize.X, io.DisplaySize.Y) * 3.0f;

            for (int pathIndex = 0; pathIndex < _shortestPaths.Count; pathIndex++)
            {
                var path = _shortestPaths[pathIndex];
                if (path.Count < 2)
                    continue;

                var color = GetShortestPathRenderColor(path[^1]);

                Vector2 prevPos = default;
                (int x, int y) prevCoord = default;
                bool hasPrev = false;

                for (int i = 0; i < path.Count; i++)
                {
                    var coord = path[i];
                    if (!TryGetShortestPathScreenPosition(coord, maxSaneCoordinate, out var pos))
                    {
                        hasPrev = false;
                        continue;
                    }

                    if (hasPrev)
                    {
                        Vector2 drawFrom = prevPos;
                        Vector2 drawTo = pos;
                        float distanceSq = Vector2.DistanceSquared(drawFrom, drawTo);

                        
                        
                        
                        if (distanceSq > maxSegmentLengthSq)
                        {
                            if (_shortestPathStableScreenByCoord.TryGetValue(prevCoord, out var stableFrom))
                            {
                                float stableDistSq = Vector2.DistanceSquared(stableFrom, drawTo);
                                if (stableDistSq <= maxSegmentLengthSq)
                                {
                                    drawFrom = stableFrom;
                                    distanceSq = stableDistSq;
                                }
                            }
                        }

                        if (distanceSq > maxSegmentLengthSq && _shortestPathStableScreenByCoord.TryGetValue(coord, out var stableTo))
                        {
                            float stableDistSq = Vector2.DistanceSquared(drawFrom, stableTo);
                            if (stableDistSq <= maxSegmentLengthSq)
                            {
                                drawTo = stableTo;
                                distanceSq = stableDistSq;
                            }
                        }

                        if (distanceSq <= maxSegmentLengthSq && distanceSq > MinConnectionLengthSquared)
                        {
                            DrawAtlasLine(drawFrom, drawTo, thickness, color);
                            _shortestPathStableScreenByCoord[prevCoord] = drawFrom;
                            _shortestPathStableScreenByCoord[coord] = drawTo;
                        }
                    }

                    prevPos = pos;
                    prevCoord = coord;
                    hasPrev = true;
                }

                
                
                var last = path[^1];
                if (TryGetShortestPathScreenPosition(last, maxSaneCoordinate, out var p))
                {
                    var label = $"{path.Count - 1} steps";
                    var textSize = ImGui.CalcTextSize(label);
                    
                    
                    
                    
                    var ringRadius = Settings.WaypointRingRadius.Value;
                    var yOffset = ringRadius + 4f;
                    if (yOffset < 20f) yOffset = 20f;
                    else if (yOffset > 34f) yOffset = 34f;
                    var labelPos = new Vector2(p.X - textSize.X * 0.5f, p.Y + yOffset);
                    DrawAtlasText(label, labelPos, color);
                }
            }
        }

        private Color GetShortestPathRenderColor((int x, int y) targetCoord)
        {
            var wps = Settings.Waypoints;
            if (wps is null || wps.Count == 0)
                return Settings.ShortestPathColor.Value;

            for (int i = 0; i < wps.Count; i++)
            {
                var wp = wps[i];
                if (!wp.Enabled || !wp.Selected || !wp.AutoFavoriteMap)
                    continue;

                if (wp.X == targetCoord.x && wp.Y == targetCoord.y)
                    return Color.FromArgb(wp.ColorArgb);
            }

            return Settings.ShortestPathColor.Value;
        }

        private bool TryGetShortestPathScreenPosition((int x, int y) coord, float maxSaneCoordinate, out Vector2 pos)
        {
            pos = default;

            if (!_nodeByCoord.TryGetValue(coord, out var nd) || nd?.Element is null)
            {
                
                
                
                return _shortestPathStableScreenByCoord.TryGetValue(coord, out pos);
            }

            if (!TryGetFrameCenter(nd, out pos) || !IsSaneShortestPathPosition(pos, maxSaneCoordinate))
            {
                return _shortestPathStableScreenByCoord.TryGetValue(coord, out pos);
            }

            
            
            _shortestPathStableScreenByCoord[coord] = pos;
            return true;
        }

        private static bool IsSaneShortestPathPosition(Vector2 pos, float maxSaneCoordinate)
        {
            if (float.IsNaN(pos.X) || float.IsNaN(pos.Y) || float.IsInfinity(pos.X) || float.IsInfinity(pos.Y))
                return false;

            return MathF.Abs(pos.X) <= maxSaneCoordinate && MathF.Abs(pos.Y) <= maxSaneCoordinate;
        }

        private string GetMapStatusPrefix(bool completed, bool attempted, bool locked, bool visited, bool unlocked)
        {
            if (locked)
                return "Locked";

            if (completed)
                return "Completed";

            if (attempted)
                return "Attempted";

            if (unlocked || visited)
                return "Runnable";

            return "Locked";
        }

        
        
        
        
        private bool WouldMainOverlayRenderMapNameLabel(AtlasNodeDescription nd)
        {
            if (!(Settings.ShowLabels.Value && Settings.ShowMapNames.Value))
                return false;

            
            if (Settings.HideCompletedMaps.Value && Utility.IsMapCompleted(nd))
                return false;
            if (Settings.HideAttemptedMaps.Value && Utility.IsMapAttempted(nd))
                return false;
            if (Settings.HideLockedMaps.Value && Utility.IsMapLocked(nd))
                return false;

            var biome = Utility.TryGetBiome(nd);

            
            bool biomeVisible = biome != Biome.Unknown && Settings.Visible.TryGetValue(biome, out var on) && on.Value;
            var sflags = Utility.TryGetSpecialFlags(nd);
            bool specialWanted =
                (HasAnyMechanicHighlightEnabled() && IsAnyMechanicHighlightEnabled(Utility.TryGetMechanicNames(nd))) ||
                ((sflags & Utility.SpecialFlags.UniqueMap) != 0 && Settings.HighlightUniqueMaps.Value) ||
                ((sflags & Utility.SpecialFlags.DeadlyBoss) != 0 && Settings.HighlightDeadlyBoss.Value) ||
                ((sflags & Utility.SpecialFlags.MomentofZen) != 0 && Settings.HighlightMomentofZen.Value) ||
                ((sflags & Utility.SpecialFlags.CorruptedNexus) != 0 && Settings.HighlightCorruptedNexus.Value) ||
                ((sflags & Utility.SpecialFlags.Cleansed) != 0 && Settings.HighlightCleansed.Value) ||
                ((sflags & Utility.SpecialFlags.AreaContainsAbyss) != 0 && Settings.HighlightAreaContainsAbyss.Value) ||
                ((sflags & Utility.SpecialFlags.AreaContainsExpedition) != 0 && Settings.HighlightAreaContainsExpedition.Value);

            bool preferredWanted = false;
            if (Settings.HighlightPreferredMaps.Value && TryGetCachedNodeTokens(nd, out var nameToken, out var idToken))
            {
                
                preferredWanted =
                    (nameToken.Length != 0 && _preferredTokensExact.Contains(nameToken)) ||
                    (idToken.Length != 0 && _preferredTokensExact.Contains(idToken));
            }

            
            
            if (Utility.TryGetAnyMapName(nd, sflags, out var mapName) && !string.IsNullOrWhiteSpace(mapName))
                return true;

            if (!biomeVisible && !(specialWanted || preferredWanted))
                return false;

            
            return Settings.Colors.ContainsKey(biome);
        }

        private bool HasAnyTowerHighlightEnabled()
        {
            if (Settings.TowerHighlights == null || Settings.TowerHighlights.Count == 0)
                return false;

            foreach (var kvp in Settings.TowerHighlights)
            {
                if (kvp.Value != null && kvp.Value.Value)
                    return true;
            }

            return false;
        }

        private bool TryGetHighlightedTowerName(string? cachedName, out string? towerName)
        {
            towerName = null;
            if (Settings.TowerHighlights == null)
                return false;

            towerName = cachedName;
            if (string.IsNullOrWhiteSpace(towerName))
                return false;

            return Settings.TowerHighlights.TryGetValue(towerName, out var node) && node.Value;
        }

        private System.Drawing.Color GetTowerHighlightColor(string towerName)
        {
            if (Settings.TowerHighlightColors != null &&
                Settings.TowerHighlightColors.TryGetValue(towerName, out var colorNode) &&
                colorNode != null)
            {
                return colorNode.Value;
            }

            return Settings.TowerHighlightRingColor.Value;
        }

        private bool HasAnyMechanicHighlightEnabled()
        {
            if (Settings.MechanicHighlights == null || Settings.MechanicHighlights.Count == 0)
                return false;

            foreach (var kvp in Settings.MechanicHighlights)
            {
                if (kvp.Value != null && kvp.Value.Value)
                    return true;
            }

            return false;
        }

        private bool IsMechanicHighlightEnabled(string name)
        {
            return Settings.MechanicHighlights != null && Settings.MechanicHighlights.TryGetValue(name, out var node) && node.Value;
        }

        private bool IsAnyMechanicHighlightEnabled(IReadOnlyList<string> names)
        {
            if (names == null || names.Count == 0)
                return false;

            for (int i = 0; i < names.Count; i++)
            {
                if (IsMechanicHighlightEnabled(names[i]))
                    return true;
            }

            return false;
        }

        private void RenderTowerRange()
        {
            if (!TryGetTowerRangeOrigin(out var origin)) return;
            if (!_nodeByCoord.TryGetValue((origin.X, origin.Y), out var originNd) || originNd?.Element is null) return;


            const int range = 11;
            var col = Settings.TowerRangeColor.Value;
            if (!Settings.DrawTowerRange.Value) return;
            if (!TryGetFrameCenter(originNd, out var originPos)) return;

            
            
            
            bool originIsTower = IsTower(originNd.Element);


            if (!originIsTower && originNd.Element.IsVisited)
                return;

            int count = 0;
            foreach (var kv in _nodeByCoord)
            {
                var nd = kv.Value;
                if (nd?.Element is null) continue;
                if (!TryGetCoordinate(nd, out var c)) continue;

                
                if (c.X == origin.X && c.Y == origin.Y) continue;

                if (Distance(origin, c) > range) continue;

                bool isTower = IsTower(nd.Element);
                if (originIsTower)
                {
                    if (isTower) continue; 
                    
                    if (nd.Element.Area?.Name?.Equals("Lost Towers", StringComparison.OrdinalIgnoreCase) == true)
                        continue;

                    if (nd.Element.IsVisited) continue;
                }
                else
                {
                    if (!isTower) continue; 

                    if (nd.Element.IsVisited) continue;
                }

                if (!TryGetFrameCenter(nd, out var pos)) continue;
                DrawCircleFast(pos, Settings.NodeRadius.Value + 10, col, 2, 20);
                DrawAtlasLine(originPos, pos, 1, col);
                count++;
            }

            var label = originIsTower ? $"{count} maps in tower range" : $"{count} towers in range";
            DrawAtlasText(label, originPos + new Vector2(12, 12), col);
        }


        private void InvalidateWaypointAtlasCache()
        {
            _waypointAtlasRows.Clear();
            _waypointAtlasBuildIndex = 0;
            _waypointAtlasBuildActive = true;
            _waypointAtlasCachedSearch = Utility.NormalizeToken(_atlasSearch);
            _waypointAtlasCachedUnlockedOnly = Settings.WaypointAtlasUnlockedOnly.Value;
            _waypointAtlasCachedHideCompleted = Settings.HideCompletedMaps.Value;
            _waypointAtlasCachedHideAttempted = Settings.HideAttemptedMaps.Value;
            _waypointAtlasCachedHideLocked = Settings.HideLockedMaps.Value;
            _waypointAtlasCachedMaxItems = Settings.WaypointAtlasMaxItems.Value;
            _waypointAtlasCachedNodeCount = _atlasNodes?.Length ?? 0;
        }

        private void InvalidateWaypointMechanicCache()
        {
            _waypointMechanicRows.Clear();
            _waypointMechanicBuildIndex = 0;
            _waypointMechanicBuildActive = true;
            _waypointMechanicCachedSearch = Utility.NormalizeToken(_mechanicSearch);
            _waypointMechanicCachedUnlockedOnly = Settings.WaypointAtlasUnlockedOnly.Value;
            _waypointMechanicCachedHideCompleted = Settings.HideCompletedMaps.Value;
            _waypointMechanicCachedHideAttempted = Settings.HideAttemptedMaps.Value;
            _waypointMechanicCachedHideLocked = Settings.HideLockedMaps.Value;
            _waypointMechanicCachedMaxItems = Settings.WaypointAtlasMaxItems.Value;
            _waypointMechanicCachedNodeCount = _atlasNodes?.Length ?? 0;
        }

        private void EnsureWaypointAtlasCacheCurrent()
        {
            var search = Utility.NormalizeToken(_atlasSearch);
            var nodeCount = _atlasNodes?.Length ?? 0;

            if (!_waypointAtlasBuildActive &&
                _waypointAtlasCachedSearch == search &&
                _waypointAtlasCachedUnlockedOnly == Settings.WaypointAtlasUnlockedOnly.Value &&
                _waypointAtlasCachedHideCompleted == Settings.HideCompletedMaps.Value &&
                _waypointAtlasCachedHideAttempted == Settings.HideAttemptedMaps.Value &&
                _waypointAtlasCachedHideLocked == Settings.HideLockedMaps.Value &&
                _waypointAtlasCachedMaxItems == Settings.WaypointAtlasMaxItems.Value &&
                _waypointAtlasCachedNodeCount == nodeCount)
            {
                return;
            }

            if (_waypointAtlasCachedSearch != search ||
                _waypointAtlasCachedUnlockedOnly != Settings.WaypointAtlasUnlockedOnly.Value ||
                _waypointAtlasCachedHideCompleted != Settings.HideCompletedMaps.Value ||
                _waypointAtlasCachedHideAttempted != Settings.HideAttemptedMaps.Value ||
                _waypointAtlasCachedHideLocked != Settings.HideLockedMaps.Value ||
                _waypointAtlasCachedMaxItems != Settings.WaypointAtlasMaxItems.Value ||
                _waypointAtlasCachedNodeCount != nodeCount)
            {
                InvalidateWaypointAtlasCache();
            }
        }

        private void EnsureWaypointMechanicCacheCurrent()
        {
            var search = Utility.NormalizeToken(_mechanicSearch);
            var nodeCount = _atlasNodes?.Length ?? 0;

            if (!_waypointMechanicBuildActive &&
                _waypointMechanicCachedSearch == search &&
                _waypointMechanicCachedUnlockedOnly == Settings.WaypointAtlasUnlockedOnly.Value &&
                _waypointMechanicCachedHideCompleted == Settings.HideCompletedMaps.Value &&
                _waypointMechanicCachedHideAttempted == Settings.HideAttemptedMaps.Value &&
                _waypointMechanicCachedHideLocked == Settings.HideLockedMaps.Value &&
                _waypointMechanicCachedMaxItems == Settings.WaypointAtlasMaxItems.Value &&
                _waypointMechanicCachedNodeCount == nodeCount)
            {
                return;
            }

            if (_waypointMechanicCachedSearch != search ||
                _waypointMechanicCachedUnlockedOnly != Settings.WaypointAtlasUnlockedOnly.Value ||
                _waypointMechanicCachedHideCompleted != Settings.HideCompletedMaps.Value ||
                _waypointMechanicCachedHideAttempted != Settings.HideAttemptedMaps.Value ||
                _waypointMechanicCachedHideLocked != Settings.HideLockedMaps.Value ||
                _waypointMechanicCachedMaxItems != Settings.WaypointAtlasMaxItems.Value ||
                _waypointMechanicCachedNodeCount != nodeCount)
            {
                InvalidateWaypointMechanicCache();
            }
        }

        private void ProcessWaypointAtlasCacheBudget()
        {
            EnsureWaypointAtlasCacheCurrent();

            if (!_waypointAtlasBuildActive || _atlasNodes == null)
                return;

            using var waypointAtlasBuildProfile = ProfileScope("Build waypoint atlas search cache");

            var maxItems = Settings.WaypointAtlasMaxItems.Value;
            var searchTok = _waypointAtlasCachedSearch;
            int processed = 0;

            while (_waypointAtlasBuildIndex < _atlasNodes.Length &&
                   processed < WaypointAtlasBuildBudgetPerFrame)
            {
                var nd = _atlasNodes[_waypointAtlasBuildIndex++];
                processed++;

                if (nd?.Element is null) continue;

                if (_waypointAtlasCachedHideCompleted && Utility.IsMapCompleted(nd))
                    continue;
                if (_waypointAtlasCachedHideAttempted && Utility.IsMapAttempted(nd))
                    continue;
                if (_waypointAtlasCachedHideLocked && Utility.IsMapLocked(nd))
                    continue;
                if (_waypointAtlasCachedUnlockedOnly && !(Utility.TryIsUnlocked(nd, out var un) && un))
                    continue;

                if (!Utility.TryGetAnyMapName(nd, out var mapName) || string.IsNullOrWhiteSpace(mapName))
                    continue;

                if (searchTok.Length != 0)
                {
                    var tok = Utility.NormalizeToken(mapName);
                    if (!tok.Contains(searchTok, StringComparison.Ordinal))
                        continue;
                }

                var coord = nd.Coordinate;
                _waypointAtlasRows.Add(new WaypointAtlasRow(nd, mapName, Utility.TryGetBiome(nd).ToString(), coord.X, coord.Y));
            }

            if (_waypointAtlasBuildIndex >= _atlasNodes.Length)
            {
                SortWaypointAtlasRowsBySteps();
                _waypointAtlasBuildActive = false;
            }
        }

        private void ProcessWaypointMechanicCacheBudget()
        {
            EnsureWaypointMechanicCacheCurrent();

            if (!_waypointMechanicBuildActive || _atlasNodes == null)
                return;

            using var waypointMechanicBuildProfile = ProfileScope("Build waypoint mechanic search cache");

            var maxItems = Settings.WaypointAtlasMaxItems.Value;
            var searchTok = _waypointMechanicCachedSearch;
            int processed = 0;

            while (_waypointMechanicBuildIndex < _atlasNodes.Length &&
                   processed < WaypointAtlasBuildBudgetPerFrame)
            {
                var nd = _atlasNodes[_waypointMechanicBuildIndex++];
                processed++;

                if (nd?.Element is null) continue;

                if (_waypointMechanicCachedHideCompleted && Utility.IsMapCompleted(nd))
                    continue;
                if (_waypointMechanicCachedHideAttempted && Utility.IsMapAttempted(nd))
                    continue;
                if (_waypointMechanicCachedHideLocked && Utility.IsMapLocked(nd))
                    continue;
                if (_waypointMechanicCachedUnlockedOnly && !(Utility.TryIsUnlocked(nd, out var un) && un))
                    continue;

                var mechanicNames = Utility.TryGetMechanicNames(nd);
                if (mechanicNames.Count == 0)
                    continue;

                if (!Utility.TryGetAnyMapName(nd, out var mapName) || string.IsNullOrWhiteSpace(mapName))
                    mapName = $"Atlas node {nd.Coordinate.X},{nd.Coordinate.Y}";

                var mechanicText = string.Join(", ", mechanicNames);

                if (searchTok.Length != 0)
                {
                    var mapTok = Utility.NormalizeToken(mapName);
                    var mechanicTok = Utility.NormalizeToken(mechanicText);
                    if (!mapTok.Contains(searchTok, StringComparison.Ordinal) &&
                        !mechanicTok.Contains(searchTok, StringComparison.Ordinal))
                    {
                        continue;
                    }
                }

                var coord = nd.Coordinate;
                _waypointMechanicRows.Add(new WaypointMechanicRow(nd, mapName, mechanicText, Utility.TryGetBiome(nd).ToString(), coord.X, coord.Y));
            }

            if (_waypointMechanicBuildIndex >= _atlasNodes.Length)
            {
                SortWaypointMechanicRowsBySteps();
                _waypointMechanicBuildActive = false;
            }
        }


        private void SortWaypointAtlasRowsBySteps()
        {
            _waypointAtlasRows.Sort((a, b) => CompareAtlasNavigatorRows(a.X, a.Y, a.Name, b.X, b.Y, b.Name));
        }

        private void SortWaypointMechanicRowsBySteps()
        {
            _waypointMechanicRows.Sort((a, b) => CompareAtlasNavigatorRows(a.X, a.Y, a.MapName, b.X, b.Y, b.MapName));
        }

        private int CompareAtlasNavigatorRows(int ax, int ay, string aName, int bx, int by, string bName)
        {
            bool hasA = TryGetAtlasRouteSteps(ax, ay, out var aSteps);
            bool hasB = TryGetAtlasRouteSteps(bx, by, out var bSteps);

            if (hasA && hasB)
            {
                int bySteps = aSteps.CompareTo(bSteps);
                if (bySteps != 0) return bySteps;
            }
            else if (hasA)
            {
                return -1;
            }
            else if (hasB)
            {
                return 1;
            }

            int byName = string.Compare(aName, bName, StringComparison.OrdinalIgnoreCase);
            if (byName != 0) return byName;

            int byX = ax.CompareTo(bx);
            return byX != 0 ? byX : ay.CompareTo(by);
        }

        private bool PassesNavigatorStepsFilter(int x, int y, out int steps)
        {
            bool hasSteps = TryGetAtlasRouteSteps(x, y, out steps);
            int minSteps = Math.Max(0, _navigatorMinSteps);
            int maxSteps = Math.Max(0, _navigatorMaxSteps);

            
            if (minSteps == 0 && maxSteps == 0)
                return true;

            if (!hasSteps)
                return false;

            if (steps < minSteps)
                return false;

            return maxSteps == 0 || steps <= maxSteps;
        }

        private void DrawNavigatorStepsFilterControls(string idSuffix)
        {
            ImGui.Text("Steps:");
            ImGui.SameLine();
            ImGui.TextDisabled("min");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(48);
            if (ImGui.InputInt($"##steps_min_{idSuffix}", ref _navigatorMinSteps, 0, 0))
                _navigatorMinSteps = Math.Clamp(_navigatorMinSteps, 0, 999);

            ImGui.SameLine();
            ImGui.TextDisabled("max");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(48);
            if (ImGui.InputInt($"##steps_max_{idSuffix}", ref _navigatorMaxSteps, 0, 0))
                _navigatorMaxSteps = Math.Clamp(_navigatorMaxSteps, 0, 999);

            ImGui.SameLine();
            if (ImGui.SmallButton($"Clear##steps_clear_{idSuffix}"))
            {
                _navigatorMinSteps = 0;
                _navigatorMaxSteps = 0;
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("0 / 0 disables the Steps filter. Max = 0 means no upper limit.");
        }

        private void RenderWaypointPanel()
        {

            if (!_waypointPanelOpen || HasSideClip || HasDeviceClip) return;
            if (!Settings.WaypointsEnabled.Value) return;

            
            ImGui.SetNextWindowSize(new Vector2(980, 680), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSizeConstraints(new Vector2(680, 420), new Vector2(float.MaxValue, float.MaxValue));

            var flags = ImGuiWindowFlags.None;
            if (!ImGui.Begin("Atlas Navigator", ref _waypointPanelOpen, flags))
            {
                ImGui.End();
                return;
            }

            ImGui.TextDisabled("Hotkeys: Insert = add waypoint, Delete = remove hovered waypoint, End = toggle this window");
            bool showWp = Settings.ShowWaypointsOnAtlas.Value;
            if (ImGui.Checkbox("Show Waypoints", ref showWp))
                Settings.ShowWaypointsOnAtlas.Value = showWp;
            ImGui.SameLine();
            bool showArr = Settings.ShowWaypointArrowsOnAtlas.Value;
            if (ImGui.Checkbox("Show Direction Arrows", ref showArr))
                Settings.ShowWaypointArrowsOnAtlas.Value = showArr;

            bool atlasJumpEnabled = Settings.WaypointJumpEnabled.Value;
            if (ImGui.Checkbox("Enable Atlas Jump", ref atlasJumpEnabled))
                Settings.WaypointJumpEnabled.Value = atlasJumpEnabled;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Enables Jump buttons that pan the atlas to the selected map without moving the mouse.");

            ImGui.SameLine();
            bool drawShortestPath = Settings.DrawShortestPath.Value;
            if (ImGui.Checkbox("Draw shortest path to selected waypoint", ref drawShortestPath))
                Settings.DrawShortestPath.Value = drawShortestPath;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Draws the calculated route from the current atlas position to the selected waypoint.");

            ImGui.SameLine();
            DrawColorEdit("Shortest path color##navigator", Settings.ShortestPathColor.Value, c => Settings.ShortestPathColor.Value = c, false);

            ImGui.SameLine();
            bool advancedMode = _waypointPanelAdvancedMode;
            if (ImGui.Checkbox("Advanced", ref advancedMode))
                _waypointPanelAdvancedMode = advancedMode;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Shows technical coordinates for debugging. Hidden by default for a cleaner UI.");
            ImGui.Spacing();

            var wps = Settings.Waypoints;

            
            if (ImGui.Button("Clear All Waypoints"))
            {
                wps.Clear();
                _selectedWaypointCoord = null;
                _shortestPath.Clear();
                _shortestPaths.Clear();
            }
            ImGui.SameLine();
            ImGui.TextDisabled($"Count: {wps.Count}  |  Favorite auto: {CountAutoFavoriteWaypoints()}");

            ImGui.Separator();

            
            var wpsTableFlags =
                ImGuiTableFlags.RowBg |
                ImGuiTableFlags.BordersInnerH |
                ImGuiTableFlags.ScrollY |
                ImGuiTableFlags.SizingStretchProp |
                ImGuiTableFlags.Resizable;

            
            var wpsAvail = ImGui.GetContentRegionAvail();
            var rowHeight = ImGui.GetTextLineHeightWithSpacing();
            var targetWaypointRows = Math.Clamp(wps.Count + 4, 8, 18);
            var rowBasedWaypointHeight = rowHeight * targetWaypointRows + ImGui.GetFrameHeightWithSpacing();
            var weightedWaypointHeight = wpsAvail.Y * 0.45f;
            var maxWaypointHeight = Math.Max(180f, wpsAvail.Y * 0.62f);
            var wpsTableH = Math.Clamp(Math.Max(rowBasedWaypointHeight, weightedWaypointHeight), 170f, maxWaypointHeight);

            int waypointColumnCount = _waypointPanelAdvancedMode ? 8 : 7;
            if (ImGui.BeginTable("##wps", waypointColumnCount, wpsTableFlags, new Vector2(0, wpsTableH)))
            {
                using var waypointListProfile = ProfileScope("Render waypoint panel saved list");
                ImGui.TableSetupColumn("Route", ImGuiTableColumnFlags.WidthFixed, 54);
                ImGui.TableSetupColumn("Label", ImGuiTableColumnFlags.WidthFixed, 54);
                ImGui.TableSetupColumn("Marker", ImGuiTableColumnFlags.WidthFixed, 54);
                ImGui.TableSetupColumn("Map", ImGuiTableColumnFlags.WidthStretch);
                if (_waypointPanelAdvancedMode)
                    ImGui.TableSetupColumn("Coord", ImGuiTableColumnFlags.WidthFixed, 80);
                ImGui.TableSetupColumn("Steps", ImGuiTableColumnFlags.WidthFixed, 58);
                ImGui.TableSetupColumn("Jump", ImGuiTableColumnFlags.WidthFixed, 58);
                ImGui.TableSetupColumn("Remove", ImGuiTableColumnFlags.WidthFixed, 62);
                ImGui.TableHeadersRow();

                for (int i = 0; i < wps.Count; i++)
                {
                    var wp = wps[i];
                    ImGui.PushID(i);
                    ImGui.TableNextRow();

                    
                    ImGui.TableNextColumn();
                    bool selected = wp.Selected;
                    if (ImGui.Checkbox("##route", ref selected))
                    {
                        wp.Selected = selected;
                        wps[i] = wp;
                        SyncSelectedWaypoint();
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Route: include this waypoint in the shortest-path routing. Multiple waypoints can be selected.");

                    
                    ImGui.TableNextColumn();
                    bool showLabel = wp.ShowLabel;
                    if (ImGui.Checkbox("##label", ref showLabel))
                    {
                        wp.ShowLabel = showLabel;
                        wps[i] = wp;
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Label: show this map name directly on the Atlas.");

                    
                    ImGui.TableNextColumn();
                    var c = System.Drawing.Color.FromArgb(wp.ColorArgb);
                    var vec = new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, 1f);
                    
                    ImGui.SetNextItemWidth(ImGui.GetFrameHeight());
                    if (ImGui.ColorEdit4("##c", ref vec, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel))
                    {
                        var nc = System.Drawing.Color.FromArgb((int)(vec.X * 255), (int)(vec.Y * 255), (int)(vec.Z * 255));
                        wp.ColorArgb = nc.ToArgb();
                        wps[i] = wp;
                    }

                    
                    ImGui.TableNextColumn();
                    var name = wp.Name ?? string.Empty;
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.InputText($"##name_{i}", ref name, 64))
                    {
                        wp.Name = name;
                        wps[i] = wp;
                    }

                    
                    if (_waypointPanelAdvancedMode)
                    {
                        ImGui.TableNextColumn();
                        ImGui.Text($"{wp.X},{wp.Y}");
                    }

                    ImGui.TableNextColumn();
                    if (TryGetAtlasRouteSteps(wp.X, wp.Y, out var waypointSteps))
                        ImGui.TextUnformatted(waypointSteps.ToString());
                    else
                        ImGui.TextDisabled("-");

                    
                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton((Settings.WaypointJumpEnabled.Value ? "Jump" : "Jump off") + $"##wpjump_{i}"))
                    {
                        if (Settings.WaypointJumpEnabled.Value)
                            QueueWaypointJumpToCoord(wp.X, wp.Y);
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Pan atlas to this waypoint without moving the mouse.");

                    
                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton("Remove"))
                    {
                        bool wasSel = wp.Selected;
                        wps.RemoveAt(i);
                        i--;
                        if (wasSel) SyncSelectedWaypoint();
                        ImGui.PopID();
                        continue;
                    }

                    ImGui.PopID();
                }

                ImGui.EndTable();
            }


            ImGui.Separator();
            DrawFavoriteMapsPanel();

            ImGui.Separator();
            bool showStepsColumn = Settings.DrawShortestPath.Value;
            if (ImGui.TreeNodeEx("Atlas Maps", ImGuiTreeNodeFlags.DefaultOpen))
            {
                
                ImGui.AlignTextToFramePadding();
                ImGui.Text("Sort:");
                ImGui.SameLine();
                ImGui.TextDisabled("Steps");

                ImGui.SameLine();
                ImGui.Dummy(new Vector2(12, 0));
                ImGui.SameLine();

                ImGui.AlignTextToFramePadding();
                ImGui.Text("Max Items:");
                ImGui.SameLine();

                int maxItems = Settings.WaypointAtlasMaxItems.Value;
                ImGui.SetNextItemWidth(50);
                if (ImGui.InputInt("##max", ref maxItems, 0, 0))
                    Settings.WaypointAtlasMaxItems.Value = Math.Clamp(maxItems, 5, 250);

                
                ImGui.SameLine();
                if (ImGui.SmallButton("-##max"))
                    Settings.WaypointAtlasMaxItems.Value = Math.Clamp(Settings.WaypointAtlasMaxItems.Value - 5, 5, 250);
                ImGui.SameLine();
                if (ImGui.SmallButton("+##max"))
                    Settings.WaypointAtlasMaxItems.Value = Math.Clamp(Settings.WaypointAtlasMaxItems.Value + 5, 5, 250);

                ImGui.SameLine();
                bool unlockedOnly = Settings.WaypointAtlasUnlockedOnly.Value;
                if (ImGui.Checkbox("Unlocked Maps Only", ref unlockedOnly))
                    Settings.WaypointAtlasUnlockedOnly.Value = unlockedOnly;

                
                ImGui.Text("Search:");
                ImGui.SameLine();
                
                var searchWidth = Math.Max(180f, ImGui.GetContentRegionAvail().X * 0.35f);
                ImGui.SetNextItemWidth(searchWidth);
                ImGui.InputText("##search", ref _atlasSearch, 64);

                DrawNavigatorStepsFilterControls("atlas");

                ImGui.Spacing();

                
                var flags2 =
                    ImGuiTableFlags.RowBg |
                    ImGuiTableFlags.BordersInnerH |
                    ImGuiTableFlags.ScrollY |
                    ImGuiTableFlags.SizingStretchProp |
                    ImGuiTableFlags.Resizable;

                var atlasAvail = ImGui.GetContentRegionAvail();
                var tableH = Math.Max(180f, atlasAvail.Y);
                int atlasColumnCount = (_waypointPanelAdvancedMode ? 6 : 4) + (showStepsColumn ? 1 : 0);
                if (ImGui.BeginTable("##atlas", atlasColumnCount, flags2, new System.Numerics.Vector2(0, tableH)))
                {
                    using var waypointAtlasProfile = ProfileScope("Render waypoint panel atlas list");
                    ImGui.TableSetupColumn("Map", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Biome", ImGuiTableColumnFlags.WidthFixed, 130);
                    if (showStepsColumn)
                        ImGui.TableSetupColumn("Steps", ImGuiTableColumnFlags.WidthFixed, 58);
                    if (_waypointPanelAdvancedMode)
                    {
                        ImGui.TableSetupColumn("X", ImGuiTableColumnFlags.WidthFixed, 45);
                        ImGui.TableSetupColumn("Y", ImGuiTableColumnFlags.WidthFixed, 45);
                    }
                    ImGui.TableSetupColumn("Jump", ImGuiTableColumnFlags.WidthFixed, 58);
                    ImGui.TableSetupColumn("Track", ImGuiTableColumnFlags.WidthFixed, 70);
                    ImGui.TableHeadersRow();

                    ProcessWaypointAtlasCacheBudget();
                    if (!_waypointAtlasBuildActive)
                        SortWaypointAtlasRowsBySteps();
                    SyncFavoriteMapWaypointsFromCurrentAtlasRows(removeStale: !_waypointAtlasBuildActive);

                    if (_waypointAtlasBuildActive)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextDisabled($"Searching... {_waypointAtlasRows.Count} shown");
                        ImGui.TableNextColumn();
                        ImGui.TextDisabled("cache");
                        if (showStepsColumn)
                        {
                            ImGui.TableNextColumn();
                            ImGui.TextDisabled("-");
                        }
                        if (_waypointPanelAdvancedMode)
                        {
                            ImGui.TableNextColumn();
                            ImGui.TextDisabled("-");
                            ImGui.TableNextColumn();
                            ImGui.TextDisabled("-");
                        }
                        ImGui.TableNextColumn();
                        ImGui.TextDisabled("...");
                        ImGui.TableNextColumn();
                        ImGui.TextDisabled("...");
                    }

                    int atlasRowsDrawn = 0;
                    for (int i = 0; i < _waypointAtlasRows.Count && atlasRowsDrawn < Settings.WaypointAtlasMaxItems.Value; i++)
                    {
                        var row = _waypointAtlasRows[i];
                        if (!PassesNavigatorStepsFilter(row.X, row.Y, out _))
                            continue;

                        atlasRowsDrawn++;
                        bool hasWp = false;
                        for (int wi = 0; wi < wps.Count; wi++)
                        {
                            if (wps[wi].X == row.X && wps[wi].Y == row.Y)
                            {
                                hasWp = true;
                                break;
                            }
                        }

                        ImGui.PushID(i);
                        ImGui.TableNextRow();

                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(row.Name);

                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(row.Biome);

                        if (showStepsColumn)
                        {
                            ImGui.TableNextColumn();
                            if (TryGetAtlasRouteSteps(row.X, row.Y, out var steps))
                                ImGui.TextUnformatted(steps.ToString());
                            else
                                ImGui.TextDisabled("-");
                        }

                        if (_waypointPanelAdvancedMode)
                        {
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(row.X.ToString());

                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(row.Y.ToString());
                        }

                        ImGui.TableNextColumn();
                        if (ImGui.SmallButton((Settings.WaypointJumpEnabled.Value ? "Jump" : "Jump off") + $"##mapjump_{row.X}_{row.Y}"))
                        {
                            if (Settings.WaypointJumpEnabled.Value)
                                QueueWaypointJumpToCoord(row.X, row.Y);
                        }
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("Pan atlas to this map without moving the mouse.");

                        ImGui.TableNextColumn();
                        if (ImGui.SmallButton((hasWp ? "Untrack" : "Track") + $"##maptrack_{row.X}_{row.Y}"))
                        {
                            if (hasWp)
                            {
                                for (int wi = wps.Count - 1; wi >= 0; wi--)
                                    if (wps[wi].X == row.X && wps[wi].Y == row.Y)
                                        wps.RemoveAt(wi);
                                SyncSelectedWaypoint();
                            }
                            else
                            {
                                AddWaypoint(row.Node);
                            }
                        }

                        ImGui.PopID();
                    }

                    ImGui.EndTable();
                }

                ImGui.TreePop();
            }

            ImGui.Spacing();
            if (ImGui.TreeNodeEx("Mechanic", ImGuiTreeNodeFlags.DefaultOpen))
            {
                ImGui.TextDisabled("Detected Map Content / Mechanics from Special Highlights. Use Search below to filter by map or mechanic name.");

                ImGui.AlignTextToFramePadding();
                ImGui.Text("Sort:");
                ImGui.SameLine();
                ImGui.TextDisabled("Steps");

                ImGui.SameLine();
                ImGui.Dummy(new Vector2(12, 0));
                ImGui.SameLine();

                ImGui.AlignTextToFramePadding();
                ImGui.Text("Max Items:");
                ImGui.SameLine();

                int mechanicMaxItems = Settings.WaypointAtlasMaxItems.Value;
                ImGui.SetNextItemWidth(50);
                if (ImGui.InputInt("##mechanic_max", ref mechanicMaxItems, 0, 0))
                    Settings.WaypointAtlasMaxItems.Value = Math.Clamp(mechanicMaxItems, 5, 250);

                ImGui.SameLine();
                if (ImGui.SmallButton("-##mechanic_max"))
                    Settings.WaypointAtlasMaxItems.Value = Math.Clamp(Settings.WaypointAtlasMaxItems.Value - 5, 5, 250);
                ImGui.SameLine();
                if (ImGui.SmallButton("+##mechanic_max"))
                    Settings.WaypointAtlasMaxItems.Value = Math.Clamp(Settings.WaypointAtlasMaxItems.Value + 5, 5, 250);

                ImGui.SameLine();
                bool mechanicUnlockedOnly = Settings.WaypointAtlasUnlockedOnly.Value;
                if (ImGui.Checkbox("Unlocked Maps Only##mechanic_unlocked", ref mechanicUnlockedOnly))
                    Settings.WaypointAtlasUnlockedOnly.Value = mechanicUnlockedOnly;

                ImGui.Text("Search:");
                ImGui.SameLine();
                var mechanicSearchWidth = Math.Max(180f, ImGui.GetContentRegionAvail().X * 0.35f);
                ImGui.SetNextItemWidth(mechanicSearchWidth);
                ImGui.InputText("##mechanic_search", ref _mechanicSearch, 64);

                DrawNavigatorStepsFilterControls("mechanic");

                ImGui.Spacing();

                    var mechanicFlags =
                        ImGuiTableFlags.RowBg |
                        ImGuiTableFlags.BordersInnerH |
                        ImGuiTableFlags.ScrollY |
                        ImGuiTableFlags.SizingStretchProp |
                        ImGuiTableFlags.Resizable;

                    var mechanicAvail = ImGui.GetContentRegionAvail();
                    var mechanicTableH = Math.Max(160f, mechanicAvail.Y);
                    int mechanicColumnCount = (_waypointPanelAdvancedMode ? 7 : 5) + (showStepsColumn ? 1 : 0);
                    if (ImGui.BeginTable("##atlas_mechanics", mechanicColumnCount, mechanicFlags, new Vector2(0, mechanicTableH)))
                    {
                        using var waypointMechanicProfile = ProfileScope("Render waypoint panel mechanic list");
                        ImGui.TableSetupColumn("Mechanic", ImGuiTableColumnFlags.WidthStretch);
                        ImGui.TableSetupColumn("Map", ImGuiTableColumnFlags.WidthStretch);
                        ImGui.TableSetupColumn("Biome", ImGuiTableColumnFlags.WidthFixed, 110);
                        if (showStepsColumn)
                            ImGui.TableSetupColumn("Steps", ImGuiTableColumnFlags.WidthFixed, 58);
                        if (_waypointPanelAdvancedMode)
                        {
                            ImGui.TableSetupColumn("X", ImGuiTableColumnFlags.WidthFixed, 45);
                            ImGui.TableSetupColumn("Y", ImGuiTableColumnFlags.WidthFixed, 45);
                        }
                        ImGui.TableSetupColumn("Jump", ImGuiTableColumnFlags.WidthFixed, 58);
                        ImGui.TableSetupColumn("Track", ImGuiTableColumnFlags.WidthFixed, 70);
                        ImGui.TableHeadersRow();

                        ProcessWaypointMechanicCacheBudget();
                        if (!_waypointMechanicBuildActive)
                            SortWaypointMechanicRowsBySteps();

                        if (_waypointMechanicBuildActive)
                        {
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();
                            ImGui.TextDisabled($"Searching... {_waypointMechanicRows.Count} shown");
                            ImGui.TableNextColumn();
                            ImGui.TextDisabled("cache");
                            ImGui.TableNextColumn();
                            ImGui.TextDisabled("-");
                            if (showStepsColumn)
                            {
                                ImGui.TableNextColumn();
                                ImGui.TextDisabled("-");
                            }
                            if (_waypointPanelAdvancedMode)
                            {
                                ImGui.TableNextColumn();
                                ImGui.TextDisabled("-");
                                ImGui.TableNextColumn();
                                ImGui.TextDisabled("-");
                            }
                            ImGui.TableNextColumn();
                            ImGui.TextDisabled("...");
                            ImGui.TableNextColumn();
                            ImGui.TextDisabled("...");
                        }

                        int mechanicRowsDrawn = 0;
                        for (int i = 0; i < _waypointMechanicRows.Count && mechanicRowsDrawn < Settings.WaypointAtlasMaxItems.Value; i++)
                        {
                            var row = _waypointMechanicRows[i];
                            if (!PassesNavigatorStepsFilter(row.X, row.Y, out _))
                                continue;

                            mechanicRowsDrawn++;
                            bool hasWp = false;
                            for (int wi = 0; wi < wps.Count; wi++)
                            {
                                if (wps[wi].X == row.X && wps[wi].Y == row.Y)
                                {
                                    hasWp = true;
                                    break;
                                }
                            }

                            ImGui.PushID($"mechanic_{i}");
                            ImGui.TableNextRow();

                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(row.Mechanics);

                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(row.MapName);

                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(row.Biome);

                            if (showStepsColumn)
                            {
                                ImGui.TableNextColumn();
                                if (TryGetAtlasRouteSteps(row.X, row.Y, out var steps))
                                    ImGui.TextUnformatted(steps.ToString());
                                else
                                    ImGui.TextDisabled("-");
                            }

                            if (_waypointPanelAdvancedMode)
                            {
                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(row.X.ToString());

                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(row.Y.ToString());
                            }

                            ImGui.TableNextColumn();
                            if (ImGui.SmallButton((Settings.WaypointJumpEnabled.Value ? "Jump" : "Jump off") + $"##mechjump_{row.X}_{row.Y}"))
                            {
                                if (Settings.WaypointJumpEnabled.Value)
                                    QueueWaypointJumpToCoord(row.X, row.Y);
                            }
                            if (ImGui.IsItemHovered())
                                ImGui.SetTooltip("Pan atlas to this mechanic map without moving the mouse.");

                            ImGui.TableNextColumn();
                            if (ImGui.SmallButton((hasWp ? "Untrack" : "Track") + $"##mechtrack_{row.X}_{row.Y}"))
                            {
                                if (hasWp)
                                {
                                    for (int wi = wps.Count - 1; wi >= 0; wi--)
                                        if (wps[wi].X == row.X && wps[wi].Y == row.Y)
                                            wps.RemoveAt(wi);
                                    SyncSelectedWaypoint();
                                }
                                else
                                {
                                    var waypointName = string.IsNullOrWhiteSpace(row.Mechanics)
                                        ? row.MapName
                                        : $"{row.MapName} - {row.Mechanics}";
                                    AddWaypoint(row.Node, waypointName);
                                }
                            }
                            if (ImGui.IsItemHovered())
                                ImGui.SetTooltip("Track/untrack this mechanic map as a waypoint, so arrows and shortest-path routing can target it.");

                            ImGui.PopID();
                        }

                        ImGui.EndTable();
                    }

                ImGui.TreePop();
            }

            ImGui.End();
        }

        private static void CenterText(string text)
        {
            var colWidth = ImGui.GetColumnWidth();
            var txtWidth = ImGui.CalcTextSize(text).X;
            var indent = (colWidth - txtWidth) * 0.5f;
            if (indent > 0) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + indent);
        }

        private static void DrawWorldDirectionIndicator(Vector2 worldCoord1, Vector2 worldCoord2)
        {
            var direction = worldCoord2 - worldCoord1;
            var distance = direction.Length();
            if (distance < 0.001f) distance = 0.001f;
            direction = Vector2.Normalize(direction);

            CenterText($"{distance / 1000:N0}");
            ImGui.Text($"{distance / 1000:N0}");

            ImGui.TableNextColumn();
            ImGui.TableSetColumnIndex(4);

            var arrowSize = new Vector2(45, 45);
            var center = ImGui.GetCursorScreenPos() + arrowSize / 2;

            var drawList = ImGui.GetWindowDrawList();
            var arrowEnd = center + direction * (arrowSize.X / 2 - 5);
            drawList.AddLine(center, arrowEnd, ImGui.GetColorU32(ImGuiCol.Text), 2f);

            var perp = new Vector2(-direction.Y, direction.X);
            drawList.AddTriangleFilled(
                arrowEnd,
                arrowEnd - direction * 8f + perp * 4f,
                arrowEnd - direction * 8f - perp * 4f,
                ImGui.GetColorU32(ImGuiCol.Text));

            ImGui.Dummy(arrowSize);
        }

        
        private void DrawArrow(System.Numerics.Vector2 from, System.Numerics.Vector2 to, int thickness, System.Drawing.Color color, int arrowSize)
        {
            DrawAtlasLine(from, to, thickness, color);
            var dir = to - from;
            if (dir.Length() < 1) return;
            dir = System.Numerics.Vector2.Normalize(dir);
            var perp = new System.Numerics.Vector2(-dir.Y, dir.X);
            var tip = to;
            var left = tip - dir * arrowSize + perp * (arrowSize * 0.5f);
            var right = tip - dir * arrowSize - perp * (arrowSize * 0.5f);
            DrawAtlasLine(tip, left, thickness, color);
            DrawAtlasLine(tip, right, thickness, color);
        }
    }
}
