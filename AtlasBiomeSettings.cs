using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using ExileCore2.Shared.Interfaces;
using ExileCore2.Shared.Nodes;

namespace AtlasBiomeHighlighter
{
    
    
    
    
    public sealed class AtlasWaypoint
    {
        public int X { get; set; }
        public int Y { get; set; }
        public float PositionX { get; set; }
        public float PositionY { get; set; }
        public int TowersCount { get; set; }

        public int ColorArgb { get; set; } = Color.FromArgb(255, 255, 255, 255).ToArgb();
        public bool Selected { get; set; }
        public bool Enabled { get; set; } = true;
        
        
        
        
        public bool ShowLabel { get; set; } = true;
        public string Name { get; set; } = string.Empty;

        public bool AutoFavoriteMap { get; set; }
        public string FavoriteMapName { get; set; } = string.Empty;
    }

    
    
    
    
    
    public sealed class PreferredMapGroup
    {
        public string Name { get; set; } = "New Group";

        
        
        
        public bool Enabled { get; set; } = true;

        
        
        
        public HashSet<string> Maps { get; set; } = new(StringComparer.OrdinalIgnoreCase);





        public HashSet<string> Mechanics { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Rumours { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class AtlasBiomeSettings : ISettings
    {
        public ToggleNode Enable { get; set; } = new(true);

        
        
        public RangeNode<int> BorderX { get; set; } = new(0, 0, 10000);
        public RangeNode<int> BorderY { get; set; } = new(0, 0, 10000);

        public RangeNode<int> AtlasRefreshMs { get; set; } = new(4753, 50, 30000);
        public RangeNode<int> ScreenRefreshMs { get; set; } = new(800, 50, 5000);
        public RangeNode<int> NodeRadius { get; set; } = new(20, 4, 40);
        public RangeNode<int> RingThickness { get; set; } = new(3, 1, 12);
        public RangeNode<float> Opacity { get; set; } = new(0.8f, 0.05f, 1.0f);
        public ToggleNode ShowConquerorsPanel { get; set; } = new(true);
        public ToggleNode ShowFactionOverview { get; set; } = new(true);
        public ToggleNode HideCompletedCastles { get; set; } = new(false);
        public bool CastlePanelMoved { get; set; }
        public RangeNode<int> CastlePanelRight { get; set; } = new(24, 0, 16384);
        public RangeNode<int> CastlePanelTop { get; set; } = new(8, 0, 16384);
        public ToggleNode HighlightBurningNodes { get; set; } = new(false);
        public ToggleNode BurningOnly { get; set; } = new(false);
        public RangeNode<int> BurningRadius { get; set; } = new(24, 6, 60);
        public ColorNode BurningNodeColor { get; set; } = new(Color.FromArgb(255, 190, 45));
        public RangeNode<int> OutpostMinUnits { get; set; } = new(0, 0, 5000);
        public string OutpostUnitName { get; set; } = string.Empty;
        public ToggleNode OutpostBestValue { get; set; } = new(false);
        public ColorNode BestValueColor { get; set; } = new(Color.FromArgb(255, 218, 91));
        public ToggleNode HighlightCastles { get; set; } = new(false);
        public ToggleNode HighlightCastleGuards { get; set; } = new(false);
        public ToggleNode HighlightConquerorBonuses { get; set; } = new(false);
        public ToggleNode HighlightOutposts { get; set; } = new(false);
        public RangeNode<int> OutpostMaxSteps { get; set; } = new(0, 0, 7);
        public RangeNode<int> OutpostMinPower { get; set; } = new(0, 0, 50);
        public RangeNode<int> OutpostMaxCost { get; set; } = new(0, 0, 1500);
        public ColorNode CastleColor { get; set; } = new(Color.FromArgb(255, 201, 60));
        public ColorNode CastleGuardColor { get; set; } = new(Color.FromArgb(255, 78, 35));
        public ColorNode ConquerorBonusColor { get; set; } = new(Color.FromArgb(242, 125, 45));
        public ColorNode OutpostColor { get; set; } = new(Color.FromArgb(72, 245, 163));
        public ColorNode LockedOutpostColor { get; set; } = new(Color.FromArgb(97, 184, 255));

        public ToggleNode ShowLabels { get; set; } = new(true);
        public ToggleNode RespectGamePanels { get; set; } = new(true);
        public ToggleNode DebugMode { get; set; } = new(false);
        public ToggleNode DebugPreferredMaps { get; set; } = new(false);
        public ToggleNode DebugPreferredDetails { get; set; } = new(false);
        public ToggleNode DebugNavigationTargets { get; set; } = new(false);
        public ToggleNode DebugSignalPositions { get; set; } = new(false);
        public ToggleNode PerformanceProfiling { get; set; } = new(false);
        public RangeNode<int> PerformanceSpikeThresholdMs { get; set; } = new(4, 1, 50);
        public int DiagnosticsSettingsVersion { get; set; }

        public int ModernLabelSettingsVersion { get; set; }
        // Only presentation preferences. An empty string is a deliberately empty pinned list.
        public string AtlasMenuPins { get; set; } = "ShowLabels|HideLockedMaps|HighlightPlayerHideouts|ShowAreaBonuses|HighlightBurningNodes|HighlightOutposts";
        public bool AtlasMenuPreview { get; set; } = true;

        
        
        public ToggleNode FastRingRendering { get; set; } = new(true);
        public RangeNode<int> FastRingMaxSegments { get; set; } = new(8, 5, 16);

    
        public ToggleNode HideCompletedMaps { get; set; } = new(true);

    
        public ToggleNode HideAttemptedMaps { get; set; } = new(false);

    
        public ToggleNode HideLockedMaps { get; set; } = new(false);


        
        public ToggleNode HighlightDeadlyBoss { get; set; } = new(true);
        public ColorNode DeadlyBossRingColor { get; set; } = new(Color.FromArgb(220, 60, 60));
        public ToggleNode HighlightCorruptedNexus { get; set; } = new(true);
        public ColorNode CorruptedNexusRingColor { get; set; } = new(Color.FromArgb(160, 32, 240));
        public ToggleNode ShowAreaBonuses { get; set; } = new(true);
        public ToggleNode HighlightPlayerHideouts { get; set; } = new(true);
        public ToggleNode ShowPlayerHideoutPanel { get; set; } = new(true);
        public bool PlayerHideoutPanelMoved { get; set; }
        public RangeNode<int> PlayerHideoutPanelX { get; set; } = new(0, 0, 16384);
        public RangeNode<int> PlayerHideoutPanelY { get; set; } = new(0, 0, 16384);
        public ToggleNode PlayerHideoutArrows { get; set; } = new(true);
        public ColorNode PlayerHideoutColor { get; set; } = new(Color.FromArgb(255, 91, 190));
        public ToggleNode HighlightCleansed { get; set; } = new(true);
        public ColorNode CleansedRingColor { get; set; } = new(Color.FromArgb(255, 255, 255));
        public ToggleNode HighlightUniqueMaps { get; set; } = new(true);
        public ColorNode UniqueMapRingColor { get; set; } = new(Color.FromArgb(255, 165, 0));
        public ToggleNode HighlightAreaContainsAbyss { get; set; } = new(true);
        public ColorNode AreaContainsAbyssRingColor { get; set; } = new(Color.FromArgb(120, 80, 255));
        public ToggleNode HighlightAreaContainsExpedition { get; set; } = new(true);
        public ColorNode AreaContainsExpeditionRingColor { get; set; } = new(Color.FromArgb(255, 170, 40));
        public ToggleNode HighlightPreferredMaps { get; set; } = new(false);
        public ColorNode PreferredMapRingColor { get; set; } = new(Color.FromArgb(0, 206, 209)); 

        public ToggleNode IslandRumoursEnabled { get; set; } = new(true);
        public ToggleNode ShowIslandRumourLabels { get; set; } = new(true);
        public ToggleNode PreviewIslandMapsOnHover { get; set; } = new(true);
        public HotkeyNode ToggleIslandRumourTablesHotkey { get; set; } = new(Keys.F7);
        public ToggleNode IslandRumourLiveTooltipScanEnabled { get; set; } = new(false);
        public RangeNode<int> IslandRumourRefreshMs { get; set; } = new(500, 250, 15000);
        public RangeNode<int> IslandRumourMaxLabels { get; set; } = new(3, 1, 3);
        public RangeNode<int> IslandRumourLabelOffsetY { get; set; } = new(44, 10, 160);
        public RangeNode<int> IslandRumourLabelSpacing { get; set; } = new(28, 22, 40);
        public RangeNode<int> IslandRumourLabelFontSize { get; set; } = new(16, 13, 22);
        public RangeNode<int> IslandRumourLabelMaxWidth { get; set; } = new(540, 420, 720);
        public RangeNode<float> IslandRumourLabelBackgroundOpacity { get; set; } = new(0.92f, 0.15f, 1.0f);
        public ColorNode IslandRumourTextColor { get; set; } = new(Color.FromArgb(255, 220, 80));
        public ToggleNode IslandRumourUseIndividualColors { get; set; } = new(true);
        public ToggleNode ShowIslandRumourRegionStats { get; set; } = new(true);
        public ColorNode IslandRumourRegionStatsColor { get; set; } = new(Color.FromArgb(120, 220, 255));
        public ToggleNode FilterIslandRumourTablesByGrandExpedition { get; set; } = new(false);
        public RangeNode<int> IslandRumourMinimumGrandExpeditionCount { get; set; } = new(5, 1, 20);
        public ColorNode IslandRumourGrandExpeditionFilterColor { get; set; } = new(Color.FromArgb(255, 196, 64));
        public ToggleNode IslandRumourRowAccents { get; set; } = new(true);
        public Dictionary<string, ColorNode> IslandRumourColors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public int IslandRumourSettingsVersion { get; set; }

        public Dictionary<string, ToggleNode> MechanicHighlights { get; set; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Overrun Abyss"] = new(false),
            ["Great Beast"] = new(false),
            ["Essence Trove"] = new(false),
            ["Monstrous Treasure"] = new(false),
            ["Spirit Guide"] = new(false),
            ["Arcane Hordes"] = new(false),
            ["Hunting Grounds"] = new(false),
            ["Nature Shrines"] = new(false),
            ["Crystalised Twinning"] = new(false),
            ["Indomitable Essence"] = new(false),
            ["Azmeri Energisation"] = new(false),
            ["Spirit Migration"] = new(false),
            ["Sacred Spirit"] = new(false),
            ["Ancient Trove"] = new(false),
            ["Twice-Locked Boxes"] = new(false),
            ["Power of Faith"] = new(false),
            ["Large Congregation"] = new(false),
            ["Zealous Reverence"] = new(false),
            ["Persistent Devotion"] = new(false),
            ["Rites of the Rogues"] = new(false),
            ["Surprising Alliances"] = new(false),
            ["Azmeri Bloodline"] = new(false),
            ["Twinned Terrors"] = new(false),
            ["Scattered Stones"] = new(false),
            ["Map Area Modified"] = new(false),
            ["Fleeing Exile"] = new(false),
            ["Breach Hive"] = new(false),
            ["Delirium"] = new(false),
            ["Grand Expedition"] = new(false),
            ["Grand Mirror"] = new(false),
            ["Simulacrum"] = new(false),
            ["Chaotic Cacophony"] = new(false),
            ["Affluent Armies"] = new(false),
            ["Monstrous Treasure - Map Boss Unique"] = new(false),
            ["Trialmaster's Trainee"] = new(false),
            ["Sekhema's Student"] = new(false),
            ["Azmeri Champion"] = new(false),
            ["Gigantic Uprising"] = new(false),
            ["Glimmering Mutation"] = new(false),
            ["Stolen Power"] = new(false),
            ["Headhunters"] = new(false),
            ["Swarming Spirits"] = new(false),
            ["Power Struggle"] = new(false),
            ["Corrupted Mirage"] = new(false),
            ["Energized Ley Lines"] = new(false),
            ["Exceptional Find"] = new(false),
            ["Water Influence"] = new(false),
            ["Mountain Influence"] = new(false),
            ["Grass Influence"] = new(false),
            ["Forest Influence"] = new(false),
            ["Swamp Influence"] = new(false),
            ["Desert Influence"] = new(false),
            ["Immured Fury"] = new(false),
            ["Mirage of Riches"] = new(false),
            ["Wisdom's Teachings"] = new(false),
            ["Tight Pockets"] = new(false),
            ["Fragment of Immortality"] = new(false),
            ["Prosperous Populous"] = new(false),
            ["Echoes of Power"] = new(false),
        };
        public ColorNode MechanicHighlightRingColor { get; set; } = new(Color.FromArgb(90, 210, 255));

        public Dictionary<string, ToggleNode> TowerHighlights { get; set; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Alpine Ridge"] = new(false),
            ["Bluff"] = new(false),
            ["Lost Towers"] = new(false),
            ["Mesa"] = new(false),
            ["Swamp Tower"] = new(false),
        };
        public ColorNode TowerHighlightRingColor { get; set; } = new(Color.FromArgb(255, 200, 80));
        public Dictionary<string, ColorNode> TowerHighlightColors { get; set; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Alpine Ridge"] = new(Color.FromArgb(120, 220, 255)),
            ["Bluff"] = new(Color.FromArgb(255, 210, 90)),
            ["Lost Towers"] = new(Color.FromArgb(190, 120, 255)),
            ["Mesa"] = new(Color.FromArgb(255, 150, 80)),
            ["Swamp Tower"] = new(Color.FromArgb(90, 180, 255)),
        };

        
        public ToggleNode PreferredGuideLines { get; set; } = new(true);
        public ToggleNode PreferredGuideOnlyOffscreen { get; set; } = new(false);
        public ToggleNode PreferredGuideFromScreenCenter { get; set; } = new(true);
        public RangeNode<int> PreferredGuideThickness { get; set; } = new(2, 1, 8);
        public RangeNode<int> PreferredArrowSize { get; set; } = new(12, 6, 28);
        public RangeNode<int> PreferredGuideLimit { get; set; } = new(40, 5, 200);
        public HotkeyNode PreferredGuideLinesToggleHotkey { get; set; } = new(Keys.Home);
        public ToggleNode PreferredGuideTargetPulse { get; set; } = new(true);
    
        
        
        public List<PreferredMapGroup> PreferredMapGroups { get; set; } = new();

        
        
        public Dictionary<string, ToggleNode> PreferredMaps { get; set; } = new()
        {
            ["Arid Plains"] = new(false),
            ["Augury"] = new(false),
            ["Azmerian Ranges"] = new(false),
            ["Backwash"] = new(false),
            ["Barren Atoll"] = new(false),
            ["Bastille"] = new(false),
            ["Bazaar"] = new(false),
            ["Bleached Shoals"] = new(false),
            ["Bloodwood"] = new(false),
            ["Blooming Field"] = new(false),
            ["Burial Bog"] = new(false),
            ["Caer Tarth"] = new(false),
            ["Caldera"] = new(false),
            ["Canyon"] = new(false),
            ["Cenotes"] = new(false),
            ["Channel"] = new(false),
            ["Chasm"] = new(false),
            ["Cliffside"] = new(false),
            ["Confluence"] = new(false),
            ["Craggy Peninsula"] = new(false),
            ["Creek"] = new(false),
            ["Crimson Shores"] = new(false),
            ["Crypt"] = new(false),
            ["Decay"] = new(false),
            ["Deforestation"] = new(false),
            ["Deserted"] = new(false),
            ["Digsite"] = new(false),
            ["Epitaph"] = new(false),
            ["Exhumed Ruins"] = new(false),
            ["Flotsam"] = new(false),
            ["Forge"] = new(false),
            ["Fortress"] = new(false),
            ["Frozen Falls"] = new(false),
            ["Garukhan's Tomb"] = new(false),
            ["Grazed Prairie"] = new(false),
            ["Greenhouse"] = new(false),
            ["Grimhaven"] = new(false),
            ["Headland"] = new(false),
            ["Hidden Grotto"] = new(false),
            ["Hive"] = new(false),
            ["Hive Colony"] = new(false),
            ["Hive Fortress"] = new(false),
            ["Ice Cave"] = new(false),
            ["Inferno"] = new(false),
            ["Lofty Summit"] = new(false),
            ["Lush Isle"] = new(false),
            ["Marrow"] = new(false),
            ["Mineshaft"] = new(false),
            ["Mire"] = new(false),
            ["Molten Vault"] = new(false),
            ["Moor of Fallen Skies"] = new(false),
            ["Mortuary"] = new(false),
            ["Mournful Cliffside"] = new(false),
            ["Necropolis"] = new(false),
            ["Oasis"] = new(false),
            ["Obscure Island"] = new(false),
            ["Orbala's Crossing"] = new(false),
            ["Ornate Chambers"] = new(false),
            ["Overgrown"] = new(false),
            ["Penitentiary"] = new(false),
            ["Pit"] = new(false),
            ["Plantation"] = new(false),
            ["Port"] = new(false),
            ["Precipice"] = new(false),
            ["Ravine"] = new(false),
            ["Razed Fields"] = new(false),
            ["Reservoir"] = new(false),
            ["Riverhold"] = new(false),
            ["Riverside"] = new(false),
            ["Rockpools"] = new(false),
            ["Rugosa"] = new(false),
            ["Rupture"] = new(false),
            ["Rustbowl"] = new(false),
            ["Sanctuary"] = new(false),
            ["Sandspit"] = new(false),
            ["Savannah"] = new(false),
            ["Scorched Cay"] = new(false),
            ["Secluded Temple"] = new(false),
            ["Seepage"] = new(false),
            ["Sinkhole"] = new(false),
            ["Sinter Rift"] = new(false),
            ["Site of the Chosen"] = new(false),
            ["Slash"] = new(false),
            ["Slick"] = new(false),
            ["Sloughed Gully"] = new(false),
            ["Snowfall"] = new(false),
            ["Spider Woods"] = new(false),
            ["Spring"] = new(false),
            ["Stagnant Basin"] = new(false),
            ["Steaming Springs"] = new(false),
            ["Steppe"] = new(false),
            ["Stronghold"] = new(false),
            ["Sulphuric Caverns"] = new(false),
            ["Sump"] = new(false),
            ["Sun Temple"] = new(false),
            ["Sunken Pyramid"] = new(false),
            ["Swarm"] = new(false),
            ["The Assembly"] = new(false),
            ["The Ezomyte Megaliths"] = new(false),
            ["The Well of Souls"] = new(false),
            ["Trenches"] = new(false),
            ["Vaal City"] = new(false),
            ["Vaal Village"] = new(false),
            ["Wayward Isle"] = new(false),
            ["Wetlands"] = new(false),
            ["Willow"] = new(false),
            ["Woodland"] = new(false),
            ["Crux of Nothingness"] = new(false),
            ["Derelict Mansion"] = new(false),
            ["Sacred Reservoir"] = new(false),
            ["Sealed Vault"] = new(false),
            ["Sprawling Jungle"] = new(false),
            ["The Copper Citadel"] = new(false),
            ["The Iron Citadel"] = new(false),
            ["The Jade Isles"] = new(false),
            ["The Matriarch Halls"] = new(false),
            ["The Patriarch Halls"] = new(false),
            ["The Stone Citadel"] = new(false),
            ["Eastern Enigma Chamber"] = new(false),
            ["Western Enigma Chamber"] = new(false),
            ["Corrupted Nexus - Corruption"] = new(false),
            ["Cleansed - Sanctification"] = new(false),
            ["Alpine Ridge"] = new(false),
            ["Bluff"] = new(false),
            ["Lost Towers"] = new(false),
            ["Mesa"] = new(false),
            ["Swamp Tower"] = new(false),
            ["The Burning Monolith"] = new(false),
            ["Eastern Gateway"] = new(false),
            ["Western Gateway"] = new(false),
            ["The Ziggurat Refuge"] = new(false),
            ["The Reliquary Vault"] = new(false),
            ["Monastery of the Keepers"] = new(false),
            ["Ruins of Kingsmarch"] = new(false),
            ["The Withered Willow"] = new(false),
            ["The Monument"] = new(false),
            ["Simulacrum of Delusion"] = new(false),
            ["Ancient Gateway"] = new(false),
            ["Merchant's Campsite"] = new(false),
            ["Jado's Campsite"] = new(false),
            ["Hilda's Campsite"] = new(false),
            ["Outlands"] = new(false),
            ["Vaal Ruins"] = new(false),
            ["The Chained Beast"] = new(false),
            ["The Fallen Star"] = new(false),
            ["Frigid Bluffs"] = new(false),
            ["Canal Hideout"] = new(false),
            ["Farmlands Hideout"] = new(false),
            ["Felled Hideout"] = new(false),
            ["Limestone Hideout"] = new(false),
            ["Prison Hideout"] = new(false),
            ["Shrine Hideout"] = new(false),
            ["Castaway"] = new(false),
            ["Moment of Zen"] = new(false),
            ["The Fractured Lake"] = new(false),
            ["The Silent Cave"] = new(false),
            ["The Viridian Wildwood"] = new(false),
            ["Untainted Paradise"] = new(false),
            ["Vaults of Kamasa"] = new(false),
        };
        public RangeNode<int> SpecialRingThickness { get; set; } = new(4, 1, 12);
        public RangeNode<float> SpecialAlphaMultiplier { get; set; } = new(0.85f, 0.1f, 2.0f);
        public ToggleNode ShowUniqueNameOnLabel { get; set; } = new(true);
        public ToggleNode ShowSpecialTag { get; set; } = new(true);
        public ToggleNode HighlightMomentofZen { get; set; } = new(true);
        public ExileCore2.Shared.Nodes.ColorNode MomentofZenRingColor { get; set; } = new(System.Drawing.Color.FromArgb(255, 208, 207));
        public ToggleNode PreferMapNameForDeadly { get; set; } = new(true);

        
        public RangeNode<int> LabelOffset { get; set; } = new(20, -60, 60);
        public ToggleNode LabelUseBiomeColor { get; set; } = new(true);
        public ColorNode LabelTextColor { get; set; } = new(Color.White);
        public ToggleNode LabelOutline { get; set; } = new(true);
        public RangeNode<int> LabelOutlineThickness { get; set; } = new(2, 1, 6);
        public ToggleNode LabelBold { get; set; } = new(true);

        // Modern label cards are a presentation-only layer. The underlying map detection,
        // status detection and biome logic remain unchanged and Classic can be restored at any time.
        public ToggleNode ModernLabelCards { get; set; } = new(true);
        public RangeNode<float> ModernLabelScale { get; set; } = new(1.00f, 0.80f, 1.45f);
        public RangeNode<float> ModernLabelBackgroundOpacity { get; set; } = new(0.88f, 0.20f, 1.0f);
        public RangeNode<int> ModernLabelMaxWidth { get; set; } = new(360, 130, 420);
        public RangeNode<float> ModernLabelPreloadViewportScale { get; set; } = new(1.5f, 1.0f, 3.0f);
        public ToggleNode ModernLabelConnector { get; set; } = new(true);
        public ToggleNode ModernLabelAutoCompact { get; set; } = new(true);
        public RangeNode<float> ModernLabelCompactScaleThreshold { get; set; } = new(0.72f, 0.40f, 1.10f);
        public ToggleNode ModernLabelHideOrdinaryWhenZoomedOut { get; set; } = new(true);
        public ToggleNode ModernLabelShowBiomeText { get; set; } = new(false);
        public ToggleNode ModernLabelReadableBiomeBadge { get; set; } = new(true);
        public ToggleNode ModernLabelUseBiomeTitleColor { get; set; } = new(true);
        public ToggleNode ModernLabelDeclutter { get; set; } = new(true);
        public RangeNode<int> ModernLabelSpacing { get; set; } = new(0, 0, 16);
        public ColorNode ModernLabelBackgroundColor { get; set; } = new(Color.FromArgb(15, 19, 25));
        public ColorNode ModernLabelBorderColor { get; set; } = new(Color.FromArgb(164, 175, 194));
        public ToggleNode ModernLabelSmoothReveal { get; set; } = new(true);
        public ToggleNode ModernLabelPrioritySignalColors { get; set; } = new(true);
        public ToggleNode ModernLabelAdaptiveTextContrast { get; set; } = new(true);
        public ToggleNode ShowDeliriumStatus { get; set; } = new(true);
        public ColorNode DeliriumStatusColor { get; set; } = new(Color.FromArgb(184, 112, 255));

        
        
        public ToggleNode ShowMapNames { get; set; } = new(true);
        public ToggleNode ShowMapStatus { get; set; } = new(false);
        public RangeNode<int> MapNameOffsetY { get; set; } = new(34, -10, 120);
        
        public ToggleNode DrawMapConnections { get; set; } = new(false);
        public ToggleNode DrawVisitedConnections { get; set; } = new(false);
        public ColorNode ConnectionColor { get; set; } = new(Color.FromArgb(230, 230, 230));
        public ColorNode ConnectionColorLocked { get; set; } = new(Color.FromArgb(120, 120, 120));
        public RangeNode<int> ConnectionThickness { get; set; } = new(1, 1, 6);

        
        public ToggleNode WaypointsEnabled { get; set; } = new(true);
        public ToggleNode ShowWaypointsOnAtlas { get; set; } = new(true);
        public ToggleNode ShowWaypointArrowsOnAtlas { get; set; } = new(true);


        
        public ToggleNode WaypointJumpEnabled { get; set; } = new(true);
        public RangeNode<int> WaypointJumpIterations { get; set; } = new(220, 60, 420);
        public RangeNode<int> WaypointJumpStopDistance { get; set; } = new(64, 24, 180);
        public RangeNode<int> WaypointJumpDelayMs { get; set; } = new(8, 4, 35);
        public ToggleNode WaypointJumpMemoryWriteTest { get; set; } = new(true);
        public RangeNode<int> WaypointJumpMemoryWriteMaxStep { get; set; } = new(1024, 64, 4096);
        public List<AtlasWaypoint> Waypoints { get; set; } = new();
        public ColorNode DefaultWaypointColor { get; set; } = new(Color.FromArgb(255, 80, 80));
        public RangeNode<int> WaypointRingRadius { get; set; } = new(32, 8, 64);
        public RangeNode<int> WaypointRingThickness { get; set; } = new(3, 1, 12);
        public RangeNode<int> WaypointAtlasMaxItems { get; set; } = new(30, 5, 250);
        public ToggleNode WaypointAtlasUnlockedOnly { get; set; } = new(false);

        public ToggleNode FavoriteMapsAutoTrack { get; set; } = new(true);
        public ToggleNode FavoriteMapsRoute { get; set; } = new(true);
        public RangeNode<int> FavoriteMapsMaxSteps { get; set; } = new(15, 1, 999);
        public RangeNode<int> FavoriteMapsMaxAutoWaypoints { get; set; } = new(40, 1, 250);
        public ColorNode FavoriteMapWaypointColor { get; set; } = new(Color.FromArgb(0, 220, 90));
        public HashSet<string> FavoriteWaypointMaps { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        
        
        
        public ToggleNode DrawShortestPath { get; set; } = new(true);
        public ColorNode ShortestPathColor { get; set; } = new(Color.FromArgb(255, 140, 0));
        public RangeNode<int> ShortestPathThickness { get; set; } = new(3, 1, 10);

        
        public ToggleNode DrawTowerRange { get; set; } = new(false);
        public RangeNode<int> TowerRange { get; set; } = new(11, 1, 30);
        public ColorNode TowerRangeColor { get; set; } = new(Color.FromArgb(255, 255, 255));

        
        public HotkeyNode AddWaypointHotkey { get; set; } = new(Keys.Insert);
        public HotkeyNode DeleteWaypointHotkey { get; set; } = new(Keys.Delete);
        public HotkeyNode ToggleWaypointPanelHotkey { get; set; } = new(Keys.End);
        public HotkeyNode ToggleShortestPathHotkey { get; set; } = new(Keys.PageDown);
        public HotkeyNode ShowTowerRangeHotkey { get; set; } = new(Keys.PageUp);

        public Dictionary<Biome, ToggleNode> Visible { get; } = new()
        {
            [Biome.Water] = new(true),
            [Biome.Ocean] = new(true),
            [Biome.BreachCity] = new(true),
            [Biome.OriathCity] = new(true),
            [Biome.Swamp] = new(true),
            [Biome.Mountain] = new(true),
            [Biome.Forest] = new(true),
            [Biome.Desert] = new(true),
            [Biome.Grass] = new(true),
            [Biome.Citadel_Stone] = new(false),
            [Biome.Citadel_Iron] = new(false),
            [Biome.Citadel_Copper] = new(false)
        };

        public Dictionary<Biome, ColorNode> Colors { get; } = new()
        {
            [Biome.Water] = new(Color.FromArgb(30, 144, 255)),
            [Biome.Ocean] = new(Color.FromArgb(0, 200, 255)),
            [Biome.BreachCity] = new(Color.FromArgb(180, 0, 255)),
            [Biome.OriathCity] = new(Color.FromArgb(255, 215, 0)),
            [Biome.Swamp] = new(Color.FromArgb(47, 79, 47)),
            [Biome.Mountain] = new(Color.FromArgb(128, 128, 128)),
            [Biome.Forest] = new(Color.FromArgb(34, 139, 34)),
            [Biome.Desert] = new(Color.FromArgb(218, 165, 32)),
            [Biome.Grass] = new(Color.FromArgb(124, 252, 0)),
            [Biome.Citadel_Stone] = new(Color.FromArgb(169, 169, 169)),
            [Biome.Citadel_Iron] = new(Color.FromArgb(70, 130, 180)),
            [Biome.Citadel_Copper] = new(Color.FromArgb(184, 115, 51)),
            [Biome.Unknown] = new(Color.FromArgb(186, 85, 211))
        };
    }
}
