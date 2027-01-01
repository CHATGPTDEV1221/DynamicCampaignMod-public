using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework N6) What the Logistics panel (Sea lanes, Bases, Depots), the base screen
    // and the map's airlift paths read of the lanes, worked out here so the tests can check it (the UI isn't built into them):
    // - a side's own lanes, worst first (LanesOf): quality and where its weakest segment is, the escort level, that segment's causes in the
    //   map tooltip's words (CauseLines, shared with UI/Map/LaneLayer), strain, ask, capacity and the inflow a day (InflowOf);
    // - what holds a base's inflow back (LimitOf): the weakest segment, the merchant tonnage (strain past 100 %), a struck depot;
    // - escort changes: what a raise costs today and why it is refused (EscortRefusal: the same rule as LaneAttrition.SetEscortLevel);
    // - the base sliders' steps (Step: 5 % each, 0-100 %);
    // - the side's pool line (PoolLine) and strain;
    // - the airlifts drawn on the map (AirliftShown, AirliftEnds; the tooltip made only when hovered, AirliftTip): ours always, the enemy's
    //   only while the player's side sees the flight and has identified it (or with the fog off), its type and count as its contact saw
    //   them, never its cargo;
    // - the tooltips' texts built from the rules' constants.
    // Fog: only the viewer's own lanes are listed with escorts and causes; an enemy segment's causes go through Lanes.FogSafe.
    internal static class LogisticsReadout
    {
        // The base sliders' step (weapons and fuel, 0-100 % of the base's own full stock, in steps of 5 %).
        public const double LimitStep = 0.05;

        // A slider moved by `steps` (each LimitStep), on the grid of steps, clamped to 0-100 %.
        public static double Step(double value, int steps) => Math.Max(0, Math.Min(1, Math.Round(value / LimitStep + steps) / Math.Round(1 / LimitStep)));

        // "85 %", "no tonnage" (asked with nothing to carry it), "no ask" (nothing asked).
        public static string StrainText(double strain) =>
            double.IsInfinity(strain) || double.IsNaN(strain) ? "no tonnage" : strain <= 0 ? "no ask" : $"{strain * 100:0} %";

        // A segment's causes as the map's tooltip words them ("−30  Submarine contact", the points first), as `viewer` may see them
        // (Lanes.FogSafe), then a struck depot of its lanes ("Yokosuka depot struck: its output −50 % until 5 Jun 02:00Z").
        public static List<string> CauseLines(CampaignState state, LaneSegment segment, LaneSegmentState record, string viewer)
        {
            var lines = new List<string>();
            if (record != null)
                foreach (LaneCause cause in Lanes.FogSafe(record, viewer))
                    lines.Add($"{(cause.Points > 0 ? "+" : "−")}{Math.Abs(cause.Points):0}  {cause.Text}");
            if (segment != null)
                lines.AddRange(segment.Lanes.Select(l => l.FromId).Distinct().OrderBy(id => id, StringComparer.Ordinal)
                    .Select(id => DepotStrikes.Cause(state, id)).Where(t => t != null));
            return lines;
        }

        // --- Lanes ---------------------------------------------------------------------------------------------

        internal sealed class LaneLine
        {
            public SupplyLane Lane;
            public LaneFlowRow Row;
            public string Key, Name, From, To;
            public double Quality, Strain, AskT, CapacityT, InflowT, OutputCut;
            public LaneCondition Condition;
            public StrainLevel StrainLevel;
            public LaneSegment Weakest;
            public string WeakestPlace;
            public EscortLevel Level;
            public List<string> Causes = new List<string>();
        }

        // A side's own lanes into bases it holds (its view: escorts and causes are its own), the worst first: the lowest quality, then the
        // highest strain, then by name.
        public static List<LaneLine> LanesOf(CampaignSim sim, string sideId)
        {
            CampaignState state = sim.State;
            SideFlow flow = sim.Flow.FlowOf(sideId);
            var lines = new List<LaneLine>();
            foreach (SupplyLane lane in sim.Lanes.Network.LanesOf(sideId))
            {
                BaseDefinition from = state.Base(lane.FromId), to = state.Base(lane.ToId);
                if (from == null || to == null || state.OwnerOf(to.id) != sideId)
                    continue;
                LaneFlowRow row = flow.Rows.FirstOrDefault(r => r.Lane.Key == lane.Key);
                var (quality, weakest) = sim.Lanes.QualityOf(lane);
                var line = new LaneLine
                {
                    Lane = lane, Row = row, Key = lane.Key, Name = lane.Name, From = from.name, To = to.name, Quality = quality,
                    Condition = Lanes.ConditionOf(quality), Weakest = weakest, WeakestPlace = weakest != null ? CampaignLogs.Place(state, weakest.Mid) : "",
                    Level = LaneAttrition.LevelOf(state, lane),
                    Strain = row?.Strain ?? 0, AskT = row?.AskT ?? 0, CapacityT = row?.CapacityT ?? 0, InflowT = InflowOf(row), OutputCut = row?.OutputCut ?? 0,
                };
                line.StrainLevel = LaneFlow.StrainLevelOf(line.Strain);
                line.Causes = CauseLines(state, weakest, weakest != null ? sim.Lanes.StateOf(weakest) : null, sideId);
                lines.Add(line);
            }
            return lines.OrderBy(l => l.Quality).ThenByDescending(l => double.IsInfinity(l.Strain) ? double.MaxValue : l.Strain)
                .ThenBy(l => l.Name, StringComparer.Ordinal).ToList();
        }

        // About what a lane brings a day now (t): what its depot can give it, cut by a strike, at most its capacity a day, times its quality.
        public static double InflowOf(LaneFlowRow row) =>
            row == null ? 0 : Math.Max(0, Math.Min(row.AvailT * (1 - row.OutputCut), row.CapacityT)) * row.Quality / 100;

        // What holds a lane's inflow back now, in a few words: its weakest segment below 100 % ("its weakest segment, 64 %, 40 nm from
        // Midway"), the merchant tonnage (strain past 100 %), its depot struck, its depot's stocks holding its ask under LittleToSpare of
        // what its base's lack asks; null when nothing does.
        public const double LittleToSpare = 0.5;

        // ((Audit L46) A lane that asks nothing because its depot has nothing to give, not because its base needs nothing: its base lacks
        // enough to ask 1 t a day from a depot with plenty (LackT / AskDays, the old "nothing needed" line), yet it asks under 1 t. The ask
        // is min(lack / AskDays, avail) item by item, so only the depot's stocks can hold it there; a base a few tonnes short of a full
        // depot lacks too little to ask 1 t a day, and is not starved. (Decided on the ask, mixed items too: a depot with 1 t
        // of something the base hardly lacks is no reason to call it "nothing more needed".)
        public static bool Starved(LaneFlowRow row) => row != null && row.LackT >= LaneFlow.AskDays && row.AskT < 1;

        // (Audit L46) Its depot's stocks holding its lack's ask (a trunk's storage aside) under LittleToSpare of what that lack asks
        // (LackT / AskDays). (Only when the stocks are what cut the ask: not when its merchant tonnage is what binds.)
        public static bool LittleSpare(LaneFlowRow row) =>
            row != null && row.LackT >= LaneFlow.AskDays && row.AskT - row.AskStoreT < row.LackT / LaneFlow.AskDays * LittleToSpare;

        public static string LimitOf(CampaignSim sim, LaneFlowRow row)
        {
            if (row == null)
                return null;
            var parts = new List<string>();
            var (quality, weakest) = sim.Lanes.QualityOf(row.Lane);
            if (weakest != null && quality < 99.5)
                parts.Add($"its weakest segment, {quality:0} % ({Lanes.ConditionOf(quality).ToString().ToLowerInvariant()}), {CampaignLogs.Place(sim.State, weakest.Mid)}");
            if (row.AskT >= 1 && row.Strain > LaneFlow.StrainRed)
                parts.Add($"merchant tonnage (strain {StrainText(row.Strain)})");
            if (row.OutputCut > 0)
                parts.Add($"{row.From.name} depot struck (output −{row.OutputCut * 100:0} %)");
            // ((Audit L46) Its depot with little of what it lacks to give (lost its own depot, a hub whose trunk is gone).)
            if (Starved(row) || LittleSpare(row))
                parts.Add($"{row.From.name}'s stocks ({(Starved(row) ? "nothing" : "little")} to spare)");
            return parts.Count == 0 ? null : string.Join("; ", parts);
        }

        // The base screen's supply line for a base supplied over a lane: "Inflow about 1,200 t a day over the lane from Pearl Harbor
        // (asks 1,500 t a day). Limited by its weakest segment, 64 % (contested), 40 nm from Midway." Null for a base with no lane.
        public static string InflowLine(CampaignSim sim, BaseDefinition b)
        {
            LaneFlowRow row = sim.Flow.RowOf(b);
            if (row == null)
                return null;
            // ((F17) Its depot just changed: nothing comes before the first delivery from the new one, said first.)
            string first = FirstDelivery(sim, b);
            string limit = LimitOf(sim, row);
            // ((Audit L46) A depot with nothing to spare asks nothing too: not "nothing needed" (Starved; the limit says why).)
            string head = Starved(row)
                ? $"Supplied over the sea lane from {row.From.name}: nothing comes now."
                : row.AskT < 1
                ? $"Supplied over the sea lane from {row.From.name}: nothing more needed now."
                : $"Inflow about {Lanes.AboutTonnes(InflowOf(row))} a day over the sea lane from {row.From.name} (asks {Lanes.AboutTonnes(row.AskT)} a day, strain {StrainText(row.Strain)}).";
            return (first != null ? first + " Then: " : "") + head + (limit != null ? $" Limited by {limit}." : " Nothing limits it.");
        }

        // (F17: the 48 h made visible to the player) A base whose depot changed and whose lane from the new one hasn't
        // delivered yet: "First delivery from Norfolk in about 31 h (its depot was changed)."; null otherwise.
        public static string FirstDelivery(CampaignSim sim, BaseDefinition b)
        {
            if (!(sim.Flow.FirstDeliveryOf(b) is (DateTime at, BaseDefinition from)))
                return null;
            double hours = Math.Max(1, Math.Ceiling((at - sim.State.Now).TotalHours));
            // ((F17) The depot it was changed to lost within the 48 h: said, and where it comes from instead.)
            if (sim.Flow.LostDepotOf(b) is BaseDefinition lost)
                return $"Its new depot, {lost.name}, was lost; first delivery from {from.name} in about {hours:0} h.";
            return $"First delivery from {from.name} in about {hours:0} h (its depot was changed).";
        }

        // --- Deliveries (1.0.1 package 7, item 2, the "Deliveries and raids" design) ----------------------------------------------

        // The Bases list's NEXT: when a base's lane next delivers ("4 h"); an airfield that draws from its port "hourly"; a depot "makes its
        // own" (on two lines in the narrow column); "" for one no lane reaches.
        public static string NextCell(CampaignSim sim, BaseDefinition b, bool depot, bool drawing)
        {
            if (depot)
                return "makes its own";
            if (drawing)
                return "hourly";
            return sim.Flow.DeliveriesInto(b) is (SupplyLane _, LaneDelivery record) ? $"{HoursTo(sim.State, record.Next):0} h" : "";
        }

        private static double HoursTo(CampaignState state, DateTime when) => Math.Max(1, Math.Ceiling((when - state.Now).TotalHours));

        // One delivery of the last three: "06:50Z · 210 of 260 t", the share that arrived and the share held back of its own bar, its quality then.
        internal sealed class PastDelivery
        {
            public string Text, Tip;
            public double LoadedT, ArrivedT;
        }

        // The selected base's Deliveries block: the lane's rhythm, the next one (when, about what it brings), the last three, what raids and
        // threats held back (every cause of its weakest segment now, the points each costs; what was held back stays at the depot), and what
        // sinkings cost the merchant fleet. Null for a base no lane of its own supplies.
        internal sealed class DeliveriesReadout
        {
            public string Rhythm, Next, NoneYet;
            public readonly List<PastDelivery> Last = new List<PastDelivery>();
            // "Held back": its share in amber ("−21 %"), then the words, the costing causes (in the warning ink), the rest.
            public string HeldShare, HeldText, HeldCauses, HeldTail;
            public string Sunk;
        }

        public static DeliveriesReadout Deliveries(CampaignSim sim, BaseDefinition b)
        {
            if (!(sim.Flow.DeliveriesInto(b) is (SupplyLane lane, LaneDelivery record)) || sim.State.Base(lane.FromId) is not BaseDefinition from)
                return null;
            CampaignState state = sim.State;
            var readout = new DeliveriesReadout
            {
                Rhythm = $"a ship from {from.name} every {LaneFlow.IntervalMinHours:0} to {LaneFlow.IntervalMaxHours:0} hours",
            };
            // Next: when, and about what it would bring if it sailed now (its avail and quality, at most its capacity over the hours between).
            LaneFlowRow row = sim.Flow.RowOf(b);
            string when = $"in about {HoursTo(state, record.Next):0} h ({TimeText.At(record.Next, state.Now)})";
            double hours = Math.Max(0, Math.Min(LaneFlow.MaxCarryHours, (record.Next - record.Last).TotalHours));
            double arrives = row == null || row.AvailT <= 0 || row.CapacityT <= 0 ? 0 : Math.Min(row.AvailT * (1 - row.OutputCut), row.CapacityT * hours / 24) * row.Quality / 100;
            if (arrives < 0.5)
                readout.Next = $"{when} · nothing to bring now";
            else
            {
                double fuel = arrives * (row.AvailShipFuelT + row.AvailJetFuelT) / row.AvailT, weapons = arrives - fuel;
                readout.Next = $"{when} · about {Lanes.AboutTonnes(arrives)}: fuel {Lanes.AboutTonnes(fuel)}, weapons {Lanes.AboutTonnes(weapons)}";
            }
            // The last three, the oldest first.
            if (record.Recent.Count == 0)
                readout.NoneYet = "no deliveries recorded yet";
            foreach (LaneDeliveryRecord past in record.Recent)
                readout.Last.Add(new PastDelivery
                {
                    LoadedT = past.LoadedT, ArrivedT = past.ArrivedT,
                    Text = $"{TimeText.At(past.At, state.Now)} · {Lanes.AboutTonnes(past.ArrivedT).Replace(" t", "")} of {Lanes.AboutTonnes(past.LoadedT)}",
                    Tip = $"{TimeText.At(past.At)}: {Lanes.AboutTonnes(past.ArrivedT)} of {Lanes.AboutTonnes(past.LoadedT)} arrived, the lane at {past.Quality:0} %",
                });
            // Held back: over the last three, then every cause of its weakest segment now, as the lane's tooltip words them, with their points.
            if (record.Recent.Count > 0)
            {
                double loaded = record.Recent.Sum(r => r.LoadedT), held = Math.Max(0, loaded - record.Recent.Sum(r => r.ArrivedT));
                readout.HeldShare = loaded > 0 && held >= 0.5 ? $"−{held / loaded * 100:0} %" : "none";
                readout.HeldText = held >= 0.5 ? $": {Lanes.AboutTonnes(held).Replace(" t", "")} of {Lanes.AboutTonnes(loaded)} stayed at {from.name} (not lost)." : ": all that was loaded arrived.";
                var (quality, weakest) = sim.Lanes.QualityOf(lane);
                LaneSegmentState segment = weakest != null ? sim.Lanes.StateOf(weakest) : null;
                List<LaneCause> causes = segment == null ? new List<LaneCause>() : Lanes.FogSafe(segment, lane.SideId).ToList();
                string Cause(LaneCause c) => $"{LowerFirst(c.Text)} {(c.Points > 0 ? "+" : "−")}{Math.Abs(c.Points):0}";
                if (weakest != null && (quality < 99.5 || causes.Count > 0))
                {
                    readout.HeldText += $" The lane's weakest segment, {CampaignLogs.Place(state, weakest.Mid)}, is at {quality:0} %" + (causes.Count > 0 ? ": " : ".");
                    readout.HeldCauses = string.Join(", ", causes.Where(c => c.Points <= 0).Select(Cause));
                    string helping = string.Join(", ", causes.Where(c => c.Points > 0).Select(Cause));
                    bool none = LaneAttrition.LevelOf(state, lane) == EscortLevel.None;
                    readout.HeldTail = (helping.Length > 0 ? (readout.HeldCauses.Length > 0 ? ", " : "") + helping : "") + (none ? "; no escorts bought." : causes.Count > 0 ? "." : "");
                }
            }
            // Sunk: the merchant tonnage sunk on our lanes lately, off the pool every lane shares.
            double sunk = state.SeaLanes.Sinkings.Where(s => s.SideId == lane.SideId && (state.Now - s.When).TotalDays <= Lanes.SinkingDays).Sum(s => s.Tonnes);
            if (sunk >= 0.5)
            {
                double pool = state.SeaLanes.TonnageOf(lane.SideId);
                readout.Sunk = $"Raids on our lanes sank about {Lanes.AboutTonnes(sunk)} of shipping in {Lanes.SinkingDays:0} days: our merchant fleet is {sunk / Math.Max(1, pool + sunk) * 100:0} % smaller, so every lane carries less.";
            }
            return readout;
        }

        private static string LowerFirst(string text) => string.IsNullOrEmpty(text) ? text : char.ToLowerInvariant(text[0]) + text.Substring(1);

        // --- Escorts -----------------------------------------------------------------------------------------

        // What raising a lane to `level` costs today (the day's difference, LaneAttrition.SetEscortLevel); 0 for the same or a lower level.
        public static int RaiseCost(CampaignState state, SupplyLane lane, EscortLevel level) =>
            Math.Max(0, LaneAttrition.CostOf(level) - LaneAttrition.CostOf(LaneAttrition.LevelOf(state, lane)));

        // Why a lane can't be set to `level` now (a raise without the points for today), or null.
        public static string EscortRefusal(CampaignState state, SupplyLane lane, EscortLevel level)
        {
            if (lane == null)
                return "No such lane.";
            int extra = RaiseCost(state, lane, level), have = state.PointsOf(lane.SideId);
            return extra > 0 && have < extra ? $"Not enough points: {extra} needed for today (you have {have:N0})." : null;
        }

        // --- The pool ----------------------------------------------------------------------------------------

        // "Merchant fleet 112,000 t, 60 % of what the lanes need (187,000 t); regrows 1,900 t a day (1 % of the need) up to 100 %."
        public static string PoolLine(CampaignSim sim, string sideId)
        {
            double need = sim.Flow.NeedOf(sideId), have = sim.Flow.TonnageOf(sideId), share = sim.Flow.PoolShareOf(sideId);
            if (need <= 0)
                return $"Merchant fleet {Lanes.AboutTonnes(have)}: no lane of ours to carry for.";
            return $"Merchant fleet {Lanes.AboutTonnes(have)}, {share * 100:0} % of what the lanes need ({Lanes.AboutTonnes(need)}); "
                   + (have >= need ? "at full strength." : $"regrows {Lanes.AboutTonnes(LaneFlow.GrowthShare * need)} a day ({LaneFlow.GrowthShare * 100:0} % of the need) up to 100 %.");
        }

        // --- Airlift paths --------------------------------------------------------------------------------------

        // Whether the player's map shows an airlift flight: ours always; any with the fog off; the enemy's under the fog only while the
        // player's side sees it (a fresh contact, SideIntel.Sees) and has identified it (an unidentified air contact isn't
        // known to be an airlift).
        public static bool AirliftShown(CampaignState state, Flight flight)
        {
            if (flight?.Airlift == null)
                return false;
            if (state.IsPlayerSide(flight.SideId) || !ContactMarkers.Fogged(state, flight))
                return true;
            // ((Rework O3) Not while held as a datum: ContactMarkers.PlayerContact.)
            return state.IntelOf(state.PlayerSideId).Sees(flight.Id, state.Now) && ContactMarkers.PlayerContact(state, flight.Id) is Contact c && c.Identified;
        }

        // An airlift's path: from where it flew from (its fleet's field) to the field it serves (one turned back with its load: from that field
        // home). False when either end is unknown. Cheap (no text, nothing made): the map asks it at each refresh.
        public static bool AirliftEnds(CampaignState state, Flight flight, out BaseDefinition from, out BaseDefinition to)
        {
            from = to = null;
            if (flight?.Airlift == null)
                return false;
            BaseDefinition fleetField = state.Base(state.Squadron(flight.SquadronId)?.BaseId ?? "");
            BaseDefinition home = state.Base(flight.LandingBaseId ?? "") ?? fleetField;
            BaseDefinition field = state.Base(flight.Airlift.FieldId ?? "") ?? state.Base(flight.Airlift.ToBaseId ?? "");
            BaseDefinition origin = fleetField ?? home;
            if (field == null || origin == null)
                return false;
            (from, to) = flight.Returning ? (field, home ?? origin) : (origin, field);
            return true;
        }

        // An airlift's tooltip, made when it is hovered: ours with its transports, way, arrival and cargo; the enemy's (under the fog) with the
        // type and count its contact saw (not the flight's own), its way and arrival, never its cargo.
        public static (string Head, string Body) AirliftTip(CampaignState state, IUnitCatalog catalog, Flight flight)
        {
            if (!AirliftEnds(state, flight, out BaseDefinition from, out BaseDefinition to))
                return ("Airlift", "");
            bool ours = state.IsPlayerSide(flight.SideId), back = flight.Returning;
            double[] hours = Movement.HoursToRoutePoints(flight, state.Now);
            string eta = hours.Length > 0 ? $"arrives {TimeText.At(state.Now.AddHours(hours[hours.Length - 1]), state.Now)}" : "arriving";
            string Type(string ini) => catalog.Aircraft(ini)?.DisplayName ?? ini;
            string aircraft;
            Contact contact = ContactMarkers.Fogged(state, flight) ? ContactMarkers.ContactOf(state, flight) : null;
            if (contact != null)
            {
                aircraft = contact.Units.Count > 0
                    ? Story.Join(contact.Units.GroupBy(u => u).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {Type(g.Key)}"))
                    : $"{contact.Count} transport{(contact.Count == 1 ? "" : "s")}";
            }
            else
            {
                int n = flight.Airframes.Count;
                aircraft = $"{n} {Type(flight.UnitIni)}";
            }
            BaseDefinition served = state.Base(flight.Airlift.ToBaseId ?? "") ?? to;
            string head = $"{(ours ? "Our" : "Enemy")} airlift to {served.name}{(back ? ", turned back" : "")}";
            string cargo = ours
                ? $"Cargo: {Supply.Describe(Supply.Scaled(flight.Airlift.Cargo, flight.Airlift.Airframes == 0 ? 1 : Math.Min(1, (double)flight.Airframes.Count / flight.Airlift.Airframes)))}"
                  + (back ? " (going back into stock where it lands)" : "")
                : "Cargo not known to us";
            return (head, $"{aircraft} · from {from.name} to {to.name} · {eta}\n{cargo}");
        }

        // --- Tooltip texts (from the rules' constants, so they follow them) ------------------------------------

        public static string StrainRule => $"green under {LaneFlow.StrainAmber * 100:0} %, amber to {LaneFlow.StrainRed * 100:0} %, red past it";

        public static string SideStrainTip =>
            $"All our lanes' asks a day over what the merchant fleet lets them carry: {StrainRule}. Past {LaneFlow.StrainRed * 100:0} % the bases ask for more than the lanes "
            + "can bring (buy tonnage in the Depots tab, lower the bases' limits, or set priorities)";

        public static string QualityTip =>
            $"The quality of its weakest segment: what arrives is cut by it. Secure from {Lanes.SecureAt:0} %, interdicted under {Lanes.InterdictedBelow:0} %";

        public static string LaneStrainTip => $"What its base asks a day over what the lane can carry: {StrainRule}";

        public static string BaseStrainTip => $"What it asks a day over what its lane can carry: {StrainRule} (it fills more slowly than it asks)";

        public static string EscortsTip =>
            $"None free, Light {LaneAttrition.LightCost}, Strong {LaneAttrition.StrongCost} points a day a lane. Light cuts the threat and what an attack sinks by "
            + $"{LaneAttrition.LightCut * 100:0} %, Strong by {LaneAttrition.StrongCut * 100:0} %; on a shared trunk the best level counts";

        public static string LanesHelp =>
            "Each depot supplies its bases over a sea lane, drawn on the map with its quality. What a lane brings is cut by its weakest segment: enemy submarines "
            + $"and surface groups in its corridor, enemy airfields within {Lanes.AirfieldReachNm:0} nm and recent sinkings lower it; our warships there raise it, a "
            + $"Cover lane order more. Escorts are paid in points each day; a lane under {Lanes.InterdictedBelow:0} % costs war will each day.";

        public static string StepDownTip => $"{LimitStep * 100:0} % less";

        public static string StepUpTip => $"{LimitStep * 100:0} % more";

        public static string LimitsTip =>
            "How much of its own full stock this base asks its lane for, weapons and fuel apart, in steps of "
            + $"{LimitStep * 100:0} % (100 %: all it can hold). Lower a base you don't need full, to leave the tonnage to others";

        public static string PriorityTip =>
            "Supply priority: when the merchant fleet can't carry every base's ask, its tonnage goes "
            + $"High {LaneFlow.WeightOf(SupplyPriority.High):0}, Medium {LaneFlow.WeightOf(SupplyPriority.Medium):0}, Low {LaneFlow.WeightOf(SupplyPriority.Low):0} by weight, "
            + "and a depot short of stock shares it by the same weights.";

        public static string DepotDamageTip =>
            $"Each air or missile strike that counts cuts what the depot sends down every lane by {DepotStrikes.CutPerStrike * 100:0} % for "
            + $"{DepotStrikes.CutHours / 24:0} days, {DepotStrikes.CutMost * 100:0} % at most";
    }
}
