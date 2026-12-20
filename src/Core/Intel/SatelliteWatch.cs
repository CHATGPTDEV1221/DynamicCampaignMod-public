using System;
using System.Collections.Generic;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (Rework O4) The satellites at work in a campaign, under the fog of war (CampaignSim, each step):
    // - the passes of every side's satellites (SatelliteOrbits) over the theatre, worked out ONCE A GAME DAY for the next WindowHours (from an
    //   hour before the day's start, so a pass running over midnight is whole) and kept in time order of their ends; between days, a step costs
    //   two comparisons (a new day? the next pass over?);
    // - as each pass ends (Report, once per pass): the PLAYER's (their side's set: the KH-11 for a blue side, RORSAT and EORSAT for a red one, Red
    //   Tide's) reveals what is under its swath at that moment (Reveal): each enemy group at sea it sees (SatelliteOrbits' kinds: a camera's
    //   surface groups in daylight and not under heavy cloud, a radar's surface ships, an ELINT's radiating groups) becomes a firm contact, now,
    //   at its position (Detection.SatelliteFix: identified by a camera or a radar; an ELINT's firm but unidentified), which then ages like any
    //   other (O3); and each enemy port or airfield under it is looked at now by what the satellite can tell
    //   (Invasions.SatelliteLook): a camera (not under heavy cloud) everything, land units, ships in port and aircraft on the ground (the only
    //   one that counts aircraft); a radar only the ships in port (an airfield without a port is skipped); an ELINT only the radar sites
    //   (anti-ship batteries, SAM sites; the ground units kept as last seen). Every pass that found something, groups or bases alone (round
    //   114), posts a Notice ("KH-11 pass 14:20Z: 3 groups located, Vladivostok port updated"), none when it found nothing;
    // - the ENEMY's passes (shown to the player as warnings; the AI doesn't use what they see until P) store NOTHING for the AI
    //   side: the map shows their tracks and times (UI/Map/SatelliteLayer), and a routine message tells the player when one went over groups of
    //   theirs it would have seen ("Enemy RORSAT pass 14:20Z over 2 of our groups.", "Enemy EORSAT pass 14:20Z heard DESRON 15 radiating.";
    //   (Rework P8, package U) no word on EMCON or what the enemy may know: the game master knows where his groups are anyway).
    // The passes come from the game's seed (SatelliteOrbits.SetOf); only the moment they have been reported up to is saved
    // (CampaignState.SatellitesReportedThrough), so a loaded game goes on from it as the game kept would. Revision counts each change of the kept
    // list (a new day's passes, a pass reported): the map redraws on it.
    internal sealed class SatelliteWatch
    {
        public const double WindowHours = 48, LeadHours = 1;
        // (The map: the next passes' ground tracks, next ~12-24 h, kept readable) Each satellite's next pass, and up to LaterShown
        // more within ShowHours, faint.
        public const double ShowHours = 24;
        public const int LaterShown = 1;

        private readonly CampaignState _state;
        private readonly Detection _detection;
        private readonly Sim.Invasions _invasions;
        private List<Satellite> _satellites;
        private readonly List<SatellitePass> _passes = new List<SatellitePass>();
        private readonly List<Mover> _movers = new List<Mover>();
        private readonly HashSet<string> _looked = new HashSet<string>();
        private int _next;
        private DateTime _day = DateTime.MinValue;

        public SatelliteWatch(CampaignState state, Detection detection, Sim.Invasions invasions)
        {
            _state = state;
            _detection = detection;
            _invasions = invasions;
        }

        public int Revision { get; private set; }

        // Every side's satellites in this game (made once).
        public List<Satellite> All
        {
            get
            {
                if (_satellites == null)
                {
                    _satellites = new List<Satellite>();
                    foreach (SideDefinition side in _state.Definition.sides)
                        _satellites.AddRange(SatelliteOrbits.SetOf(_state, side));
                }
                return _satellites;
            }
        }

        // The passes not yet over, in order of their ends (kept: don't change it).
        public int Count => _passes.Count - _next;

        public SatellitePass this[int i] => _passes[_next + i];

        // Compute the same orbital timetable without running detections or generating reports.
        internal void DisplayAt(DateTime now)
        {
            if (!_state.Definition.fogOfWar || _state.Definition.bounds == null) return;
            if (now.Date != _day)
            {
                _state.SatellitesReportedThrough = now;
                Compute(now.Date);
            }
            while (_next < _passes.Count && _passes[_next].End <= now)
            {
                _next++;
                Revision++;
            }
        }

        public void Update()
        {
            if (!_state.Definition.fogOfWar || _state.Definition.bounds == null)
                return;
            DateTime now = _state.Now;
            if (_state.SatellitesReportedThrough == default)
                _state.SatellitesReportedThrough = now;
            if (now.Date != _day)
                Compute(now.Date);
            while (_next < _passes.Count && _passes[_next].End <= now)
            {
                Report(_passes[_next]);
                _next++;
                Revision++;
            }
            _state.SatellitesReportedThrough = now;
        }

        // The day's passes: every satellite's from LeadHours before `day` for WindowHours, those not yet reported, ordered by their ends.
        private void Compute(DateTime day)
        {
            _day = day;
            _passes.Clear();
            _next = 0;
            DateTime from = day.AddHours(-LeadHours), to = day.AddHours(WindowHours);
            foreach (Satellite sat in All)
                SatelliteOrbits.PassesInto(sat, _state.Definition.bounds, from, to, _passes, _state.IsPlayerSide(sat.SideId));
            _passes.RemoveAll(p => p.End <= _state.SatellitesReportedThrough);
            _passes.Sort((a, b) => a.End != b.End ? a.End.CompareTo(b.End) : string.CompareOrdinal(a.Satellite.Id, b.Satellite.Id));
            Revision++;
        }

        // The passes the map shows: each satellite's next pass (`next`) and up to LaterShown of its later ones within ShowHours
        // (`later`), into the caller's kept lists.
        // ((O4) None without the fog (nothing was worked out, and the sets and their duty count are never made for such a game.)
        public void ShownInto(List<SatellitePass> next, List<SatellitePass> later)
        {
            next.Clear();
            later.Clear();
            if (!_state.Definition.fogOfWar || _passes.Count == 0)
                return;
            DateTime until = _state.Now.AddHours(ShowHours);
            foreach (Satellite sat in All)
            {
                int shown = 0;
                for (int i = _next; i < _passes.Count && shown <= LaterShown; i++)
                {
                    SatellitePass p = _passes[i];
                    if (p.Satellite != sat)
                        continue;
                    if (shown > 0 && p.Time > until)
                        break;
                    (shown == 0 ? next : later).Add(p);
                    shown++;
                }
            }
        }

        // A pass over: the player's reveals, the enemy's warns (Update, as each ends; the tests' own passes).
        public void Report(SatellitePass pass)
        {
            string player = _state.PlayerSideId;
            if (player == null)
                return;
            string said = pass.Player ? Tell(pass, Reveal(pass)) : Warn(pass, player);
            // ((Rework O6, "Last passes") The pass and what it told, kept for the INTELLIGENCE window (not saved: a loaded game
            // lists only the passes over since).
            Recent.Insert(0, new RecentPass { Pass = pass, Text = said ?? (pass.Player ? "Nothing found under its swath." : "None of our groups under it.") });
            if (Recent.Count > RecentKept)
                Recent.RemoveAt(Recent.Count - 1);
        }

        // ((Rework O6) A pass reported: what it said (its Notice or warning), newest first, the last RecentKept.)
        public sealed class RecentPass
        {
            public SatellitePass Pass;
            public string Text;
        }

        public const int RecentKept = 6;
        public readonly List<RecentPass> Recent = new List<RecentPass>();

        // What a pass found: the groups located and the bases looked at (their names).
        public struct Finding
        {
            public int Groups;
            public List<string> Bases;
        }

        // The pass of a satellite of `pass.Satellite.SideId` reveals what is under its swath now: the enemy groups it sees as firm
        // contacts (Detection.SatelliteFix), the enemy ports and airfields as inspected (Invasions.SatelliteLook). The box culls first; a base's
        // place (a port and the airfield beside it) is looked at once.
        public Finding Reveal(SatellitePass pass)
        {
            var found = new Finding { Bases = new List<string>() };
            Satellite sat = pass.Satellite;
            string side = sat.SideId;
            _state.MoversInto(_movers);
            foreach (Mover m in _movers)
            {
                if (m.SideId == side || !(m is TaskForce group) || !pass.Covers(m.Position) || !Sees(sat, group))
                    continue;
                _detection.SatelliteFix(side, group, sat.Source, identified: sat.Kind != SatelliteKind.Elint);
                found.Groups++;
            }
            _looked.Clear();
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                string holder = _state.OwnerOf(b.id);
                if (holder == null || holder == side)
                    continue;
                GeoPoint at = _state.Position(b);
                if (!pass.Covers(at) || sat.Kind == SatelliteKind.Camera && Cloudy(at))
                    continue;
                string key = _invasions.PlaceKey(b);
                BaseDefinition place = _state.Definition.Base(key) ?? b;
                // (A radar counts ships in port only: an airfield with no port beside it tells it nothing.)
                if (sat.Kind == SatelliteKind.Radar && place.kind == BaseKind.AirBase || !_looked.Add(key))
                    continue;
                _invasions.SatelliteLook(side, b, sat.Kind);
                found.Bases.Add(PlaceName(place));
            }
            return found;
        }

        // "Vladivostok port", "Khabarovsk airfield"; a name that says it already ("Kadena AB", "Elmendorf Air Base", "Misawa Airfield") as it is.
        public static string PlaceName(BaseDefinition place)
        {
            string name = place.name ?? "";
            if (place.kind != BaseKind.AirBase)
                return name + " port";
            foreach (string said in new[] { " AB", " Air Base", " Airfield", " Air Field", " Airbase" })
                if (name.EndsWith(said, StringComparison.OrdinalIgnoreCase))
                    return name;
            return name + " airfield";
        }

        // Whether `sat` sees `group` (under its swath): a camera a surface group (or a surfaced boat) not under heavy cloud; a radar a surface
        // group; an ELINT a radiating one (Emcon.Radiates, search radars to hear: a submarine group has none).
        public bool Sees(Satellite sat, TaskForce group)
        {
            switch (sat.Kind)
            {
                case SatelliteKind.Elint:
                    return Emcon.Radiates(_state, group) && !_detection.EmittersOf(group).Empty;
                default:
                    bool surface = _detection.KindOf(group) != ContactKind.Submarine || Detection.Surfaced(group, _movers);
                    return surface && !(sat.Kind == SatelliteKind.Camera && Cloudy(group.Position));
            }
        }

        // Heavy cloud where a camera looks (SatelliteOrbits.HeavyCloud on the weather now there; no weather: clear).
        private bool Cloudy(GeoPoint at) => _detection.Weather != null && SatelliteOrbits.HeavyCloud(_detection.Weather.At(at));

        // ((Rework O6) Returns what it told, null when nothing.)
        private string Tell(SatellitePass pass, Finding found)
        {
            if (found.Groups == 0 && found.Bases.Count == 0)
                return null;
            var text = new StringBuilder($"{pass.Name} pass {pass.Time:HH:mm}Z: ");
            if (found.Groups > 0)
                text.Append(pass.Satellite.Kind == SatelliteKind.Elint ? $"{found.Groups} radiating group{(found.Groups == 1 ? "" : "s")} located"
                    : $"{found.Groups} group{(found.Groups == 1 ? "" : "s")} located");
            if (found.Bases.Count > 0)
            {
                if (found.Groups > 0)
                    text.Append(", ");
                text.Append(found.Bases.Count <= 3 ? string.Join(", ", found.Bases) : $"{string.Join(", ", found.Bases.GetRange(0, 3))} and {found.Bases.Count - 3} more");
                text.Append(" updated");
            }
            text.Append('.');
            string told = text.ToString();
            _state.Tell(pass.Satellite.SideId, told, MessageKind.Contact, MessageLevel.Notice, pass.Label);
            return told;
        }

        // An enemy pass over the player's groups it would see: a routine warning, nothing stored for the AI. ((Rework O6) Returns
        // what it told, null when nothing.)
        private string Warn(SatellitePass pass, string player)
        {
            _state.MoversInto(_movers);
            int n = 0;
            Mover first = null;
            foreach (Mover m in _movers)
                if (m.SideId == player && m is TaskForce group && pass.Covers(m.Position) && Sees(pass.Satellite, group))
                {
                    n++;
                    first ??= m;
                }
            if (n == 0)
                return null;
            string groups = n == 1 ? $"{first.Name}" : $"{n} of our groups";
            // ((Rework P8, package U, view 9) No promise about EMCON or what the enemy may know: the game master knows anyway.)
            string text = pass.Satellite.Kind == SatelliteKind.Elint
                ? $"Enemy {pass.Name} pass {pass.Time:HH:mm}Z heard {groups} radiating."
                : $"Enemy {pass.Name} pass {pass.Time:HH:mm}Z over {groups}.";
            _state.Tell(player, text, MessageKind.Contact, MessageLevel.Routine, first.Position, first.Id);
            return text;
        }
    }
}
