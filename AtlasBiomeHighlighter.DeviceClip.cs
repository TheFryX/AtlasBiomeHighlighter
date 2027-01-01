using System;
using System.Drawing;
using System.Numerics;
using Hexa.NET.ImGui;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private RectangleF _deviceBounds;
        private long _deviceAddress;
        private bool HasDeviceClip => _deviceBounds.Width > 0;
        private AtlasDrawList AtlasBackground() => new(ImGui.GetBackgroundDrawList(), _deviceBounds);

        // The parent can be a full-screen layout container on some UI layouts.
        // Prefer the actual panel, otherwise use the bounds of its visible sections.
        private void ReadDeviceBounds(ExileCore2.PoEMemory.Element device)
        {
            _deviceAddress = device.Address;
            var bounds = ReadPart(device);
            if (bounds.IsEmpty)
            {
                foreach (var part in device.Children)
                {
                    if (part?.IsVisible != true) continue;
                    var rect = ReadPart(part);
                    if (!rect.IsEmpty) bounds = bounds.IsEmpty ? rect : RectangleF.Union(bounds, rect);
                }
            }
            if (bounds.IsEmpty || bounds.Width >= _currentRenderDisplaySize.X * .95f) return;
            _deviceBounds = RectangleF.FromLTRB(MathF.Floor(bounds.Left)-4, MathF.Floor(bounds.Top)-4,
                MathF.Ceiling(bounds.Right)+4, MathF.Ceiling(bounds.Bottom)+4);

            RectangleF ReadPart(ExileCore2.PoEMemory.Element part)
            {
                var r = part.GetClientRect();
                if (!(r.Width > 0 && r.Height > 0 && r.Width < _currentRenderDisplaySize.X * .95f &&
                    r.Height <= _currentRenderDisplaySize.Y && r.Right > 0 && r.Bottom > 0 &&
                    r.Left < _currentRenderDisplaySize.X && r.Top < _currentRenderDisplaySize.Y)) return default;
                return RectangleF.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
            }
        }

        // Do the Atlas layout once. Only primitives crossing the dialog need extra
        // draw calls. Each scissor intersects the existing inventory/army clip.
        private readonly struct AtlasDrawList(ImDrawListPtr list, RectangleF hole)
        {
            private bool Clear(Vector2 min, Vector2 max, float pad) =>
                hole.Width <= 0 || min.X-pad >= hole.Right || max.X+pad <= hole.Left ||
                min.Y-pad >= hole.Bottom || max.Y+pad <= hole.Top;

            // Up to four disjoint regions. A using scope always restores the host
            // draw list, even if a font or texture fails while drawing a primitive.
            private struct Regions : IDisposable
            {
                private readonly ImDrawListPtr _list;
                private readonly RectangleF _hole;
                private readonly Vector2 _min, _max;
                private int _next;
                private bool _pushed;

                public Regions(ImDrawListPtr list, RectangleF hole, Vector2 min, Vector2 max, float pad)
                {
                    _list=list;
                    _hole=hole;
                    var padding=new Vector2(pad);
                    _min=Vector2.Max(list.GetClipRectMin(),min-padding);
                    _max=Vector2.Min(list.GetClipRectMax(),max+padding);
                }

                public bool Next()
                {
                    Dispose();
                    while (_next<4)
                    {
                        Vector2 a=_min, b=_max;
                        switch (_next++)
                        {
                            case 0: b.Y=Math.Min(b.Y,_hole.Top); break;
                            case 1: a.Y=Math.Max(a.Y,_hole.Bottom); break;
                            case 2: b.X=Math.Min(b.X,_hole.Left); break;
                            case 3: a.X=Math.Max(a.X,_hole.Right); break;
                        }
                        if (_next>2)
                        {
                            a.Y=Math.Max(a.Y,_hole.Top);
                            b.Y=Math.Min(b.Y,_hole.Bottom);
                        }
                        if (a.X>=b.X || a.Y>=b.Y) continue;
                        _list.PushClipRect(a,b,true);
                        _pushed=true;
                        return true;
                    }
                    return false;
                }

                public void Dispose()
                {
                    if (_pushed) _list.PopClipRect();
                    _pushed=false;
                }
            }

            public void AddLine(Vector2 a, Vector2 b, uint tint, float width=1f)
            {
                Vector2 min=Vector2.Min(a,b), max=Vector2.Max(a,b);
                float pad=width+2;
                if (Clear(min,max,pad)) { list.AddLine(a,b,tint,width); return; }
                using var parts=new Regions(list,hole,min,max,pad);
                while (parts.Next()) list.AddLine(a,b,tint,width);
            }

            public void AddCircle(Vector2 center,float radius,uint tint,int segments,float width)
            {
                float pad=radius+width+2;
                if (Clear(center,center,pad)) { list.AddCircle(center,radius,tint,segments,width); return; }
                using var parts=new Regions(list,hole,center,center,pad);
                while (parts.Next()) list.AddCircle(center,radius,tint,segments,width);
            }

            public void AddCircleFilled(Vector2 center,float radius,uint tint,int segments)
            {
                if (Clear(center,center,radius+2)) { list.AddCircleFilled(center,radius,tint,segments); return; }
                using var parts=new Regions(list,hole,center,center,radius+2);
                while (parts.Next()) list.AddCircleFilled(center,radius,tint,segments);
            }

            public void AddRect(Vector2 min,Vector2 max,uint tint,float rounding,float width=1f)
            {
                if (Clear(min,max,width+2)) { list.AddRect(min,max,tint,rounding,width); return; }
                using var parts=new Regions(list,hole,min,max,width+2);
                while (parts.Next()) list.AddRect(min,max,tint,rounding,width);
            }

            public void AddRectFilled(Vector2 min,Vector2 max,uint tint,float rounding=0f)
            {
                if (Clear(min,max,2)) { list.AddRectFilled(min,max,tint,rounding); return; }
                using var parts=new Regions(list,hole,min,max,2);
                while (parts.Next()) list.AddRectFilled(min,max,tint,rounding);
            }

            public void AddTriangleFilled(Vector2 a,Vector2 b,Vector2 c,uint tint)
            {
                Vector2 min=Vector2.Min(Vector2.Min(a,b),c), max=Vector2.Max(Vector2.Max(a,b),c);
                if (Clear(min,max,2)) { list.AddTriangleFilled(a,b,c,tint); return; }
                using var parts=new Regions(list,hole,min,max,2);
                while (parts.Next()) list.AddTriangleFilled(a,b,c,tint);
            }

            public void AddText(Vector2 pos,uint tint,string text) =>
                AddText(ImGui.GetFont(),ImGui.GetFontSize(),pos,tint,text,0);

            public unsafe void AddText(ImFontPtr font,float size,Vector2 pos,uint tint,string text,float wrap)
            {
                if (hole.Width>0 && pos.X < hole.Right+2 && pos.Y < hole.Bottom+2)
                {
                    var end=pos+font.CalcTextSizeA(size,float.MaxValue,wrap,text);
                    if (!Clear(pos,end,2))
                    {
                        using var parts=new Regions(list,hole,pos,end,2);
                        while (parts.Next()) list.AddText(font,size,pos,tint,text,wrap);
                        return;
                    }
                }
                list.AddText(font,size,pos,tint,text,wrap);
            }
        }
    }
}
