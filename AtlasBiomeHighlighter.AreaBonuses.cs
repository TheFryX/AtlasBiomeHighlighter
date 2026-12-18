using System;
using System.Collections.Generic;
using System.Diagnostics;
using ExileCore2.PoEMemory.Elements.AtlasElements;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private readonly record struct AreaBonus(bool Cleansed, string Text);
        private readonly record struct BonusInput(bool Cleansed, int Seed, byte Salt, bool Fury);
        private readonly record struct BonusEntry(BonusInput Input, AreaBonus Value);
        private readonly Dictionary<(int x, int y), BonusEntry> _areaBonuses = new();
        private bool _furyEnabled;
        private bool _furyStageKnown;
        private long _nextFuryReadMs;
        private AtlasNodeDescription[] _bonusScan = Array.Empty<AtlasNodeDescription>();
        private int _bonusIndex;
        private bool _rescanBonuses;

        private void ResetAreaBonuses()
        {
            _areaBonuses.Clear();
            _furyEnabled = false;
            _furyStageKnown = false;
            _nextFuryReadMs = 0;
            _bonusScan = Array.Empty<AtlasNodeDescription>();
            _bonusIndex = 0;
            _rescanBonuses = true;
        }

        // Doryani's Science counts down. The Fury phase changes the roll pool
        // for all cleansed nodes, including areas cleansed before this quest step.
        private static bool? FuryForStage(int stage) => stage switch
        {
            >= 0 and <= 6 => true,
            >= 7 and <= 19 => false,
            _ => null
        };

        private bool? ReadFuryProgress()
        {
            try
            {
                var quests = GameController.IngameState.IngameUi.QuestStates;
                if (quests == null) return null;
                foreach (var pair in quests)
                    if (pair.Key?.Id == "EndgameClassQuestDoryani" && pair.Value != null)
                        return FuryForStage(pair.Value.QuestStateId);
            }
            catch { /* The quest list can be unavailable during loading. */ }
            return null;
        }

        private void SetFuryEnabled(bool enabled)
        {
            if (_furyEnabled == enabled) return;
            _furyEnabled = enabled;
            _areaBonuses.Clear();
            _recentAtlasInfo.Clear();
            ResetVisibleCacheBuild();
        }

        private void UpdateAreaBonusProgress(bool graphChanged)
        {
            if (!Settings.ShowAreaBonuses.Value || !Settings.ShowLabels.Value)
            {
                _bonusScan = Array.Empty<AtlasNodeDescription>();
                _rescanBonuses = true;
                _nextFuryReadMs = 0;
                return;
            }

            long now = Environment.TickCount64;
            if (now >= _nextFuryReadMs)
            {
                _nextFuryReadMs = now + 1500;
                var progress = ReadFuryProgress();
                if (progress.HasValue)
                {
                    _furyStageKnown = true;
                    SetFuryEnabled(progress.Value);
                    _bonusScan = Array.Empty<AtlasNodeDescription>();
                }
            }

            // Only scan for an off-screen marker when Core has no quest state.
            // Keep the last valid result across intermittent reads.
            if (_furyStageKnown || _furyEnabled) return;
            _rescanBonuses |= graphChanged;
            if (_bonusScan.Length == 0 && _rescanBonuses)
            {
                _bonusScan = _atlasNodes;
                _bonusIndex = 0;
                _rescanBonuses = false;
            }
            if (_bonusScan.Length == 0) return;
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 64 && _bonusIndex < _bonusScan.Length; ++i)
            {
                if (i > 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 0.5) break;
                var node = _bonusScan[_bonusIndex++];
                try
                {
                    if (node?.Element is not { } element || !element.IsCleansed) continue;
                    if (element.Content is not { } content) continue;
                    foreach (var entry in content)
                    {
                        if (entry?.Id != "ImmuredFuryQuest") continue;
                        SetFuryEnabled(true);
                        _bonusScan = Array.Empty<AtlasNodeDescription>();
                        return;
                    }
                }
                catch { /* Atlas changed during the scan. Retry on the next graph refresh. */ }
            }
            if (_bonusIndex >= _bonusScan.Length) _bonusScan = Array.Empty<AtlasNodeDescription>();
        }

        private AreaBonus ResolveAreaBonus((int x, int y) coord, bool cleansed, int seed, byte salt)
        {
            var input = new BonusInput(cleansed, seed, salt, cleansed && _furyEnabled);
            if (_areaBonuses.TryGetValue(coord, out var cached) && cached.Input == input)
                return cached.Value;
            var bonus = RollAreaBonus(cleansed, seed, coord.x, coord.y, salt, input.Fury);
            _areaBonuses[coord] = new BonusEntry(input, bonus);
            return bonus;
        }

        private AreaBonus? ReadAreaBonus(AtlasNodeDescription node, (int x, int y) coord)
        {
            try
            {
                var element = node.Element;
                var flags = element.Flags;
                if (flags == null || flags.Count <= 2 || !flags[2]) return null;
                return ResolveAreaBonus(coord, element.IsCleansed, element.ModRollSeed, element.ModRollSalt);
            }
            catch { return null; }
        }

        // Modifier weights from EndgameCleansedMods, EndgameCorruptionMods and Mods.
        // Each row has a single weight for all tiers in this build. Index order matters.
        // The Fury row affects the weighted roll across the entire Atlas.
        private static ReadOnlySpan<int> CleansedWeights => [150,40,70,0,20,90,40,40,50,50,50];
        private static ReadOnlySpan<int> CorruptedWeights => [150,80,80,20,20,25,25,0,20,20,20,40,20,30,50];

        private static AreaBonus RollAreaBonus(bool cleansed, int seed, int x, int y, byte salt, bool fury = false)
        {
            var random = new AreaRoll(seed, x, y, salt);
            var weights = cleansed ? CleansedWeights : CorruptedWeights;
            int total = 0, index = -1;
            for (int i = 0; i < weights.Length; ++i)
            {
                if (weights[i] == 0 || (cleansed && i == 4 && !fury)) continue;
                total += weights[i];
                if (random.Range(0, total - 1) < weights[i]) index = i;
            }

            if (cleansed)
            {
                int packs = random.Range(20, 30);
                string extra = index switch
                {
                    1 => "Obelisks of Cleansing",
                    2 => $"Prefixes +{random.Range(20,30)}% / Suffixes {random.Range(-30,-20)}%",
                    4 => "The Immured Fury",
                    5 => $"Gold +{random.Range(100,150)}%",
                    6 => "Mounting Greed",
                    7 => "Extra Azmeri Spirits",
                    8 => $"Rarity +{random.Range(150,200)}% / Qty {random.Range(-60,-40)}%",
                    9 => $"Rarity +{random.Range(80,120)}% / XP {random.Range(-80,-60)}%",
                    10 => "+1 Monster Level",
                    _ => ""
                };
                return new(true, extra.Length == 0 ? $"Cleansed +{packs} packs" : $"+{packs} packs  |  {extra}");
            }

            string effect = index switch
            {
                1 => $"Merge radius +{random.Range(30,70)}%",
                2 => $"Spawn chance on kill +{random.Range(20,60)}%",
                3 => $"Monster dmg +{random.Range(20,30)}% / Life {random.Range(-30,-20)}%",
                4 => $"Monster dmg {random.Range(-30,-20)}% / Life +{random.Range(40,60)}%",
                5 => $"XP +{random.Range(100,150)}% / Qty {random.Range(-60,-40)}%",
                6 => $"Rarity {random.Range(-60,-40)}% / XP +{random.Range(100,150)}%",
                8 => "+1 Shrine / extra effect",
                9 => "+1 Strongbox / rare & corrupted",
                10 => $"+1 Essence / {random.Range(13,17)}% for 2 more",
                11 => "Obelisks of Corruption",
                12 => "Tougher foes, better loot per merge",
                13 => "Stronger Amalgamations",
                14 => "+1 Monster Level",
                _ => ""
            };
            return new(false, effect.Length == 0 ? "Corrupted" : $"Corrupted  |  {effect}");
        }

        // Four-word Atlas-specific TinyMT variant. Coordinates are signed in the Atlas.
        private struct AreaRoll
        {
            private uint a, b, c, d;
            private const uint M1 = 0x8f7011ee, M2 = 0xfc78ff1f, T = 0x3793fdff;
            public AreaRoll(int seed, int x, int y, byte salt)
            {
                unchecked
                {
                    Span<uint> state = stackalloc uint[] { 0, M1, M2, T };
                    ReadOnlySpan<uint> add = stackalloc uint[] { 4, (uint)seed, (uint)x, (uint)y, salt, 0, 0, 0 };
                    for (int k = 0; k < 12; ++k)
                    {
                        int i = k & 3, j = (k + 1) & 3, h = (k + 2) & 3, prev = (k + 3) & 3;
                        if (k < 8)
                        {
                            uint v = state[i] ^ state[j] ^ state[prev];
                            uint mix = (v ^ (v >> 27)) * 1664525u;
                            state[j] += mix;
                            state[i] = mix + (uint)i + add[k];
                            state[h] += state[i];
                        }
                        else
                        {
                            uint v = state[i] + state[j] + state[prev];
                            uint mix = (v ^ (v >> 27)) * 1566083941u;
                            state[j] ^= mix;
                            state[i] = mix - (uint)i;
                            state[h] ^= state[i];
                        }
                    }
                    a = state[0]; b = state[1]; c = state[2]; d = state[3];
                    for (int i = 0; i < 8; ++i) Next();
                }
            }

            private uint Next()
            {
                unchecked
                {
                    uint p = (a & 0x7fffffffu) ^ b ^ c;
                    uint q = d ^ (d << 1);
                    d = q ^ p ^ (p >> 1);
                    bool odd = (d & 1) != 0;
                    a = b;
                    b = odd ? c ^ M1 : c;
                    c = q ^ (d << 10) ^ (odd ? M2 : 0u);
                    uint v = a + (c >> 8);
                    return d ^ v ^ ((v & 1) != 0 ? T : 0u);
                }
            }

            public int Range(int low, int high)
            {
                if (low == high) return low;
                uint size = (uint)(high - low + 1);
                const ulong domain = 1UL << 32;
                ulong limit = domain - domain % size;
                uint sample;
                do { sample = Next(); } while (sample >= limit);
                return low + (int)(sample % size);
            }
        }
    }
}
