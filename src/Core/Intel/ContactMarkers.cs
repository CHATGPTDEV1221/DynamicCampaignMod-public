using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;
using FlightLabels = DynamicCampaignMod.Core.Sim.FlightLabels;

namespace DynamicCampaignMod.Core.Intel
{
    // (0.25, audit F01, F26, F59) The groups on the player's map (Game/Mirror/MapMirror's symbols, UI/Map/ConvoyLayer's dots), in
    // the bottom bar and in the Intelligence panel, as the player's side knows them:
    // - ours, and every enemy group with the fog off: as they are, while at sea or in the air;
    // - the enemy's under the fog: a contact each, where last seen, until it is forgotten (Detection.ForgetAfterHours; an air
    //   contact shown GoneAirHours only) or our sensors look at that spot closely and find it empty (Detection.ClearEmptySpots),
    //   the same whether its group lives on or not. A group gone from the sea since (sunk, in port, merged into another, landed)
    //   stays as it was last seen, fading, as the side doesn't know it is gone (F59: it vanished at once, and an identified contact
    //   turned "Unknown surface contact"): the group the map drew for it before (its symbol kept as it was), else one made up from
    //   what the contact saw of it (StandIn: after a load).
    // A convoy is a convoy's dot when ours, with the fog off, or once identified; an unidentified one is a plain surface contact
    // among the groups (F26: its dot told it was a convoy). Nothing of an enemy group is shown beyond its contact (F01: its dot
    // opened the task force panel, with its true course, cargo and ships).
    internal static class ContactMarkers
    {
        // Under the fog of war: an enemy group, known only by the player's contact on it.
        public static bool Fogged(CampaignState state, Mover mover) =>
            state.Definition.fogOfWar && mover != null && !state.IsPlayerSide(mover.SideId);

        // The player's contact on `mover` (by its id), or null.
        public static Contact ContactOf(CampaignState state, Mover mover) =>
            mover != null && state.IntelOf(state.PlayerSideId).Contacts.TryGetValue(mover.Id, out Contact c) ? c : null;

        // Still on the map as the player knows it: ours (and any with the fog off) while at sea or in the air; the enemy's under
        // the fog while we hold a contact on it, wherever it is now (an air contact, only GoneAirHours after last seen: Lapsed). The
        // bottom bar shows a group picked while this holds.
        public static bool OnMap(CampaignState state, Mover mover)
        {
            if (mover == null)
                return false;
            if (!Fogged(state, mover))
                return ReferenceEquals(state.Mover(mover.Id), mover);
            return ContactOf(state, mover) is Contact c && !Lapsed(state, c) && !HeldAsDatum(state, c.MoverId);
        }

        // ((Rework O3: a group held as a datum hides its old firm marker, only the cone shows, and drops its old firm contact everywhere for
        // the player) The player's side holds the group (by its id) only as a datum at the last
        // sweep (SideIntel.Datums): its old firm contact, kept in SideIntel.Contacts (the sweep and the AI's flat tables go on with it), is for the
        // player as if it weren't there meanwhile: not drawn, listed or picked (OnMap, Enemies, the arrows), nor briefed, deployed, counted
        // among a mission's threats or a battle's known enemy, an airlift shown or a raid warned of (PlayerContact, Holds: the one predicate
        // every player-facing reader goes through); it comes back as it was once the datum goes, if still within its hours. (Only the player's
        // side has datums; an older save's or a cleared datum, DatumOuterNm 0, hides nothing.)
        public static bool HeldAsDatum(SideIntel intel, int moverId) => intel.Datums.TryGetValue(moverId, out Contact datum) && datum.IsDatum;

        public static bool HeldAsDatum(CampaignState state, int moverId) => HeldAsDatum(state.IntelOf(state.PlayerSideId), moverId);

        // (Rework O3) A contact the side holds as one for its player: not held as a datum, and (`now` given) not lapsed (an air contact past its
        // GoneAirHours, as the map: Lapsed).
        public static bool Holds(SideIntel intel, Contact contact, DateTime? now = null) =>
            !HeldAsDatum(intel, contact.MoverId) && !(now is DateTime at && (at - contact.LastSeen).TotalHours > ShownHours(contact));

        // (Rework O3) The player's contact on the group of that id for what the player is told (briefings, the DEPLOY tab, warnings), or null:
        // none, or held as a datum now (HeldAsDatum).
        public static Contact PlayerContact(CampaignState state, int moverId)
        {
            SideIntel intel = state.IntelOf(state.PlayerSideId);
            return intel.Contacts.TryGetValue(moverId, out Contact c) && !HeldAsDatum(intel, moverId) ? c : null;
        }

