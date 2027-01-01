using System;
using System.Drawing;
using System.Numerics;
using Hexa.NET.ImGui;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private static readonly Vector2[] PreviewNodes =
        {
            new(.10f,.55f),new(.25f,.31f),new(.46f,.48f),new(.76f,.24f),
            new(.86f,.76f),new(.25f,.91f),new(.68f,.70f),new(.92f,.42f)
        };
        private static readonly (int From, int To)[] PreviewEdges =
        {
            (0,1),(0,2),(1,2),(2,3),(3,7),(7,4),(2,6),(4,6),(0,5),(5,6),(6,7)
        };

        private static uint PreviewInk(Color color, float alpha = 1f) =>
            ImGui.GetColorU32(new Vector4(color.R/255f,color.G/255f,color.B/255f,
                Math.Clamp(alpha*color.A/255f,0f,1f)));

        // No Atlas entity lookups, map snapshots or game input in the example.
        private unsafe void DrawMenuPreview()
        {
            var s=Settings;
            ImGui.TextColored(Gold,"ATLAS PREVIEW");
            ImGui.SameLine();
            ImGui.TextDisabled("Sample data");
            ImGui.Spacing();
            var size=new Vector2(Math.Min(610,ImGui.GetContentRegionAvail().X),0);
            if(size.X<160) return;
            size.Y=Math.Max(ImGui.GetFontSize()*15,size.X*.71f);
            var p=ImGui.GetCursorScreenPos();
            ImGui.Dummy(size);
            var dl=ImGui.GetWindowDrawList();
            var font=ImGui.GetFont();
            var unit=ImGui.GetFontSize();
            bool enabled=s.Enable.Value, normal=enabled&&!ResetOnly;
            bool modern=s.ModernLabelCards.Value;
            bool labels=enabled&&s.ShowLabels.Value;
            uint edge=ImGui.GetColorU32(new Vector4(.26f,.31f,.32f,1));
            dl.AddRectFilledMultiColor(p,p+size,0xFF1E1916,0xFF1B262D,0xFF1B1912,0xFF302A12);
            dl.PushClipRect(p,p+size,true);
            try
            {
                for(int line=-3;line<20;line++)
                {
                    Vector2 prev=default;
                    for(int i=0;i<=24;i++)
                    {
                        var point=p+new Vector2(i*size.X/24f,line*size.Y/15f+
                            MathF.Sin(i*.39f+line*.11f)*size.Y*.072f-i*.7f);
                        if(i!=0) dl.AddLine(prev,point,0x1B99BB9C,1);
                        prev=point;
                    }
                }
                Vector2 Point(int index) => p+PreviewNodes[index]*size;
                foreach(var (a,b) in PreviewEdges)
                {
                    var first=Point(a);
                    var diff=Point(b)-first;
                    int count=Math.Max(2,(int)(diff.Length()/10));
                    bool linked=normal && s.DrawMapConnections.Value;
                    uint tint=linked?PreviewInk(s.ConnectionColor.Value,.72f):0xAF6294B4;
                    if (linked) dl.AddLine(first,first+diff,tint,Math.Min(5,s.ConnectionThickness.Value));
                    else for(int i=0;i<count;i++) dl.AddLine(first+diff*i/count,first+diff*(i+.48f)/count,tint,1.3f);
                }
                for(int i=0;i<PreviewNodes.Length;i++)
                {
                    dl.AddCircleFilled(Point(i),6,0xFF20221B);
                    dl.AddCircle(Point(i),6,0xFF6D96BD,16,1.5f);
                    dl.AddCircleFilled(Point(i),2.3f,0xFF94C8F6);
                }
                void Marker(int index,string title,string detail,Color color,int radius,bool special)
                {
                    var xy=Point(index);
                    float r=Math.Clamp(radius*.61f,6f,size.X*.064f);
                    float opacity=s.Opacity.Value*(special?s.SpecialAlphaMultiplier.Value:1f);
                    uint signal=PreviewInk(color,opacity);
                    int sides=s.FastRingRendering.Value?s.FastRingMaxSegments.Value:32;
                    dl.AddCircle(xy,r,signal,sides,Math.Clamp(special?s.SpecialRingThickness.Value:s.RingThickness.Value,1,6));
                    if (!labels) return;
                    float fontSize=unit*(modern?s.ModernLabelScale.Value:1);
                    float sub=fontSize*.88f;
                    float limit=Math.Min(size.X*.48f,modern?s.ModernLabelMaxWidth.Value:size.X);
                    float natural=Math.Max(ImGui.CalcTextSize(title).X*fontSize/unit,ImGui.CalcTextSize(detail).X*sub/unit);
                    float factor=Math.Min(1, (limit-14)/Math.Max(1,natural));
                    float width=natural*factor+14;
                    fontSize*=factor;
                    sub*=factor;
                    float height=fontSize+9+(detail.Length==0?0:sub+2);
                    var origin=new Vector2(Math.Clamp(xy.X-width/2,p.X+2,p.X+size.X-width-2), Math.Max(p.Y+2,xy.Y-r-height-5));
                    if (modern)
                    {
                        dl.AddRectFilled(origin,origin+new Vector2(width,height),PreviewInk(s.ModernLabelBackgroundColor.Value,s.ModernLabelBackgroundOpacity.Value),4);
                        dl.AddRect(origin,origin+new Vector2(width,height),PreviewInk(s.ModernLabelBorderColor.Value,.5f),4);
                        dl.AddLine(origin+new Vector2(1,3),origin+new Vector2(1,height-3),signal,2f);
                        if(s.ModernLabelConnector.Value)
                            dl.AddLine(new Vector2(xy.X,origin.Y+height),xy-new Vector2(0,r),signal,1);
                    }
                    uint text=PreviewInk(!modern&&!s.LabelUseBiomeColor.Value?s.LabelTextColor.Value:color);
                    var at=origin+new Vector2(7,4);
                    if(!modern&&s.LabelOutline.Value) dl.AddText(font,fontSize,at+Vector2.One,0xFF000000,title);
                    dl.AddText(font,fontSize,at,text,title);
                    if(detail.Length!=0) dl.AddText(font,sub,at+new Vector2(0,fontSize+2),ImGui.GetColorU32(Paper),detail);
                }
                if(normal && s.HighlightPlayerHideouts.Value)
                    Marker(1,"Player Hideout","Divine Orb",s.PlayerHideoutColor.Value,s.NodeRadius.Value,true);
                if(enabled && s.HighlightBurningNodes.Value)
                    Marker(3,"Burning - Reset","",s.BurningNodeColor.Value,s.BurningRadius.Value,true);
                if(normal && !s.HideLockedMaps.Value && s.Visible.TryGetValue(Biome.Forest,out var forest)&&forest.Value&&s.Colors.TryGetValue(Biome.Forest,out var green))
                    Marker(2,s.ShowMapNames.Value?"Forge":"Forest",s.ModernLabelShowBiomeText.Value&&s.ShowMapNames.Value?"Forest":"",green.Value,s.NodeRadius.Value,false);
                if(normal && s.HighlightOutposts.Value)
                    Marker(5,"Spearfisher","x214  P7 / 175g",s.OutpostColor.Value,s.NodeRadius.Value,true);
                if(normal && (s.HighlightCleansed.Value || s.ShowAreaBonuses.Value))
                    Marker(6,s.ShowMapNames.Value?"Mesa":"Cleansed",s.ShowAreaBonuses.Value?"+28 packs / Gold +132%":"",s.HighlightCleansed.Value?s.CleansedRingColor.Value:Color.LightSkyBlue,s.NodeRadius.Value,true);
            }
            finally { dl.PopClipRect(); }
            dl.AddRect(p,p+size,edge,6);
            ImGui.Spacing();
            bool firstKey=true;
            void Key(string label,Color color,bool active)
            {
                if (!firstKey && ImGui.GetItemRectMax().X+ImGui.CalcTextSize(label).X+unit*2.7f<p.X+size.X)
                    ImGui.SameLine(0,unit);
                firstKey=false;
                var at=ImGui.GetCursorScreenPos()+new Vector2(unit*.36f,unit*.5f);
                ImGui.Dummy(new Vector2(unit*.75f,unit));
                if(active) dl.AddCircleFilled(at,unit*.29f,PreviewInk(color));
                else dl.AddCircle(at,unit*.29f,ImGui.GetColorU32(Fog));
                ImGui.SameLine(0,4);
                ImGui.TextColored(active?Paper:Fog,label);
            }
            Key("Hideout",s.PlayerHideoutColor.Value,normal && s.HighlightPlayerHideouts.Value);
            Key("Reset",s.BurningNodeColor.Value,enabled && s.HighlightBurningNodes.Value);
            Key("Outpost",s.OutpostColor.Value,normal && s.HighlightOutposts.Value);
            Key("Cleansed",s.HighlightCleansed.Value?s.CleansedRingColor.Value:Color.LightSkyBlue,normal && (s.HighlightCleansed.Value||s.ShowAreaBonuses.Value));
            ImGui.Spacing();
            ImGui.Separator();
            if (ResetOnly)
            {
                ImGui.TextColored(Gold,"BURNING ONLY");
                Muted("Other Atlas markers are hidden. Turn off Burning only to see them again.");
            }
            else if (_menuSection=="Area effects" || _menuQuery.Contains("cleans",StringComparison.OrdinalIgnoreCase) ||
                     _menuQuery.Contains("corrupt",StringComparison.OrdinalIgnoreCase))
            {
                ImGui.TextColored(Gold,"AREA BONUSES");
                Muted("Turn on Show labels and Cleansed & Corrupted bonuses to see modifiers without hovering. The Cleansed ring is optional.");
            }
            else if (_menuSection=="Island Rumours" || _menuSection=="Table style" || _menuQuery.Contains("boat",StringComparison.OrdinalIgnoreCase))
            {
                ImGui.TextColored(Gold,"ISLAND RUMOURS");
                Muted("Enable Island Rumours to preview a boat's maps on hover. You can hide the tables separately.");
            }
            else if (_menuPage==Page.Conquerors && _menuSection=="Castle resets")
            {
                ImGui.TextColored(Gold,"BURNING - RESET");
                Muted("Burning markers and castle guards use separate filters. Enable Burning only to hide unrelated targets.");
            }
            else if (_menuPage==Page.Conquerors)
            {
                ImGui.TextColored(Gold,"READING AN OUTPOST");
                ImGui.TextUnformatted("x214   P7 / 175g");
                Muted("214 units available. Each has 7 power and costs 175 gold. Check means stock is unknown.");
            }
            else if (_menuPage==Page.Encounters)
            {
                ImGui.TextColored(Gold,"PLAYER HIDEOUTS");
                Muted("Drag the pink arrow or panel header to move it. Jump pans the Atlas to the selected hideout.");
            }
            else if (_menuPage==Page.Navigation)
            {
                ImGui.TextColored(Gold,"NAVIGATOR");
                Muted("Manage saved waypoints and favourite maps in the Navigator window. Change the key in Shortcuts.");
            }
            else
            {
                ImGui.TextColored(Gold,"FIND A SETTING");
                Muted("Press / to search by feature or effect. Or try a shortcut below.");
                foreach (string word in MenuSuggestions)
                {
                    if(word!="boat" && ImGui.GetItemRectMax().X+ImGui.CalcTextSize(word).X+26<p.X+size.X) ImGui.SameLine();
                    if(ImGui.SmallButton(word)) { _menuQuery=word; _menuScrollTop=true; }
                }
            }
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.TextColored(Gold,"QUICK ACCESS");
            Muted("Star a setting once to pin it. Unpinning a shortcut keeps its value.");
        }
        private static readonly string[] MenuSuggestions={"boat","reset","jump","gold"};
    }
}

