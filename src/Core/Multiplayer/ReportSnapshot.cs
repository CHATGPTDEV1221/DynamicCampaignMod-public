using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Reports can still be corrected after insertion (rescues, neutral losses,
    // late debrief details). Compare exact values, including in-place list edits,
    // before reusing the visibility-filtered representation for this connection.
    internal sealed class ReportSnapshot
    {
        private readonly List<Func<bool>> _checks = new();
        internal readonly BattleReport Source;
        internal readonly string Pages, Payload;
        internal readonly int InlineBytes;
        internal readonly string Version = "";
        internal readonly Newtonsoft.Json.Linq.JRaw Summary;

        private void Watch<T>(Func<T> read)
        {
            T value = read();
            _checks.Add(() => EqualityComparer<T>.Default.Equals(value, read()));
        }

        private void Items<T>(Func<List<T>> read)
        {
            var copy = read()?.ToArray();
            _checks.Add(() =>
            {
                var current = read();
                if (copy == null || current == null) return current == null && copy == null;
                if (current.Count != copy.Length) return false;
                for (int i = 0; i < copy.Length; i++)
                    if (!EqualityComparer<T>.Default.Equals(copy[i], current[i])) return false;
                return true;
            });
        }

        // Bound every entry, including a report with unusually long localized text.
        // The full page uses only the same public fields as the original debrief.
        private static string Short(string text)
        {
            if (text == null || text.Length <= 128) return text;
            return text.Substring(0, char.IsHighSurrogate(text[126]) ? 126 : 127) + "…";
        }

        private static object Index(BattleReport r) => new
        {
            r.EngagementId, Where = Short(r.Where), r.At, r.Hours, r.AutoResolved, r.PlayerSideId, r.OtherCommanders,
            Strike = Short(r.Strike), StrikeOn = Short(r.StrikeOn), r.Striker, r.SiteStrike, r.MissileStrike, r.Fog,
            Sides = r.Sides.ToDictionary(p => p.Key, p =>
            {
                var s = p.Value;
                return new { s.SideId, s.ShipsLost, s.AircraftLost, s.OthersLost, s.Victory, s.ValueLost,
                    Points = r.Fog && s.SideId != r.PlayerSideId ? 0 : s.Points,
                    Renown = r.Fog && s.SideId != r.PlayerSideId ? 0 : s.Renown };
            })
        };

        internal ReportSnapshot(BattleReport r, object visible)
        {
            Source = r;
            string json = GuestProjection.Pack(visible);
            bool compact = System.Text.Encoding.UTF8.GetByteCount(json) > 2048;
            Summary = new Newtonsoft.Json.Linq.JRaw(compact ? GuestProjection.Pack(Index(r)) : json);
            if (compact || r.Log != null)
            {
                var tabs = r.Log == null ? null : SharedReport.Capture(r);
                var body = GuestProjection.Pack(new { Report = visible, Tabs = tabs });
                if (System.Text.Encoding.UTF8.GetByteCount(body) <= MapBriefing.SectionLimit)
                {
                    string page = MapBriefing.Compress(body);
                    if (page.Length <= ReportPacket.PageLimit)
                    {
                        Payload = page;
                        Version = MapLayers.Hash(page);
                    }
                    // One small recent report can open immediately, as before.
                    if (!compact && tabs != null && body.Length <= 100000)
                    {
                        var inline = MapBriefing.Compress(GuestProjection.Pack(tabs), out int expanded);
                        if (inline.Length <= 49152)
                        {
                            Pages = inline;
                            InlineBytes = expanded;
                        }
                    }
                }
                if (Payload == null) Version = "!";
            }
            Watch(() => (r.EngagementId, r.Where, r.At, r.Hours, r.AutoResolved, r.Settled, r.PlayerSideId));
            Watch(() => (r.OtherCommanders, r.Landing, r.Strike, r.InFlight, r.StrikeOn, r.Striker, r.SiteStrike));
            Watch(() => (r.StrikeFoot, r.StrikeWarWill, r.MissileStrike, r.Fog, r.Rescue, r.Log));
            Items(() => r.Airliners);
            Items(() => r.Intentions);
            Items(() => r.AfterBattle);
            var sides = r.Sides.ToArray();
            _checks.Add(() =>
            {
                if (r.Sides.Count != sides.Length) return false;
                int i = 0;
                foreach (var pair in r.Sides)
                {
                    var old = sides[i++];
                    if (pair.Key != old.Key || pair.Value != old.Value) return false;
                }
                return true;
            });
            foreach (var pair in sides)
            {
                var s = pair.Value;
                Watch(() => (s.SideId, s.ValueLost, s.ValueDestroyed, s.CombatLost, s.CombatDestroyed, s.LostKinds));
                Watch(() => (s.ShipsLost, s.AircraftLost, s.OthersLost, s.Victory, s.Points, s.Renown));
                Items(() => s.Present);
                Items(() => s.Lost);
                Items(() => s.LostUnits);
                Items(() => s.LostNations);
                Items(() => s.LostValues);
            }
            var log = r.Log;
            if (log == null) return;
            Watch(() => (log.Format, log.Hours, log.Partial, log.PlayedHours, log.StartNm, log.OpeningSkipped, log.Ew));
            Items(() => log.Units);
            Items(() => log.Weapons);
            Items(() => log.Rows);
            Items(() => log.Events);
            Items(() => log.Bands);
            Items(() => log.PlayedLost);
            Items(() => log.Numbers);
            Items(() => log.Real);
            Items(() => log.Ranges);
            Items(() => log.Jams);
            Items(() => log.Decoys);
            Items(() => log.Files);
        }

        internal bool Current(BattleReport report)
        {
            if (Source != report) return false;
            foreach (var check in _checks) if (!check()) return false;
            return true;
        }
    }
}
