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
        private readonly SharedFronts.Board _frontBoard = new();
        private readonly Dictionary<Salvo, string> _missiles = new();
        private readonly Dictionary<string, Salvo> _displayed = new();

        private List<Salvo> VisibleSalvos(CampaignState state)
        {
            var known = state.Salvos.Where(m => SalvoView.Known(state, m)).ToList();
            if (_missiles.Count > 0)
            {
                var keep = new HashSet<Salvo>(known);
                foreach (var old in _missiles.Keys.Where(s => !keep.Contains(s)).ToArray()) _missiles.Remove(old);
            }
            foreach (var salvo in known)
                if (!_missiles.ContainsKey(salvo)) _missiles[salvo] = Guid.NewGuid().ToString("N");
            return known;
        }

        // A selected missile remains selected through movement, drawings and
        // repair. An expired observation cannot be rebound to a different salvo.
        private void ShowMissiles(CampaignState state, Markings marks)
        {
            var retained = new Dictionary<string, Salvo>(_displayed);
            _displayed.Clear();
            state.Salvos.Clear();
            for (int i = 0; i < marks.Salvos.Count; i++)
            {
                string key = marks.Observations[i];
                Salvo next = marks.Salvos[i];
                if (retained.TryGetValue(key, out var current) && current.SideId == next.SideId && current.Id == next.Id)
                {
                    current.Position = next.Position;
                    current.Nation = next.Nation;
                    current.Count = next.Count;
                    current.Name = next.Name;
                    current.SpeedKnots = next.SpeedKnots;
                    current.Sighting = next.Sighting;
                    current.Weapon = next.Weapon;
                    current.BaseId = next.BaseId;
                    current.RailNodeId = next.RailNodeId;
                    current.SiteOrderId = next.SiteOrderId;
                    current.LaunchedAt = next.LaunchedAt;
                    current.LaunchedFrom = next.LaunchedFrom;
                    current.FlightId = next.FlightId;
                    current.GroupId = next.GroupId;
                    current.UnitIni = next.UnitIni;
                    current.Aircraft = next.Aircraft;
                    current.SquadronId = next.SquadronId;
                    current.CarrierHullId = next.CarrierHullId;
                    current.ByHisCommand = next.ByHisCommand;
                    current.Mission = next.Mission;
                    current.Told = next.Told;
                    Replace(current.Hulls, next.Hulls);
                    Replace(current.Route, next.Route);
                    next = current;
                }
                state.Salvos.Add(next);
                _displayed.Add(key, next);
            }
        }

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
            _frontBoard.Invalidate();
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
                    n.Steering, n.Lost, n.HomePortId, n.NeedsOrders, n.Refitting, n.Doing, n.Reserve, n.Locked, n.Given,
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

        // Only the public hierarchy and identified groups qualify. Resolve
        // a known face by the same evidence as the contact board. Never send
        // an actual enemy mover, flagship, vacancy or hidden assignment.
        private sealed class VisiblePost
        {
            public string Kind, Side, Title, Fleet, Sector, Track;
            public int Person;
        }

        private readonly Dictionary<string, (DateTime Seen, VisiblePost Post)> _observedPosts = new();

        private IEnumerable<VisiblePost> VisiblePosts(CampaignState s, Dictionary<int, Dossier> met,
            Dictionary<int, string> identified)
        {
            var sightings = s.IntelOf(s.PlayerSideId);
            bool fog = s.Definition.fogOfWar;
            // Keep the last public assignment while the contact is held.
            // Losing a hidden post must not signal a disbanding or sinking.
            if (_observedPosts.Count > 0)
            {
                var visible = new HashSet<string>(identified?.Values ?? Enumerable.Empty<string>());
                foreach (var key in _observedPosts.Keys.Where(k => !visible.Contains(k)).ToArray()) _observedPosts.Remove(key);
            }
            foreach (var post in s.EnemyCommand.Posts)
            {
                if (s.IsPlayerSide(post.SideId)) continue;
                bool group = post.Kind == EnemyPost.TaskForceKind;
                string token = null;
                if (group && (identified == null || !identified.TryGetValue(post.MoverId, out token))) continue;
                if (!group && post.Kind != EnemyPost.FleetKind && post.Kind != EnemyPost.SectorKind) continue;
                var contact = group && fog ? ContactMarkers.PlayerContact(s, post.MoverId) : null;
                if (group && fog && (contact == null || !sightings.Sees(post.MoverId, s.Now) ||
                    _observedPosts.TryGetValue(token, out var known) && known.Seen == contact.LastSeen)) continue;
                string title = group && fog ? contact.Name ?? "task force" : post.Title;
                var person = EnemyCommanders.PersonOf(s, post);
                bool named = person != null && met.TryGetValue(person.Id, out var record) &&
                    (record.Post == title || group && record.PostMoverId == post.MoverId);
                var row = new VisiblePost { Kind = post.Kind, Side = post.SideId, Title = title, Track = token,
                    Fleet = group ? null : post.FleetId, Sector = group ? null : post.SectorId, Person = named ? person.Id : 0 };
                if (group && fog) _observedPosts[token] = (contact.LastSeen, row);
                else yield return row;
            }
            if (!fog) yield break;
            // A report can identify a commander without moving the contact.
            // On rejoin use evidence tied to this track, never today's hidden post.
            if (identified != null && met.Count > 0)
            {
                foreach (var d in met.Values)
                {
                    if (d.PostMoverId == 0 || !identified.TryGetValue(d.PostMoverId, out var track)) continue;
                    var contact = ContactMarkers.PlayerContact(s, d.PostMoverId);
                    if (contact == null || contact.Kind == ContactKind.Air || !contact.Identified ||
                        contact.SideId == null || s.EnemyCommand.Staff.Person(d.PersonId) is not CommanderPerson knownPerson ||
                        knownPerson.Status is CommanderStatus.Lost or CommanderStatus.Captured) continue;
                    if (!_observedPosts.TryGetValue(track, out var prior))
                    {
                        if (sightings.Sees(d.PostMoverId, s.Now)) continue;
                        prior = (contact.LastSeen, new VisiblePost { Kind = EnemyPost.TaskForceKind, Track = track,
                            Side = contact.SideId, Title = contact.Name ?? "task force" });
                        _observedPosts[track] = prior;
                    }
                    if (prior.Post.Person != 0 && met.TryGetValue(prior.Post.Person, out var old) &&
                        old.LearntAt >= d.LearntAt) continue;
                    if (d.LearntAt >= prior.Seen || !sightings.Sees(d.PostMoverId, s.Now))
                        prior.Post.Person = d.PersonId;
                }
            }
            foreach (var remembered in _observedPosts.Values)
            {
                var row = remembered.Post;
                if (row.Person != 0 && (!met.ContainsKey(row.Person) ||
                    s.EnemyCommand.Staff.Person(row.Person)?.Status is CommanderStatus.Lost or CommanderStatus.Captured))
                    row.Person = 0;
                yield return row;
            }
        }

        private readonly Dictionary<Contact, string> _revealIds = new();
        private readonly Dictionary<string, long> _revealSerials = new();

        private List<Contact> PublicAreas(SideIntel intel)
        {
            var areas = intel.Reveals.Concat(intel.ReportAreas).ToList();
            if (_revealIds.Count > 0)
            {
                var current = new HashSet<Contact>(areas);
                foreach (var c in _revealIds.Keys.Where(c => !current.Contains(c)).ToArray()) _revealIds.Remove(c);
            }
            foreach (var c in areas) if (!_revealIds.ContainsKey(c)) _revealIds[c] = Guid.NewGuid().ToString("N");
            return areas;
        }

        private static Dictionary<string, Invasions.PublicForces> Surveys(CampaignSim sim, string side)
        {
            var result = new Dictionary<string, Invasions.PublicForces>();
            var state = sim.State;
            if (state.Definition.fogOfWar) return result;
            foreach (var b in state.Definition.bases)
            {
                if (state.OwnerOf(b.id) is not string holder || holder == side) continue;
                var survey = sim.Invasions.Survey(b);
                result[b.id] = new Invasions.PublicForces
                {
                    Holder = holder, Ships = survey.ShipsInPort, Aircraft = survey.Aircraft,
                    Batteries = survey.Batteries, Sams = survey.SamSites, Radars = survey.Radars, Ground = survey.GroundUnits
                };
            }
            return result;
        }

        private static Dictionary<string, string> StrikeReports(CampaignState state)
        {
            var result = new Dictionary<string, string>();
            if (!state.RunwayDamagedUntil.Values.Any(t => t > state.Now) && state.SeaLanes.DepotDamage.Count == 0)
                return result;
            foreach (var b in state.Definition.bases)
            {
                string holder = state.OwnerOf(b.id);
                if (holder == null || holder == state.PlayerSideId) continue;
                string line = IntelBoard.StrikeReport(state, b);
                if (line.Length != 0) result.Add(b.id, line);
            }
            return result;
        }

        private static CommanderPost[] KnownLoss(CommanderPerson p, Dossier d)
        {
            if (p.Status != CommanderStatus.Lost) return Array.Empty<CommanderPost>();
            var loss = IntelBoard.LostPostOf(p, d);
            return new[] { new CommanderPost { To = loss.When, Ended = "lost with " + loss.Ship,
                SunkBy = loss.By, SunkWhere = loss.Where } };
        }

        public string[] Capture(CampaignSim sim, List<(Geo.GeoPoint At, double Nm)> recce = null,
            Dictionary<int, string> identified = null)
        {
            var s = sim.State;
            string side = s.PlayerSideId;
            var lanes = s.SeaLanes;
            var will = s.WarWill;
            bool Ours(string id) => id != null && s.OwnerOf(id) == side;
            Dictionary<string,T> Bases<T>(Dictionary<string,T> values) =>
                values.Where(p => Ours(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            var intel = s.IntelOf(side);
            var salvos = VisibleSalvos(s);
            var areas = PublicAreas(intel);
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
                    // Stop is transient on SideMessage and not part of a campaign save.
                    Stops = s.Feed.Where(m => m.SideId == side).Select(m => m.Stop),
                    Feed = s.Feed.Where(m => m.SideId == side).Select(m => new
                    {
                        m.SideId, m.At, m.Text, m.Kind, m.Level, m.Where, MoverId = Visible(m.MoverId),
                        m.Raid, m.FlightReady, m.BaseId, m.Engagement, m.From, m.IntelWarning, m.IntelReport
                    })
                }),
                Pack(1, new
                {
                    s.NewRules, LandEnabled = sim.Fronts.On, s.WeaponsYear, s.WingStores, s.StocksByClass, s.AlliedPortStores,
                    s.ConvoyFleets, s.AirliftFleets, s.IncomePaidThrough, s.DefendersVersion, s.DefendersSeeded,
                    Rank = s.Ranks.TryGetValue(side, out int rank) ? rank : 0,
                    Income = s.IncomeHistory.Where(i => i.SideId == side),
                    Orders = s.BuildOrders.Where(b => b.SideId == side),
                    Ground = s.GroundUnits.Where(g => g.SideId == side),
                    Losses = s.LandUnitsLost.Where(l => l.Until > s.Now && Ours(l.BaseId)),
                    Countdowns = sim.Invasions.MapCountdowns(),
                    Defenders = Bases(s.Defenders), Runways = Bases(s.RunwayDamagedUntil),
                    Garrisons = Bases(s.Garrisons), Priorities = Bases(s.SupplyPriorities), Targets = Bases(s.Targets),
                    Sources = Bases(s.SupplySources), SourceSides = Bases(s.SupplySourceSides),
                    s.ProducedThrough, s.ReplenishedThrough,
                    Tonnage = lanes.TonnageOf(side), lanes.FlowStarted,
                    // Lane records are keyed by origin and destination, not
                    // by a single base. Never seed the guest's own timetable.
                    Deliveries = lanes.Deliveries.Where(p => sim.Lanes.Network.Lane(p.Key)?.SideId == side)
                        .ToDictionary(p => p.Key, p => p.Value),
                    SourceChanged = lanes.SourceChanged.Where(p => Ours(p.Key)).ToDictionary(p => p.Key, p => p.Value),
                    SourceChangedTo = lanes.SourceChangedTo.Where(p => Ours(p.Key) && lanes.SourceChanged.ContainsKey(p.Key))
                        .ToDictionary(p => p.Key, p => p.Value),
                    Damage = lanes.DepotDamage.Where(p => Ours(p.Key) && p.Value.SideId == side)
                        .ToDictionary(p => p.Key, p => p.Value),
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
                    intel.Bases, intel.Looked, intel.LookedThrough, intel.PortLooked, Surveys = Surveys(sim, side),
                    Strikes = StrikeReports(s),
                    LandPlans = book?.LandPlans ?? new List<LandPlanMark>(),
                    Dossiers = known.Values.Select(d => new
                    {
                        d.PersonId, d.MetAt, d.MetHow, d.Post, d.Rank, d.PostAt, d.Battles, d.HisLosses, d.OurLosses,
                        Traits = d.Traits.Select(t => new { t.Trait, t.Source, t.Grade, t.At })
                    }),
                    Contacts = s.EnemyCommand.Staff.People.Where(p => known.ContainsKey(p.Id))
                        .Select(p => new { p.Id, p.Navy, p.First, p.Last, p.FamilyFirst,
                            Status = p.Status is CommanderStatus.Lost or CommanderStatus.Captured ? p.Status : CommanderStatus.Active,
                            Career = KnownLoss(p, known[p.Id]) }),
                    Unknown = known.ToDictionary(d => d.Key, d => IntelReports.UnknownTraits(s.EnemyCommand.Staff.Person(d.Key), d.Value)),
                    Posts = VisiblePosts(s, known, identified),
                    Reports = (book?.Reports ?? new List<IntelReport>()).Where(r => r.SideId == side).Select(r => new
                    {
                        r.Id, r.SideId, r.AboutSideId, r.Kind, r.At, r.Reliability, r.Credibility, r.Source,
                        r.Text, r.Area, r.AreaNm, r.BaseId, r.Notice, r.WhenText, r.Warning, r.Place,
                        r.Trait, r.NamedPersonId, r.Submarine, r.LandingStage, r.LandPlan, r.PlotKey,
                        PersonId = known.ContainsKey(r.PersonId) ? r.PersonId : 0
                    }),
                    RevealKeys = areas.Select(c => _revealIds[c]),
                    Reveals = areas.Select(c => new
                    {
                        c.Kind, c.Position, c.LastSeen, c.Count, c.Identified, c.Source, c.CourseDeg, c.SpeedKnots,
                        c.Stopped, c.SideId, c.Name, c.Convoy, c.DatumFrom,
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
                    Losses = include ? _reports.Select(r => new[] { r.Source.Player?.Lost.Count ?? 0, r.Source.Enemy?.Lost.Count ?? 0 }) : null,
                    Reports = include ? _reports.Select(r => r.Summary) : null
                }),
                Pack(5, new
                {
                    fronts.Started, Events = fronts.ForSide(side), fronts.Tallies,
                    Display = SharedFronts.Capture(sim, _frontBoard),
                    RailCuts = RailTimes(fronts.RailCuts), RailClosed = RailTimes(fronts.RailClosed),
                    Threats = fronts.Threats.Where(t => t.SideId == side),
                    Fronts = fronts.Fronts.Select(f => new { f.Id, f.Open, f.OpenedAt, f.Opener, f.WonBy, f.WonAt, f.LostBy,
                        Sides = f.Sides.Where(p => p.Key == side).ToDictionary(p => p.Key, p => p.Value) }),
                    Beaches = fronts.Beachheads.Where(b => b.SideId == side),
                    Passengers = s.TaskForces.Where(t => t.SideId == side && t.AtSea && SeaPlates.Carries(t))
                        .ToDictionary(t => t.Id, t => SeaPlates.Of(s, sim.Fronts, t)),
                    HarbourWait = fronts.HarbourWait.TryGetValue(side, out var waitUntil) ? waitUntil : (DateTime?)null,
                    Enemy = enemyMarks, Ours = sim.Fronts.On ? OurBeachheads.Marks(sim, side) : new List<OurBeachMark>()
                }),
                Pack(6, new
                {
                    s.Drawings,
                    // Reuse the host's warning and sighting rules. A flash needs
                    // only the public wording and where a click should centre.
                    Inbound = s.RaidsWarned.Count == 0 && salvos.Count == 0 ? Array.Empty<TopBarView.Inbound>() :
                        TopBarView.InboundNow(s, sim.Catalog).Select(i => new TopBarView.Inbound { Text = i.Text, Where = i.Where }).ToArray(),
                    Observations = salvos.Select(m => _missiles[m]),
                    Salvos = salvos.Select(m =>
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
            public List<FastForwardStop> Stops { get; set; }
        }

        private sealed class Facilities
        {
            public bool NewRules { get; set; }
            public bool LandEnabled { get; set; }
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
            public List<LandUnitLoss> Losses { get; set; }
            public List<Invasions.Countdown> Countdowns { get; set; }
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
            public Dictionary<string, DateTime> SourceChanged { get; set; }
            public Dictionary<string, string> SourceChangedTo { get; set; }
            public Dictionary<string, DepotDamage> Damage { get; set; }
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
            public Dictionary<int, int> Unknown { get; set; }
            public Dictionary<string, string> Strikes { get; set; }
            public List<VisiblePost> Posts { get; set; }
            public Dictionary<string, BaseSighting> Bases { get; set; }
            public Dictionary<string, Invasions.PublicForces> Surveys { get; set; }
            public List<string> RevealKeys { get; set; }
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
            public List<int[]> Losses { get; set; }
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
            public SharedFronts Display { get; set; }
            public Dictionary<string, DateTime> RailCuts { get; set; }
            public Dictionary<string, DateTime> RailClosed { get; set; }
            public List<FrontEvent> Events { get; set; }
            public List<FrontTally> Tallies { get; set; }
            public List<BaseThreat> Threats { get; set; }
            public List<LandFrontState> Fronts { get; set; }
            public List<Beachhead> Beaches { get; set; }
            public Dictionary<int, List<SeaPlates.Aboard>> Passengers { get; set; }
            public DateTime? HarbourWait { get; set; }
            public List<EnemyBeachMark> Enemy { get; set; }
            public List<OurBeachMark> Ours { get; set; }
        }

        private sealed class Markings
        {
            public List<TopBarView.Inbound> Inbound { get; set; }
            public List<MapDrawing> Drawings { get; set; }
            public List<Salvo> Salvos { get; set; }
            public List<string> Observations { get; set; }
        }

        private string[] _received;
        private string _validatedFront;
        private VisiblePost[] _posted = Array.Empty<VisiblePost>();
        private int[] _passengers = Array.Empty<int>();
        private readonly Dictionary<string, string> _identifiedTracks = new(StringComparer.Ordinal);

        private static void CheckLandings(MapFrame frame, List<LandUnitLoss> losses, List<Invasions.Countdown> holds)
        {
            if (losses == null || holds == null) throw new InvalidDataException("Missing landing display.");
            if (losses.Count == 0 && holds.Count == 0) return;
            if (holds.Count > 16384 || losses.Count > 32768)
                throw new InvalidDataException("Too many landing updates.");
            var owners = frame.Bases.ToDictionary(b => b.Id, b => b.Friendly);
            foreach (var loss in losses)
                if (!owners.TryGetValue(loss.BaseId, out bool ours) || !ours || string.IsNullOrEmpty(loss.UnitIni) ||
                    loss.UnitIni.Length > 256 || loss.Until.Ticks <= frame.Ticks ||
                    loss.Until.Ticks - frame.Ticks > Invasions.LandLossHours * TimeSpan.TicksPerHour)
                    throw new InvalidDataException("Invalid garrison loss.");
            if (holds.Count == 0) return;
            var groups = new HashSet<int>(frame.Units.Where(u => !u.Airborne && u.Port == null).Select(u => u.Id));
            var seen = new HashSet<(string Place, int Group)>();
            foreach (var item in holds)
                if (!owners.TryGetValue(item.Base, out bool friendly) || !seen.Add((item.Base, item.Group)) ||
                    (item.Group == 0 ? !friendly : !groups.Contains(item.Group)) ||
                    item.Since.HasValue == item.Ashore.HasValue || item.Since?.Ticks > frame.Ticks ||
                    item.Ashore is DateTime at && (item.Group == 0 || item.Paused || at.Ticks <= frame.Ticks ||
                        at.Ticks - frame.Ticks > Invasions.InvadeHours * TimeSpan.TicksPerHour))
                    throw new InvalidDataException("Invalid landing countdown.");
        }

        private void CheckSightings(MapFrame frame, IEnumerable<VisiblePost> posts,
            Dictionary<string, Invasions.PublicForces> surveys, Dictionary<string, string> strikes)
        {
            if (strikes.Count != 0)
            {
                int found = 0;
                foreach (var b in frame.Bases)
                    if (strikes.TryGetValue(b.Id, out string report))
                    {
                        if (b.Friendly || b.Owner == null || string.IsNullOrEmpty(report) || report.Length > 1024)
                            throw new InvalidDataException("Invalid strike report.");
                        found++;
                    }
                if (found != strikes.Count) throw new InvalidDataException("Unexpected strike target.");
            }
            _identifiedTracks.Clear();
            foreach (var t in frame.Tracks)
                if (t.Identified && t.Outer == 0 && t.Kind != ContactKind.Air) _identifiedTracks.Add(t.Key, t.Side);
            foreach (var post in posts)
                if (post.Track != null && (!_identifiedTracks.TryGetValue(post.Track, out var side) ||
                    side != post.Side || !_identifiedTracks.Remove(post.Track)))
                    throw new InvalidDataException("Invalid command sighting.");
            if (frame.FogOfWar)
            {
                if (surveys.Count != 0) throw new InvalidDataException("Unexpected base survey.");
                return;
            }
            int count = 0;
            foreach (var b in frame.Bases)
            {
                if (b.Owner == null || b.Friendly) continue;
                if (!surveys.TryGetValue(b.Id, out var at) || at == null || at.Holder != b.Owner)
                    throw new InvalidDataException("Incorrect survey owner.");
                count++;
            }
            if (count != surveys.Count) throw new InvalidDataException("Unexpected base survey.");
        }

        private static void CheckAssignments(SharedFronts display, IEnumerable<int> passengers,
            HashSet<int> carriers, IReadOnlyList<FrontSupport> supports)
        {
            foreach (int id in passengers)
                if (!carriers.Contains(id)) throw new InvalidDataException("Invalid troop convoy.");
            if (display.Counting.Count == 0) return;
            var assigned = new HashSet<int>();
            foreach (var support in supports)
                if (support == null || !assigned.Add(support.Id)) throw new InvalidDataException("Invalid support flight.");
            if (!display.Counting.IsSubsetOf(assigned)) throw new InvalidDataException("Unknown support flight.");
        }

        private int[] _sizes = new int[7];
        // Read the already authenticated initial picture before constructing
        // subsystems whose lifetime depends on the rules of the host save.
        private static Facilities Settings(MapFrame frame)
        {
            if (frame?.Panels?.Length != 7) throw new InvalidDataException("Missing campaign settings.");
            return Read<Facilities>(frame.Panels[1]) ?? throw new InvalidDataException("Invalid campaign settings.");
        }

        internal static bool NewRulesFor(MapFrame frame) => Settings(frame).NewRules;

        internal static CampaignState GuestState(Data.CampaignDefinition definition, Data.IUnitCatalog catalog, MapFrame frame)
        {
            var settings = Settings(frame);
            if (definition.Id != frame.Campaign || !frame.GroupSeed.HasValue || !frame.Difficulty.HasValue)
                throw new InvalidDataException("Incorrect campaign settings.");
            var state = StateFactory.Create(definition, catalog, new StartOptions
            {
                PlayerSideId = frame.Side, Mode = CampaignMode.TheatreCommander, NewRules = settings.NewRules,
                GroupSeed = frame.GroupSeed.Value, Difficulty = frame.Difficulty.Value
            });
            // Some supported saves use the modern political rules but predate
            // the land war. Construct inactive front subsystems from the outset.
            if (!settings.LandEnabled) state.Fronts = new FrontState();
            return state;
        }

        private const int AggregateLimit = 16 * 1024 * 1024;

        // Validate every changed section before publishing any of them. Unchanged
        // sections still consume their share of the decoded picture budget.
        internal Action Prepare(CampaignSim sim, MapFrame frame, bool repair,
            IReadOnlyDictionary<string, int> visible, List<MapLayers.Lane> routes, HashSet<int> carriers,
            IReadOnlyList<FrontSupport> supports)
        {
            var data = frame.Panels;
            long ticks = frame.Ticks;
            if (data == null || data.Length != _packed.Length) throw new InvalidDataException("Missing campaign panels.");
            var s = sim.State;
            string side = s.PlayerSideId;
            bool Changed(int i) => repair || _received == null || data[i] != _received[i];
            // A reused panel may depend on movers or owners replaced by a
            // different delta. Validate those links against this candidate.
            if (!Changed(1)) CheckLandings(frame, s.LandUnitsLost, sim.Invasions.DisplayedHolds);
            if (!Changed(3) && (_posted.Length != 0 || !frame.FogOfWar || sim.GuestStrikeReports.Count != 0))
                CheckSightings(frame, _posted, sim.Invasions.DisplayedBases, sim.GuestStrikeReports);
            if (!Changed(5))
            {
                CheckAssignments(sim.GuestFronts, _passengers, carriers, supports);
                if (_validatedFront != frame.FrontHash) sim.GuestFronts.Validate(sim, frame);
            }
            if (!repair && _received != null && data.SequenceEqual(_received))
            {
                if (_validatedFront == frame.FrontHash) return null;
                return () => _validatedFront = frame.FrontHash;
            }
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
                        history.Versions.Count != history.Reports.Count || history.Losses.Count != history.Reports.Count ||
                        history.Losses.Any(pair => pair.Length != 2 || pair[0] is < 0 or > 1000000 || pair[1] is < 0 or > 1000000) ||
                        history.Versions.Any(v => v == null || v.Length != 44 && v != "" && v != "!") ||
                        history.Reports.Any(r => r == null || r.PlayerSideId != side || r.Log != null))
                        throw new InvalidDataException("Invalid campaign history.");
                    for (int j = 0; j < history.Reports.Count; ++j)
                    {
                        var report = history.Reports[j];
                        var pair = history.Losses[j];
                        if (report.Player != null) report.Player.ListedLosses = pair[0];
                        if (report.Enemy != null) report.Enemy.ListedLosses = pair[1];
                    }
                    foreach (string page in history.Pages)
                        if (page != null && Read<SharedReport>(page, ref remaining) == null)
                            throw new InvalidDataException("Invalid battle report.");
                }
                sizes[i] = before - remaining;
                return item;
            }
            var news = Section<News>(0);
            var f = Section<Facilities>(1);
            if (f != null && f.LandEnabled != sim.Fronts.On)
                throw new InvalidDataException("Land campaign compatibility mismatch.");
            if (f != null)
            {
                CheckLandings(frame, f.Losses, f.Countdowns);
                var friendly = new HashSet<string>(frame.Bases.Where(b => b.Friendly).Select(b => b.Id));
                var scheduled = routes == null ? null :
                    new HashSet<string>(routes.Where(l => l.Side == side).Select(l => l.From + ">" + l.To));
                bool OurLane(string key) => scheduled?.Contains(key) ?? (sim.Lanes.Network.Lane(key)?.SideId == side);
                if (f.Deliveries.Any(p => !OurLane(p.Key) || p.Value == null || p.Value.Count < 0 ||
                        p.Value.Recent.Count > LaneDelivery.RecentKept || p.Value.Recent.Any(r => r == null ||
                            !MapValidation.Finite(r.LoadedT) || !MapValidation.Finite(r.ArrivedT) ||
                            !(r.LoadedT >= r.ArrivedT && r.ArrivedT >= 0 && r.Quality >= 0 && r.Quality <= 100))) ||
                    f.SourceChanged.Any(p => !friendly.Contains(p.Key) ||
                        p.Value > DateTime.MaxValue.AddHours(-LaneFlow.FirstDeliveryHours)) ||
                    f.SourceChangedTo.Any(p => !f.SourceChanged.ContainsKey(p.Key) || p.Value == null || s.Base(p.Value) == null) ||
                    f.Damage.Any(p => !friendly.Contains(p.Key) || p.Value?.SideId != side || p.Value.Until.Count > DepotStrikes.MostStrikes))
                    throw new InvalidDataException("Invalid supply lane records.");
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
            if (info != null)
            {
                if (info.Surveys.Count > frame.Bases.Count ||
                    info.Surveys.Any(entry => entry.Value == null || entry.Value.Ships < 0 || entry.Value.Aircraft < 0 ||
                        entry.Value.Batteries < 0 || entry.Value.Sams < 0 || entry.Value.Radars < 0 || entry.Value.Ground < 0))
                    throw new InvalidDataException("Invalid port counts.");
                var met = new HashSet<int>(info.Dossiers.Select(d => d.PersonId));
                CheckSightings(frame, info.Posts, info.Surveys, info.Strikes);
                static bool Point(Geo.GeoPoint point) => MapValidation.Coordinate(point.Lat, point.Lon);
                if (info.LandPlans.Count > 4096 || info.LandPlans.Any(mark =>
                    mark.Arms == null || mark.Arms.Count is < 1 or > 2 || !Enum.IsDefined(typeof(LandPlanKind), mark.Kind) ||
                    !Point(mark.Target) || mark.Arms.Any(arm => arm == null || !Point(arm.From) || !Point(arm.To))))
                    throw new InvalidDataException("Invalid reported land plan.");
                if (info.RevealKeys.Count != info.Reveals.Count || info.RevealKeys.Any(k => !Guid.TryParseExact(k, "N", out _)) ||
                    info.RevealKeys.Distinct().Count() != info.Reveals.Count ||
                    info.Reveals.Any(r => r.FixTime != default || r.MoverId != 0 || r.DatumSensorId != 0) ||
                    info.Contacts.Any(p => !met.Contains(p.Id) || p.Career.Count > 1) ||
                    info.Contacts.Select(p => p.Id).Distinct().Count() != info.Contacts.Count ||
                    info.Unknown.Count != met.Count || info.Unknown.Any(k => !met.Contains(k.Key) || k.Value < 0 || k.Value > 256) ||
                    info.Posts.Count > 32768 || info.Posts.Any(p => p == null || p.Side == side ||
                        p.Person != 0 && !met.Contains(p.Person) || (p.Kind == EnemyPost.TaskForceKind
                            ? p.Track == null || p.Fleet != null || p.Sector != null
                            : p.Track != null || p.Kind != EnemyPost.FleetKind && p.Kind != EnemyPost.SectorKind)) ||
                    info.Reports.Any(r => r.SideId != side || r.Wrong || r.Guess || r.Vague || r.MoverId != 0))
                    throw new InvalidDataException("Invalid shared intelligence.");
                foreach (var dossier in info.Dossiers) dossier.DisplayUnknown = info.Unknown[dossier.PersonId];
            }
            var h = Section<History>(4);
            if (h?.Officer != null)
            {
                h.Officer.Portrait = SharedPortrait(s, h.Officer);
                h.Officer.PicturesForCommanders = false;
            }
            var land = Section<Land>(5);
            if (land != null)
            {
                if (land.Display == null) throw new InvalidDataException("Missing land display.");
                land.Display.Validate(sim, frame);
                CheckAssignments(land.Display, land.Passengers.Keys, carriers, supports);
                if (land.Enemy.Any(m => m == null || m.Key != "e:" + m.CellId || sim.Fronts.Map?.Cell(m.CellId) == null ||
                    !MapValidation.Coordinate(m.At.Lat, m.At.Lon) || m.State != EnemyBeachState.Battle &&
                    (string.IsNullOrEmpty(m.Ashore) || m.SupplyPercent is < 0 or > 100 ||
                     m.State == EnemyBeachState.Unloading && m.Unloads == null ||
                     m.Aim != null && s.Base(m.Aim) == null ||
                     (m.State == EnemyBeachState.Established || m.SupplyFrom != null) &&
                     (m.SupplyFrom == null || s.Base(m.SupplyFrom) == null))))
                    throw new InvalidDataException("Invalid reported beachhead.");
                var rail = sim.Fronts.On ? sim.Fronts.Rail : null;
                void CheckRail(Dictionary<string, DateTime> times, double hours)
                {
                    foreach (var item in times)
                        if (rail == null || !rail.IsTarget(rail.IndexOf(item.Key)) ||
                            item.Value.Ticks - ticks > hours * TimeSpan.TicksPerHour)
                            throw new InvalidDataException("Invalid rail status.");
                }
                if (land.Passengers.Count > frame.Units.Count || land.Passengers.Any(p =>
                        p.Value == null || p.Value.Count > 4096 ||
                        p.Value.Any(a => a == null || !(a.Strength >= -1 && a.Strength <= 100 &&
                            a.Organisation >= -1 && a.Organisation <= 100))))
                    throw new InvalidDataException("Invalid convoy passengers.");
                CheckRail(land.RailCuts, LandRail.CutMaxHours);
                CheckRail(land.RailClosed, LandRail.CutMaxHours + LandRail.ClosedAfterRepairHours);
                if (land.HarbourWait is DateTime until && until.Ticks - ticks > Invasions.HarbourWaitHours * TimeSpan.TicksPerHour)
                    throw new InvalidDataException("Invalid supply harbour wait.");
            }
            var marks = Section<Markings>(6);
            if (marks != null && (marks.Inbound.Count > 4096 || marks.Inbound.Any(i => string.IsNullOrEmpty(i.Text) ||
                i.Text.Length > 2048 || i.Hours != 0 || !MapValidation.Coordinate(i.Where.Lat, i.Where.Lon))))
                throw new InvalidDataException("Invalid inbound warning.");
            if (marks != null && (marks.Observations.Count != marks.Salvos.Count || marks.Salvos.Count > 16384 ||
                marks.Observations.Any(key => !Guid.TryParseExact(key, "N", out _)) ||
                marks.Observations.Distinct().Count() != marks.Salvos.Count ||
                marks.Salvos.Any(m => m == null || !MapValidation.Coordinate(m.Position.Lat, m.Position.Lon) ||
                    m.Count < 0 || frame.FogOfWar && m.SideId != side &&
                    (m.Sighting == null || m.Sighting.Position.Lat != m.Position.Lat || m.Sighting.Position.Lon != m.Position.Lon ||
                     m.Count != m.Sighting.Count || m.Sighting.MoverId != 0 || m.Sighting.Units.Count != 0 ||
                     m.Told || m.ByHisCommand || m.Sighting.Name != null || m.Sighting.Nation != null ||
                     m.Sighting.SideId != null || m.Sighting.Source != null || m.Sighting.CourseDeg != null ||
                     m.Sighting.SpeedKnots != 0 || m.Sighting.Convoy || m.Sighting.Stopped || m.Sighting.FixTime != default ||
                     !m.Sighting.FixPosition.Equals(default(Geo.GeoPoint)) || !m.Sighting.DatumFrom.Equals(default(Geo.GeoPoint)) ||
                     m.Sighting.DatumSensorId != 0 || m.Sighting.DatumBearingDeg != 0 || m.Sighting.DatumOf != default ||
                     m.Sighting.DatumHalfAngleDeg != 0 || m.Sighting.DatumOuterNm != 0 || m.Sighting.DatumInnerNm != 0 ||
                     m.Sighting.ReportBaseId != null ||
                     m.Name != null || m.Mission != null || m.RailNodeId != null || m.SiteOrderId != 0 ||
                     m.LaunchedAt != default || m.LaunchedFrom.Lat != 0 || m.LaunchedFrom.Lon != 0 || m.SpeedKnots != 0 ||
                     m.Aircraft != 0 || m.UnitIni != null || m.Id != 0 || m.BaseId != null || m.GroupId != 0 || m.Hulls.Count != 0 ||
                     m.FlightId != 0 || m.SquadronId != 0 || m.CarrierHullId != 0 || m.Route.Count != 0 ||
                     !m.Sighting.Identified && (m.Weapon != null || m.Nation != null)))))
                throw new InvalidDataException("Invalid missile observations.");
            bool drawingsChanged = marks != null && (repair || GuestProjection.Pack(s.Drawings) != GuestProjection.Pack(marks.Drawings));
            if (news != null && (news.Feed.Count > CampaignState.FeedSize || news.Feed.Any(m => m.SideId != side) ||
                news.Stops.Count != news.Feed.Count || news.Stops.Any(stop => !Enum.IsDefined(typeof(FastForwardStop), stop))) ||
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
                    // Messages are ordered by FeedTold, even for two identical
                    // lines on the same tick. Reuse only unchanged public rows.
                    for (int i = 0; i < news.Feed.Count; i++)
                    {
                        var m = news.Feed[i];
                        m.Stop = news.Stops[i];
                        m.SharedSequence = (long)news.FeedTold - news.Feed.Count + i;
                        long prior = m.SharedSequence - s.FeedTold + s.Feed.Count;
                        if (_received == null || prior < 0 || prior >= s.Feed.Count) continue;
                        var old = s.Feed[(int)prior];
                        if (old.SharedSequence == m.SharedSequence && old.At == m.At && old.Kind == m.Kind &&
                            old.Text == m.Text && old.Level == m.Level && old.SideId == m.SideId && old.Stop == m.Stop &&
                            Nullable.Equals(old.Where, m.Where) && old.MoverId == m.MoverId && old.BaseId == m.BaseId &&
                            old.From == m.From && old.Engagement == m.Engagement && old.IntelReport == m.IntelReport &&
                            old.Raid == m.Raid && old.FlightReady == m.FlightReady && old.IntelWarning == m.IntelWarning)
                            news.Feed[i] = old;
                    }
                    sim.GuestFeedRevision++;
                    Replace(s.Feed, news.Feed);
                    Replace(s.Messages, news.Feed);
                    Replace(s.LastStops, news.LastStops);
                    s.FeedTold = news.FeedTold;
                    s.FeedNotable = news.FeedNotable;
                    // Each player reads messages independently.
                    s.FeedSeen = sim.RemoteSeat?.ReadCount(s.FeedSeen, news.FeedNotable) ??
                        Math.Min(s.FeedSeen, news.FeedNotable);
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
                    if (s.LandUnitsLost.Count != 0 || f.Losses.Count != 0) sim.GuestLossRevision++;
                    Replace(s.LandUnitsLost, f.Losses);
                    sim.Invasions.DisplayedHolds = f.Countdowns;
                    s.HoldsPaused.Clear();
                    s.AshoreWaits.Clear();
                    foreach (var item in f.Countdowns)
                    {
                        if (item.Group == 0) continue;
                        string key = Invasions.ApproachKey(item.Group, item.Base);
                        if (item.Paused) s.HoldsPaused.Add(key);
                        if (item.Ashore is DateTime at) s.AshoreWaits[key] = new AshoreWait { At = at };
                    }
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
                    Replace(s.SeaLanes.SourceChanged, f.SourceChanged);
                    Replace(s.SeaLanes.SourceChangedTo, f.SourceChangedTo);
                    Replace(s.SeaLanes.DepotDamage, f.Damage);
                    sim.Flow.Displayed();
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
                    sim.Invasions.DisplayedBases = info.Surveys;
                    sim.GuestStrikeReports = info.Strikes;
                    _posted = info.Posts.Where(p => p.Track != null).ToArray();
                    for (int i = 0; i < info.RevealKeys.Count; i++)
                        if (_revealSerials.TryGetValue(info.RevealKeys[i], out long serial)) info.Reveals[i].Track = serial;
                    _revealSerials.Clear();
                    for (int i = 0; i < info.RevealKeys.Count; i++) _revealSerials[info.RevealKeys[i]] = info.Reveals[i].Track;
                    Replace(intel.Reveals, info.Reveals.Take(info.RevealCount));
                    Replace(intel.ReportAreas, info.Reveals.Skip(info.RevealCount));
                    // A private enemy staff change is not a public intelligence event.
                    s.IntelReports.Revision++;
                    sim.GuestIntelRevision++;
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
                    foreach (var post in info.Posts)
                    {
                        int group = 0;
                        if (post.Track != null && (visible == null || !visible.TryGetValue(post.Track, out group))) continue;
                        s.EnemyCommand.Posts.Add(new EnemyPost { Key = post.Track ?? post.Kind + "/" + post.Side + "/" +
                            post.Fleet + "/" + post.Sector, SideId = post.Side, Title = post.Title, Kind = post.Kind,
                            FleetId = post.Fleet, SectorId = post.Sector, MoverId = group, PersonId = post.Person });
                        if (group != 0 && post.Person != 0) book.Dossiers[post.Person].PostMoverId = group;
                    }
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
                    if (repair || !land.Display.SamePlans(sim.GuestFronts)) sim.GuestPlanRevision++;
                    if (repair || sim.GuestFronts == null || !land.Display.Attacks.SequenceEqual(sim.GuestFronts.Attacks))
                        sim.GuestAttackRevision++;
                    sim.GuestFrontRevision++;
                    sim.Fronts.ForgetPortValues();
                    sim.Corps.Display = sim.GuestFronts = land.Display;
                    Replace(fronts.Corps.History, land.Display.History);
                    sim.Supports.Display = land.Display;
                    sim.GuestTroops = land.Passengers;
                    _passengers = land.Passengers.Keys.ToArray();
                    sim.GuestEnemyBeaches = land.Enemy;
                    sim.GuestBeaches = land.Ours;
                    sim.GuestBeachRevision++;
                }
                if (Changed(6))
                {
                    ShowMissiles(s, marks);
                    sim.GuestInbound = marks.Inbound;
                    sim.GuestAlertRevision++;
                    if (drawingsChanged)
                    {
                        Replace(s.Drawings, marks.Drawings);
                        sim.GuestDrawingRevision++;
                    }
                }
                _validatedFront = frame.FrontHash;
                _received = (string[])data.Clone();
                _sizes = sizes;
            };
        }
    }
}
