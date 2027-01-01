using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // A front in AIR OPS's list: what the list says of it for one squadron, and whether it can be put on it.
    internal sealed class FrontChoice
    {
        public string FrontId, Name, Order, OnIt, Gives, Tip;
        public double Nm, TransitMinutes;
        public bool Warned, Can;
    }

    // ((Rework G10, stage B) The squadron on the front. The player puts a squadron with a strike loadout (Strike..., LandAttack..., CAS...) on a fought land
    // front under a running Air support order, once, in AIR OPS (Assign). From then on, each day at a fixed hour (the minute of the day it was assigned, an hour on: FirstOffMinutes):
    // - it arms (its fuel from the base's stocks; no bombs are stocked: Prepare `unarmed`, the load given as it takes off, TookOff, and never put into a stock: AirOperations.Land, CarrierAir.Recover);
    // - it takes off by itself and flies a real flight (MissionKind.FrontSupport) to the place on the fought line nearest its base or carrier (Line), where enemy fighters can meet it as any flight
    //   (Battles.CanMeet: ships don't; the existing contact rules);
    // - over the front (Reached): its aircraft count against the enemy there for EffectHours (FrontEffects.OverFront: squadrons adding up to 8), the day counts for the order once, ground fire takes
    //   GroundFire of them (seeded as a strike's losses are), it bombs for StayMinutes and comes home to re-arm as any flight back from a mission.
    // Recall ends it (a flight in the air comes home, one arming stands down); RTB on one flight brings that flight home and leaves the squadron on the front. The order over, the front won or quiet, the
    // squadron's field or carrier lost, the squadron gone or moved, out of the player's command in Career or out of reach (a carrier sailed off): it ends, told. A missed day costs nothing but the day.
    // While on the front the squadron's aircraft it flies do nothing else ((1.0.1 frontSupport) the rest of the type are free: Reserved; AirOperations.Prepare and CarrierAir.Prepare refuse past them; AIR OPS shows the type blocked only with none free; no battle is offered the type: Battles.OnFront; its flights take no course of the player's, out or sent home: Orders.CourseRefused).
    // The enemy's air doesn't support its fronts (package P). Cost: nothing with no squadron on a front (one list's Count); else a few comparisons a step, the line looked at once in LookMinutes.
    internal sealed class FrontSupports
    {
        // Over the front, bombing; ground fire's share of the aircraft over it (about 1 in 25, once a sortie); how long its aircraft count; the first launch after the assignment.
        public const double StayMinutes = 20, GroundFire = 0.04, EffectHours = 24, FirstOffMinutes = 60;
        public const int LookMinutes = 10;

        // (A flight on front support asked for anything else.)
        public const string Busy = "On front support from AIR OPS: recall it to give it another mission.";

        // ((RTB on one flight brings that flight home; a flight in the air comes home.) A sortie is the front's from take-off to landing: no course of the player's, a right-click or a waypoint
        // dragged, whether it is out or sent home. A new course would stop it coming home with bombs no stock gave it (TookOff; dropped only as it lands). Null: not a sortie.
        public static string CourseRefused(Flight flight) => flight.FrontSupportId == 0 ? null : flight.Returning ? $"{flight.Name} is coming home from front support: it takes no other course." : Busy;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly AirOperations _air;
        private readonly Missions _missions;

        // Set by CampaignSim. (Null in a test's parts made alone: nothing can be put on a front.)
        public LandFronts Fronts;
        public Admiralty Staff;

        public FrontSupports(CampaignState state, IUnitCatalog catalog, AirOperations air, Missions missions)
        {
            _state = state;
            _catalog = catalog;
            _air = air;
            _missions = missions;
        }

        private LandFronts War => Fronts?.On == true ? Fronts : null;

        // ((AIR OPS's button) A campaign with no land war has no front to put a squadron on.)
        public bool HasLandWar => War != null;
        public const string NoLandWar = "No land war in this campaign: there is no front to support.";

        // A loadout the rule takes: a strike one (BaseStrikes.FrontLoadout, CAS with it) with weapons for targets ashore aboard.
        public bool Usable(LoadoutSpec loadout) => loadout != null && BaseStrikes.FrontLoadout(loadout.Name) && loadout.Weapons.Any(w => w.Value > 0 && _catalog.Weapon(w.Key)?.Land == true);

        // --- Who is where --------------------------------------------------------------------------------------------------

        public FrontSupport ById(int id)
        {
            if (id == 0)
                return null;
            foreach (FrontSupport fs in _state.FrontSupports)
                if (fs.Id == id)
                    return fs;
            return null;
        }

        public FrontSupport Of(Flight flight) => flight == null ? null : ById(flight.FrontSupportId);

        // The squadron's assignment, while its type is on a front: it can be used for nothing else.
        public FrontSupport Holding(Squadron squadron, string type)
        {
            if (squadron != null)
                foreach (FrontSupport fs in _state.FrontSupports)
                    if (fs.SquadronId == squadron.Id && fs.UnitIni == type)
                        return fs;
            return null;
        }

        // A carrier's aircraft of a type, the same.
        public FrontSupport Holding(Hull hull, string type)
        {
            if (hull != null)
                foreach (FrontSupport fs in _state.FrontSupports)
                    if (fs.CarrierHullId == hull.Id && fs.UnitIni == type)
                        return fs;
            return null;
        }

        // ((1.0.1 frontSupport: front support holds only the aircraft it flies) How many of the
        // type an assignment keeps back from every other mission: the count it flies while it is at home; none while its sortie arms or flies
        // (those aircraft are taken already). The rest of the type are free: AIR OPS, CAP, strikes, the base commander's missions
        // (AirOperations.Prepare, CarrierAir.Prepare, Commander's counts). One assignment a squadron or carrier type stays (Refused). Battles
        // still leave the whole type out (Battles.OnFront, the smallest version).
        // ((2c, S2) Back from its sortie, its own aircraft turning round (a field's in maintenance, a carrier's cooling down) are held
        // already: only the rest of its count is held from the ready ones, Count less those (Resting).)
        public static int Reserved(CampaignState state, FrontSupport fs, Squadron squadron = null) =>
            fs == null || fs.PendingId != 0 || fs.FlightId != 0 ? 0 : Math.Max(0, fs.Count - Resting(state, fs, squadron));

        // Of its last sortie's aircraft, those turning round now: a field's still in maintenance in its squadron (by id, FrontSupport.SortieIds); a
        // carrier's, the count back aboard until her cool-down ends (RestCount, RestUntil: Step, as it sees the flight land).
        private static int Resting(CampaignState state, FrontSupport fs, Squadron squadron)
        {
            if (fs.CarrierHullId != 0)
                return state.Now < fs.RestUntil ? fs.RestCount : 0;
            if (fs.SortieIds == null || fs.SortieIds.Count == 0 || (squadron ?? state.Squadron(fs.SquadronId)) is not Squadron q)
                return 0;
            int n = 0;
            foreach (Airframe a in q.Airframes)
                if (a.Status == AirframeStatus.Maintenance && a.UnitIni == fs.UnitIni && fs.SortieIds.Contains(a.Id))
                    n++;
            return n;
        }

        public static int Reserved(CampaignState state, Squadron squadron, string type)
        {
            if (squadron != null)
                foreach (FrontSupport fs in state.FrontSupports)
                    if (fs.CarrierHullId == 0 && fs.SquadronId == squadron.Id && fs.UnitIni == type)
                        return Reserved(state, fs, squadron);
            return 0;
        }

        public static int Reserved(CampaignState state, Hull hull, string type)
        {
            if (hull != null)
                foreach (FrontSupport fs in state.FrontSupports)
                    if (fs.CarrierHullId == hull.Id && fs.UnitIni == type)
                        return Reserved(state, fs);
            return 0;
        }

        // A squadron's ready aircraft of the type, a carrier's launchable, less what a front holds back.
        public int Free(Squadron squadron, string type) =>
            squadron == null ? 0 : Math.Max(0, squadron.Airframes.Count(a => a.UnitIni == type && a.Status == AirframeStatus.Ready) - Reserved(_state, squadron, type));

        public int Free(Hull hull, string type) => hull == null || _air.Deck == null ? 0 : Math.Max(0, _air.Deck.Launchable(hull, type) - Reserved(_state, hull, type));

        public List<FrontSupport> AtField(string baseId) => _state.FrontSupports.Where(s => s.CarrierHullId == 0 && s.BaseId == baseId).OrderBy(s => s.Id).ToList();

        public List<FrontSupport> Aboard(int hullId) => _state.FrontSupports.Where(s => s.CarrierHullId == hullId).OrderBy(s => s.Id).ToList();

        public AdmiraltyOrder OrderOf(FrontSupport fs)
        {
            foreach (AdmiraltyOrder order in _state.AdmiraltyOrders)
                if (order.Id == fs.OrderId)
                    return order;
            return null;
        }

        // The Air support order under way on a front (null: none).
        public AdmiraltyOrder OrderOn(string sideId, string frontId)
        {
            foreach (AdmiraltyOrder order in _state.AdmiraltyOrders)
                if (order.IsAirSupport && order.Status == OrderStatus.Active && order.SideId == sideId && order.SiteFrontId == frontId)
                    return order;
            return null;
        }

        private Flight FlightOf(FrontSupport fs)
        {
            if (fs.FlightId != 0)
                foreach (Flight flight in _state.Flights)
                    if (flight.Id == fs.FlightId)
                        return flight;
            return null;
        }

        private PendingFlight PendingOf(FrontSupport fs)
        {
            if (fs.PendingId != 0)
                foreach (PendingFlight pending in _state.PendingFlights)
                    if (pending.Id == fs.PendingId)
                        return pending;
            return null;
        }

        // Its field's or carrier's name, where it is now and its side (a carrier: her group's place; null where she is gone).
        private bool SourceOf(FrontSupport fs, out GeoPoint at, out string name, out Hull hull, out TaskForce group)
        {
            at = default;
            name = null;
            hull = null;
            group = null;
            if (fs.CarrierHullId != 0)
            {
                hull = _air.Deck?.HullOf(fs.CarrierHullId, out group);
                if (hull == null)
                    return false;
                at = group.Position;
                name = group.Name;
                return true;
            }
            BaseDefinition field = _state.Base(fs.BaseId);
            if (field == null)
                return false;
            at = _state.Position(field);
            name = field.name;
            return true;
        }

        // The squadron's name, for its lines: "8th Air Wing", "Midway's air wing".
        public string UnitName(FrontSupport fs)
        {
            if (fs.CarrierHullId != 0)
                return _air.Deck?.HullOf(fs.CarrierHullId, out _) is Hull hull ? $"{Hull.ShortName(hull.Name)}'s air wing" : "The air wing";
            return _state.Squadron(fs.SquadronId)?.Name ?? "The squadron";
        }

        private string SideOf(FrontSupport fs) => OrderOf(fs)?.SideId ?? _state.PlayerSideId;

        // --- The line -------------------------------------------------------------------------------------------------------

        public string Name(string frontId) => War?.FrontName(frontId) ?? frontId;

        public string Phrase(string frontId) => LandSites.FrontPhrase(Name(frontId));

        // The cells of a front on the fighting line.
        public List<LandCell> Line(string frontId)
        {
            var cells = new List<LandCell>();
            LandFronts war = War;
            if (war?.Key(frontId) is LandFronts.FrontKey key && war.Contact != null)
                foreach (int i in key.Cells)
                    if (war.Contact[i])
                        cells.Add(war.Map.Cells[i]);
            return cells;
        }

        private static GeoPoint? Nearest(List<LandCell> cells, GeoPoint from, out double nm)
        {
            nm = double.MaxValue;
            LandCell best = null;
            foreach (LandCell cell in cells)
            {
                double d = GeoPoint.DistanceNm(cell.Centre, from);
                if (d < nm)
                {
                    nm = d;
                    best = cell;
                }
            }
            return best?.Centre;
        }

        // A front quiet has no line: the distance to its nearest ground, for the list.
        private double NearestOf(LandFronts.FrontKey key, GeoPoint from)
        {
            double nm = double.MaxValue;
            foreach (int i in key.Cells)
                nm = Math.Min(nm, GeoPoint.DistanceNm(War.Map.Cells[i].Centre, from));
            return nm;
        }

        // Where it would fly from `from`; null with no line.
        public GeoPoint? OverPoint(string frontId, GeoPoint from) => Nearest(Line(frontId), from, out _);

        // Its reach: the radius AIR OPS shows it (AirOpsList.Radius: there and back, the reserve kept).
        public static bool Reaches(double nm, double rangeNm) => nm <= AirOpsList.Radius(rangeNm);

        // --- Who can reach a front ----------------------------------------------------------------------------------------

        // (What of the side's can reach the front, as BaseStrikes.ReachOf does a point: a field's ready aircraft of a type with a usable loadout that reaches, its stock having the fuel; a
        // carrier's launchable ones. `group`, `squadron`: whose count (his command's in Career). Asked as an offer is weighed or a briefing opened, never each step.
        public StrikeReach ReachOf(string frontId, string sideId, Func<TaskForce, bool> group, Func<Squadron, bool> squadron)
        {
            var reach = new StrikeReach();
            List<LandCell> line = Line(frontId);
            if (line.Count == 0)
                return reach;
            foreach (Squadron q in _state.Squadrons.Where(q => q.SideId == sideId && q.AirliftOf == null && squadron(q) && !_state.FrontSupports.Any(s => s.SquadronId == q.Id)))
                if (_state.Base(q.BaseId) is BaseDefinition home && _state.OwnerOf(home.id) == sideId && !BaseStrikes.Grounded(_state, home.id))
                {
                    GeoPoint from = _state.Position(home);
                    Nearest(line, from, out double nm);
                    BaseStock stock = _state.StockOf(home.id);
                    var force = new StrikeForce { From = home.name, Source = q.Name, Nm = nm, At = from };
                    foreach (IGrouping<string, Airframe> type in q.Airframes.Where(a => a.Status == AirframeStatus.Ready).GroupBy(a => a.UnitIni).OrderBy(g => g.Key, StringComparer.Ordinal))
                        if (_catalog.Aircraft(type.Key) is AircraftSpec spec && Reaching(spec.LoadoutsIn(_state.Now.Year), nm, spec.RangeNm, out bool longer) is LoadoutSpec loadout)
                        {
                            int n = loadout.FuelKg <= 0 ? type.Count() : Math.Min(type.Count(), (int)(stock.JetFuelT / (loadout.FuelKg / 1000)));
                            if (n <= 0)
                                continue;
                            force.Units.Add((n, spec.DisplayName));
                            force.Aircraft += n;
                            force.LongRange |= longer;
                        }
                    if (force.Aircraft > 0)
                        reach.Forces.Add(force);
                }
            if (_air.Deck != null)
                foreach (TaskForce t in _state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null && t.Ships.Count > 0 && t.AtSea && group(t)))
                {
                    Nearest(line, t.Position, out double nm);
                    foreach (Hull hull in _air.Deck.Carriers(t))
                    {
                        ShipSpec deck = _catalog.Ship(hull.UnitIni);
                        var force = new StrikeForce { From = t.Name, Source = $"{Hull.ShortName(hull.Name)}'s air wing", Nm = nm, At = t.Position };
                        foreach (CarrierAir.DeckType type in _air.Deck.Wing(hull).Where(w => w.Flies && w.Launchable > 0).OrderBy(w => w.Type, StringComparer.Ordinal))
                            if (_catalog.Aircraft(type.Type) is AircraftSpec spec && Holding(hull, type.Type) == null
                                && Reaching(CarrierAir.Loadouts(_catalog, type.Type, deck, _state.Now.Year), nm, l => _air.Deck.DeckRangeNm(hull, type.Type, l), out bool longer) != null)
                            {
                                force.Units.Add((type.Launchable, spec.DisplayName));
                                force.Aircraft += type.Launchable;
                                force.LongRange |= longer;
                            }
                        if (force.Aircraft > 0)
                            reach.Forces.Add(force);
                    }
                }
            reach.Forces.Sort((a, b) => a.Nm.CompareTo(b.Nm));
            return reach;
        }

        // (Whether any aircraft of the side's could fly to the front at all, by range and type, whatever it is doing now: in the air, in its cooldown, arming, on another front, at a field shut for the
        // day or out of fuel for the moment, on a carrier still in port. ReachOf says what could go this minute, which is what an offer or an estimate weighs; a phase beginning has days to put a squadron on the front
        // (Admiralty.PickAirPhase), and the flight that has just cut the rail for it is still out. Asked as a phase begins, never each step.
        public bool CouldReach(string frontId, string sideId, Func<TaskForce, bool> group, Func<Squadron, bool> squadron)
        {
            List<LandCell> line = Line(frontId);
            if (line.Count == 0)
                return false;
            foreach (Squadron q in _state.Squadrons.Where(q => q.SideId == sideId && q.AirliftOf == null && squadron(q)))
                if (_state.Base(q.BaseId) is BaseDefinition home && _state.OwnerOf(home.id) == sideId)
                {
                    Nearest(line, _state.Position(home), out double nm);
                    foreach (string type in q.Airframes.Select(a => a.UnitIni).Distinct())
                        if (_catalog.Aircraft(type) is AircraftSpec spec && Reaching(spec.LoadoutsIn(_state.Now.Year), nm, spec.RangeNm, out _) != null)
                            return true;
                }
            if (_air.Deck == null)
                return false;
            foreach (TaskForce t in _state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null && t.Ships.Count > 0 && group(t)))
            {
                Nearest(line, t.Position, out double nm);
                foreach (Hull hull in _air.Deck.Carriers(t))
                {
                    ShipSpec deck = _catalog.Ship(hull.UnitIni);
                    foreach (CarrierAir.DeckType type in _air.Deck.Wing(hull).Where(w => w.Flies && w.Aboard + w.Aloft > 0))
                        if (Reaching(CarrierAir.Loadouts(_catalog, type.Type, deck, _state.Now.Year), nm, l => _air.Deck.DeckRangeNm(hull, type.Type, l), out _) != null)
                            return true;
                }
            }
            return false;
        }

        // The first usable loadout that reaches; `longer`: the type's first usable one wouldn't have.
        private LoadoutSpec Reaching(IEnumerable<LoadoutSpec> loadouts, double nm, Func<LoadoutSpec, double> range, out bool longer)
        {
            longer = false;
            LoadoutSpec first = null;
            foreach (LoadoutSpec loadout in loadouts.Where(Usable))
            {
                first ??= loadout;
                if (Reaches(nm, range(loadout)))
                {
                    longer = loadout != first;
                    return loadout;
                }
            }
            return null;
        }

        // (The nearest strike squadron of his that the front is too far for, for the briefing's hint; null: none.)
        public string TooFar(string frontId, string sideId)
        {
            List<LandCell> line = Line(frontId);
            if (line.Count == 0)
                return null;
            var far = new List<(double Nm, string Text)>();
            foreach (Squadron q in _state.Squadrons.Where(q => q.SideId == sideId && q.AirliftOf == null && _state.Base(q.BaseId) != null))
            {
                BaseDefinition home = _state.Base(q.BaseId);
                Nearest(line, _state.Position(home), out double nm);
                foreach (IGrouping<string, Airframe> type in q.Airframes.GroupBy(a => a.UnitIni).OrderBy(g => g.Key, StringComparer.Ordinal))
                    if (_catalog.Aircraft(type.Key) is AircraftSpec spec && spec.LoadoutsIn(_state.Now.Year).Where(Usable).ToList() is List<LoadoutSpec> usable && usable.Count > 0 && !usable.Any(l => Reaches(nm, spec.RangeNm(l))))
                    {
                        double radius = usable.Max(l => AirOpsList.Radius(spec.RangeNm(l)));
                        far.Add((nm, $"{home.name}'s {type.Count()} {spec.DisplayName} of the {q.Name} are too far: the front is {nm:N0} nm away, their radius about {radius:N0} nm."));
                    }
            }
            return far.OrderBy(f => f.Nm).Select(f => f.Text).FirstOrDefault();
        }

        // --- Putting one on a front ------------------------------------------------------------------------------------------

        private static string Article(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "A";
            char first = char.ToUpperInvariant(name[0]);
            bool letters = name.Length > 1 && (name[1] == '-' || char.IsDigit(name[1]));
            return (letters ? "AEFHILMNORSX" : "AEIOU").IndexOf(first) >= 0 ? "An" : "A";
        }

        // A type's designation where its name starts with one: "F-4EJ Phantom II" is "F-4EJ"; "Sea Harrier FRS.1" stays whole.
        public static string Designation(string name)
        {
            int space = name?.IndexOf(' ') ?? -1;
            return space > 0 && name.Substring(0, space).Any(char.IsDigit) ? name.Substring(0, space) : name;
        }

        // Why this loadout of this type can't go on a front (null: it can). (E.g. "An F-4EJ has no strike loadout: it can't go on a front.")
        public string LoadoutRefused(string type, string loadoutName, IEnumerable<LoadoutSpec> loadouts)
        {
            string name = Designation(_catalog.DisplayName(type));
            List<LoadoutSpec> all = loadouts.ToList();
            if (!all.Any(Usable))
                return $"{Article(name)} {name} has no strike loadout: it can't go on a front.";
            return Usable(all.FirstOrDefault(l => l.Name == loadoutName)) ? null : $"{loadoutName} is no strike loadout: pick a Strike, LandAttack or CAS one to put it on a front.";
        }

        // Why a field's squadron can't be put on a front now, whichever (null: it can).
        public string Refused(Squadron squadron, string type, string loadoutName)
        {
            if (squadron == null)
                return "Nothing ready to assign.";
            if (Holding(squadron, type) != null)
                return Busy;
            if (!Career.CommandsSquadron(_state, squadron))
                return "Outside your command.";
            // ((1.0.1 loadouts) Only one in service by the campaign's date, as AIR OPS lists them.)
            return LoadoutRefused(type, loadoutName, _catalog.Aircraft(type).LoadoutsIn(_state.Now.Year));
        }

        public string Refused(Hull hull, TaskForce group, string type, string loadoutName)
        {
            if (hull == null)
                return "Nothing ready to assign.";
            if (Holding(hull, type) != null)
                return Busy;
            if (!Career.Commands(_state, group))
                return "Outside your command.";
            // (Assigned, she would come off again at the next step: Over.)
            if (PortBound(hull, group) is string port)
                return port + ".";
            return LoadoutRefused(type, loadoutName, CarrierAir.Loadouts(_catalog, type, _catalog.Ship(hull.UnitIni), _state.Now.Year));
        }

        // How many of the front's eight are assigned to it now, what losses have left of them (the squadron's own line's figure), `without` left out.
        public int OnIt(string frontId, FrontSupport without = null) => _state.FrontSupports.Where(s => s.FrontId == frontId && s != without).Sum(s => FlyingCount(s));

        // The sources already on a front ("CVBG Midway").
        private List<string> SourcesOn(string frontId, FrontSupport without = null)
        {
            var names = new List<string>();
            foreach (FrontSupport fs in _state.FrontSupports.Where(s => s.FrontId == frontId && s != without).OrderBy(s => s.Id))
                if (SourceOf(fs, out _, out string name, out _, out _) && !names.Contains(name))
                    names.Add(name);
            return names;
        }

        public static string GivesWords(int aircraft) => $"enemy −{100 * FrontEffects.AirShare(aircraft):0} %";

        // (AIR OPS's list for one squadron: the fronts under an order first, then the nearest.)
        public List<FrontChoice> Choices(string sideId, GeoPoint from, double rangeNm, double cruiseKnots, int count)
        {
            var rows = new List<FrontChoice>();
            LandFronts war = War;
            if (war == null)
                return rows;
            HashSet<string> fought = Staff?.FoughtFronts() ?? new HashSet<string>();
            double radius = AirOpsList.Radius(rangeNm);
            foreach (LandFronts.FrontKey key in war.Keys.Where(k => k.Region != null || fought.Contains(k.Id)))
            {
                bool quiet = !fought.Contains(key.Id);
                List<LandCell> line = quiet ? new List<LandCell>() : Line(key.Id);
                double nm = NearestOf(key, from);
                if (line.Count > 0)
                    Nearest(line, from, out nm);
                bool far = nm > radius;
                AdmiraltyOrder order = OrderOn(sideId, key.Id);
                int assigned = OnIt(key.Id);
                var row = new FrontChoice { FrontId = key.Id, Name = key.Name, Nm = nm, TransitMinutes = 60 * nm / Math.Max(1, cruiseKnots), Warned = far, OnIt = "—", Gives = "—" };
                if (order != null && !quiet && !far)
                {
                    row.Can = true;
                    double left = AdmiraltyList.HoursLeft(order, _state.Now);
                    row.Order = $"Air support, {Math.Ceiling(left / 24):0} day{(Math.Ceiling(left / 24) == 1 ? "" : "s")} left";
                    row.OnIt = $"{Math.Min(assigned, FrontEffects.AirFull)} of {FrontEffects.AirFull}";
                    List<string> with = SourcesOn(key.Id);
                    row.Gives = GivesWords(assigned + count) + (with.Count > 0 ? $", with {ShortSource(with[0])}" : "");
                    row.Tip = "Put it on the front: once, and it flies by itself.";
                }
                else if (order != null && far)
                {
                    row.Order = $"Too far: radius ≈ {radius:N0} nm";
                    row.OnIt = $"{Math.Min(assigned, FrontEffects.AirFull)} of {FrontEffects.AirFull}";
                    row.Tip = $"{key.Name}: out of reach.";
                }
                else if (quiet)
                {
                    // (An order still running on it is withdrawn at the next watch: Admiralty.TidySites.)
                    row.Order = far ? "Too far · quiet" : order != null ? "Quiet" : "Quiet, no order for it";
                    row.Tip = $"{key.Name} is quiet.";
                }
                else
                {
                    row.Order = far ? "Too far, and no order for it" : "No order for it";
                    if (!far)
                        row.OnIt = $"0 of {FrontEffects.AirFull}";
                    row.Tip = $"No air support order runs on {LandSites.FrontPhrase(key.Name)}.";
                }
                rows.Add(row);
            }
            return rows.OrderByDescending(r => OrderOn(sideId, r.FrontId) != null).ThenBy(r => r.Nm).ToList();
        }

        // ("CVBG Midway" stays; a carrier's group name is its own short.)
        private static string ShortSource(string name) => name.StartsWith("CVBG ", StringComparison.Ordinal) ? name.Substring(5) : name;

        // When it would first be off if put on a front now.
        public DateTime FirstLaunch(LoadoutSpec loadout, string baseId) =>
            _state.Now.AddMinutes(Math.Max(FirstOffMinutes, (loadout?.ReadyUpMinutes ?? 0) * (baseId == null ? 1 : BaseStrikes.TurnaroundFactor(_state, baseId))));

        // Puts a field's squadron on the front; why not, else null.
        public string Assign(Squadron squadron, string type, string loadoutName, int count, string callsign, string frontId)
        {
            if (Refused(squadron, type, loadoutName) is string refused)
                return refused;
            AircraftSpec spec = _catalog.Aircraft(type);
            LoadoutSpec loadout = spec.Loadout(loadoutName);
            BaseDefinition field = _state.Base(squadron.BaseId);
            return Begin(new FrontSupport { SquadronId = squadron.Id, BaseId = squadron.BaseId }, squadron.SideId, _state.Position(field), field.name, spec.RangeNm(loadout), type, loadout, count, callsign, frontId, squadron.BaseId);
        }

        // The same for a carrier's aircraft of a type.
        public string Assign(Hull hull, TaskForce group, string type, string loadoutName, int count, string callsign, string frontId)
        {
            if (Refused(hull, group, type, loadoutName) is string refused)
                return refused;
            LoadoutSpec loadout = CarrierAir.Loadouts(_catalog, type, _catalog.Ship(hull.UnitIni)).First(l => l.Name == loadoutName);
            return Begin(new FrontSupport { CarrierHullId = hull.Id }, group.SideId, group.Position, group.Name, _air.Deck.DeckRangeNm(hull, type, loadout), type, loadout, count, callsign, frontId, null);
        }

        private string Begin(FrontSupport fs, string sideId, GeoPoint from, string fromName, double rangeNm, string type, LoadoutSpec loadout, int count, string callsign, string frontId, string fieldId)
        {
            if (count < 1)
                return "Nothing ready to assign.";
            AdmiraltyOrder order = OrderOn(sideId, frontId);
            if (order == null)
                return $"No air support order runs on the {Phrase(frontId)}.";
            GeoPoint? over = Nearest(Line(frontId), from, out double nm);
            if (over == null)
                return $"The {Phrase(frontId)} is quiet.";
            if (!Reaches(nm, rangeNm))
                return $"The {Phrase(frontId)} is too far from {fromName}: {nm:N0} nm, radius about {AirOpsList.Radius(rangeNm):N0} nm.";
            fs.Id = _state.NextId();
            fs.OrderId = order.Id;
            fs.FrontId = frontId;
            fs.UnitIni = type;
            fs.LoadoutName = loadout.Name;
            fs.Callsign = callsign;
            fs.Count = count;
            fs.Point = over.Value;
            fs.NextLaunch = FirstLaunch(loadout, fieldId);
            _state.FrontSupports.Add(fs);
            _state.Tell(sideId, $"{fromName}: {count} {_catalog.DisplayName(type)} on front support, the {Phrase(frontId)}. Off each day at {Clock(fs.NextLaunch)}.", MessageKind.Air, MessageLevel.Routine, from);
            return null;
        }

        public static string Clock(DateTime at) => at.ToString("HH:mm", CultureInfo.InvariantCulture) + "Z";

        // --- Taken off a front -------------------------------------------------------------------------------------------------

        // ((Recall stops the next launch; a flight in the air comes home.) Off the front: one arming stands down, a flight in the air comes home.
        public void Recall(FrontSupport fs)
        {
            if (!_state.FrontSupports.Contains(fs))
                return;
            string source = SourceOf(fs, out GeoPoint at, out string name, out _, out _) ? name : UnitName(fs);
            End(fs, "recalled");
            _state.Tell(SideOf(fs), $"{source}: {_catalog.DisplayName(fs.UnitIni)} recalled from the {Phrase(fs.FrontId)}.", MessageKind.Air, MessageLevel.Routine, at);
        }

        // Off the front: `home`, why a flight in the air turns for home.
        private void End(FrontSupport fs, string home)
        {
            _state.FrontSupports.Remove(fs);
            if (PendingOf(fs) is PendingFlight pending)
                _air.Cancel(pending);
            if (FlightOf(fs) is Flight flight && !flight.Returning)
            {
                flight.Mission = null;
                _air.ReturnToBase(flight, home);
            }
        }

        // Ends it, told as a Notice (the squadron goes back to normal).
        private void Drop(FrontSupport fs, string why)
        {
            string side = SideOf(fs);
            string unit = UnitName(fs);
            bool placed = SourceOf(fs, out GeoPoint at, out _, out _, out _);
            string front = Phrase(fs.FrontId);
            End(fs, "front support over");
            // (The order's end has a paper of its own: only what happened to the squadron is news.)
            _state.Tell(side, $"{unit} is off the {front}: {why}.", MessageKind.Air, why == OrderOver ? MessageLevel.Routine : MessageLevel.Notice, placed ? at : (GeoPoint?)null);
        }

        private const string OrderOver = "the order is over";

        // --- Each step ------------------------------------------------------------------------------------------------------------

        private long _watch;

        public void Update()
        {
            long watch = _state.Now.Ticks / (LookMinutes * TimeSpan.TicksPerMinute);
            bool look = watch != _watch;
            _watch = watch;
            // (The order's mark follows the line, at the watch's pace.)
            if (look)
                Staff?.PlaceAirOrders();
            for (int i = _state.FrontSupports.Count - 1; i >= 0; i--)
                if (i < _state.FrontSupports.Count)
                    Step(_state.FrontSupports[i], look);
        }

        // A carrier in port or ordered there, in words (null: at sea, staying there).
        private static string PortBound(Hull hull, TaskForce group) => group.AtSea && group.DestinationPortId == null ? null : $"{hull.Name} is {(group.AtSea ? "ordered into" : "in")} port";

        // Why it can't go on (null: it can): the order, its field or carrier, the squadron, his command, its reach.
        private string Over(FrontSupport fs, bool look, out Squadron squadron, out Hull hull, out TaskForce group)
        {
            squadron = null;
            hull = null;
            group = null;
            AdmiraltyOrder order = OrderOf(fs);
            if (order == null || order.Status != OrderStatus.Active)
                return OrderOver;
            if (fs.CarrierHullId != 0)
            {
                hull = _air.Deck?.HullOf(fs.CarrierHullId, out group);
                if (hull == null)
                    return "the carrier is lost";
                // (Ordered into port, however far off: CarrierAir.PortOrdered has called her flights home and stood down the ones arming, and would again each launch.)
                if (PortBound(hull, group) is string port)
                    return port;
                if (!Career.Commands(_state, group))
                    return $"{hull.Name} is no longer in your command";
                // (Her wing is made up as it is asked for: at the watch's pace.)
                if (look && (_air.Deck.Wing(hull).FirstOrDefault(w => w.Type == fs.UnitIni) is not CarrierAir.DeckType wing || wing.Aboard + wing.Cooling + wing.Arming + wing.Flying == 0))
                    return $"no {_catalog.DisplayName(fs.UnitIni)} left";
            }
            else
            {
                squadron = _state.Squadron(fs.SquadronId);
                if (squadron == null)
                    return "the squadron is gone";
                if (squadron.BaseId != fs.BaseId)
                    return $"it has moved to {_state.Base(squadron.BaseId)?.name}";
                if (_state.OwnerOf(fs.BaseId) != squadron.SideId)
                    return $"{_state.Base(fs.BaseId)?.name} is lost";
                if (!Career.CommandsSquadron(_state, squadron))
                    return "it is no longer in your command";
                bool any = false;
                foreach (Airframe a in squadron.Airframes)
                    any |= a.UnitIni == fs.UnitIni;
                if (!any)
                    return $"no {_catalog.DisplayName(fs.UnitIni)} left";
            }
            return look ? OutOfReach(fs, hull, group) : null;
        }

        // ((A carrier that sails out of range drops out with a message; a field's too, should the line recede) Looked at once a watch.
        private string OutOfReach(FrontSupport fs, Hull hull, TaskForce group)
        {
            if (!SourceOf(fs, out GeoPoint from, out string name, out _, out _))
                return null;
            GeoPoint? over = Nearest(Line(fs.FrontId), from, out double nm);
            if (over == null)
                return null;
            fs.Point = over.Value;
            AircraftSpec spec = _catalog.Aircraft(fs.UnitIni);
            LoadoutSpec loadout = spec?.Loadouts.FirstOrDefault(l => l.Name == fs.LoadoutName);
            if (loadout == null)
                return "its loadout is gone";
            double range = hull != null ? _air.Deck.DeckRangeNm(hull, fs.UnitIni, loadout) : spec.RangeNm(loadout);
            return Reaches(nm, range) ? null : $"{name} is out of range: {nm:N0} nm from the front, radius about {AirOpsList.Radius(range):N0} nm";
        }

        private void Step(FrontSupport fs, bool look)
        {
            if (Over(fs, look, out Squadron squadron, out Hull hull, out TaskForce group) is string why)
            {
                Drop(fs, why);
                return;
            }
            if (fs.FlightId != 0 && FlightOf(fs) == null)
            {
                fs.FlightId = 0;
                // ((2c, S2) A carrier's sortie back aboard: as many as are cooling down of the type (at most the sortie's), until the last
                // of them is ready: Reserved holds only the rest of its count meanwhile. A field's are known by id: Resting.)
                if (hull != null)
                {
                    List<DeckRecovery> cooling = hull.Recovering.Where(r => r.Type == fs.UnitIni && r.Until > _state.Now).ToList();
                    fs.RestCount = Math.Min(fs.SortieIds?.Count ?? 0, cooling.Sum(r => r.Count));
                    fs.RestUntil = cooling.Count > 0 ? cooling.Max(r => r.Until) : _state.Now;
                }
            }
            PendingFlight pending = PendingOf(fs);
            if (pending != null)
            {
                // (A runway that went out or a deck that closed while it armed: stood down, a day missed. Nothing waits for a runway with fuel drawn.)
                if (_state.Now >= pending.ReadyAt && _air.LaunchRefused(pending) is string held)
                {
                    _air.Cancel(pending);
                    fs.PendingId = 0;
                    CantLaunch(fs, held.TrimEnd('.'));
                }
                return;
            }
            fs.PendingId = 0;
            AircraftSpec spec = _catalog.Aircraft(fs.UnitIni);
            LoadoutSpec loadout = spec?.Loadouts.FirstOrDefault(l => l.Name == fs.LoadoutName);
            if (loadout == null)
            {
                Drop(fs, "its loadout is gone");
                return;
            }
            double readyUp = loadout.ReadyUpMinutes * (hull != null ? 1 : BaseStrikes.TurnaroundFactor(_state, fs.BaseId));
            if (_state.Now < fs.NextLaunch.AddMinutes(-readyUp))
                return;
            Arm(fs, squadron, hull);
        }

        // ((It launches by itself each day at a fixed hour.) Today's sortie armed, to take off as it is ready; the next one a day on, whatever comes of this one, none missed by a long step.
        private void Arm(FrontSupport fs, Squadron squadron, Hull hull)
        {
            DateTime next = fs.NextLaunch;
            do
                next = next.AddDays(1);
            while (next <= _state.Now);
            fs.NextLaunch = next;
            string refused = hull != null ? _air.Deck.LaunchRefused(hull) ?? _air.Weather?.DeckClosedText(hull.Id)
                : BaseStrikes.RunwayOutText(_state, fs.BaseId) ?? _air.Weather?.FieldClosedText(fs.BaseId);
            PendingFlight pending = null;
            if (refused == null)
            {
                string callsign = CallsignFor(fs);
                if (hull != null)
                {
                    // (None she can launch: at least one is asked for, so that Prepare says why, the deck cycle or the aircraft.)
                    int launchable = Math.Max(1, Math.Min(Math.Min(fs.Count, _air.Deck.Launchable(hull, fs.UnitIni)), _air.Deck.CycleLeft(hull)));
                    pending = _air.Deck.Prepare(hull, fs.UnitIni, fs.LoadoutName, launchable, callsign, launchWhenReady: true, out refused, unarmed: true, forFront: true);
                }
                else
                    pending = _air.Prepare(squadron, fs.UnitIni, fs.LoadoutName, fs.Count, callsign, launchWhenReady: true, out refused, unarmed: true, forFront: true);
                if (pending == null)
                    refused ??= "no aircraft ready";
            }
            if (pending == null)
            {
                CantLaunch(fs, refused.TrimEnd('.'));
                return;
            }
            pending.FrontSupportId = fs.Id;
            fs.PendingId = pending.Id;
            fs.Trouble = null;
        }

        private string CallsignFor(FrontSupport fs)
        {
            bool taken = _state.Flights.Any(f => f.Name == fs.Callsign) || _state.PendingFlights.Any(p => p.Callsign == fs.Callsign);
            return !taken && fs.Callsign != null ? fs.Callsign : Callsigns.Available(_state, SideOf(fs), 1).FirstOrDefault() ?? $"Flight {_state.NextId()}";
        }

        // ((A base out of jet fuel can't launch, and says why.) A day missed, told; AIR OPS's line says it too.
        private void CantLaunch(FrontSupport fs, string why)
        {
            fs.Trouble = why;
            bool placed = SourceOf(fs, out GeoPoint at, out string name, out _, out _);
            _state.Tell(SideOf(fs), $"{(placed ? name : UnitName(fs))}: no launch for the {Phrase(fs.FrontId)} today. {why}. It tries again tomorrow.", MessageKind.Air, MessageLevel.Notice, placed ? at : (GeoPoint?)null).FlightReady = true;
        }

        // --- The sortie --------------------------------------------------------------------------------------------------------------

        // Off the ground (AirOperations.TakeOff, CarrierAir.TakeOff): its bombs aboard (they come from no stock), its mission; the front gone meanwhile, home.
        public void TookOff(Flight flight, int id)
        {
            flight.FrontSupportId = id;
            flight.HoldsOverCarrier = false;
            FrontSupport fs = ById(id);
            if (fs == null || OrderOf(fs)?.Status != OrderStatus.Active)
            {
                _air.ReturnToBase(flight, "front support over");
                return;
            }
            fs.PendingId = 0;
            fs.FlightId = flight.Id;
            // ((2c, S2) Its aircraft, to know them turning round once back: Reserved.)
            fs.SortieIds = flight.Airframes.Select(a => a.Id).ToList();
            fs.RestCount = 0;
            if (_catalog.Aircraft(flight.UnitIni)?.Loadouts.FirstOrDefault(l => l.Name == flight.LoadoutName) is LoadoutSpec loadout)
                foreach (KeyValuePair<string, int> weapon in loadout.Weapons.Where(w => w.Value > 0))
                    flight.Weapons[weapon.Key] = weapon.Value * flight.Airframes.Count;
            if (OverPoint(fs.FrontId, flight.Position) is GeoPoint over)
                fs.Point = over;
            string refused = _missions.FrontSupport(flight, fs.FrontId, fs.Point);
            if (refused != null)
                _air.ReturnToBase(flight, "front support over");
            bool placed = SourceOf(fs, out _, out string name, out _, out _);
            _state.Tell(flight.SideId, $"{flight.Name} airborne from {(placed ? name : "its base")}: front support, the {Phrase(fs.FrontId)}.", MessageKind.Air, MessageLevel.Routine, flight.Position, flight.Id);
        }

        private string[] EnemiesOf(string sideId) => War.Sides.Where(s => s != sideId).ToArray();

        // The key of a squadron's arrivals in FrontEffects: what flies, not this assignment of it.
        private static string EffectKey(FrontSupport fs) => FrontEffects.AirKey(fs.FrontId, fs.SquadronId, fs.CarrierHullId, fs.UnitIni);

        // How many aircraft count against the enemy on a front now, up to the eight that matter; 0 with no land war.
        internal Multiplayer.SharedFronts Display;

        public int AircraftOver(string sideId, string frontId)
        {
            if (Display != null)
                return sideId == _state.PlayerSideId && frontId != null && Display.Effects.TryGetValue(frontId, out var effect)
                    ? effect.Over : 0;
            LandFronts war = War;
            if (war == null)
                return 0;
            int most = 0;
            foreach (string enemy in EnemiesOf(sideId))
                most = Math.Max(most, war.Effects.AircraftOver(enemy, frontId));
            return most;
        }

        // (This squadron's last arrival still counts.)
        internal bool Counting(FrontSupport fs)
        {
            if (Display != null) return Display.Counting.Contains(fs.Id);
            LandFronts war = War;
            string side = SideOf(fs);
            return war != null && EnemiesOf(side).Any(enemy => war.Effects.Running(FrontEffects.Air, EffectKey(fs), enemy));
        }

        // Over the front (Missions.CarryFront, once): what its aircraft are worth for a day, the day counted, ground fire.
        public void Reached(Flight flight)
        {
            FrontSupport fs = Of(flight);
            AdmiraltyOrder order = fs == null ? null : OrderOf(fs);
            LandFronts war = War;
            if (order == null || war == null)
                return;
            foreach (string enemy in EnemiesOf(order.SideId))
                war.Effects.OverFront(EffectKey(fs), enemy, fs.FrontId, flight.Airframes.Count, _state.Now.AddHours(EffectHours));
            order.AirMost = Math.Max(order.AirMost, Math.Min(FrontEffects.AirFull, AircraftOver(order.SideId, fs.FrontId)));
            DateTime day = SortieDay(fs);
            if (!order.AirDays.Contains(day))
            {
                order.AirDays.Add(day);
                order.Progress = order.AirDays.Count;
                _state.Tell(order.SideId, $"Air support reached the {Phrase(fs.FrontId)}: {DaysFlown(order)}.", MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id).FlightReady = true;
            }
            GroundFired(flight, fs, order);
        }

        // The day a sortie out now counts for: the one of its launch at the fixed hour (NextLaunch has moved a day on as it armed: Arm). Not the arrival's date: a carrier sailing changes the
        // transit, and an arrival drifting over midnight would put two daily sorties on one date.
        private static DateTime SortieDay(FrontSupport fs) => fs.NextLaunch.AddDays(-1).Date;

        // ((About 1 aircraft in 25 each day, deterministic from the campaign's seeded random as other strike losses are.) Each aircraft, seeded by the flight, the front and the minute (BaseStrikes.StrikeAt's rule).
        private void GroundFired(Flight flight, FrontSupport fs, AdmiraltyOrder order)
        {
            int seed = War.Key(fs.FrontId)?.Index ?? 0;
            var rng = new Random(unchecked(flight.Id * 7919 + seed * 104729 + (int)(_state.Now.Ticks / TimeSpan.TicksPerMinute)));
            var hit = new List<Airframe>();
            foreach (Airframe a in flight.Airframes)
                if (rng.NextDouble() < GroundFire)
                    hit.Add(a);
            if (hit.Count == 0)
                return;
            CampaignLogs.AircraftLost(_state, _catalog, flight, hit.Count, $"Ground fire over the {Phrase(fs.FrontId)}");
            Squadron own = _state.Squadron(flight.SquadronId);
            foreach (Airframe a in hit)
            {
                flight.Airframes.Remove(a);
                if (own != null && own.Airframes.Remove(a))
                    Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(a.UnitIni), 1, own.BaseId);
            }
            order.AirLost[flight.UnitIni] = (order.AirLost.TryGetValue(flight.UnitIni, out int lost) ? lost : 0) + hit.Count;
            string name = _catalog.DisplayName(flight.UnitIni);
            bool none = flight.Airframes.Count == 0;
            _state.Tell(order.SideId, none ? $"{flight.Name}: lost to ground fire over the {Phrase(fs.FrontId)}." : $"{flight.Name}: {hit.Count} {name} lost to ground fire over the {Phrase(fs.FrontId)}.",
                MessageKind.Air, MessageLevel.Notice, flight.Position, none ? 0 : flight.Id);
            if (none)
            {
                flight.Mission = null;
                _state.Flights.Remove(flight);
            }
        }

        // What is left of its bombs at this share of the time over the front (the panel's weapons figure), all gone at the end.
        public void Dropping(Flight flight, double leftShare)
        {
            LoadoutSpec loadout = _catalog.Aircraft(flight.UnitIni)?.Loadouts.FirstOrDefault(l => l.Name == flight.LoadoutName);
            if (loadout == null)
                return;
            foreach (KeyValuePair<string, int> weapon in loadout.Weapons)
                if (_catalog.Weapon(weapon.Key)?.Land == true && flight.Weapons.TryGetValue(weapon.Key, out int held))
                    flight.Weapons[weapon.Key] = Math.Min(held, (int)Math.Ceiling(weapon.Value * flight.Airframes.Count * Math.Max(0, leftShare)));
        }

        // Its time over the front done: home to re-arm.
        public void Bombed(Flight flight)
        {
            Dropping(flight, 0);
            flight.Mission = null;
            _air.ReturnToBase(flight, "front support flown");
        }

        // --- Text the screens read --------------------------------------------------------------------------------------------------

        public static string DaysFlown(AdmiraltyOrder order) => $"{Math.Min(order.Progress, order.Required):0} of {order.Required} days flown";

        // The map's and the order's line: "1 of 3 days flown · 8 aircraft · enemy −30 %".
        public string OrderLine(AdmiraltyOrder order)
        {
            int over = Math.Min(FrontEffects.AirFull, AircraftOver(order.SideId, order.SiteFrontId));
            return over > 0 ? $"{DaysFlown(order)} · {over} aircraft · {GivesWords(over)}" : $"{DaysFlown(order)} · none over it yet";
        }

        // "07:12Z tomorrow", "07:12Z"
        private string When(DateTime at) => at.Date > _state.Now.Date ? $"{Clock(at)} tomorrow" : Clock(at);

        // What flies of it next: the count asked for, or what is left of the squadron or the wing.
        private int FlyingCount(FrontSupport fs)
        {
            int left = fs.Count;
            if (FlightOf(fs) is Flight flight)
                return flight.Airframes.Count;
            if (fs.CarrierHullId == 0 && _state.Squadron(fs.SquadronId) is Squadron squadron)
            {
                int have = 0;
                foreach (Airframe a in squadron.Airframes)
                    have += a.UnitIni == fs.UnitIni ? 1 : 0;
                left = Math.Min(left, have);
            }
            return left;
        }

        // AIR OPS's line: "Korea · 1 of 3 days flown · these 4 give enemy −15 % · flight out, over the front in 12 min".
        public string Line(FrontSupport fs)
        {
            AdmiraltyOrder order = OrderOf(fs);
            int n = FlyingCount(fs);
            string gives = $"{(n == 1 ? "this" : "these")} {n} {(!Counting(fs) ? "would give" : n == 1 ? "gives" : "give")} {GivesWords(n)}";
            return $"{Name(fs.FrontId)} · {(order != null ? DaysFlown(order) : "the order is over")} · {gives} · {Doing(fs)}";
        }

        private string Doing(FrontSupport fs)
        {
            if (FlightOf(fs) is Flight flight)
            {
                if (flight.Returning)
                    return "flight coming home";
                if (flight.Mission?.HoldSince != null)
                    return "over the front";
                return $"flight out, over the front in {Math.Max(1, Math.Ceiling(60 * GeoPoint.DistanceNm(flight.Position, flight.Mission?.Point ?? fs.Point) / Math.Max(1, flight.SpeedKnots))):0} min";
            }
            if (PendingOf(fs) is PendingFlight pending)
                return $"arming, off at {When(pending.ReadyAt)}";
            if (fs.Trouble != null)
                return $"{fs.Trouble}: tries again {When(fs.NextLaunch)}";
            bool servicing = false;
            if (fs.CarrierHullId == 0 && _state.Squadron(fs.SquadronId) is Squadron squadron)
                foreach (Airframe a in squadron.Airframes)
                    servicing |= a.UnitIni == fs.UnitIni && a.Status == AirframeStatus.Maintenance;
            else if (fs.CarrierHullId != 0 && _air.Deck?.HullOf(fs.CarrierHullId, out _) is Hull hull)
                servicing = hull.Recovering.Any(r => r.Type == fs.UnitIni && r.Until > _state.Now);
            return $"at home, {(servicing ? "re-arming, " : "")}off again {When(fs.NextLaunch)}";
        }

        // The Front support section's head: "1 squadron here · Korea 8 of 8 with CVBG Midway: enemy −30 %".
        public string HeadOf(IReadOnlyList<FrontSupport> here)
        {
            if (here.Count == 0)
                return "";
            var fronts = new List<string>();
            foreach (FrontSupport first in here.GroupBy(s => s.FrontId).Select(same => same.First()))
            {
                int total = OnIt(first.FrontId);
                List<string> others = SourcesOn(first.FrontId).Where(n => !(SourceOf(first, out _, out string mine, out _, out _) && n == mine)).ToList();
                fronts.Add($"{Name(first.FrontId)} {Math.Min(total, FrontEffects.AirFull)} of {FrontEffects.AirFull}" + (others.Count > 0 ? $" with {others[0]}" : "") + $": {GivesWords(total)}");
            }
            return $"{here.Count} squadron{(here.Count == 1 ? "" : "s")} here · {string.Join(" · ", fronts)}";
        }

        // The blocked line under the loadouts: "8th Air Wing is on front support: Korea. It launches by itself; recall it below to use these aircraft."
        public string BlockedText(FrontSupport fs) => $"{UnitName(fs)} is on front support: {Name(fs.FrontId)}. It launches by itself; recall it below to use these aircraft.";

        public string OnFrontLine(FrontSupport fs) => $"on front support: {Name(fs.FrontId)}";

        // ((1.0.1 frontSupport, item 8) The type's row: "4 on front support: Korea · 8 free" (`free`: its ready or launchable
        // aircraft past the front's); the hint under the buttons: "4 stay for the Korea front and launch by themselves; Recall below frees them.")
        public string OnFrontLine(FrontSupport fs, int free) => $"{FlyingCount(fs)} {OnFrontLine(fs)} · {free} free";

        public string HeldText(FrontSupport fs) => $"{FlyingCount(fs)} stay for the {Name(fs.FrontId)} front and launch by themselves; Recall below frees them.";

        // (The Fronts window's: "4 F-1, JASDF Tsuiki".)
        public string WhatFlies(FrontSupport fs) => $"{FlyingCount(fs)} {Designation(_catalog.DisplayName(fs.UnitIni))}, {(SourceOf(fs, out _, out string name, out _, out _) ? name : "gone")}";

        // And what it is doing, in a word: read at every refresh of that window, so nothing made.
        public string StatusWord(FrontSupport fs)
        {
            if (FlightOf(fs) is Flight flight)
                return flight.Returning ? "coming home" : flight.Mission?.HoldSince != null ? "over the front" : "flight out";
            return PendingOf(fs) != null ? "arming" : "at home";
        }

        // The flight line's and the panel's mission: "Front support, Korea".
        public string MissionLine(string frontId) => $"Front support, {Name(frontId)}";

        // The MISSION panel's Now.
        public string NowLine(Flight flight)
        {
            FrontSupport fs = Of(flight);
            string front = fs?.FrontId ?? flight.Mission?.FrontId;
            return flight.Returning ? "Front support, coming home" : flight.Mission?.HoldSince != null ? $"Front support, over the {Phrase(front)}" : MissionLine(front);
        }

        // Where it is, for the MISSION panel: "Korea front, near Kaesong".
        private string WhereOver(string frontId, GeoPoint at)
        {
            KeyCityDefinition city = _state.Definition.AllKeyCities().OrderBy(c => GeoPoint.DistanceNm(new GeoPoint(c.lat, c.lon), at)).FirstOrDefault();
            return city != null ? $"{Phrase(frontId)}, near {city.name}" : Phrase(frontId);
        }

        // The MISSION panel's line over a flight going home, whose list then offers Refuel from a tanker (OrdersMenu.CanBeRefuelled). (A sortie whose squadron is on the front has its own list (FrontEntries), no tanker in it, and nothing to order but Recall: no line.)
        public string GoingHomeStep(Flight flight) => Of(flight) != null ? null : $"Going home ({flight.ReturnReason}): a tanker can still be sent to it.";

        // (The panel's UNDER WAY lines.)
        public List<(string Label, string Value)> UnderWay(Flight flight)
        {
            var lines = new List<(string, string)>();
            FrontSupport fs = Of(flight);
            if (fs == null)
                return lines;
            GeoPoint point = flight.Mission?.Point ?? fs.Point;
            SideIntel intel = MissionPreview.ThreatPicture(_state, _catalog, flight.SideId);
            string known = $"{MissionPreview.DescribeThreats(MissionPreview.ThreatsNear(intel, flight.Position, now: _state.Now))} within {MissionPreview.ThreatNm:0} nm";
            const string fire = "about 1 aircraft in 25 a day, over the front";
            if (flight.Returning)
            {
                Home home = _air.HomeOf(flight);
                double minutes = home == null ? 0 : 60 * home.WayNm(flight.Position, flight.SpeedKnots) / Math.Max(1, flight.SpeedKnots);
                lines.Add(("Where", $"on the way home to {home?.Name ?? "base"}"));
                lines.Add(("Home", $"in about {Math.Max(1, Math.Round(minutes)):0} min, then re-arms"));
                lines.Add(("Next launch", When(fs.NextLaunch)));
                lines.Add(("Known threats", known));
                return lines;
            }
            lines.Add(("Where", WhereOver(fs.FrontId, point)));
            if (flight.Mission?.HoldSince is DateTime since)
            {
                lines.Add(("Over it", $"bombing, about {Math.Max(1, Math.Ceiling(StayMinutes - (_state.Now - since).TotalMinutes)):0} min left"));
                lines.Add(("Known threats", "enemy fighters can intercept"));
            }
            else
            {
                lines.Add(("Transit", $"about {Math.Max(1, Math.Ceiling(60 * GeoPoint.DistanceNm(flight.Position, point) / Math.Max(1, flight.SpeedKnots))):0} min to the front"));
                lines.Add(("Known threats", known));
            }
            lines.Add(("Ground fire", fire));
            return lines;
        }

        // ("Your order" under them: the words, the line, whether it reads green.)
        public (string Verdict, string Line, bool Good) Verdict(Flight flight)
        {
            FrontSupport fs = Of(flight);
            AdmiraltyOrder order = fs == null ? null : OrderOf(fs);
            if (order == null)
                return (null, null, false);
            string title = $"Air support on the {Phrase(fs.FrontId)}";
            bool today = order.AirDays.Contains(SortieDay(fs));
            int over = Math.Min(FrontEffects.AirFull, AircraftOver(order.SideId, fs.FrontId));
            string effect = over > 0 ? $" {over} aircraft, enemy attack and defence −{100 * FrontEffects.AirShare(over):0} %." : "";
            if (today)
                return ("Today has counted", $"{title}: {DaysFlown(order)}.{effect}", true);
            if (flight.Returning)
                return ("Today has not counted", $"{title}: {DaysFlown(order)}.", false);
            return ("Today will count once it reaches the front", $"{title}: {DaysFlown(order)}; reaching the front makes it {order.Progress + 1:0}.", true);
        }
    }
}