        // Where it is shown: where it is; the enemy's under the fog where last seen.
        public static GeoPoint ShownAt(CampaignState state, Mover mover) =>
            Fogged(state, mover) && ContactOf(state, mover) is Contact c ? c.Position : mover.Position;

        // A convoy, as far as the player knows: ours or with the fog off, as it is; the enemy's under the fog once identified as one.
        public static bool IsConvoy(CampaignState state, Mover mover)
        {
            if (!Fogged(state, mover))
                return mover is TaskForce t && (t.Convoy != null || t.Id < 0 && ContactOf(state, t)?.Convoy == true);
            Contact contact = ContactOf(state, mover);
            return contact != null && contact.Identified && (contact.Convoy || mover is TaskForce known && known.Convoy != null);
        }

        // The enemy groups the player knows of, each with the player's contact on it (null with the fog off): with the fog off every
        // enemy group at sea or in the air; under it, a group a contact (the group at sea or in the air; else, gone from the sea
        // unbeknown to us, `drawn(id)`: the one the map shows for it already, so its symbol stays; else one made up from the
        // contact, StandIn; else, an older save's contact on a group in port, that group; else, nothing to show it by: left out).
        // (0.25) An air contact only for Detection.GoneAirHours after it was last seen, its flight still up or not
        // (Lapsed: display only, the contact is kept). `only`: the contacts wanted (ConvoyLayer: identified convoys), picked before
        // any stand-in is made for them; none with the fog off.
        public static List<(Mover Group, Contact Contact)> Enemies(CampaignState state, Func<int, Mover> drawn = null, Func<Contact, bool> only = null)
        {
            string player = state.PlayerSideId;
            if (!state.Definition.fogOfWar)
                return state.Movers.Where(m => !state.IsPlayerSide(m.SideId)).Select(m => (m, (Contact)null)).ToList();
            var atSea = new Dictionary<int, Mover>();
            foreach (Mover m in state.Movers)
                atSea[m.Id] = m;
            var enemies = new List<(Mover, Contact)>();
            foreach (Contact contact in state.IntelOf(player).Contacts.Values)
            {
                // ((Rework O3) Nor one held as a datum now: only its cone shows, HeldAsDatum.)
                if (only != null && !only(contact) || Lapsed(state, contact) || HeldAsDatum(state, contact.MoverId))
                    continue;
                Mover group = atSea.TryGetValue(contact.MoverId, out Mover live) ? live
                    : drawn?.Invoke(contact.MoverId) ?? CachedStandIn(contact) ?? state.TaskForces.FirstOrDefault(t => t.Id == contact.MoverId);
                if (group != null && !state.IsPlayerSide(group.SideId))
                    enemies.Add((group, contact));
            }
            return enemies;
        }

        // ((Rework Q4.5, shared with the map's labels) The groups the map draws as symbols: ours at sea and in the air (and one routed into port until
        // its slide is over), the enemy as far as the player knows him (Enemies; `drawn`: MapMirror's, a group gone from the sea kept as that one),
        // no convoy (UI/Map/ConvoyLayer draws those as dots).
        public static HashSet<Mover> OnTheMap(CampaignState state, Func<int, Mover> drawn = null)
        {
            var live = new HashSet<Mover>();
            foreach (Mover ours in state.Movers.Where(m => state.IsPlayerSide(m.SideId)))
                live.Add(ours);
            // ((0.26, 10d F) One of ours routed into port drawn until its slide there is over: MapMirror.Sliding.)
            foreach (RetreatSlide slide in state.Slides)
                if (state.TaskForces.FirstOrDefault(t => t.Id == slide.MoverId && !t.AtSea && state.IsPlayerSide(t.SideId)) is TaskForce docked)
                    live.Add(docked);
            foreach (var (enemy, _) in Enemies(state, drawn))
                live.Add(enemy);
            live.RemoveWhere(m => IsConvoy(state, m));
            return live;
        }

        // How strongly it is shown: 1 but for the enemy's under the fog, ((Rework O3) by its age step (ContactAge: 100 % fresh,
        // 65 % stale, 35 % old; an air contact's steps scaled to its hour), where it faded evenly from fresh to forgotten before (Contact.Visibility,
        // still the salvos' own).)
        public static double Visibility(CampaignState state, Mover mover)
        {
            if (!Fogged(state, mover) || !(ContactOf(state, mover) is Contact c))
                return 1;
            return ContactAge.Opacity(ContactAge.StepOf(c, state.Now));
        }

