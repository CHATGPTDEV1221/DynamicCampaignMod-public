using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Draw the effects the host can see, not the hidden forces or their
    // operational orders. This is transient presentation data only.
    internal sealed class SharedFronts
    {
        internal sealed class Arrow
        {
            public LandPlanKind Kind;
            public GeoPoint Target;
            public string Label, Title, Front;
            public List<LandPlanArm> Arms;
        }

        internal sealed class Reading
        {
            public string Front;
            public int Over;
            public DateTime? LastArrival;
            public List<string> Strikes;
        }

        internal sealed class Standing
        {
            public string Ours, Theirs, OurFeed, TheirFeed, Rail, Beach;
            public double Supply;
            public FrontPosture Posture;
        }

        internal sealed class Header
        {
            public string Value, Sub, Tip;
            public bool Alert;
        }

        public Header Summary;
        public Dictionary<string, int[]> Sectors = new();
        public Dictionary<string, int[]> OpposingCoverage = new();
        public Dictionary<string, int[]> OpposingTrends = new();
        public Dictionary<string, Standing> Lines = new();
        public Dictionary<string, CorpsHistory> History = new();
        public Dictionary<string, string> Activity = new();
        public List<Arrow> Plans = new();
        public Dictionary<long, byte> Attacks = new();
        public Dictionary<string, Reading> Effects = new();
        public HashSet<int> Counting = new();
        public string StrikeSummary;

        // These summaries use publicly visible supply and fighting status.
        // Host-only routes, movement plans and supply factors stay local.
        internal sealed class Board
        {
            private (LandFronts Land, string Side, bool Fog, int Owner, int Attack, int Rail, int Network, int Lane,
                long Hour, long Date, int Ports) _key;
            private Dictionary<string, Standing> _lines;
            internal Dictionary<string, string> Activity;
            internal Header Summary;
            internal Dictionary<string, int[]> Sectors;
            internal Dictionary<string, int[]> OpposingCoverage;
            private readonly List<(string Id, string Side, string Cell, string March, string Moving, double Strength,
                double Organisation, bool Attacked)> _rows = new();

            // Same-hour losses, advances and marching orders can change the
            // public odds even on a paused map. Compare values, not references.
            private bool Unchanged(CampaignState state, LandFronts land)
            {
                bool same = true;
                int index = 0;
                foreach (var division in state.Fronts.Divisions)
                {
                    bool fought = division.SideId == state.PlayerSideId &&
                        land.Battle?.Attacked(land.Map.Cell(division.CellId)) == true;
                    var row = (division.Id, division.SideId, division.CellId, division.MarchTo, division.MovingTo,
                        division.Strength, division.Organisation, fought);
                    if (index == _rows.Count) { _rows.Add(row); same = false; }
                    else if (_rows[index] != row) { _rows[index] = row; same = false; }
                    index++;
                }
                if (index < _rows.Count) { _rows.RemoveRange(index, _rows.Count - index); same = false; }
                return same;
            }

            internal void Invalidate() => _lines = null;

            internal Dictionary<string, Standing> Lines(CampaignSim host)
            {
                var state = host.State;
                var land = host.Fronts;
                string side = state.PlayerSideId;
                string enemy = state.Definition.sides.FirstOrDefault(s => s.id != side)?.id;
                var key = (land, side, state.Definition.fogOfWar, land.OwnerVersion, host.Corps.RefreshAttacks(),
                    land.Rail?.CutVersion ?? 0, host.Lanes.Version, host.Lanes.Revision,
                    state.Fronts.SteppedThrough.Ticks, state.Now.Ticks / TimeSpan.TicksPerHour, land.SupplyRevision);
                if (Unchanged(state, land) && _lines != null && _key == key) return _lines;
                _lines = null;
                var activity = new Dictionary<string, string>();
                land.Battle?.Prepare(theatres: false);
                var sectors = new Dictionary<string, int[]>();
                OpposingCoverage = new Dictionary<string, int[]>();
                // Enemy tooltips only count distinct held cells. Preserve the
                // overlap between units without publishing actual assignments.
                var tokens = !state.Definition.fogOfWar ? new Dictionary<int, int>() : null;
                int Token(int cell)
                {
                    if (!tokens.TryGetValue(cell, out int value)) tokens[cell] = value = tokens.Count;
                    return value;
                }
                foreach (var d in state.Fronts.Divisions)
                {
                    if (d.Id == null || land.Map.Cell(d.CellId) is not LandCell cell) continue;
                    if (d.SideId != side)
                    {
                        if (tokens != null)
                        {
                            if (land.Battle?.SectorOf(d) is FrontSectors.Sector held)
                                OpposingCoverage[d.Id] = held.Cells.Select(Token).ToArray();
                            else if (land.Contact[cell.Index])
                                OpposingCoverage[d.Id] = new[] { Token(cell.Index) };
                        }
                        continue;
                    }
                    if (d.Attacking != null || d.MarchTo != null || land.Battle?.Attacked(land.Map.Cell(d.CellId)) == true)
                        activity[d.Id] = FrontReadout.Activity(host, d);
                    if (land.Battle?.SectorOf(d) is FrontSectors.Sector sector)
                        sectors[d.Id] = sector.Cells.ToArray();
                }
                Sectors = sectors;
                var header = host.Corps.TopBarBox(side);
                Summary = new Header { Value = header.Value, Sub = header.Sub, Tip = header.Tip, Alert = header.Alert };
                var next = new Dictionary<string, Standing>();
                if (enemy != null)
                    foreach (var group in land.ContactCells().GroupBy(i => land.KeyOf[i]))
                    {
                        string id = land.Keys[group.Key].Id;
                        var cells = group.ToList();
                        double supply = land.Battle?.SupplyOf(id, side) ?? 0;
                        var posture = land.Battle?.PostureOf(id, side) ?? FrontPosture.Hold;
                        next[id] = new Standing
                        {
                            Supply = supply, Posture = posture,
                            Ours = $"{Math.Round(100 * Math.Max(0, Math.Min(1, supply))):0} %, {FrontReadout.PostureWord(posture)}",
                            Theirs = FrontReadout.TheirStanding(host, id, enemy, side),
                            Rail = FrontReadout.RailNote(land, id, side),
                            Beach = FrontReadout.BeachNote(land, state, id, side),
                            OurFeed = FrontReadout.Feed(host, land.SupplySources(cells, side), side, true),
                            TheirFeed = FrontReadout.Feed(host, land.SupplySources(cells, enemy), enemy, !state.Definition.fogOfWar)
                        };
                    }
                _key = key;
                Activity = activity;
                return _lines = next;
            }
        }

        internal static SharedFronts Capture(CampaignSim host, Board board)
        {
            var state = host.State;
            var fronts = host.Fronts;
            var result = new SharedFronts();
            if (!fronts.On) return result;
            string side = state.PlayerSideId;
            result.Lines = board.Lines(host);
            result.Activity = board.Activity;
            result.Summary = board.Summary;
            result.Sectors = board.Sectors;
            result.OpposingCoverage = board.OpposingCoverage;
            foreach (var item in state.Fronts.Corps.History)
            {
                if (host.Corps.Definition(item.Key) is not CorpsDefinition formation) continue;
                if (formation.side == side) result.History.Add(item.Key, item.Value);
                else if (!state.Definition.fogOfWar && item.Value.Strength.Count > 24)
                    result.OpposingTrends[item.Key] = new[]
                    {
                        host.Corps.Change(item.Key, h => h.Strength).Value,
                        host.Corps.Change(item.Key, h => h.Organisation).Value,
                        host.Corps.Change(item.Key, h => h.Supply).Value
                    };
            }
            var friendly = new List<LandPlanArrow>();
            LandPlans.Own(state, fronts, side, friendly);
            foreach (var arrow in friendly)
            {
                result.Plans.Add(new Arrow
                {
                    Kind = arrow.Kind, Target = arrow.Target, Label = arrow.Label, Title = arrow.Title,
                    Front = arrow.Facts.FirstOrDefault().Value,
                    Arms = arrow.Arms.Select(a => new LandPlanArm { From = a.From, To = a.To }).ToList()
                });
            }
            foreach (var attack in FrontLines.Attacks(fronts, state.Fronts).OrderBy(a => a.Key))
            {
                int a = (int)(attack.Key >> 32), b = (int)attack.Key;
                if (!Visible(fronts, a, b, attack.Value, side, state.Definition.fogOfWar, fronts.Owner[a], fronts.Owner[b])) continue;
                result.Attacks[attack.Key] = attack.Value;
            }
            result.StrikeSummary = LandSites.RunningText(state, side);
            foreach (var fs in state.FrontSupports)
            {
                bool ours = fs.CarrierHullId != 0
                    ? state.TaskForces.Any(t => t.SideId == side && t.Ships.Any(h => h.Id == fs.CarrierHullId))
                    : state.Squadron(fs.SquadronId)?.SideId == side;
                if (ours && host.Supports.Counting(fs)) result.Counting.Add(fs.Id);
            }
            var changed = new HashSet<string>(state.Fronts.Effects.Where(x => x.SideId != side && x.Until > state.Now)
                .Select(x => x.FrontId));
            foreach (var x in state.LandSiteEffects)
                if (x.SideId != side && x.Until > state.Now) changed.Add(x.FrontId);
            foreach (var front in changed.Where(id => id != null).OrderBy(id => id, StringComparer.Ordinal))
            {
                var read = new Reading { Front = front,
                    Over = Math.Min(FrontEffects.AirFull, host.Supports.AircraftOver(side, front)),
                    Strikes = FrontsList.StrikeLines(state, front, side) };
                if (read.Over > 0)
                    read.LastArrival = state.Fronts.Effects.Where(x => x.Kind == FrontEffects.Air &&
                        x.SideId != side && x.FrontId == front && x.Until > state.Now)
                        .Max(x => x.Until).AddHours(-FrontSupports.EffectHours);
                if (read.Over > 0 || read.Strikes.Count > 0) result.Effects.Add(front, read);
            }
            return result;
        }

        internal bool SamePlans(SharedFronts previous)
        {
            if (previous == null || previous.Plans.Count != Plans.Count) return false;
            for (int i = 0; i < Plans.Count; ++i)
            {
                var old = previous.Plans[i];
                var next = Plans[i];
                if (old.Kind != next.Kind || !old.Target.Equals(next.Target) || old.Title != next.Title ||
                    old.Label != next.Label || old.Front != next.Front || old.Arms.Count != next.Arms.Count) return false;
                for (int j = 0; j < next.Arms.Count; ++j)
                    if (!old.Arms[j].From.Equals(next.Arms[j].From) || !old.Arms[j].To.Equals(next.Arms[j].To)) return false;
            }
            return true;
        }

        private static bool Visible(LandFronts fronts, int a, int b, byte winner, string side, bool fog, byte x, byte y) =>
            a < b && x != LandFronts.None && y != LandFronts.None && x != y && (winner == x || winner == y) &&
            (!fog || fronts.SideIndex(side) == x || fronts.SideIndex(side) == y) &&
            fronts.Map.Cells[a].Neighbours.Any(c => c.Index == b) && FrontLines.SidesOf(fronts.Map, a, b).Length != 0;

        internal void Validate(CampaignSim sim, MapFrame frame)
        {
            var fronts = sim.Fronts;
            if (Plans == null || Attacks == null || Effects == null || Counting == null ||
                Plans.Count > 4096 || Attacks.Count > 32768 || Effects.Count > 4096 || Counting.Count > 16384)
                throw new InvalidDataException("Invalid shared fronts.");
            if (Sectors == null || Sectors.Count > 32768 || fronts.On && Summary == null ||
                Summary != null && (Summary.Value == null || Summary.Sub == null || Summary.Tip == null || Summary.Tip.Length > 32768))
                throw new InvalidDataException("Invalid front summary.");
            if (Activity == null || Activity.Count > 32768 || Activity.Values.Any(t => string.IsNullOrEmpty(t) || t.Length > 1024) ||
                Lines == null || Lines.Count > 4096 || Lines.Any(p => fronts.Key(p.Key) == null ||
                p.Value == null || !MapValidation.Finite(p.Value.Supply) ||
                !Enum.IsDefined(typeof(FrontPosture), p.Value.Posture)) ||
                History == null || History.Count > 4096 || History.Any(p => sim.Corps.Definition(p.Key)?.side != frame.Side ||
                    p.Value == null || p.Value.Strength.Count > FrontCorps.HistoryHours ||
                    p.Value.Strength.Count != p.Value.Organisation.Count || p.Value.Strength.Count != p.Value.Supply.Count))
                throw new InvalidDataException("Invalid shared front readout.");
            static bool Valid(GeoPoint p) => MapValidation.Coordinate(p.Lat, p.Lon);
            foreach (var order in Plans)
                if (order?.Arms == null || order.Arms.Count is < 1 or > 2 || !Enum.IsDefined(typeof(LandPlanKind), order.Kind) ||
                    !Valid(order.Target) || order.Arms.Any(a => a == null || !Valid(a.From) || !Valid(a.To)))
                    throw new InvalidDataException("Invalid land plan.");
            foreach (var pair in Effects)
                if (pair.Value == null || pair.Key != pair.Value.Front || pair.Value.Strikes == null ||
                    pair.Value.Strikes.Count > 4096 || pair.Value.Over < 0 || pair.Value.Over > FrontEffects.AirFull ||
                    pair.Value.LastArrival?.Ticks > frame.Ticks)
                    throw new InvalidDataException("Invalid front effects.");
            if (OpposingCoverage == null || OpposingCoverage.Count > 32768 ||
                OpposingTrends == null || OpposingTrends.Count > 4096 ||
                frame.FogOfWar && (OpposingCoverage.Count != 0 || OpposingTrends.Count != 0) ||
                OpposingTrends.Any(t => sim.Corps.Definition(t.Key) is not CorpsDefinition formation ||
                    formation.side == frame.Side || t.Value?.Length != 3 || t.Value.Any(d => d < -100 || d > 100)))
                throw new InvalidDataException("Invalid public formation data.");
            if (Attacks.Count == 0 && Sectors.Count == 0 && Activity.Count == 0 && OpposingCoverage.Count == 0) return;
            if (!fronts.On) throw new InvalidDataException("Missing campaign terrain.");
            var land = MapLayers.Land.Read(frame);
            if (land?.Markers == null) throw new InvalidDataException("Missing front markers.");
            var friendly = new HashSet<string>(land.Markers.Where(m => m.Side == frame.Side).Select(m => m.Id));
            if (OpposingCoverage.Count != 0)
            {
                var exact = new HashSet<string>(land.Markers.Where(m => m.Side != frame.Side &&
                    m.Known == CounterKnowledge.Exact).Select(m => m.Id));
                if (OpposingCoverage.Any(p => !exact.Contains(p.Key) || p.Value == null ||
                    p.Value.Length > fronts.Map.Cells.Count || p.Value.Any(i => i < 0 || i >= fronts.Map.Cells.Count)))
                    throw new InvalidDataException("Invalid formation coverage.");
            }
            if (Activity.Keys.Any(id => !friendly.Contains(id)) || Sectors.Any(s => !friendly.Contains(s.Key) ||
                s.Value == null || s.Value.Length > fronts.Map.Cells.Count || s.Value.Any(i => i < 0 || i >= fronts.Map.Cells.Count)))
                throw new InvalidDataException("Invalid sector display.");
            byte Owner(int i) => (byte)fronts.SideIndex(land.Owners.TryGetValue(i, out var owner) ?
                owner : fronts.StartOwnerOf(fronts.Map.Cells[i]));
            foreach (var attack in Attacks)
            {
                int a = (int)(attack.Key >> 32), b = (int)attack.Key;
                if (a < 0 || b < 0 || b >= fronts.Map.Cells.Count || a >= b ||
                    !Visible(fronts, a, b, attack.Value, frame.Side, frame.FogOfWar, Owner(a), Owner(b)))
                    throw new InvalidDataException("Invalid front attack.");
            }
        }
    }
}
