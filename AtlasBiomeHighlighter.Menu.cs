using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using ExileCore2.Shared.Nodes;
using Hexa.NET.ImGui;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private Page _menuPage;
        private string _menuSection = "", _menuQuery = "", _menuFocus = "", _menuTerms;
        private readonly HashSet<string> _menuPins = new(StringComparer.Ordinal);
        private readonly List<Option> _menuResults = new();
        private readonly List<Option> _quickOptions = new();
        private readonly HashSet<string> _menuExpanded = new();
        private long _menuTypingUntil;
        private bool _menuScrollTop, _requestCapture;
        private Option _menuNavigate;
        private static readonly Vector4 Gold = new(.93f,.75f,.45f,1);
        private static readonly Vector4 Ink = new(.092f,.11f,.126f,1);
        private static readonly Vector4 Slate = new(.145f,.172f,.195f,1);
        private static readonly Vector4 Fog = new(.66f,.72f,.75f,1);
        private static readonly Vector4 Paper = new(.93f,.93f,.90f,1);
        private static readonly Vector4 HoverBg = new(.22f,.26f,.29f,1);
        private static readonly (ImGuiCol Key, Vector4 Value)[] MenuColours =
        {
            (ImGuiCol.Text,Paper), (ImGuiCol.TextDisabled,Fog), (ImGuiCol.ChildBg,Ink),
            (ImGuiCol.PopupBg,Ink), (ImGuiCol.FrameBg,new(.066f,.081f,.092f,1)),
            (ImGuiCol.FrameBgHovered,Slate), (ImGuiCol.FrameBgActive,HoverBg),
            (ImGuiCol.Button,Slate), (ImGuiCol.ButtonHovered,HoverBg), (ImGuiCol.ButtonActive,new(.31f,.26f,.17f,1)),
            (ImGuiCol.Header,Slate), (ImGuiCol.HeaderHovered,HoverBg), (ImGuiCol.HeaderActive,new(.29f,.245f,.17f,1)),
            (ImGuiCol.CheckMark,Gold), (ImGuiCol.SliderGrab,Gold), (ImGuiCol.SliderGrabActive,Paper),
            (ImGuiCol.Separator,new(.205f,.234f,.25f,1)), (ImGuiCol.Border,new(.235f,.26f,.28f,1)),
            (ImGuiCol.ScrollbarBg,Ink), (ImGuiCol.ScrollbarGrab,new(.28f,.33f,.36f,1)),
            (ImGuiCol.ScrollbarGrabHovered,Fog), (ImGuiCol.ScrollbarGrabActive,Gold)
        };

        public override void DrawSettings()
        {
            if (Settings == null) return;
            BindMenu(Settings);
            foreach (var color in MenuColours) ImGui.PushStyleColor(color.Key,color.Value);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f);
            ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 5f);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 7f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16,15));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8,5));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(9,6));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
            try
            {
                var height = ImGui.GetContentRegionAvail().Y;
                bool open = ImGui.BeginChild("Atlas settings##ABH2",new Vector2(0, height > 120 ? height : 500),ImGuiChildFlags.Borders);
                try { if (open) DrawMenuBody(); }
                finally { ImGui.EndChild(); }
            }
            finally
            {
                ImGui.PopStyleVar(7);
                ImGui.PopStyleColor(MenuColours.Length);
            }
        }

        private void DrawMenuBody()
        {
            var s = Settings;
            float w = ImGui.GetContentRegionAvail().X;
            float font = ImGui.GetFontSize();
            bool narrow = w < font*54;
            bool side = w >= font*66 && s.AtlasMenuPreview;
            var draw = ImGui.GetWindowDrawList();
            var pos = ImGui.GetCursorScreenPos();
            float start = ImGui.GetCursorPosX();
            float h = ImGui.GetFrameHeight();
            uint gold = ImGui.GetColorU32(Gold);
            DrawAtlasMark(draw,pos,h,gold);
            ImGui.Dummy(new Vector2(h+2,h));
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Gold, w > 26*font ? "Atlas Biome Highlighter" : "Atlas");
            float controls = ImGui.CalcTextSize("Overlay").X + 3*font + 18;
            if (!narrow)
            {
                ImGui.SameLine(0,22);
                SearchBox(ImGui.GetContentRegionAvail().X - controls - 20);
            }
            ImGui.SameLine();
            ImGui.SetCursorPosX(start + w - controls);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Overlay");
            ImGui.SameLine();
            if (MenuSwitch("##master",s.Enable.Value)) s.Enable.Value = !s.Enable.Value;
            if (narrow) SearchBox(w);
            ImGui.Spacing();
            bool searching = !string.IsNullOrWhiteSpace(_menuQuery);
            for (int i=0; i<MenuPages.Length; i++)
            {
                string label = MenuPages[i];
                float tw = ImGui.CalcTextSize(label).X + font*1.6f + 18;
                if (i>0 && ImGui.GetItemRectMax().X + tw + 6 < pos.X+w) ImGui.SameLine(0,5);
                bool selected = !searching && i==(int)_menuPage;
                if (ImGui.InvisibleButton("##tab"+i,new Vector2(tw,h+8)))
                    GoTo((Page)i);
                bool hot = ImGui.IsItemHovered();
                var a = ImGui.GetItemRectMin();
                var b = ImGui.GetItemRectMax();
                var tint = ImGui.GetColorU32(selected ? Gold : hot ? Paper : Fog);
                if (selected || hot) draw.AddRectFilled(a,b,ImGui.GetColorU32(Slate),4);
                if (selected) draw.AddLine(new Vector2(a.X,b.Y-1),b-Vector2.One,gold,2);
                MenuGlyph(i, new Vector2(a.X+font*.95f, (a.Y+b.Y)/2),font*.48f,tint,selected);
                draw.AddText(new Vector2(a.X+font*1.6f+9,(a.Y+b.Y-font)/2),tint,label);
            }
            ImGui.Separator();
            searching = !string.IsNullOrWhiteSpace(_menuQuery);
            if (!searching && _menuPage != Page.Quick)
            {
                string last = null;
                SectionButton("All", "",true,w,pos.X);
                foreach(var option in _options)
                {
                    if(option.Page!=_menuPage || option.Section==last) continue;
                    last = option.Section;
                    SectionButton(last,last,false,w,pos.X);
                }
            }

            float available = ImGui.GetContentRegionAvail().Y;
            float height = available > 115 ? available : 300;
            float right = side ? Math.Clamp(w*.34f, font*23, font*34) : 0;
            var content = new Vector2(side ? w-right-12 : w,height);
            bool show = ImGui.BeginChild("##options", content, ImGuiChildFlags.AlwaysUseWindowPadding);
            try
            {
                if (show)
                {
                    if (_menuScrollTop) { ImGui.SetScrollY(0); _menuScrollTop=false; }
                    DrawMenuList(searching);
                    if (!side && s.AtlasMenuPreview) DrawMenuPreview();
                }
            }
            finally { ImGui.EndChild(); }

            if (side)
            {
                ImGui.SameLine(0,12);
                bool showSide = ImGui.BeginChild("##sample",new Vector2(0,height),ImGuiChildFlags.Borders);
                try { if(showSide) DrawMenuPreview(); }
                finally { ImGui.EndChild(); }
            }
            if (_requestCapture)
            {
                ImGui.OpenPopup("WaypointHotkeyCapturePopup");
                _requestCapture = false;
            }
            DrawWaypointHotkeyCapturePopup();
            if (ImGui.GetIO().WantTextInput) _menuTypingUntil=Environment.TickCount64+140;
            if (_menuNavigate != null)
            {
                var jump = _menuNavigate;
                _menuNavigate = null;
                GoTo(jump.Page,jump.Section);
                _menuFocus = jump.Id;
            }
        }

        private void SectionButton(string label,string section,bool first,float width,float left)
        {
            if (!first && ImGui.GetItemRectMax().X+ImGui.CalcTextSize(label).X+26 < left+width)
                ImGui.SameLine(0,5);
            bool active = _menuSection==section;
            ImGui.PushStyleColor(ImGuiCol.Text,active ? Gold : Fog);
            ImGui.PushStyleColor(ImGuiCol.Button,active ? Slate : Ink);
            if (ImGui.SmallButton(label+"##filter")) GoTo(_menuPage,section);
            ImGui.PopStyleColor(2);
        }

        private void GoTo(Page page, string section="")
        {
            _menuQuery = "";
            _menuPage = page;
            _menuSection = section;
            _menuFocus = "";
            _menuScrollTop=true;
        }

        private void SearchBox(float width)
        {
            float clear = ImGui.CalcTextSize("Clear").X+24;
            ImGui.SetNextItemWidth(Math.Max(60,width-clear-6));
            if (!ImGui.GetIO().WantTextInput && !_capturingWaypointHotkey &&
                ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && ImGui.IsKeyPressed(ImGuiKey.Slash,false))
                ImGui.SetKeyboardFocusHere();
            if(ImGui.InputTextWithHint("##find","Find a setting, map feature or shortcut...",ref _menuQuery,128))
                _menuScrollTop=true;
            if (ImGui.IsItemActive()) _menuTypingUntil=Environment.TickCount64+140;
            ImGui.SameLine(0,6);
            if (ImGui.Button("Clear##find",new Vector2(clear,0))) GoTo(_menuPage,_menuSection);
        }

        private static void DrawAtlasMark(ImDrawListPtr draw, Vector2 pos, float height, uint gold)
        {
            float radius = height * .45f;
            float stroke = MathF.Max(1f, height * .06f);
            var center = pos + new Vector2(height * .5f + 1, height * .5f);
            draw.AddCircle(center, radius, gold, 32, stroke);
            draw.AddEllipse(center, new Vector2(radius * .46f, radius - .5f), gold, 0f, 32, stroke);
            var equator = new Vector2(radius - .5f, 0);
            draw.AddLine(center - equator, center + equator, gold, stroke);
        }

        private static void MenuGlyph(int icon, Vector2 center,float size,uint tint,bool filled)
        {
            var dl=ImGui.GetWindowDrawList();
            Vector2 P(float x,float y) => center + new Vector2(x,y)*size;
            void Edge(float x,float y,float a,float b) => dl.AddLine(P(x,y),P(a,b),tint,1.5f);
            switch (icon)
            {
                case 0:
                    var prev = P(0,-1);
                    for(int i=1;i<=10;i++)
                    {
                        float a=i*MathF.PI/5, r=(i&1)==0 ? 1f : .48f;
                        var next=P(MathF.Sin(a)*r,-MathF.Cos(a)*r);
                        if (filled) dl.AddTriangleFilled(center,prev,next,tint);
                        dl.AddLine(prev,next,tint,1.25f);
                        prev=next;
                    }
                    break;
                case 1:
                    Edge(-1,.8f,-.2f,-.6f); Edge(-.2f,-.6f,.7f,.8f); Edge(.2f,0,.6f,-.8f); Edge(.6f,-.8f,1,.8f); Edge(-1,.8f,1,.8f); break;
                case 2:
                    Edge(0,-1,1,0); Edge(1,0,0,1); Edge(0,1,-1,0); Edge(-1,0,0,-1); dl.AddCircleFilled(center,size*.22f,tint); break;
                case 3:
                    Edge(-1,-.8f,-.8f,.9f);Edge(-1,-.1f,1,-.1f); Edge(1,-.8f,.8f,.9f);Edge(0,-.8f,0,-.1f);Edge(-.8f,.9f,.8f,.9f);break;
                case 4:
                    Edge(-1,0,1,-1);Edge(1,-1,0,1);Edge(0,1,-.2f,.2f);Edge(-.2f,.2f,-1,0);break;
                case 5:
                    Edge(-1,-.5f,1,-.5f);Edge(-1,.5f,1,.5f);dl.AddCircleFilled(P(-.45f,-.5f),size*.32f,tint);dl.AddCircleFilled(P(.45f,.5f),size*.32f,tint);break;
                default:
                    Edge(-1,-.7f,-.25f,0);Edge(-.25f,0,-1,.7f);Edge(0,.7f,1,.7f);break;
            }
        }

        private static bool MenuSwitch(string id,bool enabled)
        {
            float h = ImGui.GetFontSize()*1.34f, w=h*1.86f;
            bool clicked=ImGui.InvisibleButton(id,new Vector2(w,h));
            var p=ImGui.GetItemRectMin();
            var d=ImGui.GetWindowDrawList();
            bool hover=ImGui.IsItemHovered();
            d.AddRectFilled(p,p+new Vector2(w,h), ImGui.GetColorU32(enabled ? hover ? new Vector4(1,.85f,.55f,1) : Gold : hover ? new Vector4(.37f,.42f,.45f,1) : new Vector4(.26f,.31f,.34f,1)),h*.5f);
            d.AddCircleFilled(p+new Vector2(enabled?w-h*.5f:h*.5f,h*.5f),h*.335f,ImGui.GetColorU32(enabled?Ink:Paper),20);
            return clicked;
        }

        private static void Muted(string text)
        {
            ImGui.PushStyleColor(ImGuiCol.Text,Fog);
            ImGui.TextWrapped(text);
            ImGui.PopStyleColor();
        }

        private void FindOptions(string query)
        {
            if(_menuTerms==query) return;
            _menuTerms=query;
            _menuResults.Clear();
            var terms=query.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
            foreach(var item in _options)
            {
                bool ok=true;
                foreach(var word in terms)
                {
                    if (word.Length>2 ? !item.Search.Contains(word,StringComparison.OrdinalIgnoreCase) :
                        !item.Search.Split(' ','/',',','.','-').Any(t=>t.StartsWith(word,StringComparison.OrdinalIgnoreCase)))
                    { ok=false;break; }
                }
                if (ok) _menuResults.Add(item);
            }
            _menuResults.Sort((a,b)=>b.Title.Contains(query,StringComparison.OrdinalIgnoreCase)
                .CompareTo(a.Title.Contains(query,StringComparison.OrdinalIgnoreCase)));
        }

        private void DrawMenuList(bool searching)
        {
            if(searching) FindOptions(_menuQuery);
            float width=ImGui.GetContentRegionAvail().X;
            ImGui.AlignTextToFramePadding();
            string title=searching ? $"Search results  /  {_menuResults.Count}" : MenuPages[(int)_menuPage];
            ImGui.TextColored(Paper,title);
            float previewWidth=ImGui.CalcTextSize("Show preview").X+18;
            if (width > ImGui.CalcTextSize(title).X+previewWidth+18)
                ImGui.SameLine(ImGui.GetCursorPosX()+width-previewWidth);
            if(ImGui.SmallButton(Settings.AtlasMenuPreview?"Hide preview":"Show preview")) Settings.AtlasMenuPreview=!Settings.AtlasMenuPreview;
            Muted(searching ? "Change settings here or click the category to open it." : MenuHints[(int)_menuPage]);
            if (!Settings.Enable.Value) { if(ImGui.SmallButton("Overlay off  /  Enable overlay")) Settings.Enable.Value=true; }
            if (ResetOnly)
            {
                ImGui.TextWrapped("Burning only is hiding other Atlas markers.");
                if(ImGui.SmallButton("Show other markers")) Flip(_lookup[nameof(Settings.BurningOnly)]);
            }
            if (!searching && _menuPage==Page.Appearance && !Settings.ModernLabelCards.Value &&
                ImGui.SmallButton("Classic is active  /  Switch to Atlas Signal")) Flip(_lookup[nameof(Settings.ModernLabelCards)]);
            if(!searching && _menuPage==Page.Advanced && _menuSection=="Diagnostics")
                Muted("Logs: AtlasBiomeHighlighter.PreferredDebug.log, NavigationDebug.log, JumpTrace.txt, SignalPositionDebug.txt and PerformanceSpikes.txt.");
            string section="";
            int shown=0;
            bool quick=!searching && _menuPage==Page.Quick;
            var list=searching?_menuResults:quick?_quickOptions:_options;
            foreach (var item in list)
            {
                if (!searching)
                {
                    if (_menuPage==Page.Quick)
                    {
                        if (!_menuPins.Contains(item.Id)) continue;
                    }
                    else if (item.Page!=_menuPage || (_menuSection.Length!=0 && item.Section!=_menuSection)) continue;
                    string group = quick ? QuickGroup(item) : item.Section;
                    if(section!=group)
                    {
                        section=group;
                        ImGui.Spacing();
                        ImGui.TextColored(Gold,group.ToUpperInvariant());
                        if(_menuPage==Page.Encounters && (section=="Towers"||section=="Mechanics"))
                        {
                            ImGui.SameLine();
                            ImGui.PushID(section);
                            if(ImGui.SmallButton("All on")) BulkMarkers(section,true);
                            ImGui.SameLine();
                            if(ImGui.SmallButton("All off")) BulkMarkers(section,false);
                            ImGui.PopID();
                        }
                        ImGui.Separator();
                    }
                }
                ImGui.PushID(item.Id);
                try
                {
                    if (searching && ImGui.SmallButton(MenuPages[(int)item.Page]+" / "+item.Section+"  >")) _menuNavigate=item;
                    DrawMenuRow(item,width);
                    if(_menuFocus==item.Id) { ImGui.SetScrollHereY(.15f); _menuFocus=""; }
                }
                finally { ImGui.PopID(); }
                shown++;
            }
            if (shown==0) Muted(searching?"No results. Try boat, reset, jump or gold.":"No shortcuts yet. Click a star in another category.");
        }

        private static string QuickGroup(Option item) =>
            item.Page==Page.Maps || item.Id==nameof(AtlasBiomeSettings.ShowLabels) ? "Map display" : MenuPages[(int)item.Page];

        private void BulkMarkers(string section,bool value)
        {
            if (section=="Towers") SetAllTowerHighlights(Settings,value);
            else SetAllMechanicHighlights(Settings,value);
        }

        private void Pin(string id)
        {
            if (!_menuPins.Remove(id)) _menuPins.Add(id);
            Settings.AtlasMenuPins=string.Join("|",_menuPins.OrderBy(x=>x,StringComparer.Ordinal));
        }

        private static void Flip(Option item)
        {
            if (item.Node is not ToggleNode node) return;
            node.Value=!node.Value;
            item.Changed?.Invoke();
        }

        private void DrawMenuRow(Option row,float width)
        {
            ImGui.Spacing();
            float font = ImGui.GetFontSize();
            float h = ImGui.GetFrameHeight();
            float left = ImGui.GetCursorPosX();
            float top = ImGui.GetCursorPosY();
            bool pinned=_menuPins.Contains(row.Id);
            bool pin=ImGui.InvisibleButton("##pin",new Vector2(h,h));
            bool hover=ImGui.IsItemHovered();
            MenuGlyph(0,ImGui.GetItemRectMin()+new Vector2(h*.5f),font*.53f,
                ImGui.GetColorU32(pinned||hover?Gold:new Vector4(.43f,.50f,.54f,1)),pinned);
            if(hover) ImGui.SetTooltip(pinned?"Remove from Quick access":"Pin to Quick access");
            if(pin) Pin(row.Id);
            float controlWidth=row.Node switch {
                ToggleNode => font*2.6f+(row.Tint!=null?h+10:0),
                ColorNode => h+3,
                MenuAction a=>Math.Max(85,ImGui.CalcTextSize(a.Name).X+22),
                HotkeyNode=>Math.Max(font*7,98),
                _=>Math.Clamp(width*.31f,114,234)+(row.Tint!=null?h+10:0)
            };
            bool stack=width-controlWidth-h<font*14;
            float textWidth=width-h-10-(stack?0:controlWidth+14);
            ImGui.SameLine(0,9);
            ImGui.BeginGroup();
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+Math.Max(70,textWidth));
            ImGui.TextUnformatted(row.Title);
            ImGui.PushStyleColor(ImGuiCol.Text,Fog);
            ImGui.TextUnformatted(row.Hint);
            ImGui.PopStyleColor();
            ImGui.PopTextWrapPos();
            ImGui.EndGroup();
            float bottom=ImGui.GetCursorPosY();
            ImGui.SetCursorPos(new Vector2(left+Math.Max(0,width-controlWidth-2),stack?bottom:top+MathF.Max(0,(bottom-top-h-6)/2)));
            DrawMenuValue(row,controlWidth);
            ImGui.SetCursorPos(new Vector2(left,Math.Max(bottom,ImGui.GetCursorPosY())));
            if (row.Parent!=null && _lookup.TryGetValue(row.Parent,out var parent) && parent.Node is ToggleNode toggle && !toggle.Value &&
                (row.Node is not ToggleNode child || (child.Value ^ row.Invert)))
            {
                string hint=parent.Invert?"Switch to Atlas Signal":"Turn on  /  "+parent.Title;
                if(ImGui.SmallButton(hint+"##fix")) Flip(parent);
            }
            if (row.Id==nameof(Settings.ShowPlayerHideoutPanel)&& Settings.ShowPlayerHideoutPanel.Value && !Settings.WaypointJumpEnabled.Value)
                if(ImGui.SmallButton("Jump off  /  Enable Atlas Jump")) Settings.WaypointJumpEnabled.Value=true;
            if (row.Node is MenuAction a2 && _menuExpanded.Contains(row.Id))
            {
                ImGui.Separator();
                a2.Run();
            }
            ImGui.Spacing();
            ImGui.Separator();
        }

        private void DrawMenuValue(Option row,float width)
        {
            if(row.Tint!=null)
            {
                if(DrawColorSquare("swatch",row.Tint.Value,out var tint)) row.Tint.Value=tint;
                ImGui.SameLine(0,8);
                width-=ImGui.GetFrameHeight()+10;
            }
            switch(row.Node)
            {
                case ToggleNode toggle:
                    if (MenuSwitch("##toggle",toggle.Value ^ row.Invert)) Flip(row);
                    break;
                case ColorNode color:
                    if(DrawColorSquare("color",color.Value,out var c)) color.Value=c;
                    break;
                case RangeNode<int> n:
                    int i=n.Value;
                    string format=row.Id switch {
                        nameof(Settings.OutpostMaxSteps) when i==0 => "Unlocked only",
                        nameof(Settings.OutpostMaxSteps) when i==AllOutposts => "All",
                        nameof(Settings.OutpostMaxCost) when i==0 => "No limit",
                        nameof(Settings.OutpostMinUnits) when i==0 => "Include unknown",
                        nameof(Settings.BorderX) or nameof(Settings.BorderY) when i==0 => "Auto",
                        _ => "%d"
                    };
                    ImGui.SetNextItemWidth(width);
                    if(ImGui.SliderInt("##value",ref i,n.Min,n.Max,format)) n.Value=Math.Clamp(i,n.Min,n.Max);
                    break;
                case RangeNode<float> n:
                    float f=n.Value;
                    ImGui.SetNextItemWidth(width);
                    if(ImGui.SliderFloat("##value",ref f,n.Min,n.Max,"%.2f")) n.Value=Math.Clamp(f,n.Min,n.Max);
                    break;
                case HotkeyNode key:
                    if(ImGui.Button((key.Value==Keys.None?"Disabled":key.Value.ToString())+"###key",new Vector2(width,0)))
                    {
                        _capturingWaypointHotkey=true;
                        _capturingWaypointHotkeyNode=key;
                        _capturingWaypointHotkeyLabel=row.Title;
                        _requestCapture=true;
                    }
                    break;
                case AtlasBiomeSettings profile:
                    string unit=profile.OutpostUnitName ?? "";
                    ImGui.SetNextItemWidth(width-35);
                    if(ImGui.InputTextWithHint("##unit","All troops",ref unit,96)) profile.OutpostUnitName=unit;
                    ImGui.SameLine(0,5);
                    if(ImGui.Button("x##unit",new Vector2(30,0))) profile.OutpostUnitName="";
                    break;
                case MenuAction action:
                    bool inline=row.Id is "groups" or "rumourTools" or "targets";
                    if(ImGui.Button((inline&&_menuExpanded.Contains(row.Id)?"Close":action.Name)+"###action",new Vector2(width,0)))
                    {
                        if (inline) { if(!_menuExpanded.Remove(row.Id)) _menuExpanded.Add(row.Id); }
                        else action.Run();
                    }
                    break;
            }
        }
    }
}
