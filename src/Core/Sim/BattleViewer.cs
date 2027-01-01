using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // The drawing surface consumes only the current public picture. A guest
    // supplies the same geometry and local selection without running an exchange.
    internal interface IBattlePlot
    {
        int Index { get; }
        string SelectedRow { get; }
        double BandNm { get; }
        bool Done { get; }
        (double X, double Y, double Span) Extent(double scale);
        (double X, double Y) RingCentre();
        double RingNm();
        (double Radar, double Sam) Ranges(int id);
        (double X, double Y)? Spot(int id, double scale);
        List<BattleViewer.Mark> Marks(double scale);
        List<BattleViewer.Sector> Sectors();
        List<BattleViewer.Track> Tracks();
        HashSet<int> Selected();
        void Select(int id);
        void SelectRow(string row);
        void ClearSelection();
    }

    // (0.26, battle viewer, auto-resolve 8b) What the battle viewer shows,
    // worked out here, free of Noesis, so that it is tested; UI/Viewer draws it. A watched auto-resolve (WeaponExchange.Start) frame by
    // frame (BandFrame), and the player's hand on it (ViewerOrders).
    // ((0.26, battle viewer redesign, auto-resolve 10c: so that the player can easily see what is happening; ten rules:)
    // - playback: each band plays BandSeconds at x1 (BandSecondsFor: about 48 s over the bands the battle may still fight, 8 to 12 s a band,
    //   the first picture StartSeconds), x2, x4 or paused (Speed 0); (10c, 4) each new half hour holds HoldSeconds on its banner before
    //   anything moves (Holding; the band's own time, Play, starts after it, so a battle still takes 30-60 s); Tick moves the clock and fights
    //   the next band when one has played; Skip fights the rest at once (the orders as they stand) and ends; Ended once the last frame has
    //   played: (10c, 6) the window stays on the battle, the report only when asked; (10c, 7) a replay (StartReplay) from the first half hour,
    //   its feed in full, back and forward by half hour (ReplayStep);
    // - the banner (Banner, 10c 4): "Phase 1 of up to 5: long range, 100 nm, from 80" and a line on why, under the fog (the nearest enemy
    //   held and how far, launchers not found, what is still coming and when: an enemy's only once seen);
    // - the plot (10c, 1-3): each unit's place on the battle's flat map (FrameUnit.X, Y in nm), eased from the band before (Place); framed
    //   on the whole engagement (Extent: the band's ring round our force, every group drawn, the sectors of unseen launchers), into the
    //   formation only at 12 nm and below or on a selection; a symbol a group (Marks: our task force one "Kitty Hawk group, 5 ships, 1 lost",
    //   a flight one "F-14A ×5"; its units when expanded, selected, or at close range), labels never stacked (Spread); the band's salvos
    //   (Tracks) each launched in turn and flying FlightSeconds from its shooter to its aim, its rounds' fates on arrival; one from a
    //   launcher the player doesn't hold from its sector (Sectors: the true bearing rounded to a compass point of 45°, at the band's span,
    //   SectorFor, never its place);
    // - the grid: a row a group (Rows: WeaponExchange.RowOf), ours first, the enemy's only once seen (its true group, only the units seen); its
    //   leader's name and a bar of one segment a unit, ours filled by its damage, the enemy's full and coloured by its state in the report's
    //   words; (10c, 10) a column each standard band, 200, 100, 40, 25, 12, 3 nm, whether fought or not (BattleLogs.Columns: "100 nm, from
    //   80"; one not fought says why); a cell what the group fired and hit in the band, what hit it and what it lost;
    // - selection (a unit, or a row): highlighted on the plot and the grid, a details card (Card), the feed filtered to it;
    // - (10c, 5) the event feed (Feed: BattleLogs.Feed of the report so far, a card an attack, the defences folded in), the band being played
    //   card by card as its salvos fly; the raw log one click away (LogLines, the report's tables);
    // - cues for the game's combat sounds: a launch, a hit, one of ours lost (Cues, drained by the UI).
    // Names: BattleLogs.Names of the report so far, its unidentified enemies numbered by first detection (BattleLog.Numbers: the same numbers
    // in the viewer, the report and the history, never changing). Fog: nothing of an enemy unit the player hasn't detected is shown, on the
    // plot, the grid, the card or the banner (Visible); a shooter of his never seen fires from its coarse sector; our aircraft are placed only
    // against what he holds (Geometry.Plot).
    internal sealed class BattleViewer : IBattlePlot
    {
        double IBattlePlot.BandNm => Current.Nm;
        bool IBattlePlot.Done => Current.Done;
        public (double Radar, double Sam) Ranges(int id)
        {
            var unit = Shown(id);
            return unit?.State == FrameState.Fighting && (unit.Ours || Known(id))
                ? (unit.RadarNm, unit.SamNm) : (0, 0);
        }
        public const double StartSeconds = 3, MinBandSeconds = 8, MaxBandSeconds = 12, TargetSeconds = 48, FlightSeconds = 1.6, HoldSeconds = 2;
        // A band's salvos are launched over this share of its play; units ease to their new places over EaseShare; states change at ShowStates.
        public const double LaunchShare = 0.7, EaseShare = 0.33, ShowStates = 0.85;
        // (10c, 1) The view: from the close-range formation to the opening band's ring (200 nm round our force) and its sectors.
        public const double MinViewNm = 3, MaxViewNm = 480;
        // (10c, 3) An unseen launcher's sector: a compass point's width, at the band's range less and more SectorShare of it.
        public const double SectorDegrees = 45, SectorShare = 0.125;
        public static readonly double[] Speeds = { 0, 1, 2, 4 };

        // ((The auto-resolve speed is saved and reused) The playing speed the player last picked (the mod's options,
        // Game/Session/ModOptions.ViewerSpeed), each battle and session opening at it: one of the playing Speeds (x1, x2, x4); anything else
        // (an older options file's 0, a hand-edited value) x1.
        public static double PlayingSpeed(double saved) => Speeds.Any(s => s > 0 && Math.Abs(s - saved) < 1e-9) ? saved : 1;
        public static readonly string[] CompassNames = { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };

        public enum CellState
        {
            NotYet,
            Untouched,
            Damaged,
            Hard,
            Lost,
        }

        public enum Cue
        {
            Launch,
            Hit,
            Alert,
        }

        public sealed class Segment
        {
            public int LogId;
            public double Fill;
            public CellState State;
        }

        public sealed class Cell
        {
            public int Key;
            public CellState State;
            public string Text = "";
            public int Fired, Hits, Taken, Lost;
        }

        public sealed class Row
        {
            public string Key, Leader;
            public bool Ours, Aircraft, Ships;
            public int LeaderId = -1;
            public readonly List<int> Units = new List<int>();
            public readonly List<Segment> Segments = new List<Segment>();
            public readonly List<Cell> Cells = new List<Cell>();
            // Expanded: a row a unit (Units of one), Key "<row>#<log id>".
            public readonly List<Row> Members = new List<Row>();
            // (The engine's rows it stands for (ViewerOrders' keys): one, or each ship's helicopters for "ships' helicopters".)
            public readonly List<string> OrderKeys = new List<string>();
            // Our row of ships still in the fight: its radars (true radiating), what was ordered for the next band, and whether it may be told
            // to break off or switch its radars.
            public bool Radiating, CanBreakOff, CanSwitchRadars, BreakOffOrdered;
            public bool? RadarsOrdered;
            // ((0.26, battle viewer: the carrier at bay is the player's choice) A carrier group that can hold at its
            // launch distance now (BandFrame.Holds), whether it is ordered to from the next band (ViewerOrders.HoldsAtRange; default hold) and
            // whether it held in the band shown.)
            public bool CanHold, Holding, Held;
        }

        public sealed class Track
        {
            public int Salvo, From, To;
            public bool Ours;
            public LogPhase Phase;
            public string Weapon;
            public int Rounds, Hits, Stopped, Missed;
            // (Its rounds that got through: hits, and hits on a target already gone.)
            public int Through;
            // 0 launched, 1 arrived; below 0 not yet launched.
            public double Progress;
            // ((The fog) Fired by an enemy the player doesn't hold.) ((10c, 3) It comes from its sector: Compass its
            // compass point (0 north, clockwise), FromX, FromY the sector's middle on the plot (nm), nothing of where the shooter is.)
            public bool Unseen;
            public int Compass = -1;
            public double FromX, FromY;
            // (When it arrives, in the band's play time (after the banner's hold): the feed tells it from then.)
            public double Arrive;
        }

        // (10c, 3) An unseen launcher's sector: its compass point, the band's span (nm from our force's middle), the words.
        public sealed class Sector
        {
            public int Compass;
            public double Lo, Hi;
            public string Label = "";
        }

        // (10c, 2) A symbol on the plot: a group's (its units' middle) or a unit's.
        public sealed class Mark
        {
            public string Key, Row, Label = "";
            // The unit, or the group's leader (its symbol's kind and side).
            public int LogId;
            public bool Group, Ours, Known, Lost, Faded, Helicopter, Sam;
            // ((Ships always spread) The leader's symbol of a group of ships: it carries the group's name.)
            public bool Leads;
            public BattleUnitKind Kind;
            public double X, Y;
            public readonly List<int> Units = new List<int>();
        }

        public sealed class Card
        {
            public string Title = "", Kind = "", State = "", Damage = "", Left = "", Fired = "", HitBy = "";
            // ((Rework Q3.5) The window's picture of it: its log id, whether the player knows what it is (ours, or identified: only then its unit
            // file and nation, the fog's rule for the name), its state as the grid colours it and its kind.)
            public int LogId = -1;
            public bool Identified;
            public string UnitIni, Nation;
            public CellState Condition;
            public BattleUnitKind UnitKind;
        }

        private readonly ExchangeSteps _steps;
        private readonly BattlePlan _plan;
        private readonly IUnitCatalog _catalog;
        private readonly Func<ICollection<string>, Func<BattleUnit, Scoring.Sight>> _sightFor;
        private readonly string _player;
        public readonly List<BandFrame> Frames = new List<BandFrame>();
        private readonly List<Cue> _cues = new List<Cue>();
        // (Each frame's report so far, under the fog, and what is told from it: names, the report's tables, the feed (made when first asked),
        // what the player knows of each unit, the phases it may still fight.)
        private readonly List<BattleReport> _reports = new List<BattleReport>();
        private readonly List<List<(string Name, bool Known)>> _names = new List<List<(string, bool)>>();
        private readonly List<BattleLogs.View> _views = new List<BattleLogs.View>();
        private readonly Dictionary<int, List<BattleLogs.FeedCard>> _feeds = new Dictionary<int, List<BattleLogs.FeedCard>>();
        private readonly List<List<int>> _sights = new List<List<int>>();
        private readonly List<int> _upTo = new List<int>();
        private readonly List<HashSet<int>> _seenUpTo = new List<HashSet<int>>();
        // (While a band's banner holds, what the player held before it: its own contacts come with its tracks.)
        private HashSet<int> _everSeen => _seenUpTo[Math.Max(0, Math.Min(Index, _seenUpTo.Count - 1) - (Holding && Index > 0 ? 1 : 0))];

        // Whether the player holds an enemy unit now (its band's contact; the band before's while the banner holds).
        private bool HeldNow(FrameUnit u) => u != null && (Holding ? In(Before, u.LogId)?.Contact ?? false : u.Contact);
        private int At => Math.Min(Index, _reports.Count - 1);
        // (What the player knows of each unit as shown: while the banner holds, the frame before's.)
        private int PublicBand => Math.Max(0, At - (Holding && Index > 0 && !Replaying ? 1 : 0));
        private List<int> SightsShown => _sights[PublicBand];
        // Cues already given, by salvo and what (0 launch, 1 arrival) and by unit lost.
        private readonly HashSet<(int, int)> _cued = new HashSet<(int, int)>();
        private readonly HashSet<int> _lostCued = new HashSet<int>();

        // The frame being played (Frames' index) and the clock in it (seconds at x1).
        public int Index { get; private set; }
        public double Clock { get; private set; }
        public double Speed { get; set; } = 1;
        public bool Ended { get; private set; }
        // ((10c, 7) Played again from the first half hour, after the end: each band's feed shown in full.)
        public bool Replaying { get; private set; }
        // The battle fought to its end (its outcome known): no more orders, whatever frame a replay shows.
        public bool Over => _steps.Done;
        public ViewerOrders Orders => _steps.Orders;
        public AutoResolve.Outcome Outcome => _steps.Outcome;
        public string Player => _player;
        public BattlePlan Plan => _plan;

        // The selection: a unit (log id) or a row (its key); none: -1 and null.
        public int SelectedUnit { get; private set; } = -1;
        public string SelectedRow { get; private set; }
        public readonly HashSet<string> Expanded = new HashSet<string>(StringComparer.Ordinal);

        public BattleViewer(ExchangeSteps steps, BattlePlan plan, IUnitCatalog catalog, Func<ICollection<string>, Func<BattleUnit, Scoring.Sight>> sightFor)
        {
            _steps = steps;
            _plan = plan;
            _catalog = catalog;
            _sightFor = sightFor ?? (_ => null);
            _player = plan.Engagement.PlayerSideId;
            Add(_steps.Next());
        }

        public BandFrame Current => Frames[Index];

        // Each frame's units by log id (looked up every frame by the plot: no scan of the list each time).
        private readonly Dictionary<BandFrame, Dictionary<int, FrameUnit>> _byId = new Dictionary<BandFrame, Dictionary<int, FrameUnit>>();

        private FrameUnit In(BandFrame frame, int logId)
        {
            if (frame == null)
                return null;
            if (!_byId.TryGetValue(frame, out var units))
                _byId[frame] = units = frame.Units.GroupBy(u => u.LogId).ToDictionary(g => g.Key, g => g.First());
            return units.TryGetValue(logId, out FrameUnit u) ? u : null;
        }

        // ((The escorts' helicopters, four rows "SH-2F (Ticonderoga-class (Mk-26))" ...: one) A unit's row as the viewer
        // groups it: the engine's (WeaponExchange.RowOf), but a side's ships' own helicopters aloft (each ship's wing row "<side>/w<tag>" of
        // helicopters only) one row, "<side>/helicopters". The orders still go to the engine's rows (Row.OrderKeys).
        public const string HelicoptersKey = "/helicopters";
        private HashSet<string> _helicopterRows;

        public string RowKey(FrameUnit u)
        {
            if (_helicopterRows == null)
                _helicopterRows = new HashSet<string>(Frames[0].Units.GroupBy(o => o.Row)
                    .Where(g => g.Key.Contains("/w") && g.All(o => o.Kind == BattleUnitKind.Aircraft && o.Helicopter)).Select(g => g.Key), StringComparer.Ordinal);
            int slash = u.Row.IndexOf('/');
            return _helicopterRows.Contains(u.Row) && slash > 0 ? u.Row.Substring(0, slash) + HelicoptersKey : u.Row;
        }

        // Whether an enemy unit was ever held by the player up to the frame shown (or the one before it: what it showed so far), and whether
        // it may be shown at all: ours always, an enemy once held. Nothing of one never held is shown anywhere (plot, grid, card).
        public bool EverSeen(int logId) => _everSeen.Contains(logId);

        public bool Visible(FrameUnit u) => u != null && (u.Ours || _everSeen.Contains(u.LogId));
        private BandFrame Before => Index > 0 ? Frames[Index - 1] : null;
        public ExchangeLog Log => Frames[Frames.Count - 1].Log;

        // --- Playback --------------------------------------------------------------------------------------------------------------

        // How long a frame plays at x1: the first picture StartSeconds; a band TargetSeconds over the bands fought so far and those the
        // battle may still fight (the standard bands below its range), MinBandSeconds to MaxBandSeconds, its banner's hold among it; the last
        // frame (the outcome) none.
        public static double BandSecondsFor(BandFrame frame, int fought)
        {
            if (frame == null || frame.Done)
                return 0;
            if (frame.Round < 0)
                return StartSeconds;
            // ((Allocations; Place asks it of every unit) A loop, no closure.)
            int still = 0;
            foreach (double b in WeaponExchange.BandNm)
                if (b < frame.Nm - 1e-9)
                    still++;
            return Math.Max(MinBandSeconds, Math.Min(MaxBandSeconds, TargetSeconds / Math.Max(1, fought + still)));
        }

        public double BandSeconds => BandSecondsFor(Current, Current.Round + 1);

        private bool IsBand => Current.Round >= 0 && !Current.Done;

        // ((10c, 4) A new half hour holds on its banner first: nothing moves for HoldSeconds, (real seconds whatever
        // the speed: Tick).)
        public bool Holding => !Ended && IsBand && Clock < HoldSeconds;

        // The band's own time (after its banner's hold) and how long it plays.
        private double Play => IsBand ? Math.Max(0, Clock - HoldSeconds) : Clock;
        // ((Rework Q3.5) What of the clock the grid and the card read: the hold, and whether the band's hits have landed (Shown, Fill). The
        // window's unit list is rebuilt when this, the frame or an order moves, not with every tick of the clock.)
        public int RowsPhase => (Holding ? 1 : 0) + (Play < ResultTime ? 0 : 2);
        // The shortest band can still have a final salvo in flight at
        // 85 percent. Reveal its results everywhere on the same tick.
        private int _revealBand = -1;
        private double _revealAt;
        private double ResultTime
        {
            get
            {
                if (Index == _revealBand) return _revealAt;
                _revealAt = ShowStates * PlaySpan;
                if (IsBand)
                {
                    var tracks = Tracks();
                    if (tracks.Count > 0) _revealAt = Math.Max(_revealAt, tracks[tracks.Count - 1].Arrive);
                }
                _revealBand = Index;
                return _revealAt;
            }
        }

        private double PlaySpan => Math.Max(1e-6, IsBand ? BandSeconds - HoldSeconds : BandSeconds);

        // Time passes (`seconds` real, at the speed set): the next band is fought once this one has played; the last frame reached, it has
        // ended ((10c, 6) the window stays on the battle).
        // (The banner's hold passes in real seconds, the rest at the speed set.)
        public void Tick(double seconds)
        {
            if (Ended || Speed <= 0)
                return;
            double left = seconds;
            for (int guard = 0; left > 1e-12 && !Ended && guard < 1000; guard++)
            {
                if (Holding)
                {
                    double hold = Math.Min(left, HoldSeconds - Clock);
                    Clock += hold;
                    left -= hold;
                }
                else
                {
                    Clock += left * Speed;
                    left = 0;
                }
                Cues();
                if (!Ended && Clock >= BandSeconds - 1e-9)
                {
                    // (What is left of the step, in real seconds, goes on into the next frame.)
                    left += Math.Max(0, Clock - BandSeconds) / Speed;
                    Clock = 0;
                    Advance();
                    Cues();
                }
            }
        }
        private void Advance()
        {
            if (Index + 1 < Frames.Count)
                Index++;
            else if (!_steps.Done)
            {
                Add(_steps.Next());
                Index = Frames.Count - 1;
            }
            if (Current.Done)
            {
                Ended = true;
                Clock = 0;
            }
        }

        // Skip: the rest fought at once, the orders as they stand, and ended.
        public void Skip()
        {
            while (!_steps.Done)
                Add(_steps.Next());
            Index = Frames.Count - 1;
            Clock = 0;
            Ended = true;
            _cues.Clear();
        }

        // Back to a frame already fought, played from its start; past the battle's end, nothing is fought again.
        public void Replay(int index)
        {
            Index = Math.Max(0, Math.Min(Frames.Count - 1, index));
            Clock = 0;
            Ended = Current.Done;
        }

        // After the end, played again from a frame: Tick walks the frames kept.
        public void PlayFrom(int index)
        {
            Replay(index);
            Ended = false;
        }

        // ((10c, 7) The replay: from the first half hour (the first band's frame), each band's feed in full; the cues of the battle given
        // again as it plays.)
        public void StartReplay()
        {
            Replaying = true;
            _cued.Clear();
            _lostCued.Clear();
            _cues.Clear();
            PlayFrom(Frames.Count > 1 ? 1 : 0);
        }

        // ((10c, 7) Back or forward by a half hour in the replay (the first half hour to the end), playing on at the speed set.)
        public void ReplayStep(int by)
        {
            Replaying = true;
            int to = Math.Max(Frames.Count > 1 ? 1 : 0, Math.Min(Frames.Count - 1, Index + by));
            PlayFrom(to);
            if (Current.Done)
                Ended = true;
        }

        private void Add(BandFrame frame)
        {
            Frames.Add(frame);
            // (What the player has held so far, frame by frame: a replay shows no more than he knew then.)
            var held = new HashSet<int>(_seenUpTo.Count > 0 ? _seenUpTo[_seenUpTo.Count - 1] : new HashSet<int>());
            held.UnionWith(frame.Units.Where(u => !u.Ours && u.Contact).Select(u => u.LogId));
            _seenUpTo.Add(held);
            // (The report so far, under the fog as the campaign knows the enemy and what the battle found: names, the tables, the feed.)
            var destroyed = new HashSet<string>(frame.Log.Events.Where(e => e.Kind == LogEventKind.Lost && e.Unit >= 0 && e.Unit < frame.Log.Units.Count && frame.Log.Units[e.Unit].Tag != null)
                .Select(e => frame.Log.Units[e.Unit].Tag));
            var report = new BattleReport { PlayerSideId = _player, AutoResolved = true, Fog = true, Log = BattleLogs.Store(frame.Log, _plan, _catalog, _sightFor(destroyed)) };
            _reports.Add(report);
            _names.Add(BattleLogs.Names(report));
            _views.Add(BattleLogs.Render(report));
            _sights.Add(BattleLogs.Sights(report));
            // ((10c, 4) "Phase 1 of up to 5": the bands fought so far and the standard bands below this one, never fewer than said before.)
            // ((0.26, battle viewer: with the engine's speed-limited closing the half hours are fought at their
            // real distances, 80, 72, 65 ... nm, as many as the schedule set at the start: "up to M" honest) The count the first picture says
            // (its band and the standard bands below it), raised only by a half hour beyond it (a parting band).
            int upTo = frame.Round + 1;
            if (_upTo.Count == 0)
                upTo = frame.Done ? frame.Round + 1 : Math.Max(frame.Round, 0) + 1 + WeaponExchange.BandNm.Count(b => b < frame.Nm - 1e-9);
            _upTo.Add(Math.Max(upTo, _upTo.Count > 0 ? _upTo[_upTo.Count - 1] : 0));
        }

        // The game's sounds for what happened since the last call: a salvo of ours or theirs launched, a hit arriving, one of ours lost.
        public List<Cue> DrainCues()
        {
            var cues = _cues.ToList();
            _cues.Clear();
            return cues;
        }

        private void Cues()
        {
            foreach (Track t in Tracks())
            {
                // (A launch heard for missiles and strikes only, not guns, torpedoes nor air-to-air missiles.)
                if (t.Progress >= 0 && _cued.Add((t.Salvo, 0)) && (t.Phase == LogPhase.Missile || t.Phase == LogPhase.Strike))
                    _cues.Add(Cue.Launch);
                if (t.Progress >= 1 && t.Hits > 0 && _cued.Add((t.Salvo, 1)))
                    _cues.Add(Cue.Hit);
            }
            if (Play >= ResultTime || Current.Done)
                foreach (FrameUnit u in Current.Units.Where(u => u.Ours && u.State == FrameState.Lost))
                    if (_lostCued.Add(u.LogId))
                        _cues.Add(Cue.Alert);
        }

        // --- The banner ------------------------------------------------------------------------------------------------------------

        // ((10c, 4) "Phase 1 of up to 5: long range, 100 nm, from 80", and a line on why. The battle over: "Battle over" and why it ended
        // (the window adds the result).)
        public (string Title, string Why) Banner()
        {
            BandFrame f = Current;
            if (f.Done)
                return ("Battle over", Capital(EndCause));
            if (f.Round < 0)
                return ($"Contact, {f.Nm:0} nm apart: up to {_upTo[At]} half hours of fighting", Situation());
            string phase = $"Phase {f.Round + 1} of up to {_upTo[At]}";
            // ((0.26, auto-resolve 10d G: "Phase 4 of up to 6: medium range, 25 nm" had been shown under "Nearest enemy:
            // Yukan-class group, 143 nm off") A band whose range isn't where the forces are (ExchangeLog.Real: WeaponExchange.HeldRange) reads
            // the real distance to the nearest enemy ship, submarine or unit ashore held, by name once the player holds it on the plot ("Phase 4
            // of up to 6: stand-off range, 143 nm from Type 072 (Yukan) group"; while the banner holds, before the band's contacts are shown, "from
            // the nearest enemy held"), or "no contact held"; the line under it then names no nearest enemy of that row again.)
            if (f.Log.Real.TryGetValue(f.Key, out var real))
            {
                if (real.Nm < 0)
                    return ($"{phase}: no contact held", Situation());
                FrameUnit enemy = EverSeen(real.Unit) ? In(f, real.Unit) : null;
                string row = enemy != null ? RowKey(enemy) : null;
                return ($"{phase}: {BattleLogs.RangeName(real.Nm)}, {real.Nm:0} nm from {(row != null ? RowName(row) : "the nearest enemy held")}", Situation(row ?? ""));
            }
            BattleLogs.BandColumn column = Columns().FirstOrDefault(c => c.Fought && c.Key == f.Key);
            return ($"{phase}: {BattleLogs.RangeName(f.Nm)}, {column?.Title ?? $"{f.Nm:0} nm"}", Situation());
        }

        private static string Capital(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

        // ((10c, 4: "Subs 80 nm off; the Backfire raid 300 nm off, due next half hour"; under the fog only what the player knows) The nearest
        // enemy held and how far from our force; else launchers not found, or no contact yet; then what is still coming and when: ours, and
        // the enemy's only once seen (by the campaign or the battle), by the name the report gives it.
        // ((0.26, auto-resolve 10d G) `named`: the row the banner's title already names as the nearest held (its distance there): not again;
        // "" when it names none yet (the banner holding). Either way no "no enemy in contact now" under a title that has one held.)
        public string Situation(string named = null)
        {
            BandFrame f = Current;
            var parts = new List<string>();
            List<FrameUnit> ours = f.Units.Where(u => u.Ours && (u.State == FrameState.Fighting || u.State == FrameState.Leaving)).ToList();
            if (ours.Any(u => u.Kind != BattleUnitKind.Aircraft))
                ours = ours.Where(u => u.Kind != BattleUnitKind.Aircraft).ToList();
            // (While the banner holds, what the player knew before the band: its sights too.)
            List<int> sights = SightsShown;
            bool Seen(int id) => id >= 0 && id < sights.Count && sights[id] >= 1;
            // (While the banner holds, as the band before left it: its places and contacts.)
            BandFrame shown = Holding && Before != null ? Before : f;
            List<FrameUnit> held = shown.Units.Where(u => !u.Ours && (u.State == FrameState.Fighting || u.State == FrameState.Leaving)
                                                           && (shown.Round >= 0 ? u.Contact : Seen(u.LogId))).ToList();
            List<FrameUnit> own = shown.Units.Where(u => u.Ours && ours.Any(o => o.LogId == u.LogId)).ToList();
            if (held.Count > 0 && own.Count > 0)
            {
                var (enemy, nm) = held.Select(e => (e, own.Min(o => Math.Sqrt((o.X - e.X) * (o.X - e.X) + (o.Y - e.Y) * (o.Y - e.Y))))).OrderBy(p => p.Item2).First();
                if (RowKey(enemy) != named)
                    parts.Add($"nearest enemy: {RowName(RowKey(enemy))}, {nm:0} nm off");
            }
            else if (f.Round >= 0 && UnseenFired())
            {
                // (Nothing of how many: "Missiles from an unseen launch area (east)", the compass points of this
                // band's salvos from launchers not held.)
                List<int> from = Tracks().Where(t => t.Unseen && t.Progress >= 0 && t.Compass >= 0).Select(t => t.Compass).Distinct().OrderBy(c => c).ToList();
                parts.Add("missiles from an unseen launch area" + (from.Count > 0 ? $" ({string.Join(", ", from.Select(c => CompassNames[c]))})" : ""));
            }
            // ((10d G) Not while the title names the enemy held: one broken off, whom this line leaves out, is still held.)
            else if (named == null)
                parts.Add(f.Round < 0 ? "nothing of the enemy held yet" : _everSeen.Count > 0 ? "no enemy in contact now" : "no contact on the enemy yet");
            foreach (var row in f.Units.Where(u => u.State == FrameState.Coming && (u.Ours || Seen(u.LogId))).GroupBy(RowKey).Take(3))
            {
                FrameUnit first = row.First();
                int joins = row.Min(u => u.JoinsAt);
                string when = joins <= f.Round + 1 ? "due next half hour" : $"due in half hour {joins + 1}";
                double nm = row.Where(u => !double.IsNaN(u.ComingNm)).Select(u => u.ComingNm).DefaultIfEmpty(double.NaN).Min();
                parts.Add($"{(first.Ours ? "our " : "")}{RowName(row.Key)}{(double.IsNaN(nm) ? "" : $" {nm:0} nm off")}, {when}");
            }
            return Capital(string.Join("; ", parts));
        }

        // Whether a launcher the player doesn't hold has fired at us so far: in the bands before, or (this band's once
        // its track has started, not before).
        private bool UnseenFired()
        {
            ExchangeLog log = Current.Log;
            int upTo = Math.Min(Before?.Salvos ?? 0, log.Salvos.Count);
            for (int i = 0; i < upTo; i++)
            {
                LogSalvo s = log.Salvos[i];
                if (s.Shooter >= 0 && s.Aim >= 0 && log.Units[s.Shooter].SideId != _player && !_everSeen.Contains(s.Shooter))
                    return true;
            }
            return Tracks().Any(t => t.Unseen && t.Progress >= 0);
        }

        // A row as the banner and the plot name it: a flight by its aircraft ("F-14A ×5"), a group by its leader ("Kitty Hawk group"), a lone
        // unit by its name; only what the player may see of the enemy's.
        public string RowName(string row)
        {
            List<int> sights = SightsShown;
            List<FrameUnit> units = Current.Units.Where(u => RowKey(u) == row && (u.Ours || _everSeen.Contains(u.LogId) || u.LogId < sights.Count && sights[u.LogId] >= 1)).ToList();
            if (units.Count == 0)
                return "?";
            if (units.All(u => u.Kind == BattleUnitKind.Aircraft))
                return FlightName(row, units);
            FrameUnit leader = units.Where(u => u.Kind != BattleUnitKind.Aircraft).OrderBy(u => u.State == FrameState.Lost ? 1 : 0).ThenBy(u => u.LogId).First();
            return units.Count(u => u.Kind != BattleUnitKind.Aircraft) > 1 ? $"{Name(leader.LogId)} group" : Name(leader.LogId);
        }

        // A flight's label: an unidentified one by the report's name ("Unidentified flight 1 (10 aircraft)"), else by type and count
        // ("F-14A ×5"; a wing of several types "5 F-14A, 3 S-3A"), and how many of it were lost.
        // `aircraft` those of the flight drawn (lost ones among them), `lost` how many of them are.
        private string FlightLabel(List<FrameUnit> aircraft, int lost)
        {
            string tail = lost > 0 ? $", {lost} lost" : "";
            if (aircraft.Count == 0)
                return "?";
            if (!aircraft[0].Ours && !Known(aircraft[0].LogId))
                return Name(aircraft[0].LogId) + tail;
            var types = aircraft.GroupBy(u => Type(Name(u.LogId))).Select(g => (Type: g.Key, N: g.Count(u => u.State != FrameState.Lost))).ToList();
            if (types.All(t => t.N == 0))
                return string.Join(", ", types.Select(t => t.Type)) + $": {lost} lost";
            types = types.Where(t => t.N > 0).ToList();
            return (types.Count == 1 ? types[0].N > 1 ? $"{types[0].Type} ×{types[0].N}" : types[0].Type : string.Join(", ", types.Select(t => $"{t.N} {t.Type}"))) + tail;
        }

        // A flight's row by name (the grid, the plot, the banner alike): its FlightLabel, the ships' helicopters as "Ships' helicopters:
        // SH-2F ×4".
        // (The enemy's, not identified: "Ships' helicopters: 4 unidentified aircraft", not one flight's name.)
        public string FlightName(string row, List<FrameUnit> aircraft)
        {
            int lost = aircraft.Count(u => u.State == FrameState.Lost);
            if (!row.EndsWith(HelicoptersKey, StringComparison.Ordinal))
                return FlightLabel(aircraft, lost);
            if (aircraft.Count > 0 && !aircraft[0].Ours && !Known(aircraft[0].LogId))
                return $"Ships' helicopters: {aircraft.Count - lost} unidentified aircraft{(lost > 0 ? $", {lost} lost" : "")}";
            return "Ships' helicopters: " + FlightLabel(aircraft, lost);
        }

        // "F-14A (Kitty Hawk)" → "F-14A".
        private static string Type(string name)
        {
            int paren = name.IndexOf(" (", StringComparison.Ordinal);
            return paren > 0 ? name.Substring(0, paren) : name;
        }

        // --- The plot --------------------------------------------------------------------------------------------------------------

        // The band's salvos of attack (since the frame before), each launched in turn over LaunchShare of the band's play and flying
        // FlightSeconds; ((10c, 3) one from a launcher the player doesn't hold from its sector's middle.)
        // ((Allocations every frame) Worked out once a tick (the plot, the cues, the sectors and the feed ask often); the
        // list is shared, not to be changed.)
        private List<Track> _tracks;
        private (int, double, bool) _tracksAt = (-1, -1, false);

        public List<Track> Tracks()
        {
            if (_tracks != null && _tracksAt == (Index, Clock, Ended))
                return _tracks;
            _tracksAt = (Index, Clock, Ended);
            _tracks = MakeTracks();
            return _tracks;
        }

        // ((Rework Q3.5) The header's SALVOS: the attacks shown so far (those of the bands before, this band's as they launch: a launcher not held
        // shows only as a track from its sector, the count says no more) and those in the air now. Nothing allocated but the tick's Tracks.)
        public (int Fired, int Flying) SalvosShown()
        {
            BandFrame frame = Current;
            ExchangeLog log = frame.Log;
            bool band = IsBand;
            int upTo = Math.Min(band ? Before?.Salvos ?? 0 : frame.Salvos, log.Salvos.Count);
            if (_salvosCounted.Index != Index || _salvosCounted.UpTo != upTo)
            {
                int attacks = 0;
                for (int i = 0; i < upTo; i++)
                {
                    LogSalvo s = log.Salvos[i];
                    if (s.Shooter >= 0 && s.Aim >= 0 && s.Phase != LogPhase.AirDefence && s.Phase != LogPhase.MissileDefence)
                        attacks++;
                }
                _salvosCounted = (Index, upTo, attacks);
            }
            int fired = _salvosCounted.Attacks, flying = 0;
            if (band)
            {
                List<Track> tracks = Tracks();
                for (int i = 0; i < tracks.Count; i++)
                    if (tracks[i].Progress >= 0)
                    {
                        fired++;
                        if (tracks[i].Progress < 1)
                            flying++;
                    }
            }
            return (fired, flying);
        }

        private (int Index, int UpTo, int Attacks) _salvosCounted = (-1, -1, 0);

        private List<Track> MakeTracks()
        {
            var tracks = new List<Track>();
            BandFrame frame = Current, before = Before;
            if (frame.Round < 0 || frame.Done || before == null)
                return tracks;
            ExchangeLog log = frame.Log;
            int from = before.Salvos, to = Math.Min(frame.Salvos, log.Salvos.Count);
            var attacks = Enumerable.Range(from, Math.Max(0, to - from)).Where(i => log.Salvos[i].Shooter >= 0 && log.Salvos[i].Aim >= 0
                                                                                  && log.Salvos[i].Phase != LogPhase.AirDefence && log.Salvos[i].Phase != LogPhase.MissileDefence).ToList();
            double span = PlaySpan, play = Play;
            (double X, double Y)? centre = null;
            for (int k = 0; k < attacks.Count; k++)
            {
                LogSalvo s = log.Salvos[attacks[k]];
                double start = span * LaunchShare * k / Math.Max(1, attacks.Count);
                var track = new Track
                {
                    Salvo = attacks[k], From = s.Shooter, To = s.Aim, Ours = log.Units[s.Shooter].SideId == _player, Phase = s.Phase, Weapon = WeaponName(s.Weapon),
                    Rounds = s.Rounds, Hits = s.Results.Where(r => r.Fate == RoundFate.Hit).Sum(r => r.Count),
                    Stopped = s.Results.Where(r => r.Fate == RoundFate.ShotDown || r.Fate == RoundFate.Ciws || r.Fate == RoundFate.Guns || r.Fate == RoundFate.Decoyed).Sum(r => r.Count),
                    // (A hit on a target already gone got through, it didn't miss.)
                    Missed = s.Results.Where(r => r.Fate == RoundFate.Missed).Sum(r => r.Count),
                    Through = s.Results.Where(r => r.Fate == RoundFate.Hit || r.Fate == RoundFate.Overkill).Sum(r => r.Count),
                    // ((10c, 4) Nothing launched while the banner holds.)
                    Progress = Holding ? -1 : (play - start) / FlightSeconds,
                    Arrive = start + FlightSeconds,
                    Unseen = log.Units[s.Shooter].SideId != _player && !(In(Current, s.Shooter)?.Contact ?? false) && !(In(Before, s.Shooter)?.Contact ?? false),
                };
                if (track.Unseen && In(Current, s.Shooter) is FrameUnit shooter)
                {
                    centre = centre ?? RingCentre();
                    double bearing = Math.Atan2(shooter.X - centre.Value.X, shooter.Y - centre.Value.Y) * 180 / Math.PI;
                    var (compass, lo, hi) = SectorFor(bearing, frame.Nm);
                    double mid = (lo + hi) / 2, rad = compass * SectorDegrees * Math.PI / 180;
                    track.Compass = compass;
                    (track.FromX, track.FromY) = (centre.Value.X + mid * Math.Sin(rad), centre.Value.Y + mid * Math.Cos(rad));
                    // (The feed names the launcher by the compass point its sector first showed.)
                    if (track.Progress >= 0 && !_compass.ContainsKey((Index, s.Shooter)))
                        _compass[(Index, s.Shooter)] = compass;
                }
                tracks.Add(track);
            }
            return tracks;
        }

        // ((A background grid in the battle) The plot's grid spacing (and its scale bar's distance) for a view `span`
        // nm across: the smallest round step (GridSteps, 1-2-5) with at most GridMaxLines cells across (so about 5 to 12).
        public const double GridMaxLines = 12;
        public static readonly double[] GridSteps = { 0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 50, 100, 200 };

        public static double GridStep(double span)
        {
            foreach (double step in GridSteps)
                if (span / step <= GridMaxLines + 1e-9)
                    return step;
            return GridSteps[GridSteps.Length - 1];
        }

        // (The grid's step with hysteresis: the step shown (`current`, 0 none) kept while the view holds GridKeepFrom to
        // GridKeepTo of its cells across, else GridStep's (so a zoom easing round a threshold doesn't flicker between two spacings).
        public const double GridKeepFrom = 4.5, GridKeepTo = 12.5;

        public static double GridStepFrom(double current, double span) =>
            current > 0 && span / current >= GridKeepFrom && span / current <= GridKeepTo ? current : GridStep(span);

        // ((10c, 3; the fog) An unseen launcher's sector from its true bearing (degrees from north, clockwise) and the band's range: the
        // bearing rounded to the nearest compass point of SectorDegrees (what our ships see of the missiles coming in), the span the band's
        // range less and more SectorShare of it (rounded out to 5 nm from 20 nm up, to 1 nm below): nothing of its distance or its exact
        // bearing. A shooter anywhere in the same compass point gives the same sector.
        public static (int Compass, double Lo, double Hi) SectorFor(double bearingDegrees, double bandNm)
        {
            double b = (bearingDegrees % 360 + 360) % 360;
            int compass = (int)Math.Round(b / SectorDegrees) % (int)(360 / SectorDegrees);
            double band = Math.Round(bandNm);
            double lo = band * (1 - SectorShare), hi = band * (1 + SectorShare);
            double step = bandNm >= 20 ? 5 : 1;
            return (compass, Math.Max(0, Math.Floor(lo / step) * step), Math.Ceiling(hi / step) * step);
        }

        // The sectors of the unseen launchers whose salvos have started this band, one a compass point.
        public List<Sector> Sectors()
        {
            var sectors = new List<Sector>();
            foreach (var g in Tracks().Where(t => t.Unseen && t.Compass >= 0 && t.Progress >= 0).GroupBy(t => t.Compass))
            {
                var (_, lo, hi) = SectorFor(g.Key * SectorDegrees, Current.Nm);
                // (Nothing of how many launchers: a launch area.)
                sectors.Add(new Sector { Compass = g.Key, Lo = lo, Hi = hi, Label = $"unseen launch area, {CompassNames[g.Key]}, {lo:0}-{hi:0} nm" });
            }
            return sectors;
        }

        // ((10c, 1) The band's ring: round the middle of our force (its ships, submarines and units ashore in the fight, else all of ours),
        // its radius the band's range, eased from the band before's as the units are.)
        private (double X, double Y) _centre;
        private (int, double) _centreAt = (-1, -1);

        public (double X, double Y) RingCentre()
        {
            if (_centreAt == (Index, Clock))
                return _centre;
            _centreAt = (Index, Clock);
            return _centre = MakeCentre();
        }

        private (double X, double Y) MakeCentre()
        {
            List<(double X, double Y)> points = Current.Units.Where(u => u.Ours && u.Kind != BattleUnitKind.Aircraft && u.State != FrameState.Home && u.State != FrameState.Withdrawn)
                .Select(u => Place(u.LogId)).Where(p => p != null).Select(p => p.Value).ToList();
            if (points.Count == 0)
                points = Current.Units.Where(u => u.Ours).Select(u => Place(u.LogId)).Where(p => p != null).Select(p => p.Value).ToList();
            return points.Count == 0 ? (0, 0) : (points.Average(p => p.X), points.Average(p => p.Y));
        }

        public double RingNm()
        {
            BandFrame was = Before;
            if (was == null || Current.Done)
                return Current.Nm;
            double f = Math.Max(0, Math.Min(1, Play / Math.Max(1e-6, EaseShare * PlaySpan)));
            return was.Nm + (Current.Nm - was.Nm) * f;
        }

        // A unit's place now: eased from the frame before over the band's first EaseShare (after its banner's hold).
        public (double X, double Y)? Place(int logId)
        {
            FrameUnit now = In(Current, logId);
            if (now == null)
                return null;
            FrameUnit was = In(Before, logId);
            // (A unit still on its way the frame before (Coming, not drawn there) is not eased from that
            // place: it stands at its own from the start. Any other is eased as before.)
            if (was == null || Current.Done || was.State == FrameState.Coming)
                return (now.X, now.Y);
            double f = Math.Max(0, Math.Min(1, Play / Math.Max(1e-6, EaseShare * PlaySpan)));
            return (was.X + (now.X - was.X) * f, was.Y + (now.Y - was.Y) * f);
        }

        // A unit as the plot shows it now: its state and damage of the frame before until the band's hits have landed (ShowStates).
        public FrameUnit Shown(int logId)
        {
            FrameUnit now = In(Current, logId);
            FrameUnit was = In(Before, logId);
            return was != null && !Current.Done && Play < ResultTime ? was : now;
        }

        // Whether the plot draws a unit: ours in the fight or coming; the enemy's while the player holds it, or (lost, broken off) once held.
        // (An enemy found this band shows from the moment a track of its starts (it fires, or is fired at), not only once
        // the band's states change: DrawnNow.)
        // ((The F-14 had disappeared at the end) A unit out of the fight (gone home, broke off: Gone), ours
        // or the enemy's once held, stays drawn, faded, through the band it left in and on the battle's last picture (the replay's too), so
        // that the end shows both sides; between, it is off the plot.)
        public bool Drawn(FrameUnit u) => DrawnIn(u, Before, Current.Done, _everSeen);

        // ((The schema) Drawn's rule for any frame: `before` its frame before, `done` whether it is the last, `seen` the
        // enemies held so far (Formation asks it of a band before the one shown).)
        private bool DrawnIn(FrameUnit u, BandFrame before, bool done, HashSet<int> seen)
        {
            if (u == null || u.State == FrameState.Coming)
                return false;
            if (Gone(u))
                return (u.Ours || seen.Contains(u.LogId)) && (done || In(before, u.LogId) is FrameUnit was && !Gone(was) && was.State != FrameState.Coming);
            if (u.Ours)
                return true;
            return u.Contact || seen.Contains(u.LogId) && u.State != FrameState.Fighting && u.State != FrameState.Leaving;
        }

        // Out of the fight, not lost: gone home (an aircraft) or broke off.
        private static bool Gone(FrameUnit u) => u.State == FrameState.Home || u.State == FrameState.Withdrawn;

        // Drawn now: as shown (Shown), or an enemy the player holds this band whose track has started.
        public bool DrawnNow(int logId)
        {
            FrameUnit shown = Shown(logId);
            if (Drawn(shown))
                return true;
            FrameUnit now = In(Current, logId);
            return now != null && !now.Ours && now.Contact && Started().Contains(logId);
        }

        // The units of the band's tracks that have started (shooters and aims), worked out once a tick.
        private HashSet<int> _started;
        private (int, double) _startedAt = (-1, -1);

        private HashSet<int> Started()
        {
            if (_started != null && _startedAt == (Index, Clock))
                return _started;
            _started = new HashSet<int>(Tracks().Where(t => t.Progress >= 0).SelectMany(t => new[] { t.From, t.To }));
            _startedAt = (Index, Clock);
            return _started;
        }

        // ((10c, 2) The symbols: a group's one (our task force "Kitty Hawk group, 5 ships, 1 lost", a flight "F-14A ×5"); its units one by one
        // when the group is expanded or selected, a lone unit, or (ships) at close range, 12 nm and below.)
        // ((0.26, battle viewer: the units disperse a bit, so that it is more of a schema and not real distances)
        // The plot is a schema: the groups stand at their real distances from each other (a group's place its leader's), but inside a group
        // its ships are spread in a pattern sized on the SCREEN, not in nm (Slot: the leader, a carrier first, in the middle, the others on
        // rings ShipStepPx apart), so nothing piles up at any zoom; a flight's aircraft likewise a small cluster AirStepPx apart round where
        // the flight is, pushed off any group's or other flight's symbols it would cover (so a CAP over its carrier stands beside it, a raid
        // between the groups), except an aircraft over an enemy ship or submarine (its target: an ASW aircraft dropping from on top), drawn
        // on that target's symbol, OnTargetPx off its middle. `pxPerNm` the plot's scale (0: the real places, as before); every symbol's place,
        // the tracks' ends (Spot), the hit flashes, the selection, a click and AUTO's framing (Extent) use these places. A group's pattern
        // is stable: its ships' order is worked out once a band (Formation: those drawn at any moment of the band), eased from the band
        // before's as the units are. This replaces the earlier rule "a group opens at close range only when its ships stand MinApartPx 20
        // px apart": spread on the screen, a group always has room to open.)
        // (Worked out once a tick for a scale and selection; shared, not to be changed.)
        // ((0.26, auto-resolve 10d E: the aircraft closer together and smaller, so they don't clutter the battle view)
        // An aircraft's symbol half a unit's (AirScale of a group's: ViewerPlot, a unit's UnitScale), its reach AirSymbolPx; a flight's aircraft
        // packed round its lead AirStepPx apart (24 before: 7684022 "every aircraft its own symbol"), its name once, on the lead.)
        public const double ShipStepPx = 30, AirStepPx = 4, SymbolPx = 12, AirSymbolPx = 6, GapPx = 4, OnTargetPx = 9, UnitScale = 0.75, AirScale = 0.375;
        private List<Mark> _marks;
        private Dictionary<int, (double X, double Y)> _spots = new Dictionary<int, (double X, double Y)>();
        private (int, double, int, string, int, int, double) _marksAt;

        public List<Mark> Marks(double pxPerNm = 0)
        {
            // ((Allocations, Spot asks this twice a track a tick) The rows opened by their count and an
            // order-free hash, nothing built.)
            int opened = 0;
            foreach (string e in Expanded)
                opened ^= StringComparer.Ordinal.GetHashCode(e) * 16777619;
            var at = (Index, Clock, SelectedUnit, SelectedRow, Expanded.Count, opened, Math.Round(pxPerNm, 3));
            if (_marks != null && _marksAt == at)
                return _marks;
            _marksAt = at;
            _spots = new Dictionary<int, (double X, double Y)>();
            return _marks = MakeMarks(pxPerNm, _spots);
        }

        // ((The schema) Where a unit is drawn now at the plot's scale: its own symbol's place (every unit drawn has one:
        // ships and aircraft always spread), so a track starts and ends on a symbol; one not drawn, its real place.)
        public (double X, double Y)? Spot(int logId, double pxPerNm = 0)
        {
            Marks(pxPerNm);
            return _spots.TryGetValue(logId, out var at) ? at : Place(logId);
        }

        // A group's middle as drawn (its leader's place, the pattern's slot 0), null without a pattern or a scale.
        public (double X, double Y)? GroupSpot(string row, double pxPerNm) => pxPerNm > 0 ? FormationAt(row, -1, pxPerNm) : null;

        // A slot of a group's pattern (screen pixels, east and north of its middle): slot 0 the middle, then rings `step` apart, ring r holding
        // up to 6r slots spread evenly round it (the last one's as many as are left of the `count`); no two slots closer than `step`.
        public static (double Dx, double Dy) Slot(int slot, int count, double step)
        {
            if (slot <= 0)
                return (0, 0);
            int ring = 1, first = 1;
            while (slot >= first + 6 * ring)
            {
                first += 6 * ring;
                ring++;
            }
            int inRing = Math.Max(1, Math.Min(6 * ring, count - first));
            double a = 2 * Math.PI * (slot - first) / inRing;
            return (step * ring * Math.Sin(a), step * ring * Math.Cos(a));
        }

        // How far (rings) a pattern of `count` reaches from its middle.
        public static int Rings(int count)
        {
            int ring = 0, first = 1;
            while (count > first)
            {
                ring++;
                first += 6 * ring;
            }
            return ring;
        }

        // A flight on the plot (an aircraft row's symbol, or a cluster of its aircraft close together): its real middle, where it is drawn
        // (nm) and how far its pattern reaches (px).
        private sealed class Flight
        {
            public string Row;
            public bool Ours, Fixed, Merged;
            public List<FrameUnit> Units;
            public (double X, double Y) Real, At, TargetAt;
            public int Target = -1;
            public double Reach;
            public int Order;
        }

        internal List<Mark> PublicMarks(double scale) =>
            MakeMarks(scale, new Dictionary<int, (double X, double Y)>(), independent: true);

        private List<Mark> MakeMarks(double k, Dictionary<int, (double X, double Y)> spots, bool independent = false)
        {
            var marks = new List<Mark>();
            bool close = Current.Round >= 0 && Current.Nm <= WeaponExchange.ShortNm + 1e-9;
            bool schema = k > 0;
            var flights = new List<Flight>();
            // (The symbols drawn of ships, submarines and units ashore: where they stand (nm) and how far they reach (px); and each such unit drawn,
            // its real place and its symbol's.)
            var footprints = new List<(double X, double Y, double R)>();
            var afloat = new List<(FrameUnit Unit, (double X, double Y) Real, (double X, double Y) At)>();
            foreach (var row in Current.Units.GroupBy(RowKey))
            {
                var drawn = row.Where(u => DrawnNow(u.LogId)).Select(u => (Unit: Shown(u.LogId) ?? u, Place: Place(u.LogId))).Where(d => d.Place != null).ToList();
                if (drawn.Count == 0)
                    continue;
                // ((0.26, battle viewer: ships always spread, never in one icon)
                // A group's ships, submarines and units ashore are always drawn one by one in its pattern, at any zoom and range, ours and the
                // enemy's held: the group's name on its leader's symbol ("Iowa-class group, 5 ships", Mark.Leads), each other ship's name only
                // when the row is expanded or selected or at close range (where it fits: Spread).)
                // ((Aircraft not bunched together) Aircraft likewise: each its own
                // symbol, a flight's cluster spread in its pattern, its name once on its lead; nothing folds by the row's expand state.)
                bool opened = !independent && (Expanded.Contains(row.Key) || SelectedRow == row.Key || drawn.Any(d => d.Unit.LogId == SelectedUnit));
                var ships = drawn.Where(d => d.Unit.Kind != BattleUnitKind.Aircraft).ToList();
                var planes = drawn.Where(d => d.Unit.Kind == BattleUnitKind.Aircraft).ToList();
                if (ships.Count > 0)
                {
                    (double X, double Y) middle = schema && FormationAt(row.Key, -1, k) is (double cx, double cy) ? (cx, cy) : ships[0].Place.Value;
                    List<int> order = Formation(Index, row.Key);
                    int leaderId = order.Where(id => ships.Any(s => s.Unit.LogId == id)).DefaultIfEmpty(ships.Min(s => s.Unit.LogId)).First();
                    bool names = opened || close;
                    double reach = 0;
                    foreach (var (u, place) in ships)
                    {
                        (double X, double Y) at = schema && FormationAt(row.Key, u.LogId, k) is (double sx, double sy) ? (sx, sy) : place.Value;
                        Mark mark = MarkOf(u, at, $"u:{u.LogId}", false);
                        if (ships.Count > 1 && u.LogId == leaderId)
                        {
                            mark.Leads = true;
                            int lost = ships.Count(s => s.Unit.State == FrameState.Lost);
                            mark.Label = $"{Name(u.LogId)} group, {ships.Count} {(u.Kind == BattleUnitKind.Land ? "units" : "ships")}{(lost > 0 ? $", {lost} lost" : "")}"
                                         + Left(ships.Select(s => s.Unit).ToList());
                        }
                        else if (ships.Count > 1 && !names)
                            mark.Label = "";
                        else if (Gone(u))
                            mark.Label += Left(new List<FrameUnit> { u });
                        mark.Row = row.Key;
                        marks.Add(mark);
                        spots[u.LogId] = at;
                        afloat.Add((u, place.Value, at));
                        if (schema)
                            reach = Math.Max(reach, Math.Sqrt((at.X - middle.X) * (at.X - middle.X) + (at.Y - middle.Y) * (at.Y - middle.Y)) * k);
                    }
                    footprints.Add((middle.X, middle.Y, reach + SymbolPx));
                }
                if (planes.Count > 0)
                {
                    // (A flight's aircraft close together (within FlightNm of one another) one cluster; those apart, one each.)
                    var left = planes.OrderBy(d => d.Unit.LogId).ToList();
                    while (left.Count > 0)
                    {
                        var cluster = new List<(FrameUnit Unit, (double X, double Y)? Place)> { left[0] };
                        left.RemoveAt(0);
                        for (bool grew = true; grew;)
                        {
                            grew = false;
                            for (int i = 0; i < left.Count; i++)
                                if (cluster.Any(c => Math.Abs(c.Place.Value.X - left[i].Place.Value.X) <= FlightNm && Math.Abs(c.Place.Value.Y - left[i].Place.Value.Y) <= FlightNm))
                                {
                                    cluster.Add(left[i]);
                                    left.RemoveAt(i--);
                                    grew = true;
                                }
                        }
                        flights.Add(FlightOf(row.Key, cluster.Select(d => d.Unit).ToList(), flights.Count));
                    }
                }
            }
            PlaceFlights(flights, footprints, afloat, k);
            foreach (Flight f in flights)
            {
                // (Merged into another cluster of its row on the same target: drawn with it.)
                if (f.Merged)
                    continue;
                // ((Aircraft not bunched together) Each aircraft a symbol; the flight's name on its lead
                // (Leads). ((10d E) "one label a flight": the others none, whether the row is expanded or selected (their names are the grid's
                // and the card's).)
                for (int i = 0; i < f.Units.Count; i++)
                {
                    FrameUnit u = f.Units[i];
                    // ((Stable across frames) A flight's slots at fixed bearings (each ring's full count), so an aircraft
                    // joining or leaving the cluster moves none of the others.)
                    var (dx, dy) = !schema ? (0, 0) : Slot(i, int.MaxValue, AirStepPx);
                    (double X, double Y) at = schema ? (f.At.X + dx / k, f.At.Y + dy / k) : Place(u.LogId).Value;
                    Mark mark = MarkOf(u, at, $"u:{u.LogId}", false);
                    mark.Leads = i == 0 && f.Units.Count > 1;
                    mark.Label = i == 0 ? FlightName(f.Row, f.Units) + Left(f.Units) : "";
                    mark.Row = f.Row;
                    marks.Add(mark);
                    spots[u.LogId] = at;
                }
            }
            return marks;
        }

        // How close a row's aircraft are to count as one cluster (nm, east and north).
        public const double FlightNm = 1;

        private Flight FlightOf(string row, List<FrameUnit> units, int order)
        {
            List<FrameUnit> live = units.Where(u => u.State != FrameState.Lost).ToList();
            List<(double X, double Y)> places = (live.Count > 0 ? live : units).Select(u => Place(u.LogId)).Where(p => p != null).Select(p => p.Value).ToList();
            (double X, double Y) real = places.Count == 0 ? (0, 0) : (places.Average(p => p.X), places.Average(p => p.Y));
            return new Flight
            {
                Row = row, Ours = units[0].Ours, Units = units, Real = real, At = real, Order = order,
                Reach = Rings(units.Count) * AirStepPx + AirSymbolPx,
            };
        }

        // ((Aircraft drawn between the groups) Where each flight is drawn: one over an enemy ship, submarine or unit ashore (within OverheadNm: its target, an ASW aircraft over
        // the submarine it attacks) on that unit's symbol, OnTargetPx up and right of its middle; any other at its real middle, pushed (on the
        // screen) off the groups' symbols and the other flights it would cover, outward from what it covers (from a symbol it stands right
        // on, toward the nearest enemy group), a few passes. Only what is drawn counts: nothing of an enemy unheld moves anything.
        private void PlaceFlights(List<Flight> flights, List<(double X, double Y, double R)> footprints, List<(FrameUnit Unit, (double X, double Y) Real, (double X, double Y) At)> afloat, double k)
        {
            foreach (Flight f in flights)
            {
                // ((Every aircraft drawn) Ours over our own ships no longer hidden: pushed off the group's pattern,
                // beside it, as any flight.)
                if (k <= 0)
                    continue;
                // (Any of its aircraft over one: the cluster with it; the nearest, then the first by log id. Loops, no lists.)
                double best = double.MaxValue;
                foreach (var a in afloat)
                {
                    if (a.Unit.Ours == f.Ours)
                        continue;
                    double off = double.MaxValue;
                    foreach (FrameUnit u in f.Units)
                        if (Place(u.LogId) is (double px, double py))
                            off = Math.Min(off, Math.Max(Math.Abs(a.Real.X - px), Math.Abs(a.Real.Y - py)));
                    if (off > OverheadNm || off > best || off == best && a.Unit.LogId > f.Target)
                        continue;
                    best = off;
                    f.Fixed = true;
                    f.Target = a.Unit.LogId;
                    f.TargetAt = a.At;
                }
            }
            if (k <= 0)
                return;
            // (A row's clusters over the same target one cluster on it.)
            foreach (var same in flights.Where(f => f.Fixed).GroupBy(f => (f.Row, f.Target)).Where(g => g.Count() > 1).ToList())
            {
                Flight first = same.First();
                foreach (Flight other in same.Skip(1))
                {
                    first.Units.AddRange(other.Units);
                    other.Merged = true;
                }
                first.Units.Sort((a, b) => a.LogId.CompareTo(b.LogId));
                first.Reach = Rings(first.Units.Count) * AirStepPx + AirSymbolPx;
            }
            // (On its target: OnTargetPx off its symbol, on a bearing of the flight's row's own (up-right, up-left, down-left, down-right by
            // its key), its pattern's reach further out: so a second flight arriving over the same target moves nothing of the first (stable
            // across frames); two that still cover each other are moved apart half each below.)
            foreach (Flight f in flights.Where(f => f.Fixed && !f.Merged))
            {
                int quarter = 0;
                foreach (char c in f.Row)
                    quarter = (quarter * 31 + c) & 0xFFFF;
                double a = (45 + 90 * (quarter % 4)) * Math.PI / 180, r = OnTargetPx * Math.Sqrt(2) + Rings(f.Units.Count) * AirStepPx;
                f.At = (f.TargetAt.X + r * Math.Sin(a) / k, f.TargetAt.Y + r * Math.Cos(a) / k);
            }
            List<Flight> drawn = flights.Where(f => !f.Merged).ToList();
            // (Each pass: two flights covering each other each moved half the way apart (one on its target stays, the
            // other the whole way), then each flight moved off any group it covers; until nothing
            // moves.)
            for (int pass = 0; pass < 40; pass++)
            {
                bool moved = false;
                for (int i = 0; i < drawn.Count; i++)
                    for (int j = i + 1; j < drawn.Count; j++)
                    {
                        Flight a = drawn[i], b = drawn[j];
                        // (Two on targets (the same, or close together on the screen) each moved half.)
                        var (ux, uy, d) = Apart(b, a.At.X, a.At.Y, k, afloat);
                        double need = a.Reach + b.Reach + GapPx;
                        if (d >= need - 1e-6)
                            continue;
                        double shareA = a.Fixed == b.Fixed ? 0.5 : a.Fixed ? 0 : 1, gap = need - d;
                        a.At = (a.At.X - ux * gap * shareA / k, a.At.Y - uy * gap * shareA / k);
                        b.At = (b.At.X + ux * gap * (1 - shareA) / k, b.At.Y + uy * gap * (1 - shareA) / k);
                        moved = true;
                    }
                foreach (Flight f in drawn)
                    foreach (var (ox, oy, r) in footprints)
                    {
                        if (f.Fixed)
                            break;
                        var (ux, uy, d) = Apart(f, ox, oy, k, afloat);
                        double need = r + f.Reach + GapPx;
                        if (d >= need - 1e-6)
                            continue;
                        f.At = (ox + ux * need / k, oy + uy * need / k);
                        moved = true;
                    }
                if (!moved)
                    break;
            }
        }

        // The way (a unit vector, screen pixels) from a point (nm) to a flight and how far (px); from right on top, toward the nearest enemy
        // symbol of the flight (between the groups), else a bearing of its own.
        private static (double X, double Y, double D) Apart(Flight f, double ox, double oy, double k,
                                                            List<(FrameUnit Unit, (double X, double Y) Real, (double X, double Y) At)> afloat)
        {
            double dx = (f.At.X - ox) * k, dy = (f.At.Y - oy) * k, d = Math.Sqrt(dx * dx + dy * dy);
            if (d >= 0.5)
                return (dx / d, dy / d, d);
            // ((Allocations) A loop, no list.)
            double ex = 0, ey = 0, best = double.MaxValue;
            foreach (var a in afloat)
            {
                if (a.Unit.Ours == f.Ours)
                    continue;
                double d2 = (a.At.X - ox) * (a.At.X - ox) + (a.At.Y - oy) * (a.At.Y - oy);
                if (d2 < best)
                    (best, ex, ey) = (d2, (a.At.X - ox) * k, (a.At.Y - oy) * k);
            }
            double n = Math.Sqrt(ex * ex + ey * ey);
            if (n < 0.5)
            {
                double a = (45 + 60 * f.Order) * Math.PI / 180;
                return (Math.Sin(a), Math.Cos(a), d);
            }
            return (ex / n, ey / n, d);
        }

        // ((The schema) Where a group's unit (`logId`; -1 its middle) is drawn: its leader's real place (eased) and its
        // slot of the band's pattern (Formation), screen pixels made nm at `k`, eased from the band before's pattern as the units are (Place);
        // null if the group has no pattern.
        private (double X, double Y)? FormationAt(string row, int logId, double k)
        {
            (double X, double Y)? At(int frame)
            {
                if (frame < 0 || frame >= Frames.Count)
                    return null;
                List<int> order = Formation(frame, row);
                if (order.Count == 0 || !(Place(order[0]) is (double ax, double ay)))
                    return null;
                if (logId < 0)
                    return (ax, ay);
                int slot = order.IndexOf(logId), count = order.Count;
                if (slot < 0)
                {
                    // (Drawn now though not in the band's pattern (it can't be, but never on top of another): after the others.)
                    if (frame != Index)
                        return null;
                    slot = count++;
                }
                var (dx, dy) = Slot(slot, count, ShipStepPx);
                return (ax + dx / k, ay + dy / k);
            }
            (double X, double Y)? now = At(Index);
            (double X, double Y)? was = Before != null && !Current.Done ? At(Index - 1) : null;
            if (now == null || was == null)
                return now ?? was;
            double f = Math.Max(0, Math.Min(1, Play / Math.Max(1e-6, EaseShare * PlaySpan)));
            return (was.Value.X + (now.Value.X - was.Value.X) * f, was.Value.Y + (now.Value.Y - was.Value.Y) * f);
        }

        // ((The schema) A group's pattern in a frame: its ships, submarines and units ashore drawn at any moment of that
        // frame's play (as Drawn: before the band's states the frame before's, after them its own; an enemy held this band once its track
        // starts), the leader first (ours, or an enemy group all identified: a carrier, else the largest; else the first by log id: nothing
        // told of what the player hasn't identified), the others by log id. Worked out once a frame and row.
        private readonly Dictionary<(int, string), List<int>> _formations = new Dictionary<(int, string), List<int>>();
        private HashSet<string> _carriers;

        private List<int> Formation(int frame, string row)
        {
            if (_formations.TryGetValue((frame, row), out List<int> order))
                return order;
            BandFrame cur = Frames[frame], bef = frame > 0 ? Frames[frame - 1] : null;
            HashSet<int> seen = _seenUpTo[Math.Min(frame, _seenUpTo.Count - 1)];
            ExchangeLog log = cur.Log;
            var involved = new HashSet<int>();
            if (bef != null && cur.Round >= 0 && !cur.Done)
                for (int i = bef.Salvos; i < Math.Min(cur.Salvos, log.Salvos.Count); i++)
                {
                    LogSalvo s = log.Salvos[i];
                    if (s.Shooter >= 0 && s.Aim >= 0 && s.Phase != LogPhase.AirDefence && s.Phase != LogPhase.MissileDefence)
                    {
                        involved.Add(s.Shooter);
                        involved.Add(s.Aim);
                    }
                }
            List<FrameUnit> units = cur.Units.Where(u => u.Kind != BattleUnitKind.Aircraft && RowKey(u) == row).Where(u =>
            {
                FrameUnit was = In(bef, u.LogId);
                return DrawnIn(u, bef, cur.Done, seen) || was != null && !cur.Done && DrawnIn(was, bef, false, seen) || !u.Ours && u.Contact && involved.Contains(u.LogId);
            }).OrderBy(u => u.LogId).ToList();
            if (_carriers == null)
                _carriers = new HashSet<string>(Log.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && u.CarrierTag != null).Select(u => u.CarrierTag), StringComparer.Ordinal);
            var names = _names[Math.Min(frame, _names.Count - 1)];
            bool known = units.All(u => u.Ours || u.LogId >= names.Count || names[u.LogId].Known);
            FrameUnit leader = !known ? units.FirstOrDefault()
                : units.OrderBy(u => u.LogId < log.Units.Count && log.Units[u.LogId].Tag != null && _carriers.Contains(log.Units[u.LogId].Tag) ? 0 : 1)
                    .ThenByDescending(u => u.LogId < log.Units.Count ? log.Units[u.LogId].Capacity : 0).ThenBy(u => u.LogId).FirstOrDefault();
            order = units.Select(u => u.LogId).ToList();
            if (leader != null)
            {
                order.Remove(leader.LogId);
                order.Insert(0, leader.LogId);
            }
            _formations[(frame, row)] = order;
            return order;
        }

        // (A symbol whose units still afloat or aloft are all out of the fight says so: " (returned)" for
        // aircraft gone home ("2 F-14A, 1 E-2C (returned)"), " (withdrew)" for those that broke off; else nothing.
        // ((0.26, battle viewer: a carrier's aircraft gone home to rearm isn't gone) Any of them rearming (Home with
        // FrameUnit.ReturnsAt): " (rearming, back next half hour)" / " (rearming, back at +1.5 h)", the soonest back. ((0.26, auto-resolve 10d C)
        // Rearmed on her deck for her next wave (FrameUnit.OnDeck): " (rearmed, on deck)".)
        private string Left(List<FrameUnit> units)
        {
            int live = 0, gone = 0, rearming = int.MaxValue;
            bool home = true, onDeck = false;
            foreach (FrameUnit u in units)
            {
                if (u.State == FrameState.Lost)
                    continue;
                live++;
                if (!Gone(u))
                    continue;
                gone++;
                home &= u.Kind == BattleUnitKind.Aircraft && u.State == FrameState.Home;
                if (Rearming(u))
                    rearming = Math.Min(rearming, u.ReturnsAt);
                onDeck |= u.State == FrameState.Home && u.OnDeck;
            }
            if (live == 0 || gone < live)
                return "";
            if (rearming != int.MaxValue)
                return $" (rearming, {Back(rearming)})";
            if (onDeck)
                return " (rearmed, on deck)";
            return home ? " (returned)" : " (withdrew)";
        }

        // A carrier's aircraft gone home to rearm, due back in the fight (FrameUnit.ReturnsAt, a band counted as JoinsAt).
        public static bool Rearming(FrameUnit u) => u != null && u.State == FrameState.Home && u.ReturnsAt >= 0;

        // "back next half hour", "back at +1.5 h": from the band shown to the one it is back in.
        private string Back(int returnsAt)
        {
            int halfHours = returnsAt - Math.Max(0, Current.Round);
            return halfHours <= 1 ? "back next half hour" : $"back at +{halfHours * 0.5:0.#} h";
        }

        // How near our ships our aircraft count as over them (Marks).
        public const double OverheadNm = 0.5;

        private Mark MarkOf(FrameUnit u, (double X, double Y) place, string key, bool group)
        {
            var mark = new Mark
            {
                Key = key, Row = u.Row, LogId = u.LogId, Group = group, Ours = u.Ours, Known = u.Ours || Known(u.LogId), Lost = u.State == FrameState.Lost,
                Faded = u.State == FrameState.Lost || u.State == FrameState.Leaving || Gone(u), Kind = u.Kind, Helicopter = u.Helicopter,
                Sam = u.SamNm > 0, X = place.X, Y = place.Y,
                Label = u.Kind == BattleUnitKind.Aircraft ? "" : Name(u.LogId),
            };
            mark.Units.Add(u.LogId);
            return mark;
        }

        // ((10c, 2: "names never stack") Labels placed so that none overlaps another: by priority (the highest first), each at its place,
        // else a line below, above, two lines below or above, or on its symbol's left; hidden when none is free. Screen units; each label's
        // offset from where it was asked for, and whether it is shown.
        public static List<(double Dx, double Dy, bool Shown)> Spread(IList<(double X, double Y, double W, double H, int Priority)> labels)
        {
            var result = Enumerable.Repeat((0.0, 0.0, false), labels.Count).ToList();
            var placed = new List<(double X, double Y, double W, double H)>();
            foreach (int i in Enumerable.Range(0, labels.Count).OrderByDescending(i => labels[i].Priority).ThenBy(i => i))
            {
                var (x, y, w, h, _) = labels[i];
                var tries = new[] { (0.0, 0.0), (0.0, h + 1), (0.0, -(h + 1)), (0.0, 2 * (h + 1)), (0.0, -2 * (h + 1)), (-(w + 26), 0.0) };
                foreach (var (dx, dy) in tries)
                {
                    bool free = placed.All(o => x + dx + w <= o.X || o.X + o.W <= x + dx || y + dy + h <= o.Y || o.Y + o.H <= y + dy);
                    if (!free)
                        continue;
                    placed.Add((x + dx, y + dy, w, h));
                    result[i] = (dx, dy, true);
                    break;
                }
            }
            return result;
        }

        // Whether the player knows what an enemy unit is (else its kind and a "?").
        public bool Known(int logId)
        {
            var names = _names[PublicBand];
            return logId >= 0 && logId < names.Count && names[logId].Known;
        }

        public BattleUnitKind KindOf(int logId) => logId >= 0 && logId < Log.Units.Count ? Log.Units[logId].Kind : BattleUnitKind.Ship;

        public string Name(int logId)
        {
            var names = _names[PublicBand];
            if (logId >= 0 && logId < names.Count)
                return names[logId].Name;
            LogUnit u = logId >= 0 && logId < Log.Units.Count ? Log.Units[logId] : null;
            return u == null ? "?" : u.Kind == BattleUnitKind.Submarine ? BattleLogs.UnidentifiedSubmarine : u.Kind == BattleUnitKind.Aircraft ? BattleLogs.UnidentifiedFlight : BattleLogs.UnidentifiedShip;
        }

        // ((10c, 1: "the plot framed on the whole engagement") The view to frame: the centre and the span (nm across), MinViewNm to MaxViewNm.
        // A selection: its group's units (into the formation). At close range (12 nm and below): the units in the fight. Else the whole
        // engagement: the band's ring round our force, every symbol drawn, the sectors of unseen launchers.
        // (`pxPerNm` the plot's scale, as Marks takes it.) ((The schema) The units where they are drawn (Spot).)
        public (double X, double Y, double Span) Extent(double pxPerNm = 0) => Extent(pxPerNm, false);
        internal (double X, double Y, double Span) PublicExtent() => Extent(0, true);
        private (double X, double Y, double Span) Extent(double pxPerNm, bool independent)
        {
            var points = new List<(double X, double Y)>();
            string row = independent ? null : SelectedRow ?? (SelectedUnit >= 0 && In(Current, SelectedUnit) is FrameUnit one ? RowKey(one) : null);
            if (row != null)
                points = Current.Units.Where(u => RowKey(u) == row && DrawnNow(u.LogId)).Select(u => Spot(u.LogId, pxPerNm)).Where(p => p != null).Select(p => p.Value).ToList();
            bool close = Current.Round >= 0 && Current.Nm <= WeaponExchange.ShortNm + 1e-9;
            if (points.Count == 0 && close)
                points = Current.Units.Where(u => DrawnNow(u.LogId) && (u.State == FrameState.Fighting || u.State == FrameState.Leaving))
                    .Select(u => Spot(u.LogId, pxPerNm)).Where(p => p != null).Select(p => p.Value).ToList();
            double margin = 2;
            if (points.Count == 0)
            {
                var (cx, cy) = RingCentre();
                double r = RingNm();
                points.AddRange(new[] { (cx - r, cy), (cx + r, cy), (cx, cy - r), (cx, cy + r) });
                points.AddRange(Marks(pxPerNm).Select(m => (m.X, m.Y)));
                foreach (Sector s in Sectors())
                    for (int k = -1; k <= 1; k++)
                    {
                        double rad = (s.Compass * SectorDegrees + k * SectorDegrees / 2) * Math.PI / 180;
                        points.Add((cx + s.Hi * Math.Sin(rad), cy + s.Hi * Math.Cos(rad)));
                    }
                margin = 6;
            }
            double x0 = points.Min(p => p.X), x1 = points.Max(p => p.X), y0 = points.Min(p => p.Y), y1 = points.Max(p => p.Y);
            double span = Math.Max(MinViewNm, Math.Min(MaxViewNm, 1.15 * Math.Max(x1 - x0, y1 - y0) + margin));
            return ((x0 + x1) / 2, (y0 + y1) / 2, span);
        }

        // --- The grid --------------------------------------------------------------------------------------------------------------

        // ((10c, 10) The columns: the standard bands 200, 100, 40, 25, 12 and 3 nm always (BattleLogs.Columns), each band fought in its own
        // ("100 nm, from 80"), one not fought saying why; the battle over (a replay), the bands it fought.)
        public List<BattleLogs.BandColumn> Columns()
        {
            IEnumerable<BandFrame> frames = Over ? Frames : Frames.Take(Index + 1);
            var fought = frames.Where(f => f.Round >= 0 && !f.Done).Select(f => (f.Key, f.Nm)).ToList();
            ExchangeLog log = Frames[0].Log;
            // ((0.26, auto-resolve 10d G) The bands whose range wasn't where the forces were, at their real distance: ExchangeLog.Real.)
            return BattleLogs.Columns(fought, Frames[0].Nm, log.StartNm, log.OpeningSkipped, Over, Over ? EndCause : null, log.Real.ToDictionary(r => r.Key, r => r.Value.Nm));
        }

        // Why the battle ended (BattleLogs.EndCause of the whole report), worked out once.
        private string _endCause;
        private string EndCause => _endCause ??= BattleLogs.EndCause(_reports[_reports.Count - 1]) ?? "";

        public List<Row> Rows(bool allMembers = false)
        {
            var rows = new List<Row>();
            BandFrame frame = Current;
            var columns = Columns();
            foreach (var group in frame.Units.GroupBy(RowKey).OrderBy(g => g.First().Ours ? 0 : 1).ThenBy(g => g.Min(u => u.LogId)))
            {
                bool ours = group.First().Ours;
                List<FrameUnit> units = group.OrderBy(u => u.Kind == BattleUnitKind.Aircraft ? 1 : 0).ThenBy(u => u.LogId).ToList();
                // (While the banner holds, the enemy as held before the band: its own contacts come with its tracks.)
                if (!ours && !units.Any(u => _everSeen.Contains(u.LogId) || HeldNow(u)))
                    continue;
                if (!ours)
                    units = units.Where(u => _everSeen.Contains(u.LogId) || HeldNow(u)).ToList();
                var row = new Row { Key = group.Key, Ours = ours, Aircraft = units.All(u => u.Kind == BattleUnitKind.Aircraft) };
                row.OrderKeys.AddRange(group.Select(u => u.Row).Distinct());
                row.Units.AddRange(units.Select(u => u.LogId));
                row.LeaderId = units[0].LogId;
                // (("F-14A (Kitty Hawk-class) x11" for 5 F-14A, 3 S-3A, 3 SH-3H) A flight's row by its aircraft, as the plot.)
                row.Leader = row.Aircraft ? FlightName(group.Key, units.Select(u => Shown(u.LogId) ?? u).ToList())
                    : Name(row.LeaderId) + (units.Count > 1 ? $" +{units.Count - 1}" : "");
                foreach (FrameUnit u in units)
                {
                    FrameUnit shown = Shown(u.LogId) ?? u;
                    row.Segments.Add(SegmentOf(shown));
                }
                Fill(row, columns);
                if (ours)
                {
                    // Controls reveal the same moment as the grid. A ship lost
                    // later in this exchange still appears on the current row.
                    foreach (FrameUnit unit in units)
                    {
                        var shown = Shown(unit.LogId) ?? unit;
                        if (shown.State is not (FrameState.Fighting or FrameState.Coming)) continue;
                        if (shown.Kind != BattleUnitKind.Land && !Over) row.CanBreakOff = true;
                        if (shown.Kind != BattleUnitKind.Ship) continue;
                        row.Ships = true;
                        row.Radiating |= !shown.Silent;
                    }
                    row.CanSwitchRadars = !Over && row.Ships;
                    row.RadarsOrdered = Orders.PendingRadars(row.Key);
                    row.BreakOffOrdered = row.OrderKeys.All(Orders.Ordered);
                    List<string> holds = row.OrderKeys.Where(k => frame.Holds.ContainsKey(k)).ToList();
                    row.CanHold = !Over && !row.BreakOffOrdered && holds.Count > 0;
                    row.Holding = holds.Count > 0 && holds.All(Orders.HoldsAtRange);
                    row.Held = holds.Count > 0 && holds.All(k => frame.Holds[k]);
                }
                if ((allMembers || Expanded.Contains(row.Key)) && units.Count > 1)
                    foreach (FrameUnit u in units)
                    {
                        var member = new Row { Key = $"{row.Key}#{u.LogId}", Ours = ours, Aircraft = u.Kind == BattleUnitKind.Aircraft, LeaderId = u.LogId, Leader = Name(u.LogId) };
                        member.Units.Add(u.LogId);
                        FrameUnit shown = Shown(u.LogId) ?? u;
                        member.Segments.Add(SegmentOf(shown));
                        Fill(member, columns);
                        row.Members.Add(member);
                    }
                rows.Add(row);
            }
            return rows;
        }

        // A unit's segment of its row's bar: ours filled by its damage (lost: full); the enemy's full width, coloured
        // by its state alone (no share under the fog).
        private static Segment SegmentOf(FrameUnit u) =>
            new Segment { LogId = u.LogId, Fill = u.State == FrameState.Lost || !u.Ours ? 1 : Math.Min(1, u.Damage), State = StateOf(u) };

        // A state as the report words it: untouched, damaged, heavily damaged (hit hard), sunk (lost; shot down for an aircraft).
        public static string Words(CellState state, BattleUnitKind kind) => state switch
        {
            CellState.Untouched => "untouched",
            CellState.Damaged => "damaged",
            CellState.Hard => "heavily damaged",
            CellState.Lost => kind == BattleUnitKind.Aircraft ? "shot down" : kind == BattleUnitKind.Land ? "destroyed" : "sunk",
            _ => "",
        };

        public static CellState StateOf(FrameUnit u) =>
            u.State == FrameState.Lost ? CellState.Lost : u.Damage >= WeaponExchange.NeverSinksBelow - 1e-9 ? CellState.Hard : u.Damage > 1e-9 ? CellState.Damaged : CellState.Untouched;

        // A row's cells: for each band fought, what its units fired at the enemy and hit, the hits they took and those lost in it, coloured
        // by the worst of their states after it; the bands not fought (yet), none. The band being played counts once its hits have landed.
        private void Fill(Row row, List<BattleLogs.BandColumn> columns)
        {
            ExchangeLog log = Log;
            var ids = new HashSet<int>(row.Units);
            foreach (BattleLogs.BandColumn column in columns)
            {
                var cell = new Cell { Key = column.Key };
                row.Cells.Add(cell);
                BandFrame after = column.Fought ? Frames.Take(Index + 1).FirstOrDefault(f => f.Round >= 0 && !f.Done && f.Key == column.Key) : null;
                bool playing = after == Current && !Current.Done && Play < ResultTime;
                if (after == null || playing)
                {
                    cell.State = CellState.NotYet;
                    continue;
                }
                int index = Frames.IndexOf(after);
                int first = index > 0 ? Frames[index - 1].Salvos : 0, last = after.Salvos;
                for (int i = first; i < last && i < log.Salvos.Count; i++)
                {
                    LogSalvo s = log.Salvos[i];
                    bool defence = s.Phase == LogPhase.AirDefence || s.Phase == LogPhase.MissileDefence;
                    if (ids.Contains(s.Shooter) && !defence)
                    {
                        cell.Fired += s.Rounds;
                        cell.Hits += s.Results.Where(r => r.Fate == RoundFate.Hit).Sum(r => r.Count);
                    }
                    if (!defence)
                        cell.Taken += s.Results.Where(r => r.Fate == RoundFate.Hit && ids.Contains(r.Target)).Sum(r => r.Count);
                }
                cell.Lost = log.Events.Where(e => e.Band == column.Key && e.Kind == LogEventKind.Lost && ids.Contains(e.Unit)).Select(e => e.Unit).Distinct().Count();
                List<FrameUnit> states = after.Units.Where(u => ids.Contains(u.LogId)).ToList();
                cell.State = states.Count == 0 ? CellState.Untouched : (CellState)states.Max(u => (int)StateOf(u));
                var parts = new List<string>();
                if (cell.Fired > 0)
                    parts.Add($"fired {cell.Fired}" + (cell.Hits > 0 ? $", {cell.Hits} hit" : ""));
                if (cell.Taken > 0)
                    parts.Add($"took {cell.Taken} hit{(cell.Taken == 1 ? "" : "s")}");
                if (cell.Lost > 0)
                    parts.Add($"{cell.Lost} lost");
                cell.Text = parts.Count == 0 ? "—" : string.Join("\n", parts);
            }
        }

        // --- Selection, card, feed and log -----------------------------------------------------------------------------------------

        public void Select(int logId)
        {
            SelectedUnit = SelectedUnit == logId ? -1 : logId;
            SelectedRow = null;
        }

        public void SelectRow(string key)
        {
            // (A member row: its unit.)
            int hash = key?.IndexOf('#') ?? -1;
            if (hash >= 0 && int.TryParse(key.Substring(hash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int unit))
            {
                Select(unit);
                return;
            }
            SelectedRow = SelectedRow == key ? null : key;
            SelectedUnit = -1;
        }

        public void ClearSelection()
        {
            SelectedUnit = -1;
            SelectedRow = null;
        }

        public void Toggle(string row)
        {
            if (!Expanded.Remove(row))
                Expanded.Add(row);
        }

        // The units selected (a unit, or a row's), none without a selection.
        public HashSet<int> Selected()
        {
            if (SelectedUnit >= 0)
                return new HashSet<int> { SelectedUnit };
            if (SelectedRow == null)
                return new HashSet<int>();
            return new HashSet<int>(Current.Units.Where(u => RowKey(u) == SelectedRow && Visible(u)).Select(u => u.LogId));
        }

        // The details card of the selected unit (a row's: its leader's), or null.
        public Card CardOf()
        {
            int id = SelectedUnit >= 0 ? SelectedUnit : SelectedRow != null ? Current.Units.Where(u => RowKey(u) == SelectedRow && Visible(u)).Select(u => u.LogId).DefaultIfEmpty(-1).Min() : -1;
            return CardFor(id);
        }

        internal Card CardFor(int id)
        {
            FrameUnit u = id >= 0 ? Shown(id) : null;
            // (Never a unit the player hasn't held.)
            if (u == null || !Visible(u))
                return null;
            ExchangeLog log = Log;
            bool known = u.Ours || Known(id);
            var card = new Card
            {
                LogId = id, Identified = known, UnitKind = u.Kind, Condition = StateOf(u),
                UnitIni = known && id < log.Units.Count ? log.Units[id].UnitIni : null,
                Nation = known && id < log.Units.Count ? _plan.Units.FirstOrDefault(p => p.Tag == log.Units[id].Tag)?.Nation : null,
                Title = Name(id),
                Kind = (u.Ours ? "Ours" : "Enemy") + " · " + (u.Kind == BattleUnitKind.Aircraft ? "aircraft" : u.Kind == BattleUnitKind.Submarine ? "submarine" : u.Kind == BattleUnitKind.Land ? "ashore" : "ship"),
                State = u.State == FrameState.Lost ? "Lost" : u.State == FrameState.Withdrawn ? "Withdrew"
                    // (Gone home to rearm: not gone.)
                    : Rearming(u) ? "Rearming, " + Back(u.ReturnsAt).Replace("back at", "back in the fight at")
                    // ((0.26, auto-resolve 10d C) Rearmed on her deck, waiting for her next wave: not gone either.)
                    : u.State == FrameState.Home && u.OnDeck ? "Rearmed on deck, for the next wave" : u.State == FrameState.Home ? "Gone home"
                    : u.State == FrameState.Leaving ? "Breaking off" : u.State == FrameState.Coming ? "On its way" : "In the fight",
                // (Ours by share; the enemy's in the report's words, no share.)
                Damage = u.Kind == BattleUnitKind.Aircraft ? "" : u.Ours && u.State != FrameState.Lost && u.Damage > 1e-9 ? $"Damage: {u.Damage * 100:0} %"
                    : "Damage: " + Words(StateOf(u), u.Kind),
            };
            if (known && u.Ours)
                card.Left = u.Left.Count == 0 ? "Weapons left: none" : "Weapons left: " + string.Join(", ", u.Left.Select(w => $"{w.Rounds} {WeaponName(w.Weapon)}"));
            // The simulator already knows the result of this whole band.
            // Cards must not announce a kill before its tracks arrive.
            int salvos = IsBand && !Replaying && !Ended && Play < ResultTime
                ? Before?.Salvos ?? 0 : Current.Salvos;
            int upTo = Math.Min(salvos, log.Salvos.Count);
            var fired = new Dictionary<string, int>();
            var by = new Dictionary<string, int>();
            for (int i = 0; i < upTo; i++)
            {
                LogSalvo s = log.Salvos[i];
                if (s.Shooter == id && s.Phase != LogPhase.AirDefence && s.Phase != LogPhase.MissileDefence)
                    fired[WeaponName(s.Weapon)] = (fired.TryGetValue(WeaponName(s.Weapon), out int n) ? n : 0) + s.Rounds;
                int hits = s.Results.Where(r => r.Fate == RoundFate.Hit && r.Target == id).Sum(r => r.Count);
                if (hits > 0)
                {
                    string source = s.Shooter >= 0 ? Name(s.Shooter) : "in flight";
                    if (s.Shooter >= 0 && s.Shooter < log.Units.Count && log.Units[s.Shooter].SideId != _player &&
                        !_everSeen.Contains(s.Shooter))
                    {
                        int frame = 0;
                        while (frame < Index && Frames[frame].Salvos <= i) frame++;
                        source = Unknown(frame, s.Shooter);
                    }
                    string who = $"{WeaponName(s.Weapon)} ({source})";
                    by[who] = (by.TryGetValue(who, out int m) ? m : 0) + hits;
                }
            }
            card.Fired = fired.Count == 0 ? "Fired: nothing" : "Fired: " + string.Join(", ", fired.Select(f => $"{f.Value} {f.Key}"));
            card.HitBy = by.Count == 0 ? "Hit by: nothing" : "Hit by: " + string.Join(", ", by.Select(b => $"{b.Value} {b.Key}"));
            return card;
        }

        // ((10c, 5) The event feed: the cards of the bands before the one shown in full, the band being played card by card as its salvos
        // fly (in a replay, or the battle over, in full), filtered to the selection's units when there is one.)
        public List<BattleLogs.FeedCard> Feed(bool ignoreSelection = false)
        {
            if (!_feeds.TryGetValue(PublicBand, out List<BattleLogs.FeedCard> all))
                _feeds[PublicBand] = all = BattleLogs.Feed(_reports[PublicBand]);
            var before = new HashSet<int>(Frames.Take(Index).Where(f => f.Round >= 0 && !f.Done).Select(f => f.Key));
            var cards = all.Where(c => before.Contains(c.Band)).ToList();
            if (IsBand)
            {
                List<BattleLogs.FeedCard> band = all.Where(c => c.Band == Current.Key && !before.Contains(c.Band)).ToList();
                // ((The feed had told results before the plot, then stayed silent through most of a band) An
                // attack's card as its first salvo is launched, "in flight", what stopped its rounds growing as its tracks arrive ("7
                // stopped so far, 1 missed; 16 still in flight"), its whole defence once all have; the contacts as the band begins, the rest
                // with the band's states; in order (none before the one above it); what the hits did (its result, the kills on the way in, a
                // red or amber edge) only once the plot shows it (ShowStates). In a replay, or the battle over, each card in full. A card whose
                // salvos are in the air is marked Flying (the window lights it).)
                bool full = Replaying || Ended;
                bool states = full || Play >= ResultTime;
                List<Track> tracks = Tracks();
                double due = 0;
                foreach (BattleLogs.FeedCard card in band)
                {
                    List<Track> mine = card.Kind == BattleLogs.FeedKind.Attack
                        ? tracks.Where(t => card.Shooters.Contains(t.From) && BattleLogs.PhaseCode(t.Phase) == card.Phase && t.Weapon == card.Weapon).ToList()
                        : new List<Track>();
                    if (!full)
                    {
                        // ((10d D) The jamming as the band begins, with its contacts: it is what they were found through.)
                        double when = card.Kind == BattleLogs.FeedKind.Contact || card.Kind == BattleLogs.FeedKind.Jamming ? 0
                            : card.Kind == BattleLogs.FeedKind.Unfound ? due
                            : card.Kind == BattleLogs.FeedKind.Attack && mine.Count > 0 ? mine.Min(t => t.Arrive - FlightSeconds)
                            : ResultTime;
                        due = Math.Max(due, when);
                        if (Holding || Play < due - 1e-9)
                            break;
                    }
                    BattleLogs.FeedCard shown = states ? card.Copy() : card.Untold();
                    // ((The running tally had called hits missed and didn't add up) Before the band's states a
                    // running tally of its rounds, each arrived one stopped, missed or through (a hit, or one on a target already gone),
                    // neutrally ("5 stopped so far, 2 got through; 1 still in flight"), every round counted once; from the states the card's
                    // own final numbers and its result, never a result on top of a tally.)
                    // (An aircraft or a submarine aimed at: its rounds "reached the target".)
                    string reached = mine.Count > 0 && mine.All(t => KindOf(t.To) == BattleUnitKind.Aircraft || KindOf(t.To) == BattleUnitKind.Submarine)
                        ? "reached the target" : "got through";
                    if (!states && mine.Count > 0 && mine.Any(t => t.Progress < 1))
                    {
                        List<Track> arrived = mine.Where(t => t.Progress >= 1).ToList();
                        int stopped = arrived.Sum(t => t.Stopped), missed = arrived.Sum(t => t.Missed), through = arrived.Sum(t => t.Through);
                        int flying = mine.Where(t => t.Progress < 1).Sum(t => t.Rounds);
                        var said = new List<string>();
                        if (stopped > 0)
                            said.Add($"{stopped} stopped so far");
                        if (missed > 0)
                            said.Add($"{missed} missed");
                        if (through > 0)
                            said.Add($"{through} {reached}");
                        shown.Stopped = said.Count == 0 ? "in flight" : $"{string.Join(", ", said)}; {flying} still in flight";
                        shown.Tally = (stopped, missed, through, flying);
                    }
                    else if (!states && mine.Count > 0)
                    {
                        // (All arrived, the states not shown yet: the whole defence, and those that got through, until the result
                        // replaces them.)
                        int stopped = mine.Sum(t => t.Stopped), missed = mine.Sum(t => t.Missed), through = mine.Sum(t => t.Through);
                        if (through > 0)
                            shown.Stopped = (shown.Stopped.Length > 0 ? shown.Stopped + "; " : "") + $"{through} {reached}";
                        shown.Tally = (stopped, missed, through, 0);
                    }
                    shown.Flying = mine.Any(t => t.Progress >= 0 && t.Progress < 1);
                    cards.Add(shown);
                }
            }
            else if (Current.Done)
                cards = all.ToList();
            cards = cards.Select(Unknown).ToList();
            HashSet<int> selected = ignoreSelection ? new HashSet<int>() : Selected();
            return selected.Count == 0 ? cards : cards.Where(c => c.Units.Overlaps(selected)).ToList();
        }

        // (An attack from a launcher the player has never held, told as the plot shows it: "Unknown launcher (east)", its
        // compass point from our force's middle, as its sector's (the report after the battle keeps its numbered name).)
        private BattleLogs.FeedCard Unknown(BattleLogs.FeedCard card)
        {
            if (card.Kind != BattleLogs.FeedKind.Attack || card.Shooters.Count == 0 || card.Ours || card.Shooters.Any(_everSeen.Contains))
                return card;
            int first = card.Shooters.Min();
            string name = Name(first);
            int frame = Frames.FindIndex(f => f.Round >= 0 && !f.Done && f.Key == card.Band);
            if (!card.Title.StartsWith(name, StringComparison.Ordinal) || frame < 0)
                return card;
            BattleLogs.FeedCard told = card.Copy();
            told.Title = Unknown(frame, first) + card.Title.Substring(name.Length);
            return told;
        }

        // "Unknown launcher (east)": (by the compass point its sector showed as it fired in that band (kept by
        // Tracks), else worked out from that band's own picture; the same in a replay.)
        private readonly Dictionary<(int Frame, int Shooter), int> _compass = new Dictionary<(int, int), int>();

        private string Unknown(int frame, int shooter)
        {
            if (!_compass.TryGetValue((frame, shooter), out int compass))
            {
                BandFrame f = Frames[frame];
                FrameUnit s = In(f, shooter);
                List<FrameUnit> ours = f.Units.Where(u => u.Ours && u.Kind != BattleUnitKind.Aircraft && u.State != FrameState.Home && u.State != FrameState.Withdrawn).ToList();
                if (ours.Count == 0)
                    ours = f.Units.Where(u => u.Ours).ToList();
                double cx = ours.Count == 0 ? 0 : ours.Average(u => u.X), cy = ours.Count == 0 ? 0 : ours.Average(u => u.Y);
                compass = s == null ? 0 : SectorFor(Math.Atan2(s.X - cx, s.Y - cy) * 180 / Math.PI, f.Nm).Compass;
                _compass[(frame, shooter)] = compass;
            }
            return $"Unknown launcher ({CompassNames[compass]})";
        }

        // The full detail (the feed's "Show salvos"): the report of the bands so far, a heading a band and a line a row of its table (then its
        // lines: withdrew, radars ...); filtered to the selection's names when there is one.
        public List<(string Text, bool Heading, bool Ours)> LogLines(bool ignoreSelection = false)
        {
            var names = ignoreSelection ? new HashSet<string>() : new HashSet<string>(Selected().Select(Name), StringComparer.Ordinal);
            var lines = new List<(string, bool, bool)>();
            BattleLogs.View view = _views[PublicBand];
            // (A table a band fought, in order: those before the band being played in full, its own row by row as its salvos fly, none
            // after it; the whole report once over.)
            bool over = Current.Done || Ended && Index == Frames.Count - 1;
            int playing = over ? int.MaxValue : Current.Round;
            for (int b = 0; b < view.Tables.Count && b <= playing; b++)
            {
                BattleLogs.Table table = view.Tables[b];
                var body = new List<(string, bool, bool)>();
                // ((No results before the plot) The band being played's rows once its hits have landed on the plot.)
                int shownRows = b < playing || Replaying || Play >= ResultTime ? table.Rows.Count : 0;
                // (A launcher never held named by its compass point, as the feed and the plot name it.)
                int frame = b + 1;
                Dictionary<string, int> unheld = frame < Frames.Count
                    ? Enumerable.Range(0, Log.Units.Count).Where(id => Log.Units[id].SideId != _player && !_everSeen.Contains(id) && Log.Units[id].Kind != BattleUnitKind.Aircraft)
                        .GroupBy(Name).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal)
                    : new Dictionary<string, int>();
                foreach (BattleLogs.Row r in table.Rows.Take(shownRows))
                {
                    string shooter = !r.Ours && unheld.TryGetValue(r.Shooter, out int id) ? Unknown(frame, id) : r.Shooter;
                    string text = $"{shooter}: {r.Fired} {r.Weapon}" + (string.IsNullOrEmpty(r.Stopped) || r.Stopped == "—" ? "" : $"; stopped {r.Stopped}")
                                  + (string.IsNullOrEmpty(r.Hits) ? "" : $"; {r.Hits} hit") + (string.IsNullOrEmpty(r.Effect) || r.Effect == "—" ? "" : $": {r.Effect}");
                    if (names.Count == 0 || names.Any(n => Names(text, n)))
                        body.Add((text, false, r.Ours));
                }
                foreach (string l in b < playing || Replaying || Play >= ResultTime ? table.Lines : new List<string>())
                    if (names.Count == 0 || names.Any(n => Names(l, n)))
                        body.Add((l, false, false));
                if (body.Count == 0)
                    continue;
                lines.Add((table.Title, true, false));
                lines.AddRange(body);
            }
            return lines;
        }

        // (Whether a line names a unit: its name whole, not "Unidentified ship 1" inside "Unidentified ship 12".)
        public static bool Names(string text, string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            for (int at = text.IndexOf(name, StringComparison.Ordinal); at >= 0; at = text.IndexOf(name, at + 1, StringComparison.Ordinal))
            {
                int end = at + name.Length;
                bool before = at == 0 || !char.IsLetterOrDigit(text[at - 1]);
                bool after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
                if (before && after)
                    return true;
            }
            return false;
        }

        private string WeaponName(string key) =>
            key == ExchangeLog.CiwsKey ? "CIWS" : key == ExchangeLog.EcmKey ? "ECM" : key == ExchangeLog.ChaffKey ? "chaff" : BattleLogs.WeaponName(_catalog, key);

        // The band being played in a few words (the window's title line under the banner).
        public string Status()
        {
            BandFrame f = Current;
            if (f.Done || Ended)
                return $"Battle over after {Outcome?.Hours ?? 0:0.0} h";
            if (f.Round < 0)
                return $"Contact at {f.Nm:0} nm";
            // ((0.26, auto-resolve 10d G) At the real distance where the band's range isn't it: ExchangeLog.Real.)
            if (f.Log.Real.TryGetValue(f.Key, out var real))
                return real.Nm < 0 ? $"Half hour {f.Round + 1}: no contact held" : $"Half hour {f.Round + 1}: {real.Nm:0} nm, {BattleLogs.RangeName(real.Nm)}";
            return $"Half hour {f.Round + 1}: {f.Nm:0} nm, {BattleLogs.RangeName(f.Nm)}";
        }
    }
}
