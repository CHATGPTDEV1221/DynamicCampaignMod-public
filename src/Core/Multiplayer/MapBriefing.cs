using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Snapshots of the player's panels, independent of which windows either player has open.
    // Keep fast-changing data separate so a new message doesn't resend the entire fleet roster.
    internal sealed class MapBriefing
    {
        internal const int SectionLimit = 4 * 1024 * 1024;
        internal const int SharedReports = 64;
        private readonly string[] _raw = new string[7], _packed = new string[7];
        private readonly int[] _expanded = new int[7];

        private string Pack(int index, object value)
        {
            string json = MapJson.Pack(value, _raw[index]);
            if (_raw[index] == json) return _packed[index];
            _packed[index] = Compress(json, out _expanded[index]);
            _raw[index] = json;
            return _packed[index];
        }

        internal static string Compress(string json) => Compress(json, out _);

        internal static string Compress(string json, out int size)
        {
            var data = Encoding.UTF8.GetBytes(json);
            size = data.Length;
            if (size > SectionLimit) throw new InvalidDataException(MapTransport.TooLarge);
            using var buffer = new MemoryStream();
            using (var stream = new DeflateStream(buffer, CompressionLevel.Fastest, true))
                stream.Write(data, 0, data.Length);
            return Convert.ToBase64String(buffer.ToArray());
        }

        internal static string WithoutInlinePage(string packed) => WithoutInlinePage(packed, out _);

        private static string WithoutInlinePage(string packed, out int expanded)
        {
            expanded = -1;
            var history = Read<Newtonsoft.Json.Linq.JObject>(packed);
            if (history?["Pages"] is not Newtonsoft.Json.Linq.JArray pages || pages.Count == 0 ||
                pages[pages.Count - 1].Type == Newtonsoft.Json.Linq.JTokenType.Null) return packed;
            pages[pages.Count - 1] = Newtonsoft.Json.Linq.JValue.CreateNull();
            return Compress(GuestProjection.Pack(history), out expanded);
        }

        internal static T Read<T>(string packed)
        {
            int remaining = SectionLimit;
            return Read<T>(packed, ref remaining);
        }

        private static T Read<T>(string packed, ref int remaining)
        {
            using var input = new MemoryStream(Convert.FromBase64String(packed));
            using var stream = new DeflateStream(input, CompressionMode.Decompress);
            using var result = new MemoryStream();
            var block = new byte[8192];
            int n;
            while ((n = stream.Read(block, 0, block.Length)) != 0)
            {
                if (result.Length + n > SectionLimit || result.Length + n > remaining) throw new InvalidDataException("Campaign panel too large.");
                result.Write(block, 0, n);
            }
            remaining -= (int)result.Length;
            return GuestProjection.Unpack<T>(Encoding.UTF8.GetString(result.GetBuffer(), 0, (int)result.Length));
        }

        private static void Replace<T>(List<T> target, IEnumerable<T> source)
        {
            target.Clear();
            target.AddRange(source);
        }

        private static void Replace<K,V>(IDictionary<K,V> target, IDictionary<K,V> source)
        {
            target.Clear();
            foreach (var pair in source) target.Add(pair.Key, pair.Value);
        }

        private readonly List<ReportSnapshot> _reports = new();
        private CampaignState _reportState;
        private string _reportSide, _liveHistory;
        private bool _fog;

        private static SideResult ReportedLosses(SideResult side)
        {
            // Scoring.Report masks unidentified losses. Do not copy the enemy roster.
            var shown = new SideResult
            {
                SideId = side.SideId, ShipsLost = side.ShipsLost, AircraftLost = side.AircraftLost,
                OthersLost = side.OthersLost, Victory = side.Victory, ValueLost = side.ValueLost,
                LostKinds = side.LostKinds, LostUnits = side.LostUnits, LostNations = side.LostNations,
                LostValues = side.LostValues
            };
            shown.Lost.AddRange(side.Lost);
            return shown;
        }

        private ReportSnapshot Report(BattleReport r, string side)
        {
            return new ReportSnapshot(r, new
            {
                r.EngagementId, r.Where, r.At, r.Hours, r.AutoResolved, r.Settled, r.PlayerSideId, r.OtherCommanders,
                r.Landing, r.Strike, r.InFlight, r.StrikeOn, r.Striker, r.SiteStrike, r.StrikeFoot, r.StrikeWarWill,
                r.MissileStrike, r.Airliners, r.Intentions, r.AfterBattle, r.Fog, r.Rescue,
                Sides = r.Sides.ToDictionary(p => p.Key, p => p.Key == side || !r.Fog ? p.Value : ReportedLosses(p.Value))
            });
        }

        internal string Page(CampaignState state, ReportPacket request)
        {
            if (_reportState != state || _reportSide != state.PlayerSideId || _fog != state.Definition.fogOfWar ||
                request.Side != _reportSide) return null;
            var snapshot = _reports.FirstOrDefault(r => r.Source.EngagementId == request.Encounter &&
                r.Version == request.Version);
            if (snapshot == null || !snapshot.Current(snapshot.Source) ||
                !state.Reports.Where(r => r.PlayerSideId == _reportSide).Reverse().Take(SharedReports).Contains(snapshot.Source))
                return null;
            return snapshot.Payload;
        }

        internal void InvalidateReports()
        {
            _reports.Clear();
            _liveHistory = null;
            _reportState = null;
        }

        private string HistorySection(CampaignState state, List<BattleReport> reports, Func<bool, object> section)
        {
            if (_reportState != state || _reportSide != state.PlayerSideId || _fog != state.Definition.fogOfWar)
            {
                InvalidateReports();
                _reportState = state;
                _reportSide = state.PlayerSideId;
                _fog = state.Definition.fogOfWar;
            }
            // The non-report fields (war will, current offer, log, officer) can
            // change independently, even on a paused map.
            if (reports.Count == 0)
            {
                _reports.Clear();
                _liveHistory = null;
                return Pack(4, section(true));
            }
            string live = MapJson.Pack(section(false), _liveHistory);
            bool changed = live != _liveHistory || reports.Count != _reports.Count;
            for (int i = 0; i < reports.Count; i++)
            {
                if (i < _reports.Count && _reports[i].Current(reports[i])) continue;
                _liveHistory = null;
                // When the oldest entry expires, the other reports shift left.
                // Reuse their verified pages instead of rebuilding the whole archive.
                var fresh = i + 1 < _reports.Count && _reports[i + 1].Current(reports[i])
                    ? _reports[i + 1] : Report(reports[i], _reportSide);
                if (i < _reports.Count) _reports[i] = fresh;
                else _reports.Add(fresh);
                changed = true;
            }
            if (!changed) return _packed[4];
            _liveHistory = null;
            if (_reports.Count > reports.Count) _reports.RemoveRange(reports.Count, _reports.Count - reports.Count);
            string result = Pack(4, section(true));
            _liveHistory = live;
            return result;
        }

        private CommandPanelSnapshot _command = new(), _candidate = new();
        private CampaignState _commandState;

        private string CommandPanel(CampaignState s)
        {
            _candidate.Capture(s);
            if (ReferenceEquals(s, _commandState) && _candidate.Matches(_command)) return _packed[2];
            var tree = s.Command;
            var result = Pack(2, new
            {
                tree.NextNodeId, tree.PlayerNodeId, tree.SectorsBuilt, tree.EscortsSetByPlayer,
                s.FleetBaseChoices, s.FleetBasesKnown, s.FleetBasesVersion,
                Nodes = tree.Nodes.Select(n => new
                {
                    n.Id, n.ParentId, n.Level, n.MoverId, n.BaseId, n.Commander, n.Setting, n.Detached,
                    n.Steering, n.Lost, n.HomePortId, n.NeedsOrders, n.Refitting, n.Doing, n.Reserve, n.Locked,
                    n.FleetId, n.SectorId, n.Reinforce, n.SetByCommander, n.EscortCap, n.PersonId, n.FlagshipHullId
                }),
                People = tree.Staff.People.Select(p => new
                {
                    p.Id, p.Navy, p.First, p.Last, p.Status, p.NodeId, p.Post, p.RankKey, p.Since, p.Xp,
                    p.Personality, p.Flaws, p.Earned, p.Assigned, p.AssignPending, p.Battles, p.Won, p.Lost,
                    p.ShipsLost, p.CapitalsLost, p.TonnageSunk, p.Deeds, p.Career, p.FamilyFirst, p.CommandKind, p.AshoreSince
                }),
                tree.Staff.Events, tree.Staff.Replacements, tree.Help
            });
            (_candidate, _command) = (_command, _candidate);
            _commandState = s;
            return result;
        }

        // Personal photographs and paths stay on their owner's PC. Resolve
        // only filenames from the local mod manifest, on both ends.
        private static string SharedPortrait(CampaignState state, PlayerCharacter officer)
        {
            if (string.IsNullOrWhiteSpace(officer?.Portrait)) return null;
            var book = Commanders.Book(state);
            var selected = PlayerCommander.ModFile(officer);
            string fallback = null;
            foreach (var entry in book.portraits)
            {
                string file = entry?.file;
                if (string.IsNullOrWhiteSpace(file) || file.Contains('/') || file.Contains('\\') ||
                    file.Contains(':') || !PlayerCommander.IsPicture(file)) continue;
                if (string.Equals(file, selected, StringComparison.OrdinalIgnoreCase))
                    return PlayerCommander.ModPrefix + file;
                if (entry.navy == null || entry.navy == officer.Navy) fallback ??= file;
            }
            return fallback == null ? null : PlayerCommander.ModPrefix + fallback;
        }

        public string[] Capture(CampaignSim sim, List<(Geo.GeoPoint At, double Nm)> recce = null)
        {
            var s = sim.State;
            string side = s.PlayerSideId;
            var lanes = s.SeaLanes;
            var will = s.WarWill;
            bool Ours(string id) => id != null && s.OwnerOf(id) == side;
            Dictionary<string,T> Bases<T>(Dictionary<string,T> values) =>
                values.Where(p => Ours(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            var intel = s.IntelOf(side);
            s.IntelReports.Sides.TryGetValue(side, out var book);
            var known = book?.Dossiers.Values.Where(d => d.Met).ToDictionary(d => d.PersonId) ?? new Dictionary<int, Dossier>();
            var friendly = new HashSet<int>(s.TaskForces.Where(t => t.SideId == side).Select(t => t.Id)
                .Concat(s.Flights.Where(f => f.SideId == side).Select(f => f.Id)));
            int Visible(int id) => friendly.Contains(id) ? id : 0;
            var fronts = s.Fronts;
            // Lift belongs to individual ships and can change without a roster change.
            // Only index the fleet when a landing or a replenishment is in progress.
            HashSet<int> liftHulls = null;
            if (s.Consolidating.Count + s.WornLifts.Count + fronts.EmptyShips.Count != 0)
                liftHulls = new HashSet<int>(s.TaskForces.Where(t => t.SideId == side).SelectMany(t => t.Ships).Select(h => h.Id));
            // RailLayer shows these target dots and their repair and reopening
            // times on both sides of the front. Do not send supply or AI data.
            IDictionary<string, DateTime> RailTimes(SortedDictionary<string, DateTime> times)
            {
                if (times.Count == 0) return times;
                var rail = sim.Fronts.On ? sim.Fronts.Rail : null;
                return times.Where(p => p.Value > s.Now && rail != null && rail.IsTarget(rail.IndexOf(p.Key)))
                    .ToDictionary(p => p.Key, p => p.Value);
            }
            var reports = s.Reports.Where(r => r.PlayerSideId == side).Reverse().Take(SharedReports).Reverse().ToList();
            var enemyMarks = sim.Fronts.On ? EnemyBeachheads.Marks(sim, side, recce ?? sim.Detection.RecceOf(side)) : new List<EnemyBeachMark>();
            var result = new[]
            {
                Pack(0, new
                {
                    s.FeedTold, s.FeedNotable, s.LastStops,
                    Feed = s.Feed.Where(m => m.SideId == side).Select(m => new
                    {
                        m.SideId, m.At, m.Text, m.Kind, m.Level, m.Where, MoverId = Visible(m.MoverId),
                        m.Raid, m.FlightReady, m.BaseId, m.Engagement, m.From, m.IntelWarning, m.IntelReport
                    })
                }),
                Pack(1, new
                {
                    s.NewRules, s.WeaponsYear, s.WingStores, s.StocksByClass, s.AlliedPortStores,
                    s.ConvoyFleets, s.AirliftFleets, s.IncomePaidThrough, s.DefendersVersion, s.DefendersSeeded,
                    Rank = s.Ranks.TryGetValue(side, out int rank) ? rank : 0,
                    Income = s.IncomeHistory.Where(i => i.SideId == side),
                    Orders = s.BuildOrders.Where(b => b.SideId == side),
                    Ground = s.GroundUnits.Where(g => g.SideId == side),
                    Defenders = Bases(s.Defenders), Runways = Bases(s.RunwayDamagedUntil),
                    Garrisons = Bases(s.Garrisons), Priorities = Bases(s.SupplyPriorities), Targets = Bases(s.Targets),
                    Sources = Bases(s.SupplySources), SourceSides = Bases(s.SupplySourceSides),
                    s.ProducedThrough, s.ReplenishedThrough,
                    Tonnage = lanes.TonnageOf(side), lanes.FlowStarted,
                    Deliveries = Bases(lanes.Deliveries),
                    Limits = lanes.Limits.Where(p => p.Value.SideId == side).ToDictionary(p => p.Key, p => p.Value),
                    Escorts = lanes.Escorts.Where(p => p.Value.SideId == side).ToDictionary(p => p.Key, p => p.Value),
                    ConvoysBought = s.ConvoysBought.Where(p => p.Key == side).ToDictionary(p => p.Key, p => p.Value),
                    AirliftsBought = Bases(s.AirliftsBought), AirliftsDue = Bases(s.AirliftsDue),
                    AirliftTroops = sim.Airlift.TroopsPool(side),
                    Consolidating = s.Consolidating.Where(c => liftHulls.Contains(c.ShipId)),
                    WornLifts = s.WornLifts.Where(w => liftHulls.Contains(w.ShipId)),
                    EmptyShips = fronts.EmptyShips.Where(e => liftHulls.Contains(e.ShipId)),
                    AlertLines = s.AlertLines.Where(l => Ours(l.BaseId))
                }),
                CommandPanel(s),
                Pack(3, new
                {
                    intel.Bases, s.IntelReports.Revision, intel.Looked, intel.LookedThrough, intel.PortLooked,
                    LandPlans = book?.LandPlans ?? new List<LandPlanMark>(),
                    Dossiers = known.Values.Select(d => new
                    {
                        d.PersonId, d.MetAt, d.MetHow, d.Post, d.Rank, d.PostAt, d.Battles, d.HisLosses, d.OurLosses,
                        Traits = d.Traits.Select(t => new { t.Trait, t.Source, t.Grade, t.At })
                    }),
                    Contacts = s.EnemyCommand.Staff.People.Where(p => known.ContainsKey(p.Id))
                        .Select(p => new { p.Id, p.Navy, p.First, p.Last, p.FamilyFirst }),
                    Reports = (book?.Reports ?? new List<IntelReport>()).Where(r => r.SideId == side).Select(r => new
                    {
                        r.Id, r.SideId, r.AboutSideId, r.Kind, r.At, r.Reliability, r.Credibility, r.Source,
                        r.Text, r.Area, r.AreaNm, r.BaseId, r.Notice, r.Guess, r.WhenText, r.Warning, r.Place,
                        r.Trait, r.NamedPersonId, r.Submarine, r.LandingStage, r.LandPlan, r.PlotKey,
                        PersonId = known.ContainsKey(r.PersonId) ? r.PersonId : 0
                    }),
                    Reveals = intel.Reveals.Concat(intel.ReportAreas).Select(c => new
                    {
                        c.Kind, c.Position, c.LastSeen, c.Count, c.Identified, c.Source, c.CourseDeg, c.SpeedKnots,
                        c.Stopped, c.FixPosition, c.FixTime, c.SideId, c.Name, c.Convoy, c.DatumFrom,
                        c.DatumBearingDeg, c.DatumInnerNm, c.DatumOuterNm, c.DatumHalfAngleDeg, c.DatumOf, c.ReportBaseId
                    }),
                    RevealCount = intel.Reveals.Count
                }),
                HistorySection(s, reports, include => new
                {
                    s.War, s.Victor, s.VictoryAt, s.EndedBy, s.OverrunWhat, will.Starts, will.Top, will.Hourly,
                    will.TalksOpen, will.Offer, will.OffersMade, will.Dropped,
                    Changes = will.Changes.Select(c => new
                    {
                        c.When, c.SideId, c.Amount, c.After, Cause = c.CauseFor(side), c.Known,
                        Kind = c.SideId == side || c.Known ? c.Kind : default,
                        BaseId = c.SideId == side || c.Known ? c.BaseId : null,
                        Engagement = c.SideId == side || c.Known ? c.Engagement : 0
                    }),
                    s.Log, s.Recap,
                    Service = new { s.Service.Awards, s.Service.Posts, s.Service.Events, s.Service.Battles, s.Service.Won,
                        s.Service.Lost, s.Service.ShipsSunk, s.Service.AircraftDowned, s.Service.ShipsLost,
                        s.Service.AircraftLost, s.Service.Rescued, s.Service.ServiceHours },
                    Officer = s.Player == null ? null : new { s.Player.Name, s.Player.Nation, s.Player.Navy,
                        s.Player.Trait, s.Player.Flaw, s.Player.Background, s.Player.RankFloor, Portrait = SharedPortrait(s, s.Player) },
                    Pages = include ? _reports.Select((r, i) => i == _reports.Count - 1 ? r.Pages : null) : null,
                    Versions = include ? _reports.Select(r => r.Version) : null,
                    Reports = include ? _reports.Select(r => r.Summary) : null
                }),
                Pack(5, new
                {
                    fronts.Started, Events = fronts.ForSide(side), fronts.Tallies,
                    RailCuts = RailTimes(fronts.RailCuts), RailClosed = RailTimes(fronts.RailClosed),
                    Threats = fronts.Threats.Where(t => t.SideId == side),
                    Fronts = fronts.Fronts.Select(f => new { f.Id, f.Open, f.OpenedAt, f.Opener, f.WonBy, f.WonAt, f.LostBy,
                        Sides = f.Sides.Where(p => p.Key == side).ToDictionary(p => p.Key, p => p.Value) }),
                    Beaches = fronts.Beachheads.Where(b => b.SideId == side),
                    HarbourWait = fronts.HarbourWait.TryGetValue(side, out var waitUntil) ? waitUntil : (DateTime?)null,
                    Enemy = enemyMarks, Ours = sim.Fronts.On ? OurBeachheads.Marks(sim, side) : new List<OurBeachMark>()
                }),
                Pack(6, new
                {
                    s.Drawings,
                    Salvos = s.Salvos.Where(m => SalvoView.Known(s, m)).Select(m =>
                    {
                        if (m.SideId == side || !s.Definition.fogOfWar) return m;
                        var seen = m.Sighting;
                        return new Salvo
                        {
                            SideId = m.SideId, Position = seen.Position, Count = seen.Count,
                            Weapon = seen.Identified ? m.Weapon : null, Nation = seen.Identified ? m.Nation : null,
                            Sighting = new Contact { Position = seen.Position, Kind = seen.Kind, Count = seen.Count,
                                LastSeen = seen.LastSeen, Identified = seen.Identified }
                        };
                    })
                })
            };
            int total = _expanded.Sum();
            if (total + (_reports.LastOrDefault()?.InlineBytes ?? 0) > AggregateLimit)
            {
                result[4] = WithoutInlinePage(result[4], out int slimBytes);
                if (slimBytes < 0 || total - _expanded[4] + slimBytes > AggregateLimit)
                    throw new InvalidDataException(MapTransport.TooLarge);
            }
            return result;
        }

        private sealed class News
        {
            public int FeedTold { get; set; }
            public int FeedNotable { get; set; }
            public List<ClockStop> LastStops { get; set; }
            public List<SideMessage> Feed { get; set; }
        }

        private sealed class Facilities
        {
            public bool NewRules { get; set; }
            public bool WingStores { get; set; }
            public bool StocksByClass { get; set; }
            public bool AlliedPortStores { get; set; }
            public bool ConvoyFleets { get; set; }
            public bool AirliftFleets { get; set; }
            public bool DefendersSeeded { get; set; }
            public bool FlowStarted { get; set; }
            public int WeaponsYear { get; set; }
            public int DefendersVersion { get; set; }
            public int Rank { get; set; }
            public DateTime IncomePaidThrough { get; set; }
            public DateTime ProducedThrough { get; set; }
            public DateTime ReplenishedThrough { get; set; }
            public List<IncomeRecord> Income { get; set; }
            public List<BuildOrder> Orders { get; set; }
            public List<GroundUnit> Ground { get; set; }
            public Dictionary<string, List<BaseDefender>> Defenders { get; set; }
            public Dictionary<string, DateTime> Runways { get; set; }
            public Dictionary<string, DateTime> AirliftsDue { get; set; }
            public Dictionary<string, double> Garrisons { get; set; }
            public Dictionary<string, SupplyPriority> Priorities { get; set; }
            public Dictionary<string, BaseStock> Targets { get; set; }
            public Dictionary<string, string> Sources { get; set; }
            public Dictionary<string, string> SourceSides { get; set; }
            public double Tonnage { get; set; }
            public Dictionary<string, LaneDelivery> Deliveries { get; set; }
            public Dictionary<string, SupplyLimits> Limits { get; set; }
            public Dictionary<string, LaneEscort> Escorts { get; set; }
            public Dictionary<string, int> ConvoysBought { get; set; }
            public Dictionary<string, int> AirliftsBought { get; set; }
            public double AirliftTroops { get; set; }
            public List<Consolidation> Consolidating { get; set; }
            public List<WornLift> WornLifts { get; set; }
            public List<EmptyLift> EmptyShips { get; set; }
            public List<AlertLine> AlertLines { get; set; }
        }

        private sealed class Command
        {
            public Dictionary<string, string> FleetBasesKnown { get; set; }
            public Dictionary<string, string> FleetBaseChoices { get; set; }
            public int FleetBasesVersion { get; set; }
            public int NextNodeId { get; set; }
            public int PlayerNodeId { get; set; }
            public bool SectorsBuilt { get; set; }
            public List<string> EscortsSetByPlayer { get; set; }
            public List<CommandNode> Nodes { get; set; }
            public List<CommanderPerson> People { get; set; }
            public List<CommanderEvent> Events { get; set; }
            public List<Replacement> Replacements { get; set; }
            public GroupHelp Help { get; set; }
        }

        private sealed class Intelligence
        {
            public List<LookedAt> Looked { get; set; }
            public DateTime LookedThrough { get; set; }
            public Dictionary<string, DateTime> PortLooked { get; set; }
            public List<LandPlanMark> LandPlans { get; set; }
            public List<Dossier> Dossiers { get; set; }
            public List<CommanderPerson> Contacts { get; set; }
            public Dictionary<string, BaseSighting> Bases { get; set; }
            public int Revision { get; set; }
            public int RevealCount { get; set; }
            public List<IntelReport> Reports { get; set; }
            public List<Contact> Reveals { get; set; }
        }

        private sealed class History
        {
            public ServiceRecord Service { get; set; }
            public PlayerCharacter Officer { get; set; }
            public CampaignRecap Recap { get; set; }
            public List<string> Pages { get; set; }
            public List<string> Versions { get; set; }
            public WarRecord War { get; set; }
            public string Victor { get; set; }
            public string OverrunWhat { get; set; }
            public DateTime VictoryAt { get; set; }
            public WarEndKind EndedBy { get; set; }
            public Dictionary<string, double> Starts { get; set; }
            public double Top { get; set; }
            public Dictionary<string, List<double>> Hourly { get; set; }
            public bool TalksOpen { get; set; }
            public PeaceOffer Offer { get; set; }
            public int OffersMade { get; set; }
            public int Dropped { get; set; }
            public List<WarWillChange> Changes { get; set; }
            public CampaignLog Log { get; set; }
            public List<BattleReport> Reports { get; set; }
        }

        private sealed class Land
        {
            public bool Started { get; set; }
            public Dictionary<string, DateTime> RailCuts { get; set; }
            public Dictionary<string, DateTime> RailClosed { get; set; }
            public List<FrontEvent> Events { get; set; }
            public List<FrontTally> Tallies { get; set; }
            public List<BaseThreat> Threats { get; set; }
            public List<LandFrontState> Fronts { get; set; }
            public List<Beachhead> Beaches { get; set; }
            public DateTime? HarbourWait { get; set; }
            public List<EnemyBeachMark> Enemy { get; set; }
            public List<OurBeachMark> Ours { get; set; }
        }

        private sealed class Markings
        {
            public List<MapDrawing> Drawings { get; set; }
            public List<Salvo> Salvos { get; set; }
        }

        private string[] _received;

        private int[] _sizes = new int[7];
        // Read the already authenticated initial picture before constructing
        // subsystems whose lifetime depends on the rules of the host save.
        internal static bool NewRulesFor(MapFrame frame)
        {
            if (frame.Panels?.Length != 7) throw new InvalidDataException("Missing campaign settings.");
            return Read<Facilities>(frame.Panels[1]).NewRules;
        }

        private const int AggregateLimit = 16 * 1024 * 1024;

        // Validate every changed section before publishing any of them. Unchanged
        // sections still consume their share of the decoded picture budget.
        internal Action Prepare(CampaignSim sim, MapFrame frame, bool repair = false)
        {
            var data = frame.Panels;
            long ticks = frame.Ticks;
            if (data == null || data.Length != _packed.Length) throw new InvalidDataException("Missing campaign panels.");
            var s = sim.State;
            string side = s.PlayerSideId;
            bool Changed(int i) => repair || _received == null || data[i] != _received[i];
            if (!repair && _received != null && data.SequenceEqual(_received)) return null;
            var sizes = new int[data.Length];
            int remaining = AggregateLimit;
            for (int i = 0; i < sizes.Length; i++)
                if (!Changed(i)) { sizes[i] = _sizes[i]; remaining -= sizes[i]; }

            T Section<T>(int i) where T : class
            {
                if (!Changed(i)) return null;
                int before = remaining;
                var item = Read<T>(data[i], ref remaining);
                MapValidation.Collections(item, i switch { 0 => 32768, 2 => 65536, 4 => 32768, 6 => 16384, _ => 100000 });
                if (item is History history)
                {
                    if (history.Reports.Count > SharedReports || history.Pages.Count != history.Reports.Count ||
                        history.Versions.Count != history.Reports.Count ||
                        history.Versions.Any(v => v == null || v.Length != 44 && v != "" && v != "!") ||
                        history.Reports.Any(r => r == null || r.PlayerSideId != side || r.Log != null))
                        throw new InvalidDataException("Invalid campaign history.");
                    foreach (string page in history.Pages)
                        if (page != null && Read<SharedReport>(page, ref remaining) == null)
                            throw new InvalidDataException("Invalid battle report.");
                }
                sizes[i] = before - remaining;
                return item;
            }
            var news = Section<News>(0);
            var f = Section<Facilities>(1);
            if (f != null)
            {
                if (!(f.AirliftTroops >= 0 && f.AirliftTroops <= Airlift.PoolMax))
                    throw new InvalidDataException("Invalid airlift pool.");
                if (f.Consolidating.Count + f.WornLifts.Count + f.EmptyShips.Count != 0)
                {
                    var hulls = new HashSet<int>(frame.Units.Where(u => !u.Airborne).SelectMany(u => u.Hulls).Select(h => h.Id));
                    if (f.Consolidating.Any(c => !hulls.Contains(c.ShipId) || c.BaseId == null || s.Base(c.BaseId) == null) ||
                        f.WornLifts.Any(w => !hulls.Contains(w.ShipId) || w.Strengths.Any(x => !(x >= 0 && x <= 1))) ||
                        f.EmptyShips.Any(e => !hulls.Contains(e.ShipId)))
                        throw new InvalidDataException("Invalid landing force.");
                }
            }
            var c = Section<Command>(2);
            var info = Section<Intelligence>(3);
            var h = Section<History>(4);
            if (h?.Officer != null)
            {
                h.Officer.Portrait = SharedPortrait(s, h.Officer);
                h.Officer.PicturesForCommanders = false;
            }
            var land = Section<Land>(5);
            if (land != null)
            {
                var rail = sim.Fronts.On ? sim.Fronts.Rail : null;
                void CheckRail(Dictionary<string, DateTime> times, double hours)
                {
                    foreach (var item in times)
                        if (rail == null || !rail.IsTarget(rail.IndexOf(item.Key)) ||
                            item.Value.Ticks - ticks > hours * TimeSpan.TicksPerHour)
                            throw new InvalidDataException("Invalid rail status.");
                }
                CheckRail(land.RailCuts, LandRail.CutMaxHours);
                CheckRail(land.RailClosed, LandRail.CutMaxHours + LandRail.ClosedAfterRepairHours);
                if (land.HarbourWait is DateTime until && until.Ticks - ticks > Invasions.HarbourWaitHours * TimeSpan.TicksPerHour)
                    throw new InvalidDataException("Invalid supply harbour wait.");
            }
            var marks = Section<Markings>(6);
            bool drawingsChanged = marks != null && (repair || GuestProjection.Pack(s.Drawings) != GuestProjection.Pack(marks.Drawings));
            if (news != null && news.Feed.Any(m => m.SideId != side) ||
                f != null && f.Orders.Any(o => o.SideId != side) ||
                c != null && (c.Nodes.Select(n => n.Id).Distinct().Count() != c.Nodes.Count ||
                    c.People.Select(p => p.Id).Distinct().Count() != c.People.Count) ||
                info != null && (info.RevealCount < 0 || info.RevealCount > info.Reveals.Count ||
                    info.Dossiers.Select(d => d.PersonId).Distinct().Count() != info.Dossiers.Count))
                throw new InvalidDataException("Inconsistent shared campaign panels.");

            return () =>
            {
                if (Changed(0))
                {
                    Replace(s.Feed, news.Feed);
                    Replace(s.Messages, news.Feed);
                    Replace(s.LastStops, news.LastStops);
                    s.FeedTold = news.FeedTold;
                    s.FeedNotable = news.FeedNotable;
                    // Each player reads messages independently.
                    s.FeedSeen = Math.Min(s.FeedSeen, news.FeedNotable);
                }
                if (Changed(1))
                {
                    s.NewRules = f.NewRules;
                    s.WeaponsYear = f.WeaponsYear;
                    s.StocksByClass = f.StocksByClass;
                    s.WingStores = f.WingStores;
                    s.AlliedPortStores = f.AlliedPortStores;
                    s.ConvoyFleets = f.ConvoyFleets;
                    s.AirliftFleets = f.AirliftFleets;
                    s.Ranks[side] = f.Rank;
                    s.IncomePaidThrough = f.IncomePaidThrough;
                    s.DefendersSeeded = f.DefendersSeeded;
                    s.DefendersVersion = f.DefendersVersion;
                    s.ProducedThrough = f.ProducedThrough;
                    s.ReplenishedThrough = f.ReplenishedThrough;
                    Replace(s.IncomeHistory, f.Income);
                    Replace(s.BuildOrders, f.Orders);
                    Replace(s.GroundUnits, f.Ground);
                    Replace(s.Defenders, f.Defenders);
                    Replace(s.RunwayDamagedUntil, f.Runways);
                    Replace(s.Garrisons, f.Garrisons);
                    Replace(s.SupplyPriorities, f.Priorities);
                    Replace(s.Targets, f.Targets);
                    Replace(s.SupplySources, f.Sources);
                    Replace(s.SupplySourceSides, f.SourceSides);
                    Replace(s.AirliftsDue, f.AirliftsDue);
                    Replace(s.AirliftsBought, f.AirliftsBought);
                    s.AirliftTroops.Clear();
                    s.AirliftTroops[side] = f.AirliftTroops;
                    Replace(s.Consolidating, f.Consolidating);
                    Replace(s.WornLifts, f.WornLifts);
                    Replace(s.Fronts.EmptyShips, f.EmptyShips);
                    Replace(s.ConvoysBought, f.ConvoysBought);
                    Replace(s.AlertLines, f.AlertLines);
                    s.SeaLanes.FlowStarted = f.FlowStarted;
                    s.SeaLanes.Tonnage[side] = f.Tonnage;
                    Replace(s.SeaLanes.Deliveries, f.Deliveries);
                    Replace(s.SeaLanes.Limits, f.Limits);
                    Replace(s.SeaLanes.Escorts, f.Escorts);
                }
                if (Changed(2))
                {
                    var tree = s.Command;
                    s.FleetBasesVersion = c.FleetBasesVersion;
                    Replace(s.FleetBasesKnown, c.FleetBasesKnown);
                    Replace(s.FleetBaseChoices, c.FleetBaseChoices);
                    tree.NextNodeId = c.NextNodeId;
                    tree.PlayerNodeId = c.PlayerNodeId;
                    tree.SectorsBuilt = c.SectorsBuilt;
                    tree.Help = c.Help;
                    tree.ReplaceSharedRoster(c.Nodes, c.People);
                    Replace(tree.EscortsSetByPlayer, c.EscortsSetByPlayer);
                    Replace(tree.Staff.Events, c.Events);
                    Replace(tree.Staff.Replacements, c.Replacements);
                    sim.GuestOrdersRevision++;
                }
                if (Changed(3))
                {
                    var intel = s.IntelOf(side);
                    Replace(intel.Bases, info.Bases);
                    Replace(intel.Reveals, info.Reveals.Take(info.RevealCount));
                    Replace(intel.ReportAreas, info.Reveals.Skip(info.RevealCount));
                    s.IntelReports.Revision = info.Revision;
                    Replace(intel.Looked, info.Looked);
                    intel.LookedThrough = info.LookedThrough;
                    Replace(intel.PortLooked, info.PortLooked);
                    var book = s.IntelReports.Of(side);
                    Replace(book.Reports, info.Reports);
                    Replace(book.LandPlans, info.LandPlans);
                    Replace(book.Dossiers, info.Dossiers.ToDictionary(d => d.PersonId));
                    s.EnemyCommand.Staff.People.Clear();
                    foreach (var person in info.Contacts) s.EnemyCommand.Staff.Add(person);
                    s.EnemyCommand.Posts.Clear();
                }
                if (Changed(4))
                {
                    s.War = h.War;
                    s.Victor = h.Victor;
                    s.VictoryAt = h.VictoryAt;
                    s.EndedBy = h.EndedBy;
                    s.OverrunWhat = h.OverrunWhat;
                    var will = s.WarWill;
                    will.Top = h.Top;
                    will.TalksOpen = h.TalksOpen;
                    will.Offer = h.Offer;
                    will.OffersMade = h.OffersMade;
                    will.Dropped = h.Dropped;
                    Replace(will.Starts, h.Starts);
                    Replace(will.Hourly, h.Hourly);
                    Replace(will.Changes, h.Changes);
                    s.Log = h.Log;
                    s.Recap = h.Recap;
                    s.Service = h.Service;
                    if (h.Officer != null) s.Player = h.Officer;
                    Replace(s.Reports, h.Reports);
                    sim.RemoteSeat?.Reports.Index(h.Reports, h.Versions);
                    sim.ReportPages.Clear();
                    for (int i = 0; i < s.Reports.Count; i++)
                        if (h.Pages[i] != null) sim.ReportPages[s.Reports[i]] = h.Pages[i];
                    // Automatic reports are announced separately. A join must not
                    // reopen the entire report history or reset a guest's read state.
                    foreach (var report in s.Reports) report.Seen = true;
                }
                if (Changed(5))
                {
                    var fronts = s.Fronts;
                    fronts.Started = land.Started;
                    Replace(fronts.Events, land.Events);
                    Replace(fronts.Tallies, land.Tallies);
                    Replace(fronts.Threats, land.Threats);
                    Replace(fronts.Fronts, land.Fronts);
                    Replace(fronts.Beachheads, land.Beaches);
                    fronts.HarbourWait.Clear();
                    if (land.HarbourWait is DateTime wait) fronts.HarbourWait[side] = wait;
                    if (!fronts.RailCuts.SequenceEqual(land.RailCuts) || !fronts.RailClosed.SequenceEqual(land.RailClosed))
                    {
                        Replace(fronts.RailCuts, land.RailCuts);
                        Replace(fronts.RailClosed, land.RailClosed);
                        sim.Fronts.Rail?.SharedCutsChanged();
                    }
                    sim.GuestEnemyBeaches = land.Enemy;
                    sim.GuestBeaches = land.Ours;
                    sim.GuestBeachRevision++;
                }
                if (Changed(6))
                {
                    Replace(s.Salvos, marks.Salvos);
                    if (drawingsChanged)
                    {
                        Replace(s.Drawings, marks.Drawings);
                        sim.GuestDrawingRevision++;
                    }
                }
                _received = (string[])data.Clone();
                _sizes = sizes;
            };
        }
    }
}
