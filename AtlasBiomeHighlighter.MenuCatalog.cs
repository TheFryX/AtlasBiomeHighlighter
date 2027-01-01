using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore2.Shared.Nodes;
using Hexa.NET.ImGui;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private enum Page { Quick, Maps, Encounters, Conquerors, Navigation, Appearance, Advanced }
        private static readonly string[] MenuPages = { "Quick access", "Maps & biomes", "Encounters", "Conquerors", "Navigation", "Appearance", "Advanced" };
        private static readonly string[] MenuHints =
        {
            "Star a setting on any page to keep it here.",
            "Choose which maps appear, then build your preferred groups.",
            "Find hideouts, area effects, island rewards and map mechanics.",
            "Track castles, reset missions and recruitment opportunities.",
            "Set up routes, waypoints, guides and keyboard shortcuts.",
            "Control what the Atlas shows and how it looks at different zoom levels.",
            "Adjust performance, compatibility and diagnostics."
        };

        // These are bindings to the active Core profile. Quick access and search
        // share the same nodes, callbacks, colours and keyboard capture.
        private sealed record Option(string Id, Page Page, string Section, string Title, string Hint,
            object Node, ColorNode Tint, string Parent, Action Changed, string Search, bool Invert);
        private readonly List<Option> _options = new();
        private readonly Dictionary<string, Option> _lookup = new(StringComparer.Ordinal);
        private AtlasBiomeSettings _menuProfile;
        private sealed record MenuAction(string Name, Action Run);

        private void BindMenu(AtlasBiomeSettings s)
        {
            if (ReferenceEquals(s, _menuProfile)) return;
            _options.Clear();
            _lookup.Clear();
            _menuResults.Clear();
            _menuPins.Clear();
            _menuExpanded.Clear();
            _requestCapture = false;
            _menuTerms = null;
            _menuPins.UnionWith((s.AtlasMenuPins ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries));
            _capturingWaypointHotkey = false;
            _capturingWaypointHotkeyNode = null;
            _selectedPreferredGroup = 0;
            _renamePreferredGroupPopupOpen = false;
            _menuSection = "";
            _menuFocus = "";
            Page page = Page.Maps;
            string section = "", aliases = "";
            void Group(Page p, string name, string extra = "") { page = p; section = name; aliases = extra; }
            void Add(string id, object node, string title, string hint, string words = "",
                ColorNode tint = null, string parent = null, Action changed = null, bool invert = false)
            {
                if (node == null || _lookup.ContainsKey(id)) return;
                var text = $"{MenuPages[(int)page]} {section} {title} {hint} {words} {aliases}";
                var item = new Option(id, page, section, title, hint, node, tint, parent, changed, text, invert);
                _lookup.Add(id, item);
                _options.Add(item);
            }
            void Tool(string id, string title, string hint, string button, Action run, string keywords = "")
                => Add(id, new MenuAction(button, run), title, hint, keywords);

            Group(Page.Maps, "Visibility", "general filters");
            Add(nameof(s.HideLockedMaps), s.HideLockedMaps, "Hide locked maps", "Hide locked maps while keeping selected Conquerors targets visible.");
            Add(nameof(s.HideCompletedMaps), s.HideCompletedMaps, "Hide completed maps", "Focus on maps you have yet to complete.", "finished");
            Add(nameof(s.HideAttemptedMaps), s.HideAttemptedMaps, "Hide attempted maps", "Hide maps you have already tried.");
            Group(Page.Maps, "Preferred maps", "favorite favourite farm map groups");
            Add(nameof(s.HighlightPreferredMaps), s.HighlightPreferredMaps, "Highlight preferred maps", "Use the preferred ring for matches in enabled groups.", "preferred ring", s.PreferredMapRingColor);
            Tool("groups", "Map groups", "Choose maps, bosses, mechanics and rumours for each group.", "Edit groups", DrawMapGroups, "add rename delete preferred maps");
            Group(Page.Maps, "Biomes", "biome color terrain");
            foreach (var (biome, visible) in s.Visible)
                if (biome != Biome.Unknown && s.Colors.TryGetValue(biome, out var color))
                    Add("Biome." + biome, visible, biome.ToString().Replace('_',' '), "Show this biome and choose its colour.", biome.ToString(), color);

            Group(Page.Encounters, "Player Hideouts", "special highlights player hideout reward divine orb");
            Add(nameof(s.HighlightPlayerHideouts), s.HighlightPlayerHideouts, "Player Hideouts", "Mark discovered player hideouts and show known rewards.", tint:s.PlayerHideoutColor);
            Add(nameof(s.ShowPlayerHideoutPanel), s.ShowPlayerHideoutPanel, "Hideout panel", "Click the pink arrow for rewards and Jump. Drag the arrow or header to move it.", "list table jump", parent:nameof(s.HighlightPlayerHideouts));
            Add(nameof(s.PlayerHideoutArrows), s.PlayerHideoutArrows, "Off-screen guides", "Point towards hideouts outside your view.", "arrow direction guide", parent:nameof(s.HighlightPlayerHideouts));
            Tool("sitePos", "Hideout panel position", "Return the pink arrow to its starting position.", "Reset position", ResetSitePanelPosition, "move drag reset");
            Tool("siteGuide", "Hideout guide", "Stop tracking the selected hideout.", "Clear guide", () => _guidedSite = null);

            Group(Page.Encounters, "Area effects", "special highlights");
            Add(nameof(s.ShowAreaBonuses), s.ShowAreaBonuses, "Cleansed & Corrupted bonuses", "Show estimated modifiers below map names. Check tooltips after game updates.", "bonus gold xp packs rarity quantity greed level immured fury", parent:nameof(s.ShowLabels));
            Add(nameof(s.HighlightCleansed), s.HighlightCleansed, "Cleansed", "Mark cleansed maps independently of their bonus text.", tint:s.CleansedRingColor);
            Add(nameof(s.HighlightCorruptedNexus), s.HighlightCorruptedNexus, "Corrupted Nexus", "Mark the Nexus that cleanses a region.", "corruption", s.CorruptedNexusRingColor);
            Add(nameof(s.HighlightDeadlyBoss), s.HighlightDeadlyBoss, "Deadly Map Boss", "Highlight deadly boss encounters.", tint:s.DeadlyBossRingColor);
            Add(nameof(s.HighlightMomentofZen), s.HighlightMomentofZen, "Moment of Zen / Merchant", "Mark merchant encounters.", tint:s.MomentofZenRingColor);
            Add(nameof(s.HighlightUniqueMaps), s.HighlightUniqueMaps, "Unique maps", "Give unique locations their own ring.", tint:s.UniqueMapRingColor);
            Add(nameof(s.HighlightAreaContainsAbyss), s.HighlightAreaContainsAbyss, "Area contains Abysses", "Highlight areas containing an Abyss.", tint:s.AreaContainsAbyssRingColor);
            Add(nameof(s.HighlightAreaContainsExpedition), s.HighlightAreaContainsExpedition, "Area contains Expedition", "Highlight areas containing an Expedition.", tint:s.AreaContainsExpeditionRingColor);

            Group(Page.Encounters, "Island Rumours", "island rumors boats ships");
            Add(nameof(s.IslandRumoursEnabled), s.IslandRumoursEnabled, "Island Rumours", "Enable island information and boat previews.");
            string island = nameof(s.IslandRumoursEnabled);
            Add(nameof(s.ShowIslandRumourLabels), s.ShowIslandRumourLabels, "Show tables near Atlas buttons", "Hide tables without clearing cached information.", parent:island);
            Add(nameof(s.PreviewIslandMapsOnHover), s.PreviewIslandMapsOnHover, "Preview maps on boat hover", "Cyan marks unvisited maps. Gold marks Grand Expeditions, even with tables hidden.", parent:island);
            Add(nameof(s.ShowIslandRumourRegionStats), s.ShowIslandRumourRegionStats, "Region counts", "Show map and Grand Expedition totals.", tint:s.IslandRumourRegionStatsColor, parent:island);
            Add(nameof(s.FilterIslandRumourTablesByGrandExpedition), s.FilterIslandRumourTablesByGrandExpedition, "Filter by Grand Expeditions", "Limit visible tables without changing routes.", "GE matching accent", s.IslandRumourGrandExpeditionFilterColor, island);
            Add(nameof(s.IslandRumourMinimumGrandExpeditionCount), s.IslandRumourMinimumGrandExpeditionCount, "Minimum Grand Expedition maps", "Show a table when its count meets this threshold.", "GE", parent:nameof(s.FilterIslandRumourTablesByGrandExpedition));
            Add(nameof(s.IslandRumourLiveTooltipScanEnabled), s.IslandRumourLiveTooltipScanEnabled, "Live tooltip scan", "Read up to three visible entries. Turn off to use all discovered entries.", parent:island, changed:RequestIslandRumourRefresh);
            Add(nameof(s.IslandRumourRefreshMs), s.IslandRumourRefreshMs, "Button cache refresh (ms)", "Time between checks for updated island data.");
            Tool("rumourTools", "Rumours catalogue & cache", "Inspect known rumours, edit tier colours, refresh data or reset table style.", "Open tools", () => DrawRumourTools(s), "rumors cache refresh clear reset colors");
            Group(Page.Encounters, "Table style", "island rumours boats rumors");
            Add(nameof(s.IslandRumourUseIndividualColors), s.IslandRumourUseIndividualColors, "Per-rumour colours", "Use the colours in the rumours catalogue.", "colors");
            Add(nameof(s.IslandRumourTextColor), s.IslandRumourTextColor, "Rumour text", "Default text colour for table rows.");
            Add(nameof(s.IslandRumourRowAccents), s.IslandRumourRowAccents, "Coloured row accents", "Add colour markers beside each rumour.", "colored");
            Add(nameof(s.IslandRumourLabelOffsetY), s.IslandRumourLabelOffsetY, "Table distance from button", "Vertical gap between the boat and its table.");
            Add(nameof(s.IslandRumourLabelFontSize), s.IslandRumourLabelFontSize, "Table font size", "Set text size in pixels.");
            Add(nameof(s.IslandRumourLabelMaxWidth), s.IslandRumourLabelMaxWidth, "Table max width", "Limit table width in pixels.");
            Add(nameof(s.IslandRumourLabelSpacing), s.IslandRumourLabelSpacing, "Table row height", "Set the space available to each entry.");
            Add(nameof(s.IslandRumourLabelBackgroundOpacity), s.IslandRumourLabelBackgroundOpacity, "Table background opacity", "Control how much terrain shows through.");

            Group(Page.Encounters, "Towers", "special highlights tower");
            EnsureTowerHighlightSettings(s);
            foreach (string tower in Utility.PreferredTowerNames)
                Add("Tower."+tower, s.TowerHighlights[tower], tower, "Highlight this tower with its own ring.", tint:s.TowerHighlightColors[tower]);
            Group(Page.Encounters, "Mechanics", "special highlights map content");
            EnsureMechanicHighlightSettings(s);
            Add(nameof(s.MechanicHighlightRingColor), s.MechanicHighlightRingColor, "Mechanic highlight colour", "Shared ring colour for selected mechanics.", "color");
            foreach(var m in Utility.MapContentMechanics)
                Add("Mechanic."+m.Name, s.MechanicHighlights[m.Name], m.Name, "Mark matching nodes before hovering.");

            Group(Page.Conquerors, "Castle resets", "burning fire beckon warlord");
            Add(nameof(s.HighlightBurningNodes), s.HighlightBurningNodes, "Burning - Reset", "Mark burning missions. Look for Beckon Warlord after victory.", "reset", s.BurningNodeColor, changed:() => {
                if (!s.HighlightBurningNodes.Value) s.BurningOnly.Value = false;
                _armyRefresh = true;
            });
            Add(nameof(s.BurningOnly), s.BurningOnly, "Burning only", "Hide other Atlas markers while hunting for resets.", parent:nameof(s.HighlightBurningNodes),
                changed:() => { _armyTarget = null; _guidedStory = -1; _armyRefresh = true; });
            Add(nameof(s.BurningRadius), s.BurningRadius, "Burning ring radius", "Size of the ring around a reset mission.", parent:nameof(s.HighlightBurningNodes));
            Group(Page.Conquerors, "Castles", "castle");
            Add(nameof(s.ShowConquerorsPanel), s.ShowConquerorsPanel, "Castle tracker", "Click the arrow beside Atlas Skill Control. Drag the arrow or header to move it.", "atlas panel", changed:() => { _guidedStory = -1; _castleExpanded = false; });
            Add(nameof(s.ShowFactionOverview), s.ShowFactionOverview, "Faction overview", "Refresh public league data every five minutes while the panel is open.", "rarity bonus", parent:nameof(s.ShowConquerorsPanel));
            Add(nameof(s.HideCompletedCastles), s.HideCompletedCastles, "Hide completed story castles", "Keep available story targets in the tracker.", parent:nameof(s.ShowConquerorsPanel), changed:() => {
                if (s.HideCompletedCastles.Value && _guidedStory >= 0 && _story[_guidedStory]?.Completed == true) _guidedStory = -1;
            });
            Tool("castlePos", "Castle panel position", "Return the arrow to Atlas Skill Control.", "Reset position", () => { s.CastlePanelMoved = false; s.CastlePanelRight.Value = 24; s.CastlePanelTop.Value = 8; }, "move drag");
            Tool("castleGuide", "Castle guide", "Stop tracking the selected story castle.", "Clear guide", () => _guidedStory = -1);
            void ArmyChanged() => _armyRefresh = true;
            Add(nameof(s.HighlightCastles), s.HighlightCastles, "Castles", "Mark castle locations on the Atlas.", tint:s.CastleColor, changed:ArmyChanged);
            Add(nameof(s.HighlightCastleGuards), s.HighlightCastleGuards, "Castle guards", "Highlight guard missions around castles.", "swords", s.CastleGuardColor, changed:ArmyChanged);
            Add(nameof(s.HighlightConquerorBonuses), s.HighlightConquerorBonuses, "Conqueror bonus maps", "Mark maps carrying a Conqueror bonus.", tint:s.ConquerorBonusColor, changed:ArmyChanged);

            Group(Page.Conquerors, "Recruitment", "troops army recruiter outposts units");
            string post = nameof(s.HighlightOutposts);
            Add(post, s.HighlightOutposts, "Recruitment outposts", "Show troop names, available units, power and cost per recruit.", "ready", s.OutpostColor, changed:ArmyChanged);
            Add(nameof(s.OutpostUnitName), s, "Unit name", "Type part of a troop name. Clear it to match all units.", "search", parent:post);
            Add(nameof(s.OutpostMaxSteps), s.OutpostMaxSteps, "Extra steps", "Estimate from known routes. All includes outposts with unknown routes.", "unlocked distance", parent:post);
            Add(nameof(s.OutpostMinPower), s.OutpostMinPower, "Minimum unit power", "P8 means eight power per unit.", "p8", parent:post);
            Add(nameof(s.OutpostMaxCost), s.OutpostMaxCost, "Max gold per unit", "Limit hiring cost per soldier.", "price", parent:post);
            Add(nameof(s.OutpostMinUnits), s.OutpostMinUnits, "Minimum units", "x214 means 214 remaining. Empty outposts stay hidden.", "stock quantity", parent:post);
            Add(nameof(s.OutpostBestValue), s.OutpostBestValue, "Best power per gold", "Compare unlocked, stocked matches. Ties keep their normal colours.", "best value", s.BestValueColor, post);
            Add(nameof(s.LockedOutpostColor), s.LockedOutpostColor, "Locked outposts", "Colour for targets that require additional maps.", parent:post);
            Group(Page.Conquerors, "Targets");
            Tool("targets", "Target browser", "Search troops, map names or prices. Select a row to toggle its guide.", "Browse", () => DrawTargetBrowser(s), "army search recruitment castle guards burning fire outpost");

            Group(Page.Navigation, "Waypoints", "waypoints routing navigator");
            Add(nameof(s.WaypointJumpEnabled), s.WaypointJumpEnabled, "Atlas Jump", "Pan to targets from the Navigator or Player Hideouts panel.", "jump off teleport move focus");
            Add(nameof(s.WaypointsEnabled), s.WaypointsEnabled, "Enable waypoints", "Mark locations to revisit and choose their default colour.", "default waypoint color", s.DefaultWaypointColor);
            Add(nameof(s.ShowWaypointsOnAtlas), s.ShowWaypointsOnAtlas, "Show waypoints", "Draw saved markers on the Atlas.", parent:nameof(s.WaypointsEnabled));
            Add(nameof(s.ShowWaypointArrowsOnAtlas), s.ShowWaypointArrowsOnAtlas, "Waypoint arrows", "Point towards saved locations.", parent:nameof(s.WaypointsEnabled));
            Add(nameof(s.WaypointRingRadius), s.WaypointRingRadius, "Waypoint ring radius", "Size of each saved marker.");
            Add(nameof(s.WaypointRingThickness), s.WaypointRingThickness, "Waypoint ring thickness", "Width of the waypoint outline.");

            Group(Page.Navigation, "Routes", "routing rendering");
            Add(nameof(s.DrawShortestPath), s.DrawShortestPath, "Shortest path", "Draw a route to the selected waypoint.", "pathfinding", s.ShortestPathColor);
            Add(nameof(s.ShortestPathThickness), s.ShortestPathThickness, "Shortest path thickness", "Width of the route line.", parent:nameof(s.DrawShortestPath));
            Add(nameof(s.DrawMapConnections), s.DrawMapConnections, "Map connections", "Draw links between connected nodes.", "lines");
            Add(nameof(s.DrawVisitedConnections), s.DrawVisitedConnections, "Hide visited connections", "Skip links involving visited nodes.", parent:nameof(s.DrawMapConnections), invert:true);
            Add(nameof(s.ConnectionThickness), s.ConnectionThickness, "Connection thickness", "Width of the lines between maps.", parent:nameof(s.DrawMapConnections));
            Add(nameof(s.ConnectionColor), s.ConnectionColor, "Unlocked connections", "Colour for routes that are already available.", parent:nameof(s.DrawMapConnections));
            Add(nameof(s.ConnectionColorLocked), s.ConnectionColorLocked, "Locked connections", "Colour for routes that are still locked.", parent:nameof(s.DrawMapConnections));
            Add(nameof(s.DrawTowerRange), s.DrawTowerRange, "Tower range", "Use the tower shortcut over a map to toggle its coverage.", "radius", s.TowerRangeColor);
            Add(nameof(s.TowerRange), s.TowerRange, "Tower radius", "Coverage in Atlas coordinate units.", "tower range", parent:nameof(s.DrawTowerRange));

            Group(Page.Navigation, "Preferred guides", "preferred maps guide arrows");
            Add(nameof(s.PreferredGuideLines), s.PreferredGuideLines, "Preferred guide lines", "Point towards maps matching preferred groups.", parent:nameof(s.HighlightPreferredMaps));
            Add(nameof(s.PreferredGuideOnlyOffscreen), s.PreferredGuideOnlyOffscreen, "Off-screen targets only", "Hide preferred guides once a target is in view.", parent:nameof(s.PreferredGuideLines));
            Add(nameof(s.PreferredGuideFromScreenCenter), s.PreferredGuideFromScreenCenter, "Start at screen centre", "Turn off to start at the centre of the Atlas panel.", "center origin", parent:nameof(s.PreferredGuideLines));
            Add(nameof(s.PreferredGuideThickness), s.PreferredGuideThickness, "Guide thickness", "Width of direction lines.");
            Add(nameof(s.PreferredArrowSize), s.PreferredArrowSize, "Arrow size", "Size of the guide arrowhead.");
            Add(nameof(s.PreferredGuideTargetPulse), s.PreferredGuideTargetPulse, "Pulse visible targets", "Animate a signal when a target enters the view.");
            Add(nameof(s.PreferredGuideLimit), s.PreferredGuideLimit, "Max guide count", "Cap the number of simultaneous guides.");

            Group(Page.Navigation, "Shortcuts", "hotkey keyboard key settings bind shortcut keys");
            Add(nameof(s.AddWaypointHotkey), s.AddWaypointHotkey, "Add waypoint", "Mark the map under your cursor.", "insert");
            Add(nameof(s.DeleteWaypointHotkey), s.DeleteWaypointHotkey, "Remove hovered waypoint", "Remove a saved map under the cursor.", "delete");
            Add(nameof(s.ToggleWaypointPanelHotkey), s.ToggleWaypointPanelHotkey, "Toggle Navigator window", "Open the window for saved locations, routes and favourite maps.", "end favorites");
            Add(nameof(s.ToggleShortestPathHotkey), s.ToggleShortestPathHotkey, "Toggle shortest path", "Show or hide the current route.", "page down pagedown");
            Add(nameof(s.ShowTowerRangeHotkey), s.ShowTowerRangeHotkey, "Toggle tower range", "Choose the node under the cursor as the centre.", "page up pageup");
            Add(nameof(s.ToggleIslandRumourTablesHotkey), s.ToggleIslandRumourTablesHotkey, "Toggle Rumours tables", "Keep island data cached when hiding the tables.", "f7 boat ships island rumors");
            Add(nameof(s.PreferredGuideLinesToggleHotkey), s.PreferredGuideLinesToggleHotkey, "Toggle preferred guides", "Toggle arrows without changing preferred map groups.", "home");

            Group(Page.Appearance, "Map display", "general labels");
            Add(nameof(s.ShowLabels), s.ShowLabels, "Show labels", "Display map names, area bonuses and other text on the Atlas.", "text");
            Add(nameof(s.ShowMapNames), s.ShowMapNames, "Show map names", "Include a map title where available.", parent:nameof(s.ShowLabels));
            Add(nameof(s.ShowMapStatus), s.ShowMapStatus, "Show map status", "Include map state on labels.", parent:nameof(s.ShowLabels));
            Add(nameof(s.RespectGamePanels), s.RespectGamePanels, "Keep game panels clear", "Keep the map device, inventory and stash clear. Hide the overlay during army management.", "overlap hide UI map device traverse waystone tablets");
            Add(nameof(s.ShowUniqueNameOnLabel), s.ShowUniqueNameOnLabel, "Unique map names", "Prefer the unique name over the biome.");
            Add(nameof(s.PreferMapNameForDeadly), s.PreferMapNameForDeadly, "Map name on Deadly", "Prefer the map name for deadly encounters.");
            Group(Page.Appearance, "Atlas Signal", "modern style labels");
            string signal = nameof(s.ModernLabelCards);
            Add(nameof(s.ModernLabelScale), s.ModernLabelScale, "Label scale", "Resize text and signal cards together.", "size", parent:signal);
            Add(nameof(s.ModernLabelMaxWidth), s.ModernLabelMaxWidth, "Maximum label width", "Limit the width of a card in pixels.", parent:signal);
            Add(nameof(s.ModernLabelBackgroundOpacity), s.ModernLabelBackgroundOpacity, "Signal plate opacity", "Set background transparency and colour.", "background color", s.ModernLabelBackgroundColor, signal);
            Add(nameof(s.ModernLabelBorderColor), s.ModernLabelBorderColor, "Muted signal rail", "Base colour for secondary outlines.", parent:signal);
            Add(nameof(s.ModernLabelReadableBiomeBadge), s.ModernLabelReadableBiomeBadge, "Readable biome badge", "Improve contrast on biome tags.", parent:signal);
            Add(nameof(s.ModernLabelShowBiomeText), s.ModernLabelShowBiomeText, "Biome text", "Include biome names on full-size labels.", "grass forest desert", parent:signal);
            Add(nameof(s.ModernLabelUseBiomeTitleColor), s.ModernLabelUseBiomeTitleColor, "Colour names by biome", "Use biome colours on map titles.", "color map names", parent:signal);
            Add(nameof(s.ModernLabelSmoothReveal), s.ModernLabelSmoothReveal, "Smooth signal reveal", "Fade in newly visible labels.", parent:signal);
            Add(nameof(s.ModernLabelPrioritySignalColors), s.ModernLabelPrioritySignalColors, "Priority signal colours", "Use distinctive colours for priority targets.", "colors", parent:signal);
            Add(nameof(s.ModernLabelAdaptiveTextContrast), s.ModernLabelAdaptiveTextContrast, "Adaptive label contrast", "Keep text legible over bright and dark terrain.", parent:signal);
            Add(nameof(s.ShowDeliriumStatus), s.ShowDeliriumStatus, "Always show Delirium status", "Include Delirium information on signal cards.", tint:s.DeliriumStatusColor, parent:signal);
            Add(nameof(s.ModernLabelDeclutter), s.ModernLabelDeclutter, "Avoid overlapping labels", "Keep nearby labels apart.", "declutter", parent:signal);
            Add(nameof(s.ModernLabelSpacing), s.ModernLabelSpacing, "Label spacing", "Minimum gap between nearby cards.", parent:nameof(s.ModernLabelDeclutter));
            Add(nameof(s.ModernLabelConnector), s.ModernLabelConnector, "Extended signal connector", "Connect an offset label to its map.", parent:signal);
            Add(nameof(s.ModernLabelAutoCompact), s.ModernLabelAutoCompact, "Compact on zoom out", "Shorten labels for a clearer overview.", "overview mode", parent:signal);
            Add(nameof(s.ModernLabelCompactScaleThreshold), s.ModernLabelCompactScaleThreshold, "Overview below Atlas scale", "Switch to compact labels below this zoom.", parent:nameof(s.ModernLabelAutoCompact));
            Add(nameof(s.ModernLabelHideOrdinaryWhenZoomedOut), s.ModernLabelHideOrdinaryWhenZoomedOut, "Only important labels in overview", "Hide ordinary labels when zoomed out.", parent:nameof(s.ModernLabelAutoCompact));

            Group(Page.Appearance, "Rings", "rendering");
            Add(nameof(s.NodeRadius), s.NodeRadius, "Node radius", "Size of map rings in pixels.");
            Add(nameof(s.RingThickness), s.RingThickness, "Ring thickness", "Width of the map outline.");
            Add(nameof(s.Opacity), s.Opacity, "Opacity", "Adjust the visibility of biome rings.");
            Add(nameof(s.SpecialRingThickness), s.SpecialRingThickness, "Special ring thickness", "Outline width for special highlights.");
            Add(nameof(s.SpecialAlphaMultiplier), s.SpecialAlphaMultiplier, "Special alpha multiplier", "Adjust special highlights relative to regular rings.");

            Group(Page.Advanced, "Performance", "rendering fps refresh cache");
            Add(nameof(s.FastRingRendering), s.FastRingRendering, "Fast ring rendering", "Limit the cost of drawing many markers.");
            Add(nameof(s.FastRingMaxSegments), s.FastRingMaxSegments, "Fast ring max segments", "Higher values produce rounder outlines.", parent:nameof(s.FastRingRendering));
            Add(nameof(s.AtlasRefreshMs), s.AtlasRefreshMs, "Atlas refresh (ms)", "Interval between Atlas data updates.");
            Add(nameof(s.ScreenRefreshMs), s.ScreenRefreshMs, "Screen refresh (ms)", "Interval between screen data updates.");
            Add(nameof(s.ModernLabelPreloadViewportScale), s.ModernLabelPreloadViewportScale, "Preload viewport scale", "Prepare signal cards beyond the visible area.", parent:signal);
            Group(Page.Advanced, "Screen", "ultrawide viewport monitor resolution");
            Add(nameof(s.BorderX), s.BorderX, "Viewport width", "Override horizontal bounds in pixels. Zero uses automatic detection.", "borderx");
            Add(nameof(s.BorderY), s.BorderY, "Viewport height", "Override vertical bounds in pixels. Zero uses automatic detection.", "bordery");

            Group(Page.Advanced, "Legacy", "classic labels style");
            Add(signal, s.ModernLabelCards, "Use Classic labels", "Turn off to return to Atlas Signal. Both styles retain their settings.", "modern", invert:true);
            Add(nameof(s.MapNameOffsetY), s.MapNameOffsetY, "Map name Y offset", "Move map titles vertically.");
            Add(nameof(s.LabelOffset), s.LabelOffset, "Label vertical offset", "Move other Classic labels vertically.");
            Add(nameof(s.LabelUseBiomeColor), s.LabelUseBiomeColor, "Use biome colour for text", "Turn off to use the chosen text colour.", "color", s.LabelTextColor);
            Add(nameof(s.LabelOutline), s.LabelOutline, "Label outline", "Draw a dark outline around Classic text.");
            Add(nameof(s.LabelOutlineThickness), s.LabelOutlineThickness, "Outline thickness", "Width of the text outline.", parent:nameof(s.LabelOutline));
            Add(nameof(s.LabelBold), s.LabelBold, "Bold labels", "Use thicker text on Classic labels.");
            Add(nameof(s.ShowSpecialTag), s.ShowSpecialTag, "Show special tag", "Add encounter tags to Classic labels.");

            Group(Page.Advanced, "Diagnostics", "debug logs");
            Add(nameof(s.DebugMode), s.DebugMode, "Debug mode", "Enable diagnostics when troubleshooting.");
            Add(nameof(s.DebugPreferredMaps), s.DebugPreferredMaps, "Preferred map hits", "Write matched targets to the preferred map log.", parent:nameof(s.DebugMode));
            Add(nameof(s.DebugPreferredDetails), s.DebugPreferredDetails, "Include node details", "Add detailed fields to the preferred map log.", parent:nameof(s.DebugPreferredMaps));
            Add(nameof(s.DebugNavigationTargets), s.DebugNavigationTargets, "Navigation targets", "Inspect guides, arrows and Jump targets.");
            Add(nameof(s.DebugSignalPositions), s.DebugSignalPositions, "Atlas Signal positions", "Record label positions when testing movement.");
            Tool("clearLog", "Signal position log", "Remove the recorded signal samples.", "Clear log", ClearAtlasSignalPositionDebugLog);
            Add(nameof(s.PerformanceProfiling), s.PerformanceProfiling, "Spike profiler", "Record slow frames in the performance log.", parent:nameof(s.DebugMode));
            Add(nameof(s.PerformanceSpikeThresholdMs), s.PerformanceSpikeThresholdMs, "Spike threshold (ms)", "Record frames that exceed this duration.", parent:nameof(s.PerformanceProfiling));
            _quickOptions.Clear();
            _quickOptions.AddRange(_options.OrderByDescending(row => row.Id == nameof(s.ShowLabels)));
            _menuProfile = s;
        }

        private void DrawTargetBrowser(AtlasBiomeSettings s)
        {
            if (!ArmyEnabled) ImGui.TextWrapped("Enable a map marker or recruitment outposts to browse targets.");
            else if (_atlasHiddenSinceMs != 0 || _atlasNodes.Length == 0) ImGui.TextWrapped("Open the Atlas to see matching nodes.");
            else DrawArmyTargets(s);
        }
    }
}