        // ((Rework O3) The name the map writes under an enemy group's symbol under the fog: its name as known (NameOf), with its
        // age badge once out of sight ("Unknown surface contact · 1 h 40") and "UNCONFIRMED" after 2 h ("Frunze Group · 6 h · UNCONFIRMED"):
        // by the contact alone, so a group sunk, docked, merged or out of sight reads the same. Ours and any with the fog off: its name. ((The
        // performance rule) Asked every frame by the map: the string is kept per contact and made again only when its name or its
        // badge's bucket changes, nothing allocated otherwise.)
        private sealed class LabelMemo
        {
            public string Name;
            public int Bucket = -1;
            public string Label;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Contact, LabelMemo> Labels =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Contact, LabelMemo>();

        // ((1.0.3, C5) A flight's: its squadron's name and number (Sim/FlightLabels: "18th TFW 1"), ours
        // and any with the fog off, and an enemy flight once identified ("A": his squadron's name, as the battle shows it); an unidentified one
        // as before ("Unknown aircraft"); a carrier's flights keep their callsigns. Kept per flight there: nothing made a frame.)
        public static string MapLabel(CampaignState state, Mover mover)
        {
            bool fogged = Fogged(state, mover);
            if (!fogged || !(ContactOf(state, mover) is Contact c))
                return (fogged ? null : FlightLabels.Label(state, mover)) ?? mover.Name;
            string name = c.Identified && c.Kind == ContactKind.Air && FlightLabels.Label(state, mover) is string squadron ? squadron : NameOf(state, mover);
            double hours = ContactAge.Hours(c, state.Now);
            // (In sight: bucket -1, the name alone.)
            int bucket = hours < ContactAge.InSightHours ? -1 : ContactAge.Bucket(hours);
            LabelMemo memo = Labels.GetOrCreateValue(c);
            if (memo.Label != null && memo.Bucket == bucket && ReferenceEquals(memo.Name, name))
                return memo.Label;
            memo.Name = name;
            memo.Bucket = bucket;
            memo.Label = bucket < 0 ? name
                : $"{name} · {ContactAge.Badge(bucket)}" + (ContactAge.Unconfirmed(bucket) ? $" · {ContactAge.UnconfirmedText}" : "");
            return memo.Label;
        }

        // (0.25) How long after it was last seen a contact is shown: an air contact Detection.GoneAirHours, its
        // flight still up or landed alike (the player can't tell which); any other until forgotten (Detection.ForgetAfterHours).
        public static double ShownHours(Contact contact) => contact.Kind == ContactKind.Air ? Detection.GoneAirHours : Detection.ForgetAfterHours;

        // A contact no longer shown (display only: it is kept until forgotten): an air contact last seen more than GoneAirHours ago.
        public static bool Lapsed(CampaignState state, Contact contact) => (state.Now - contact.LastSeen).TotalHours > ShownHours(contact);

        // The units its symbol is made of: the enemy's under the fog as its contact last saw them (its losses or reinforcements out
        // of sight aren't the player's to know), else (or an older save's contact, which saw none) as it is.
        public static List<string> UnitsOf(CampaignState state, Mover mover)
        {
            if (Fogged(state, mover) && ContactOf(state, mover) is Contact c && c.Units.Count > 0)
                return c.Units;
            return mover is TaskForce t ? t.Ships.Select(s => s.UnitIni).ToList() : mover is Flight f ? f.Airframes.Select(a => a.UnitIni).ToList() : new List<string>();
        }

        // Stand-ins made, by contact (until it is seen again: its picture may have changed), so the map's layers don't make a new one
        // on every refresh.
        private sealed class Made
        {
            public DateTime LastSeen;
            public Mover Group;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Contact, Made> StandIns =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Contact, Made>();

        private static Mover CachedStandIn(Contact contact)
        {
            Made made = StandIns.GetValue(contact, _ => new Made());
            if (made.Group == null || made.LastSeen != contact.LastSeen)
            {
                made.Group = StandIn(contact);
                made.LastSeen = contact.LastSeen;
            }
            return made.Group;
        }

