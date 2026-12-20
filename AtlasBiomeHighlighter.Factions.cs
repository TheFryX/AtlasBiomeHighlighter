using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace AtlasBiomeHighlighter
{
    public partial class AtlasBiomeHighlighter
    {
        private sealed record FactionTotals(int Ezomyte, int Karui, int Maraketh, DateTimeOffset? Updated)
        {
            public int Total => Ezomyte + Karui + Maraketh;
        }

        private sealed record FactionReply(FactionTotals Totals, string Error);
        private const long FactionInterval = 300_000;
        private static readonly HttpClient CastleClient = new(new HttpClientHandler
        {
            UseCookies = false, AllowAutoRedirect = false
        })
        {
            Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 512 * 1024
        };

        // Keep only aggregate counts. No login, account IDs or file cache.
        private static FactionTotals CountCastles(byte[] bytes)
        {
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            var unique = new HashSet<int>();
            int ezomyte = 0, karui = 0, maraketh = 0;
            foreach (var castle in root.GetProperty("data").EnumerateArray())
            {
                int index = castle.GetProperty("index").GetInt32();
                if (index < 0 || !unique.Add(index)) throw new JsonException();
                switch (castle.GetProperty("faction").GetString())
                {
                    case "Ezomyte": ezomyte++; break;
                    case "Karui": karui++; break;
                    case "Maraketh": maraketh++; break;
                    case null: case "": case "Unclaimed": break;
                    default: throw new JsonException();
                }
            }
            if (unique.Count == 0) throw new JsonException();
            DateTimeOffset? updated = null;
            if (root.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object &&
                meta.TryGetProperty("last_update", out var date) && date.ValueKind == JsonValueKind.String &&
                date.TryGetDateTimeOffset(out var value)) updated = value;
            return new(ezomyte, karui, maraketh, updated);
        }

        private static async Task<FactionReply> FetchFactions(string league)
        {
            try
            {
                var url = "https://web.poecdn.com/api/endgame-castles/" + Uri.EscapeDataString(league);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("AtlasBiomeHighlighter/1.0");
                using var response = await CastleClient.SendAsync(request).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return new(null, $"HTTP {(int)response.StatusCode}");
                return new(CountCastles(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false)), null);
            }
            catch (OperationCanceledException) { return new(null, "Timed out"); }
            catch (HttpRequestException) { return new(null, "Offline"); }
            catch (Exception) { return new(null, "Invalid response"); }
        }

        private Task<FactionReply> _factionRequest;
        private FactionTotals _totals, _previousTotals;
        private string _league, _factionError;
        private long _pollLeagueAt, _refreshFactionsAt;

        private static bool IsCastleLeague(string league) => league is
            "Conquerors of Wraeclast" or "HC Conquerors of Wraeclast" or
            "SSF Conquerors of Wraeclast" or "HC SSF Conquerors of Wraeclast";

        private void UpdateFactionTable()
        {
            long now = Environment.TickCount64;
            if (now >= _pollLeagueAt)
            {
                _pollLeagueAt = now + 2500;
                string league;
                try { league = GameController.IngameState?.ServerData?.League; }
                catch { league = null; }
                if (_league != league)
                {
                    _league = league;
                    _totals = _previousTotals = null;
                    _factionRequest = null;
                    _refreshFactionsAt = 0;
                    _factionError = null;
                }
            }
            if (!IsCastleLeague(_league)) return;
            if (_factionRequest is { IsCompleted: true })
            {
                var result = _factionRequest.GetAwaiter().GetResult();
                _factionRequest = null;
                _factionError = result.Error;
                if (result.Totals != null)
                {
                    _previousTotals = _totals;
                    _totals = result.Totals;
                }
            }
            if (_factionRequest != null || now < _refreshFactionsAt) return;
            _refreshFactionsAt = now + FactionInterval;
            string current = _league;
            _factionRequest = Task.Run(() => FetchFactions(current));
        }
    }
}
