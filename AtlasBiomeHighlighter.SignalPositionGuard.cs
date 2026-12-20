using System;
using System.Collections.Generic;
using System.Numerics;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private const float AtlasSignalOriginEpsilon = 0.75f;
        private const float AtlasSignalCollisionBucketSize = 6f;

        private readonly Dictionary<(int x, int y), AtlasSignalOriginBucket> _atlasSignalOriginBuckets = new(256);
        private readonly HashSet<(int x, int y)> _atlasSignalOriginCollisionBuckets = new();

        private readonly record struct AtlasSignalOriginBucket(int Index, bool OriginConfirmed);

        private void PrepareAtlasSignalOriginCollisionGuard()
        {
            _atlasSignalOriginBuckets.Clear();
            _atlasSignalOriginCollisionBuckets.Clear();

            // The common case is a unique screen position. Read local coordinates
            // only when two distinct atlas nodes actually share a screen bucket.
            for (int i = 0; i < _visibleNodeInfos.Count; i++)
            {
                var info = _visibleNodeInfos[i];
                // Skip nodes that cannot be drawn, before requesting their live rectangles.
                if (!CanSampleMap(info)) continue;
                if (info.Node == null || !TryGetFrameCenter(info.Node, out var center) ||
                    !NearOverlayViewport(center))
                    continue;

                var key = GetAtlasSignalCollisionBucketKey(center);
                if (!_atlasSignalOriginBuckets.TryGetValue(key, out var first))
                {
                    _atlasSignalOriginBuckets.Add(key, new(i, false));
                    continue;
                }

                if (_atlasSignalOriginCollisionBuckets.Contains(key) ||
                    info.Coordinate == _visibleNodeInfos[first.Index].Coordinate || !IsLocalOrigin(info))
                    continue;

                if (first.OriginConfirmed || IsLocalOrigin(_visibleNodeInfos[first.Index]))
                    _atlasSignalOriginCollisionBuckets.Add(key);
                else
                    _atlasSignalOriginBuckets[key] = new(i, true);
            }
        }

        private bool IsAtlasSignalOriginCollision(NodeRenderInfo info, Vector2 center) =>
            _atlasSignalOriginCollisionBuckets.Count != 0 &&
            _atlasSignalOriginCollisionBuckets.Contains(GetAtlasSignalCollisionBucketKey(center)) &&
            IsLocalOrigin(info);

        private static bool IsLocalOrigin(NodeRenderInfo info)
        {
            try
            {
                var element = info.Node?.Element;
                if (element == null) return false;
                var position = element.Position;
                return Math.Abs(position.X) <= AtlasSignalOriginEpsilon &&
                       Math.Abs(position.Y) <= AtlasSignalOriginEpsilon;
            }
            catch { return false; }
        }

        private static (int x, int y) GetAtlasSignalCollisionBucketKey(Vector2 center)
        {
            return (
                (int)MathF.Round(center.X / AtlasSignalCollisionBucketSize),
                (int)MathF.Round(center.Y / AtlasSignalCollisionBucketSize));
        }

        private static bool IsInvalidAtlasSignalPlaceholder(NodeRenderInfo info, Vector2 center)
        {
            if (center.Y < 0f || center.Y > 300f ||
                (center.Y > 40f && (center.X < 0f || center.X > 320f)))
                return false;

            try
            {
                var element = info.Node?.Element;
                if (element == null || element.ChildCount != 0)
                    return false;

                var position = element.Position;
                float width = element.Width;
                float height = element.Height;

                bool localOrigin =
                    Math.Abs(position.X) <= AtlasSignalOriginEpsilon &&
                    Math.Abs(position.Y) <= AtlasSignalOriginEpsilon;
                bool cornerCenter =
                    center.X >= 0f && center.X <= 320f &&
                    center.Y >= 0f && center.Y <= 300f;

                // Second captured signature: a childless wrapper can be expanded to 120x138
                // while still sitting at local origin. A legitimate origin-based 60x60 node in
                // the log had a real transformed center at 633,881, so constrain this guard to
                // the corner placeholder region instead of rejecting every origin-based node.
                if (localOrigin && cornerCenter)
                    return true;

                // Captured ExileCore failure signature:
                //   position=<0,0> or <60,0>, size=60x60, childCount=0,
                //   center=<23,23> or <69,23>, IsVisible=True.
                // Do not use IsVisible or map status here: placeholder wrappers report visible,
                // while legitimate locked nodes may report invisible.
                return float.IsFinite(center.X) &&
                       float.IsFinite(center.Y) &&
                       Math.Abs(position.Y) <= 0.75f &&
                       width >= 59f && width <= 61f &&
                       height >= 59f && height <= 61f &&
                       center.Y >= 0f && center.Y <= 40f;
            }
            catch
            {
                return false;
            }
        }
    }
}