        // A group gone from the sea as its contact last saw it (Contact.Remember): its id, side, name, flag and units (a flight for
        // an air contact), where last seen; null when the contact saw nothing of it (an older save's). Not in the campaign: for the
        // map and the panels only.
        internal static bool SameSymbol(Contact drawn, Contact seen) => drawn != null && seen != null &&
            drawn.MoverId == seen.MoverId && drawn.Kind == seen.Kind && drawn.Identified == seen.Identified &&
            drawn.Nation == seen.Nation && drawn.SideId == seen.SideId && drawn.Convoy == seen.Convoy &&
            drawn.Units.SequenceEqual(seen.Units);

        public static Mover StandIn(Contact contact, Mover retained = null)
        {
            if (contact?.Name == null || contact.SideId == null)
                return null;
            Mover group;
            if (contact.Kind == ContactKind.Air)
            {
                var flight = retained as Flight ?? new Flight();
                flight.UnitIni = contact.Units.FirstOrDefault();
                if (retained == null || !flight.Airframes.Select(a => a.UnitIni).SequenceEqual(contact.Units))
                {
                    flight.Airframes.Clear();
                    flight.Airframes.AddRange(contact.Units.Select(u => new Airframe { UnitIni = u }));
                }
                group = flight;
            }
            else
            {
                var taskForce = retained as TaskForce ?? new TaskForce();
                if (retained == null || !taskForce.Ships.Select(s => s.UnitIni).SequenceEqual(contact.Units))
                {
                    taskForce.Ships.Clear();
                    taskForce.Ships.AddRange(contact.Units.Select(u => new Hull { UnitIni = u }));
                }
                group = taskForce;
            }
            group.Id = contact.MoverId;
            group.SideId = contact.SideId;
            group.Name = contact.Name;
            group.Nation = contact.Nation;
            group.Position = contact.Position;
            return group;
        }

        // (Rework O1) The player's datums under the fog (SideIntel.Datums: groups a radar of ours sees only beyond its firm band),
        // drawn as a wedge from the sensor (UI/Map/DatumLayer); none with the fog off. Nothing else of the map, the panels or the briefings shows
        // them: no symbol, no name, no count, no exact place (O3/O6 restyle them).
        // ((Rework O2) Its ESM cones among them (the same dictionary), and the reveals enemy fire gave (SideIntel.Reveals: a
        // launch point's circle, a shooter's bearing) while still shown (Reveals.KeepHours).)
        public static List<Contact> Datums(CampaignState state) => Datums(state, new List<Contact>());

        // ((Perf: the campaign map must never chug) The same into `into` (cleared first; returned), in the same order, by plain
        // loops: the datum layer keeps one list for it (UI/Map/DatumLayer), filled again at each sweep.)
        public static List<Contact> Datums(CampaignState state, List<Contact> into)
        {
            into.Clear();
            if (!state.Definition.fogOfWar)
                return into;
            SideIntel intel = state.IntelOf(state.PlayerSideId);
            foreach (Contact d in intel.Datums.Values)
                if (d.IsDatum)
                    into.Add(d);
            foreach (Contact r in intel.Reveals)
                if (r.IsDatum && Reveals.Visibility(r, state.Now) > 0)
                    into.Add(r);
            // ((Rework O5) And its graded reports' areas while still shown (IntelReports.AreaHours).)
            foreach (Contact a in intel.ReportAreas)
                if (a.IsDatum && IntelReports.Visibility(a, state.Now) > 0)
                    into.Add(a);
            return into;
        }

        // A datum's wedge as the map draws it: the dotted line from the sensor out to its firm-band edge on the bearing
        // (Line), and the wedge's outline from there out to the reach, DatumHalfAngleDeg each side (Outline: inner arc, one side, the outer
        // arc, the other side, closed), `steps` points an arc.
        // (`apex`: where the wedge is drawn from, DatumApex (the sensor now); none given, where it was taken.)
        public static (GeoPoint From, GeoPoint Inner) DatumLine(Contact datum, GeoPoint? apex = null)
        {
            GeoPoint from = apex ?? datum.DatumFrom;
            return (from, GeoPoint.Offset(from, datum.DatumBearingDeg, datum.DatumInnerNm));
        }

