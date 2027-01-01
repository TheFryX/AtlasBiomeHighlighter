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
        private string _preferredFilter = string.Empty;
        private string _newPreferredGroupName = "New Group";
        private string _renamePreferredGroupName = string.Empty;
        private int _selectedPreferredGroup;
        private bool _renamePreferredGroupPopupOpen;
        private bool _capturingWaypointHotkey;
        private HotkeyNode? _capturingWaypointHotkeyNode;
        private string _capturingWaypointHotkeyLabel = string.Empty;

        private string _armySearch = string.Empty;
        private string[] _armyTerms = Array.Empty<string>();
        private readonly List<ArmyNode> _armyMatches = new();

        private static string ArmyGroupName(ArmyKind kind) => kind switch
        {
            ArmyKind.Castle => "Castles",
            ArmyKind.Burning => "Burning - Reset",
            ArmyKind.Guards => "Castle guards",
            ArmyKind.Bonus => "Conqueror bonus maps",
            ArmyKind.Outpost => "Recruitment outposts",
            _ => string.Empty
        };

        private static bool MatchesArmySearch(ArmyNode node, string[] terms)
        {
            foreach (string term in terms)
                if (!node.Summary.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                    !ArmyGroupName(node.Kind).Contains(term, StringComparison.OrdinalIgnoreCase))
                    return false;
            return true;
        }

        private void DrawArmyTargets(AtlasBiomeSettings s)
        {
            ImGui.Separator();
            ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X - 135f, 90f, 320f));
            bool changed = ImGui.InputText("Search##Army", ref _armySearch, 128);
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear##ArmySearch"))
            {
                _armySearch = string.Empty;
                changed = true;
            }
            if (changed)
                _armyTerms = _armySearch.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);

            _armyMatches.Clear();
            int available = 0;
            foreach (var node in _armyList)
            {
                if (!MatchesArmyFilters(node, s)) continue;
                available++;
                if (MatchesArmySearch(node, _armyTerms)) _armyMatches.Add(node);
            }

            ImGui.TextDisabled($"Targets {_armyMatches.Count}/{available}    Select a row to toggle its guide.");
            if (_armyTarget.HasValue)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Clear guide##Army")) _armyTarget = null;
            }

            bool open = ImGui.BeginChild("##ArmyTargets", new Vector2(0, ImGui.GetTextLineHeightWithSpacing() * 12),
                ImGuiChildFlags.Borders, ImGuiWindowFlags.HorizontalScrollbar);
            if (open)
            {
                if (changed) ImGui.SetScrollY(0f);
                if (_armyMatches.Count == 0)
                    ImGui.TextDisabled(_armyCursor >= 0 && available == 0 ? "Scanning..." :
                        available == 0 ? "No targets match the selected filters." : "No results. Try a name, Ready, P8 or 200g.");

                // The scan sorts by kind. Keep that order and only expand matches when searching.
                for (int first = 0; first < _armyMatches.Count;)
                {
                    var kind = _armyMatches[first].Kind;
                    int end = first + 1;
                    while (end < _armyMatches.Count && _armyMatches[end].Kind == kind) end++;
                    string heading = $"{ArmyGroupName(kind)} ({end - first})";
                    if (_armyTerms.Length != 0)
                        ImGui.TextUnformatted(heading);
                    else if (!ImGui.CollapsingHeader($"{heading}###ArmyGroup{kind}", ImGuiTreeNodeFlags.DefaultOpen))
                    {
                        first = end;
                        continue;
                    }
                    for (; first < end; first++)
                    {
                        var node = _armyMatches[first];
                        bool selected = _armyTarget == node.Coord;
                        var color = ArmyColor(node);
                        ImGui.TextColored(new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, 1f), "*");
                        ImGui.SameLine();
                        string badge = IsBestPost(node) ? "BEST   " : string.Empty;
                        if (ImGui.Selectable($"{badge}{node.Summary}   {node.Coord}###Army{node.Coord}", selected))
                        {
                            _guidedStory = -1;
                            _armyTarget = selected ? null : node.Coord;
                            _guidedSite = null;
                        }
                    }
                }
            }
            ImGui.EndChild();
        }

        private void DrawRumourTools(AtlasBiomeSettings s)
        {
            ImGui.Indent();
            if (ImGui.SmallButton("Reset table style##island_rumours_reset_style"))
            {
                s.IslandRumourLabelFontSize.Value = 16;
                s.IslandRumourLabelMaxWidth.Value = 540;
                s.IslandRumourLabelSpacing.Value = 28;
                s.IslandRumourLabelOffsetY.Value = 44;
                s.IslandRumourLabelBackgroundOpacity.Value = 0.92f;
            }

            ImGui.Separator();
            if (ImGui.SmallButton("Refresh now##island_rumours_refresh_now"))
            {
                RequestIslandRumourRefresh();
                UpdateIslandRumourCache();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear cache##island_rumours_clear_cache"))
            {
                ClearIslandRumourCache();
            }

            ImGui.TextWrapped($"Cached boats {_islandRumourLastButtonCount}   With rumours {_islandRumourLastNodeCount}   Rumours {_islandRumourLastRumourCount}");
            var regionStatButtons = _islandRumourSnapshots.Count(snapshot => snapshot.RegionMapCount > 0);
            var regionStatMaps = _islandRumourSnapshots.Sum(snapshot => snapshot.RegionMapCount);
            var regionStatGrandExpeditions = _islandRumourSnapshots.Sum(snapshot => snapshot.RegionGrandExpeditionCount);
            ImGui.TextWrapped($"Regions {regionStatButtons}   Maps {regionStatMaps}   Grand Expeditions {regionStatGrandExpeditions}");
            Muted("Map and Grand Expedition totals are cached for this session.");
            if (!string.IsNullOrWhiteSpace(_islandRumourLastSource))
                ImGui.TextDisabled("Current source: " + _islandRumourLastSource);
            if (!string.IsNullOrWhiteSpace(_islandRumourLastError))
                ImGui.TextDisabled("Last error: " + _islandRumourLastError);

            DrawIslandRumoursCacheTable();

            ImGui.Unindent();
        }

        private void DrawIslandRumoursCacheTable()
        {
            if (!ImGui.CollapsingHeader("Rumours Cache"))
                return;

            EnsureIslandRumourColorSettings();
            var activePreferredGroup = GetActivePreferredMapGroupForUi();
            var observed = BuildIslandRumourCatalog();
            var observedTokens = observed
                .Select(GetIslandRumourToken)
                .Where(token => token.Length != 0)
                .ToHashSet(StringComparer.Ordinal);

            ImGui.Indent();
            Muted("Names are matched without punctuation or ellipses.");
            ImGui.TextDisabled($"Preferred group: {activePreferredGroup.Name} [{(activePreferredGroup.Enabled ? "ON" : "OFF")}]");
            if (ImGui.SmallButton("Reset tier colors##island_rumour_reset_colors"))
            {
                foreach (var definition in BuildIslandRumourDefinitionList())
                    Settings.IslandRumourColors[definition.Name] = new ColorNode(GetDefaultIslandRumourColor(definition));
            }

            var flags =
                ImGuiTableFlags.RowBg |
                ImGuiTableFlags.BordersInnerH |
                ImGuiTableFlags.ScrollY |
                ImGuiTableFlags.SizingStretchProp |
                ImGuiTableFlags.Resizable;

            if (ImGui.BeginTable("##island_rumours_cache_table", 7, flags, new Vector2(0, 330)))
            {
                ImGui.TableSetupColumn("Seen", ImGuiTableColumnFlags.WidthFixed, 42f);
                ImGui.TableSetupColumn("Color", ImGuiTableColumnFlags.WidthFixed, 54f);
                ImGui.TableSetupColumn("Preferred", ImGuiTableColumnFlags.WidthFixed, 72f);
                ImGui.TableSetupColumn("Rumor", ImGuiTableColumnFlags.WidthStretch, 1.1f);
                ImGui.TableSetupColumn("Map Type", ImGuiTableColumnFlags.WidthStretch, 1.0f);
                ImGui.TableSetupColumn("Mods", ImGuiTableColumnFlags.WidthStretch, 1.2f);
                ImGui.TableSetupColumn("Rating", ImGuiTableColumnFlags.WidthFixed, 96f);
                ImGui.TableHeadersRow();

                string currentCategory = string.Empty;
                var definitions = BuildIslandRumourDefinitionList();
                for (int i = 0; i < definitions.Count; i++)
                {
                    var definition = definitions[i];
                    if (!string.Equals(currentCategory, definition.Category, StringComparison.Ordinal))
                    {
                        currentCategory = definition.Category;
                        ImGui.TableNextRow();
                        ImGui.TableSetColumnIndex(0);
                        ImGui.TextDisabled(currentCategory);
                        for (int col = 1; col < 7; col++)
                        {
                            ImGui.TableSetColumnIndex(col);
                            ImGui.TextDisabled("-");
                        }
                    }

                    ImGui.PushID("rumour_cache_" + definition.Name);
                    ImGui.TableNextRow();

                    ImGui.TableSetColumnIndex(0);
                    ImGui.TextUnformatted(observedTokens.Contains(Utility.NormalizeToken(definition.Name)) ? "Yes" : "");

                    ImGui.TableSetColumnIndex(1);
                    var colorNode = Settings.IslandRumourColors[definition.Name];
                    if (DrawColorSquare("color", colorNode.Value, out var newColor))
                        colorNode.Value = newColor;

                    ImGui.TableSetColumnIndex(2);
                    bool preferred = activePreferredGroup.Rumours.Contains(definition.Name);
                    if (ImGui.Checkbox("##preferred", ref preferred))
                    {
                        if (preferred)
                            activePreferredGroup.Rumours.Add(definition.Name);
                        else
                            activePreferredGroup.Rumours.Remove(definition.Name);
                    }

                    ImGui.TableSetColumnIndex(3);
                    ImGui.TextUnformatted(definition.Name);

                    ImGui.TableSetColumnIndex(4);
                    ImGui.TextUnformatted(definition.MapType);

                    ImGui.TableSetColumnIndex(5);
                    ImGui.TextUnformatted(definition.Mods);

                    ImGui.TableSetColumnIndex(6);
                    ImGui.TextUnformatted(definition.Rating);

                    ImGui.PopID();
                }

                ImGui.EndTable();
            }

            var unknownObserved = observed
                .Where(name => !TryGetIslandRumourDefinition(name, out _))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (unknownObserved.Length != 0 && ImGui.CollapsingHeader($"Observed outside table ({unknownObserved.Length})"))
            {
                ImGui.Indent();
                for (int i = 0; i < Math.Min(unknownObserved.Length, 32); i++)
                    ImGui.BulletText(unknownObserved[i]);
                if (unknownObserved.Length > 32)
                    ImGui.TextDisabled($"+ {unknownObserved.Length - 32} more");
                ImGui.Unindent();
            }

            ImGui.Unindent();
        }

        private PreferredMapGroup GetActivePreferredMapGroupForUi()
        {
            MigratePreferredGroupsIfNeeded();

            var groups = Settings.PreferredMapGroups;
            if (groups == null)
                Settings.PreferredMapGroups = groups = new List<PreferredMapGroup>();
            if (groups.Count == 0)
                groups.Add(new PreferredMapGroup { Name = "Default", Enabled = true });

            if (_selectedPreferredGroup < 0)
                _selectedPreferredGroup = 0;
            if (_selectedPreferredGroup >= groups.Count)
                _selectedPreferredGroup = groups.Count - 1;

            var activeGroup = groups[_selectedPreferredGroup];
            activeGroup.Maps ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            activeGroup.Mechanics ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            activeGroup.Rumours ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return activeGroup;
        }

        private void DrawMapGroups()
        {
            ImGui.Indent();
            var activeGroup = GetActivePreferredMapGroupForUi();
            var groups = Settings.PreferredMapGroups;
            ImGui.TextDisabled("Map Groups");
            ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X - 115, 80, 260));
            ImGui.InputText("##preferred_new_group", ref _newPreferredGroupName, 64);
            ImGui.SameLine();
            if (ImGui.Button("Add Group"))
            {
                var name = string.IsNullOrWhiteSpace(_newPreferredGroupName) ? "New Group" : _newPreferredGroupName.Trim();
                groups.Add(new PreferredMapGroup { Name = name, Enabled = true });
                _selectedPreferredGroup = groups.Count - 1;
                activeGroup = groups[_selectedPreferredGroup];
            }

            float tabBarHeight = ImGui.GetFrameHeight() + ImGui.GetStyle().ScrollbarSize + 12;
            bool tabsOpen = ImGui.BeginChild("##preferred_group_tabs", new Vector2(0, tabBarHeight), ImGuiChildFlags.Borders, ImGuiWindowFlags.HorizontalScrollbar);
            if (tabsOpen)
            {

                for (int i = 0; i < groups.Count; i++)
                {
                    var g = groups[i];
                    ImGui.PushID(i);
                    string tabText = $"{g.Name} [{(g.Enabled ? "ON" : "OFF")}]";
                    float w = ImGui.CalcTextSize(tabText).X + 16f;


                    if (ImGui.Selectable(tabText, _selectedPreferredGroup == i, ImGuiSelectableFlags.None, new Vector2(w, 0)))
                        _selectedPreferredGroup = i;

                    ImGui.SameLine(0, 6f);
                    ImGui.PopID();
                }
            }
            ImGui.EndChild();

            activeGroup = groups[_selectedPreferredGroup];
            bool enabled = activeGroup.Enabled;
            if (ImGui.Checkbox("Enable this group", ref enabled)) activeGroup.Enabled = enabled;
            if (ImGui.GetContentRegionAvail().X>ImGui.CalcTextSize("Enable this group   Rename   Delete group").X+80)
                ImGui.SameLine();
            if (ImGui.Button("Rename"))
            {
                _renamePreferredGroupName = activeGroup.Name;
                _renamePreferredGroupPopupOpen = true;
                ImGui.OpenPopup("RenamePreferredGroupPopup");
            }
            if (groups.Count > 1)
            {
                ImGui.SameLine();
                if (ImGui.Button("Delete group")) ImGui.OpenPopup("Delete map group");
            }
            if (ImGui.BeginPopup("Delete map group"))
            {
                ImGui.TextUnformatted("Remove this group and its selections?");
                if (ImGui.Button("Remove") && groups.Count > 1)
                {
                    groups.RemoveAt(_selectedPreferredGroup);
                    _selectedPreferredGroup = Math.Min(_selectedPreferredGroup, groups.Count - 1);
                    activeGroup = groups[_selectedPreferredGroup];
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
            }

            if (_renamePreferredGroupPopupOpen && ImGui.BeginPopupModal("RenamePreferredGroupPopup", ref _renamePreferredGroupPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.TextDisabled("New name:");
                ImGui.SetNextItemWidth(280);
                ImGui.InputText("##rename_pref_group", ref _renamePreferredGroupName, 64);
                if (ImGui.Button("OK"))
                {
                    activeGroup.Name = string.IsNullOrWhiteSpace(_renamePreferredGroupName) ? activeGroup.Name : _renamePreferredGroupName.Trim();
                    _renamePreferredGroupPopupOpen = false;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel"))
                {
                    _renamePreferredGroupPopupOpen = false;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            ImGui.TextDisabled("Select maps / mechanics for this group:");
            ImGui.InputText("Filter##preferred", ref _preferredFilter, 128);
            ImGui.BeginChild("##preferred_maps_child", new Vector2(0, 300), ImGuiChildFlags.Borders, ImGuiWindowFlags.None);

            DrawPreferredCategory("Normal Maps", activeGroup, key => IsPreferredInCategory(key, PreferredNormalMaps));
            DrawPreferredCategory("Bosses", activeGroup, key => IsPreferredInCategory(key, PreferredBosses));
            DrawPreferredCategory("Towers", activeGroup, key => IsPreferredInCategory(key, PreferredTowers));
            DrawPreferredCategory("Atlas Objects", activeGroup, key => IsPreferredInCategory(key, PreferredAtlasObjects));
            DrawPreferredCategory("Hideout", activeGroup, key => IsPreferredInCategory(key, PreferredHideouts));
            DrawPreferredCategory("Unique Maps", activeGroup, key => IsPreferredInCategory(key, PreferredUniqueMaps));
            DrawPreferredMechanicsCategory("Mechanics", activeGroup);
            DrawPreferredRumoursCategory("Island Rumours", activeGroup);

            ImGui.EndChild();
            ImGui.Unindent();
        }

        private static void SetAllTowerHighlights(AtlasBiomeSettings settings, bool enabled)
        {
            EnsureTowerHighlightSettings(settings);
            foreach (var tower in Utility.PreferredTowerNames)
                settings.TowerHighlights[tower].Value = enabled;
        }

        private static void EnsureTowerHighlightSettings(AtlasBiomeSettings s)
        {
            if (s.TowerHighlights == null)
                s.TowerHighlights = new System.Collections.Generic.Dictionary<string, ToggleNode>(StringComparer.OrdinalIgnoreCase);
            if (s.TowerHighlightColors == null)
                s.TowerHighlightColors = new System.Collections.Generic.Dictionary<string, ColorNode>(StringComparer.OrdinalIgnoreCase);

            foreach (var tower in Utility.PreferredTowerNames)
            {
                if (!s.TowerHighlights.ContainsKey(tower))
                    s.TowerHighlights[tower] = new ToggleNode(false);
                if (!s.TowerHighlightColors.ContainsKey(tower))
                    s.TowerHighlightColors[tower] = new ColorNode(s.TowerHighlightRingColor.Value);
            }
        }

        private static void SetAllMechanicHighlights(AtlasBiomeSettings settings, bool enabled)
        {
            foreach (var mechanic in Utility.MapContentMechanics)
            {
                if (!settings.MechanicHighlights.TryGetValue(mechanic.Name, out var node))
                {
                    node = new ToggleNode(enabled);
                    settings.MechanicHighlights[mechanic.Name] = node;
                    continue;
                }

                node.Value = enabled;
            }
        }

        private static void EnsureMechanicHighlightSettings(AtlasBiomeSettings s)
        {
            if (s.MechanicHighlights == null)
                s.MechanicHighlights = new System.Collections.Generic.Dictionary<string, ToggleNode>(StringComparer.OrdinalIgnoreCase);

            foreach (var mechanic in Utility.MapContentMechanics)
            {
                if (!s.MechanicHighlights.ContainsKey(mechanic.Name))
                    s.MechanicHighlights[mechanic.Name] = new ToggleNode(false);
            }
        }


        private static readonly Keys[] PreferredGuideCaptureKeys =
        {
            Keys.Back, Keys.Tab, Keys.Enter, Keys.Pause, Keys.CapsLock,
            Keys.Space, Keys.PageUp, Keys.PageDown, Keys.End, Keys.Home,
            Keys.Left, Keys.Up, Keys.Right, Keys.Down,
            Keys.Insert, Keys.Delete,
            Keys.D0, Keys.D1, Keys.D2, Keys.D3, Keys.D4, Keys.D5, Keys.D6, Keys.D7, Keys.D8, Keys.D9,
            Keys.A, Keys.B, Keys.C, Keys.D, Keys.E, Keys.F, Keys.G, Keys.H, Keys.I, Keys.J, Keys.K, Keys.L, Keys.M,
            Keys.N, Keys.O, Keys.P, Keys.Q, Keys.R, Keys.S, Keys.T, Keys.U, Keys.V, Keys.W, Keys.X, Keys.Y, Keys.Z,
            Keys.NumPad0, Keys.NumPad1, Keys.NumPad2, Keys.NumPad3, Keys.NumPad4,
            Keys.NumPad5, Keys.NumPad6, Keys.NumPad7, Keys.NumPad8, Keys.NumPad9,
            Keys.Multiply, Keys.Add, Keys.Subtract, Keys.Decimal, Keys.Divide,
            Keys.F1, Keys.F2, Keys.F3, Keys.F4, Keys.F5, Keys.F6, Keys.F7, Keys.F8, Keys.F9, Keys.F10, Keys.F11, Keys.F12,
            Keys.OemSemicolon, Keys.Oemplus, Keys.Oemcomma, Keys.OemMinus, Keys.OemPeriod, Keys.OemQuestion,
            Keys.Oemtilde, Keys.OemOpenBrackets, Keys.OemPipe, Keys.OemCloseBrackets, Keys.OemQuotes
        };


        private void DrawWaypointHotkeyCapturePopup()
        {
            if (ImGui.BeginPopup("WaypointHotkeyCapturePopup"))
            {
                var label = string.IsNullOrWhiteSpace(_capturingWaypointHotkeyLabel)
                    ? "waypoint action"
                    : _capturingWaypointHotkeyLabel;

                ImGui.Text($"Press new key for {label}.");
                ImGui.TextDisabled("Esc = cancel");

                if (ImGui.Button("Clear"))
                {
                    if (_capturingWaypointHotkeyNode != null)
                        _capturingWaypointHotkeyNode.Value = Keys.None;

                    _capturingWaypointHotkey = false;
                    _capturingWaypointHotkeyNode = null;
                    _capturingWaypointHotkeyLabel = string.Empty;
                    ImGui.CloseCurrentPopup();
                }

                ImGui.SameLine();
                if (ImGui.Button("Cancel"))
                {
                    _capturingWaypointHotkey = false;
                    _capturingWaypointHotkeyNode = null;
                    _capturingWaypointHotkeyLabel = string.Empty;
                    ImGui.CloseCurrentPopup();
                }

                if (IsKeyPressedOnce(Keys.Escape))
                {
                    _capturingWaypointHotkey = false;
                    _capturingWaypointHotkeyNode = null;
                    _capturingWaypointHotkeyLabel = string.Empty;
                    ImGui.CloseCurrentPopup();
                }
                else if (_capturingWaypointHotkeyNode != null)
                {
                    foreach (var key in PreferredGuideCaptureKeys)
                    {
                        if (!IsKeyPressedOnce(key))
                            continue;

                        _capturingWaypointHotkeyNode.Value = key;
                        _capturingWaypointHotkey = false;
                        _capturingWaypointHotkeyNode = null;
                        _capturingWaypointHotkeyLabel = string.Empty;
                        ImGui.CloseCurrentPopup();
                        break;
                    }
                }

                ImGui.EndPopup();
            }
            else if (_capturingWaypointHotkey)
            {

                _capturingWaypointHotkey = false;
                _capturingWaypointHotkeyNode = null;
                _capturingWaypointHotkeyLabel = string.Empty;
            }
        }

        private void DrawPreferredCategory(string label, PreferredMapGroup activeGroup, System.Func<string, bool> predicate)
        {
            var keys = Settings.PreferredMaps.Keys
                .Where(k => predicate(k))
                .Where(k => string.IsNullOrEmpty(_preferredFilter) || k.IndexOf(_preferredFilter, System.StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(k => k, System.StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (keys.Length == 0)
                return;

            if (!ImGui.CollapsingHeader($"{label} ({keys.Length})"))
                return;

            ImGui.Indent();
            foreach (var key in keys)
            {
                bool on = activeGroup.Maps.Contains(key);
                if (ImGui.Checkbox(key, ref on))
                {
                    if (on) activeGroup.Maps.Add(key);
                    else activeGroup.Maps.Remove(key);
                }
            }
            ImGui.Unindent();
        }

        private void DrawPreferredMechanicsCategory(string label, PreferredMapGroup activeGroup)
        {
            activeGroup.Mechanics ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var keys = Utility.MapContentMechanics
                .Select(m => m.Name)
                .Where(k => string.IsNullOrEmpty(_preferredFilter) || k.IndexOf(_preferredFilter, System.StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(k => k, System.StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (keys.Length == 0)
                return;

            if (!ImGui.CollapsingHeader($"{label} ({keys.Length})"))
                return;

            ImGui.Indent();
            Muted("Matches the map mechanics listed in Encounters.");
            foreach (var key in keys)
            {
                bool on = activeGroup.Mechanics.Contains(key);
                if (ImGui.Checkbox($"{key}##preferred_mechanic_{key}", ref on))
                {
                    if (on) activeGroup.Mechanics.Add(key);
                    else activeGroup.Mechanics.Remove(key);
                }
            }
            ImGui.Unindent();
        }

        private void DrawPreferredRumoursCategory(string label, PreferredMapGroup activeGroup)
        {
            activeGroup.Rumours ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var keys = BuildIslandRumourDefinitionList()
                .Where(d => string.IsNullOrEmpty(_preferredFilter) ||
                            d.Name.IndexOf(_preferredFilter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            d.MapType.IndexOf(_preferredFilter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            d.Mods.IndexOf(_preferredFilter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            d.Rating.IndexOf(_preferredFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToArray();

            if (keys.Length == 0)
                return;

            if (!ImGui.CollapsingHeader($"{label} ({keys.Length})"))
                return;

            ImGui.Indent();
            if (ImGui.BeginTable("##preferred_rumours_table", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 42f);
                ImGui.TableSetupColumn("Rumor", ImGuiTableColumnFlags.WidthStretch, 1.1f);
                ImGui.TableSetupColumn("Map Type", ImGuiTableColumnFlags.WidthStretch, 0.95f);
                ImGui.TableSetupColumn("Mods", ImGuiTableColumnFlags.WidthStretch, 1.1f);
                ImGui.TableSetupColumn("Rating", ImGuiTableColumnFlags.WidthFixed, 82f);
                ImGui.TableHeadersRow();

                for (int i = 0; i < keys.Length; i++)
                {
                    var definition = keys[i];
                    ImGui.PushID("preferred_rumour_" + definition.Name);
                    ImGui.TableNextRow();

                    ImGui.TableSetColumnIndex(0);
                    bool on = activeGroup.Rumours.Contains(definition.Name);
                    if (ImGui.Checkbox("##enabled", ref on))
                    {
                        if (on) activeGroup.Rumours.Add(definition.Name);
                        else activeGroup.Rumours.Remove(definition.Name);
                    }

                    ImGui.TableSetColumnIndex(1);
                    ImGui.TextUnformatted(definition.Name);

                    ImGui.TableSetColumnIndex(2);
                    ImGui.TextUnformatted(definition.MapType);

                    ImGui.TableSetColumnIndex(3);
                    ImGui.TextUnformatted(definition.Mods);

                    ImGui.TableSetColumnIndex(4);
                    ImGui.TextUnformatted(definition.Rating);

                    ImGui.PopID();
                }

                ImGui.EndTable();
            }

            Muted("Preferred guides point to selected rumours found in the Island Rumours cache.");
            ImGui.Unindent();
        }

        private static readonly string[] PreferredNormalMaps = { "Arid Plains", "Augury", "Azmerian Ranges", "Backwash", "Barren Atoll", "Bastille", "Bazaar", "Bleached Shoals", "Bloodwood", "Blooming Field", "Burial Bog", "Caer Tarth", "Caldera", "Canyon", "Cenotes", "Channel", "Chasm", "Cliffside", "Confluence", "Craggy Peninsula", "Creek", "Crimson Shores", "Crypt", "Decay", "Deforestation", "Deserted", "Digsite", "Epitaph", "Exhumed Ruins", "Flotsam", "Forge", "Fortress", "Frozen Falls", "Garukhan's Tomb", "Grazed Prairie", "Greenhouse", "Grimhaven", "Headland", "Hidden Grotto", "Hive", "Hive Colony", "Hive Fortress", "Ice Cave", "Inferno", "Lofty Summit", "Lush Isle", "Marrow", "Mineshaft", "Mire", "Molten Vault", "Moor of Fallen Skies", "Mortuary", "Mournful Cliffside", "Necropolis", "Oasis", "Obscure Island", "Orbala's Crossing", "Ornate Chambers", "Overgrown", "Penitentiary", "Pit", "Plantation", "Port", "Precipice", "Ravine", "Razed Fields", "Reservoir", "Riverhold", "Riverside", "Rockpools", "Rugosa", "Rupture", "Rustbowl", "Sanctuary", "Sandspit", "Savannah", "Scorched Cay", "Secluded Temple", "Seepage", "Sinkhole", "Sinter Rift", "Site of the Chosen", "Slash", "Slick", "Sloughed Gully", "Snowfall", "Spider Woods", "Spring", "Stagnant Basin", "Steaming Springs", "Steppe", "Stronghold", "Sulphuric Caverns", "Sump", "Sun Temple", "Sunken Pyramid", "Swarm", "The Assembly", "The Ezomyte Megaliths", "The Well of Souls", "Trenches", "Vaal City", "Vaal Village", "Wayward Isle", "Wetlands", "Willow", "Woodland" };
        private static readonly string[] PreferredBosses = { "Crux of Nothingness", "Derelict Mansion", "Sacred Reservoir", "Sealed Vault", "Sprawling Jungle", "The Copper Citadel", "The Iron Citadel", "The Jade Isles", "The Matriarch Halls", "The Patriarch Halls", "The Stone Citadel", "Eastern Enigma Chamber", "Western Enigma Chamber", "Corrupted Nexus - Corruption", "Cleansed - Sanctification" };
        private static readonly string[] PreferredTowers = { "Alpine Ridge", "Bluff", "Lost Towers", "Mesa", "Swamp Tower" };
        private static readonly string[] PreferredAtlasObjects = { "The Burning Monolith", "Eastern Gateway", "Western Gateway", "Site of the Chosen", "The Ziggurat Refuge", "The Reliquary Vault", "Monastery of the Keepers", "Ruins of Kingsmarch", "The Withered Willow", "The Monument", "Simulacrum of Delusion", "Ancient Gateway", "Merchant's Campsite", "Jado's Campsite", "Hilda's Campsite", "Outlands", "Vaal Ruins", "The Chained Beast", "The Fallen Star", "Frigid Bluffs" };
        private static readonly string[] PreferredHideouts = { "Canal Hideout", "Farmlands Hideout", "Felled Hideout", "Limestone Hideout", "Prison Hideout", "Shrine Hideout" };
        private static readonly string[] PreferredUniqueMaps = { "Castaway", "Moment of Zen", "The Fractured Lake", "The Silent Cave", "The Viridian Wildwood", "Untainted Paradise", "Vaults of Kamasa" };

        private static bool IsPreferredInCategory(string key, string[] category)
        {
            for (int i = 0; i < category.Length; i++)
            {
                if (key.Equals(category[i], System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void DrawColorEdit(string label, System.Drawing.Color color, System.Action<System.Drawing.Color> setColor, bool includeAlpha = true)
        {
            var vec = new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, includeAlpha ? color.A / 255f : 1f);
            var flags = ImGuiColorEditFlags.NoInputs;
            if (!includeAlpha)
                flags |= ImGuiColorEditFlags.NoAlpha;

            if (ImGui.ColorEdit4(label, ref vec, flags))
            {
                int r = ClampToByte(vec.X * 255f);
                int g = ClampToByte(vec.Y * 255f);
                int b = ClampToByte(vec.Z * 255f);
                int a = includeAlpha ? ClampToByte(vec.W * 255f) : 255;
                setColor(System.Drawing.Color.FromArgb(a, r, g, b));
            }
        }

        private static bool DrawColorSquare(string id, System.Drawing.Color color, out System.Drawing.Color newColor)
        {
            float size = ImGui.GetFrameHeight();
            if (size < 18f) size = 18f;

            ImGui.PushID(id);
            ImGui.SetNextItemWidth(size);

            var vec = new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f);
            bool changed = ImGui.ColorEdit4("##c", ref vec, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel);
            if (changed)
            {
                newColor = System.Drawing.Color.FromArgb(ClampToByte(vec.W * 255f), ClampToByte(vec.X * 255f), ClampToByte(vec.Y * 255f), ClampToByte(vec.Z * 255f));
            }
            else
            {
                newColor = color;
            }

            ImGui.PopID();
            return changed;
        }

        private static int ClampToByte(float value)
        {
            if (value < 0f) return 0;
            if (value > 255f) return 255;
            return (int)value;
        }
    }
}