        // ((Rework O2) A launch point's circle (Contact.IsCircle): its ring alone, 8 x `steps` points round DatumFrom at DatumOuterNm.)
        public static List<GeoPoint> DatumOutline(Contact datum, int steps = 6, GeoPoint? apex = null)
        {
            GeoPoint from = apex ?? datum.DatumFrom;
            var points = new List<GeoPoint>();
            if (datum.IsCircle)
            {
                for (int i = 0; i <= 8 * steps; i++)
                    points.Add(GeoPoint.Offset(from, i * 360.0 / (8 * steps), datum.DatumOuterNm));
                return points;
            }
            double left = datum.DatumBearingDeg - datum.DatumHalfAngleDeg, span = 2 * datum.DatumHalfAngleDeg;
            for (int i = 0; i <= steps; i++)
                points.Add(GeoPoint.Offset(from, left + span * i / steps, datum.DatumInnerNm));
            for (int i = steps; i >= 0; i--)
                points.Add(GeoPoint.Offset(from, left + span * i / steps, datum.DatumOuterNm));
            points.Add(points[0]);
            return points;
        }

        // ((The cones must keep up with fast-moving aircraft) Where a
        // radar's or an ESM's wedge is drawn from: its sensor's group or flight where it is now (Contact.DatumSensorId, while it is still at
        // sea or in the air), so the wedge stays on the aircraft between two sweeps; else where it was taken (a base's sensor, a reveal, a
        // report, an older save, a sensor gone). The wedge keeps its bearing and ranges from the sweep: carried along, not looked at again.
        public static GeoPoint DatumApex(CampaignState state, Contact datum) =>
            (datum.DatumOf == DatumKind.Radar || datum.DatumOf == DatumKind.Esm) && datum.DatumSensorId != 0 && state.Mover(datum.DatumSensorId) is Mover sensor
                ? sensor.Position : datum.DatumFrom;

        // ((1.0.4: no ring, the base is marked) The landing reports that name a base, of `datums`, that the map marks: for
        // each base the freshest one only (two reports on one base are one label, not two on top of each other). The others of that base are
        // not drawn at all; a report on a group at sea, or a landing on a beach, is not among them and keeps its ring.
        public static HashSet<Contact> BaseReportsShown(List<Contact> datums)
        {
            Dictionary<string, Contact> freshest = null;
            foreach (Contact d in datums)
                if (d.DatumOf == DatumKind.Report && d.ReportBaseId != null)
                {
                    freshest ??= new Dictionary<string, Contact>();
                    if (!freshest.TryGetValue(d.ReportBaseId, out Contact kept) || d.LastSeen > kept.LastSeen)
                        freshest[d.ReportBaseId] = d;
                }
            return freshest == null ? null : new HashSet<Contact>(freshest.Values);
        }

        // Its label's place carried along with the apex: as far along the axis as the sweep put it.
        public static GeoPoint DatumLabel(Contact datum, GeoPoint apex) =>
            datum.IsCircle ? datum.Position : GeoPoint.Offset(apex, datum.DatumBearingDeg, GeoPoint.DistanceNm(datum.DatumFrom, datum.Position));

        // What a datum is called on the map: "Unknown aircraft (datum)", "Unknown surface contact (datum)".
        // ((Rework O2) An ESM cone "Unknown emitter (ESM)", unidentified (O5/O6 may name the radar later); a launch point
        // "Missile launch point (datum)"; a shooter's bearing "Missile shooter's bearing (datum)".)
        public static string DatumName(Contact datum) => datum.DatumOf switch
        {
            DatumKind.Esm => "Unknown emitter (ESM)",
            DatumKind.LaunchPoint => "Missile launch point (datum)",
            DatumKind.ShooterBearing => "Missile shooter's bearing (datum)",
            // ((1.0.4) A landing report that names a base (Contact.ReportBaseId): "Landing reported (C4)", at the base, no ring.)
            DatumKind.Report when datum.ReportBaseId != null => $"Landing reported ({datum.Source})",
            // ((Rework O5) A graded report's area, its grade in Source: "Reported surface group (C3)".)
            DatumKind.Report =>$"Reported {(datum.Kind == ContactKind.Submarine ? "submarine" : "surface group")} ({datum.Source})",
            _ => (datum.Kind == ContactKind.Air ? "Unknown aircraft" : "Unknown surface contact") + " (datum)",
        };

        // What it is called: the enemy's under the fog by its name once identified (as last seen), else by what it looks like.
        public static string NameOf(CampaignState state, Mover mover)
        {
            if (!Fogged(state, mover) || !(ContactOf(state, mover) is Contact c))
                return mover.Name;
            return c.Identified ? c.Name ?? mover.Name
                : c.Kind == ContactKind.Air ? "Unknown aircraft" : c.Kind == ContactKind.Submarine ? "Submarine contact" : "Unknown surface contact";
        }
    }
}
