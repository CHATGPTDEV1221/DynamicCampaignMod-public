using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Contact
{
    // Auto-resolve's odds (AutoResolve.xaml): both sides' orders of battle and their summed anti-air, anti-ship and anti-submarine ratings, with
    // the losses each side can expect; RESOLVE settles the battle, Back returns to the deployment. (0.23) The estimate with the possible others in
    // it too (AutoResolve.WithOthers; (0.26) AutoResolveOdds.Work.WithOthers, null with none). (0.26, auto-resolve step 7) Both again for "Fight to
    // the end" ticked or not (FightToEnd), which Resolve reads. (0.26, auto-resolve step 10) The losses as a range of
    // outcomes of 200 runs (the low end, typical and the high end of each side's losses); no warnings. Worked out over frames (the
    // window opens at once with "Working out the odds..." and fills in when done): `start` makes the work for "Fight to the end" off or on
    // (AutoResolveOdds.Work), CampaignUI steps it each frame (WorkFrame); RESOLVE never waits on it (Cancel).
    // ((Rework Q3.3) The ODDS step of the battle flow as a full window (about 1600 x 860,
    // centred on the screen under the step strip's room: Sizes), in the Q rules' shared look:
    // - the header: both sides' flags and names, one line ("Auto-resolve · 200 runs · ..."), the KPIs OUR LOSSES (typical, "typical · 2-19 %"), THEIRS
    //   and VERDICT (while working: its per cent);
    // - a column a side (OddsSide): the order of battle as the game's profile rows ("n × class", its type; the enemy's unidentified ones a
    //   dashed "?" box "n unidentified ...", taken as typical of their kind; the groups unseen in the count line, its (i) saying how they
    //   count), the three ratings as bars with the number ("Ratings partly unknown" when so);
    // - "Losses, as a share of each side's force": a range bar each (the low end to the high end, the typical mark) for ours, theirs and ours
    //   with the unseen groups, the figures beside; the method's two paragraphs in one (i) (Method);
    // - the verdict as a banner in its tone (Good / Bad / Even);
    // - the footer: Fight to the end and its (i), Back, RESOLVE (sand).
    // Built once: the sides' rows when the window opens, the range rows and KPIs per odds result; the progress text only on a whole-per-cent
    // change; idle ticks (Refresh, a WorkFrame with nothing to do) change and allocate nothing. Fog: the enemy only as the scene knows him (a
    // group's units by class once identified, else by its contact's kind; the unseen ones only counted). RESOLVE checks the deployment the odds
    // are of (`deployment`, CampaignUI's DeploymentKey): changed behind the window, `again` (the odds for it now), else `resolve`.
    public sealed partial class AutoResolveViewModel : ViewModel
    {
        // ((Rework Q3.3) The window's sizes in the content's units: c2's 1600 x 860 at most, StepRoom above and below it for the battle flow's step
        // strip (Kit/BattleSteps) over the scene.)
        public const double MostWidth = 1600, MostHeight = 860, StepRoom = BattleSteps.Height;
        private const double SideRoom = 12;

        internal AutoResolveViewModel(CampaignSim sim, IFleetPictures pictures, BattlePlan plan, Func<bool, AutoResolveOdds.Work> start, Func<string> deployment,
                                      Action resolve, Action again, Action back, Func<(double Width, double Height)> size = null)
        {
            _start = start;
            _size = size;
            _deployment = deployment;
            _deployed = deployment?.Invoke();
            _work = start(false);
            // (The sides' orders of battle, ratings and values are there from the start: AutoResolve.EstimateWork.)
            AutoResolve.Estimate estimate = _work.Estimate.Estimate;
            AutoResolve.SideEstimate ours = estimate.Sides[plan.Engagement.PlayerSideId], theirs = estimate.Sides[plan.Engagement.EnemySideId];
            _player = ours.SideId;
            _enemy = theirs.SideId;
            var build = new Builder(sim, pictures, plan);
            // ((Rework Q3.3) The enemy's figures as AutoResolve.ShownRatings has them, both columns' bars against those.)
            (int Aaw, int Asuw, int Asw) shown = AutoResolve.ShownRatings(plan, sim.State, sim.Catalog);
            OurSide = build.Ours(ours, shown);
            EnemySide = build.Theirs(theirs, shown, ours);
            OurName = OurSide.Name;
            EnemyName = EnemySide.Name;
            OurFlag = OurSide.Flag;
            EnemyFlag = EnemySide.Flag;
            Context = $"Auto-resolve · {AutoResolve.EstimateRuns} runs · "
                      + (build.Unidentified > 0 ? "the enemy's unidentified ones taken as typical of their kind" : "each side's losses as a share of its force by value");
            for (int i = 0; i < 3; i++)
                Kpis.Add(new Kpi());
            OursRange = new OddsRange("Ours", true);
            TheirsRange = new OddsRange("Theirs", false);
            OthersRange = new OddsRange("Ours, with the unseen groups", true);
            OthersVisibility = _work.WithOthers != null ? Visibility.Visible : Visibility.Collapsed;
            ShowWorking();
            ResolveCommand = Command("Resolve", () =>
            {
                // ((0.26, auto-resolve step 10: RESOLVE never waits on it) The odds still being worked out are dropped.)
                Cancel();
                // ((0.25, audit F13) The deployment these odds are for changed behind the window (it isn't modal): the odds for it as it is now,
                // instead of the old plan settled.)
                if (_deployment != null && !string.Equals(_deployment(), _deployed, StringComparison.Ordinal))
                    again();
                else
                    resolve();
            });
            BackCommand = Command("Back", back);
        }

        private readonly string _player, _enemy, _deployed;
        private readonly Func<bool, AutoResolveOdds.Work> _start;
        private readonly Func<(double Width, double Height)> _size;
        private readonly Func<string> _deployment;
        // ((0.26, auto-resolve step 10) The work under way (null once done or dropped), and each way of "Fight to the end" once worked out:
        // ticked back, the odds come from here, not 200 runs again.)
        private AutoResolveOdds.Work _work;
        private readonly Dictionary<bool, (AutoResolve.Estimate Estimate, AutoResolve.Estimate WithOthers)> _worked =
            new Dictionary<bool, (AutoResolve.Estimate, AutoResolve.Estimate)>();
        private bool _fightToEnd;
        private string _verdict = "", _verdictLine = "", _tone = "Even";
        // ((Rework Q3.3) The progress last shown, in whole per cents: its text made again only when it moves.)
        private int _percent = -1;
        private double _viewWidth = MostWidth, _viewHeight = MostHeight;

        // ((Rework Q3.3) How many times the odds' parts were filled in (a result, the working state): the tests' count of rebuilds.)
        internal int Builds { get; private set; }
        // (And the progress's texts made: once a whole per cent.)
        internal int ProgressTexts { get; private set; }

        // The range of outcomes and the verdict, from an estimate (and the one with the possible others, null with none).
        // ((0.26, auto-resolve step 10: a range of outcomes only, best / typical / worst case of the losses per side)
        // No warning of any kind.)
        private void Odds(AutoResolve.Estimate estimate, AutoResolve.Estimate withOthers)
        {
            Builds++;
            AutoResolve.SideEstimate ours = estimate.Sides[_player], theirs = estimate.Sides[_enemy];
            OursRange.Fill(ours);
            TheirsRange.Fill(theirs);
            // (0.23: the auto-resolve window adds a "with possible others" expected loss.)
            if (withOthers != null && withOthers.Sides.TryGetValue(_player, out AutoResolve.SideEstimate others))
                OthersRange.Fill(others);
            else
                OthersRange.Clear("");
            Kpis[0].Fill("Our losses", AutoResolveOdds.Share(ours, ours.Loss.Typical), Spread(ours), tip: SpreadTip);
            Kpis[1].Fill("Theirs", AutoResolveOdds.Share(theirs, theirs.Loss.Typical), Spread(theirs), tip: SpreadTip);
            // One side expected to lose half as large a share again of its force as the other: the odds favour the other (by the mean shares,
            // ExpectedLoss: (0.26, step 10) the bars show their spread).
            double ourShare = LossShare(ours), theirShare = LossShare(theirs);
            if (theirShare > 0 && theirShare > 1.5 * ourShare)
                Verdicts("Odds in our favour", "their losses average over 1.5 × ours", "in our favour", "Good");
            else if (ourShare > 0 && ourShare > 1.5 * theirShare)
                Verdicts("Odds against us", "our losses average over 1.5 × theirs", "against us", "Bad");
            else
                Verdicts("Even odds", "neither side's losses average 1.5 × the other's", "even", "Even");
        }

        private const string SpreadTip = "Typical: the median of the runs. The side's own best and worst: 1 battle in 10 goes better than the best, 1 in 10 worse than the worst.";

        private void Verdicts(string verdict, string line, string word, string tone)
        {
            Verdict = verdict;
            VerdictLine = line;
            Tone = tone;
            Kpis[2].Fill("Verdict", word, "", warn: tone == "Bad", tip: line.Length > 0 ? $"{verdict}: {line}" : verdict);
        }

        // "typical · 2-19 %" (c2): the low and the high end of a side's runs.
        private static string Spread(AutoResolve.SideEstimate side) => $"typical · {OddsRange.Percent(side, side.Loss.Low)}-{OddsRange.Percent(side, side.Loss.High)} %";

        // (0.26, auto-resolve step 7, rule 5) "Fight to the end": for this battle only, our side breaks off by none of the
        // exchange's rules (convoys still scatter, aircraft still go home when spent or at bingo); the enemy still does. Ticked or not, the
        // odds are worked out again for it (`start`, over frames).
        public bool FightToEnd
        {
            get => _fightToEnd;
            set
            {
                if (_remoteFight != null)
                {
                    // Only a confirmed picture can change the policy being resolved.
                    if (value != _fightToEnd)
                    {
                        _remoteFight(value);
                        OnChanged(nameof(FightToEnd));
                    }
                    return;
                }
                if (!Set(ref _fightToEnd, value))
                    return;
                // ((0.26, auto-resolve step 10) Worked out before: at once. Else the work under way (for the other choice) is dropped and
                // this one's started, the window "Working out the odds..." until it is done.)
                if (_worked.TryGetValue(value, out var odds))
                {
                    _work = null;
                    Odds(odds.Estimate, odds.WithOthers);
                    return;
                }
                _work = _start(value);
                ShowWorking();
            }
        }

        // ((0.26, auto-resolve step 10) While the odds are worked out: the figures "…", the verdict's line the progress.)
        private void ShowWorking()
        {
            Builds++;
            OursRange.Clear("…");
            TheirsRange.Clear("…");
            OthersRange.Clear("…");
            Kpis[0].Fill("Our losses", "…", "typical · …", tip: SpreadTip);
            Kpis[1].Fill("Theirs", "…", "typical · …", tip: SpreadTip);
            VerdictLine = "";
            Tone = "Even";
            _percent = -1;
            Progress(_work);
        }

        // The progress shown: its texts made again only on a whole per cent's change.
        private void Progress(AutoResolveOdds.Work work)
        {
            int percent = (int)Math.Round(work.Progress * 100);
            if (percent == _percent)
                return;
            _percent = percent;
            ProgressTexts++;
            Verdict = AutoResolveOdds.Working(work);
            Kpis[2].Fill("Verdict", $"{percent} %", "working out the odds…", tip: "Worked out a few runs a frame; RESOLVE need not wait for it");
        }

        // (0.26, auto-resolve step 10) A frame's share of the work (about `budgetMs`; CampaignUI.Frame while the window is open). Returns the
        // work when it has just finished (for the log), else null.
        internal AutoResolveOdds.Work WorkFrame(double budgetMs = AutoResolveOdds.Work.FrameBudgetMs)
        {
            AutoResolveOdds.Work work = _work;
            if (work == null)
                return null;
            if (!work.Step(budgetMs))
            {
                Progress(work);
                return null;
            }
            _work = null;
            // (A run that failed: the odds unavailable, not a range of zeros reading "none"; CampaignUI logs it once.
            // Not kept, so a tick back tries again.)
            if (work.Failed != null)
            {
                Builds++;
                OursRange.Clear(AutoResolveOdds.Unavailable);
                TheirsRange.Clear(AutoResolveOdds.Unavailable);
                OthersRange.Clear(AutoResolveOdds.Unavailable);
                Kpis[0].Fill("Our losses", AutoResolveOdds.Unavailable, "");
                Kpis[1].Fill("Theirs", AutoResolveOdds.Unavailable, "");
                Verdicts(AutoResolveOdds.UnavailableVerdict, "", AutoResolveOdds.Unavailable, "Even");
                return work;
            }
            _worked[work.FightToEnd] = (work.Estimate.Estimate, work.WithOthers?.Estimate);
            if (work.FightToEnd == _fightToEnd)
                Odds(work.Estimate.Estimate, work.WithOthers?.Estimate);
            return work;
        }

        // (0.26, auto-resolve step 10) The work dropped (RESOLVE, Back, the window closed): nothing more is run for this window.
        internal void Cancel() => _work = null;

        // Whether odds are still being worked out (the tests').
        internal bool Working => _work != null;

        // The mean share of the side's value lost (the verdict's).
        private static double LossShare(AutoResolve.SideEstimate side) => side.Value > 0 ? side.ExpectedLoss / side.Value : 0;

        // ---- The header ----
        public string OurName { get; }
        public string EnemyName { get; }
        public ImageSource OurFlag { get; }
        public ImageSource EnemyFlag { get; }
        public Visibility OurFlagVisibility => OurFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EnemyFlagVisibility => EnemyFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public string Context { get; }
        // OUR LOSSES, THEIRS, VERDICT (Kit/StripStyles.xaml's KpiBox), made once.
        public List<Kpi> Kpis { get; } = new List<Kpi>(3);

        // ---- The two columns ----
        public OddsSide OurSide { get; }
        public OddsSide EnemySide { get; }

        // ---- The losses ----
        public OddsRange OursRange { get; }
        public OddsRange TheirsRange { get; }
        public OddsRange OthersRange { get; }
        public Visibility OthersVisibility { get; }
        // ((Rework Q3.3: c2's cut, "the Note and Footnote paragraphs") The method, in the losses' (i).)
        public string Method { get; } = "Worked out by fighting the battle " + AutoResolve.EstimateRuns + " times over, as RESOLVE fights it, against the enemy as far "
                                         + "as we know him (unidentified ships and aircraft counted as typical ones of theirs; the unseen groups only in their own "
                                         + "line). Losses are the share of each side's force by value (a carrier counts for more than a frigate). Each side on its "
                                         + "own: its losses are under its best figure in only 1 battle in 10, and over its worst in only 1 in 10. Each side breaks "
                                         + "off when outmatched, badly hurt or out of weapons, unless ours are ordered to fight to the end.";

        // ---- The verdict ----
        public string Verdict { get => _verdict; private set => Set(ref _verdict, value); }
        public string VerdictLine
        {
            get => _verdictLine;
            private set
            {
                if (Set(ref _verdictLine, value ?? ""))
                    OnChanged(nameof(VerdictLineVisibility));
            }
        }
        public Visibility VerdictLineVisibility => _verdictLine.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // "Good" (green), "Bad" (red), "Even" (neutral; also while working): the banner's tone, by the shared brushes.
        public string Tone { get => _tone; private set => Set(ref _tone, value); }

        // ---- The footer ----
        private const string WaitingTip = "Waiting for the host to confirm the last choice.";
        public bool CanChoose => !_waiting && _guest?.RemoteSeat?.Pending.EditingDeployment != true;
        public string BackTip => CanChoose ? "Back to the deployment" : WaitingTip;
        public string ResolveTip => CanChoose ? "Settle the battle now and watch it (the odds need not be finished)" : WaitingTip;
        public string FightToEndTip => !CanChoose ? WaitingTip : "Our ships, submarines and fighters do not break off in this battle, whatever their losses. Convoys still scatter and aircraft "
                                       + "still go home when out of weapons or fuel. The enemy breaks off by its own rules. Ticked or not, the odds are worked out for it.";
        public ICommand ResolveCommand { get; }
        public ICommand BackCommand { get; }

        // ---- The window's size ----
        public double ViewWidth { get => _viewWidth; private set => Set(ref _viewWidth, value); }
        public double ViewHeight { get => _viewHeight; private set => Set(ref _viewHeight, value); }

        // ((Rework Q3.3) Only the window's size (4 times a second): the odds' parts change in WorkFrame and FightToEnd alone.)
        private void UpdateChoice()
        {
            _lastEnabled = CanChoose;
            OnChanged(nameof(CanChoose));
            OnChanged(nameof(BackTip));
            OnChanged(nameof(ResolveTip));
            OnChanged(nameof(FightToEndTip));
        }

        private bool _lastEnabled = true;
        public override void Refresh()
        {
            if (_guest != null && _lastEnabled != CanChoose)
            {
                UpdateChoice();
            }
            if (_size == null)
                return;
            var (width, height) = _size();
            ViewWidth = width;
            ViewHeight = height;
        }

        // ((Rework Q3.3) The view's size in the content's units: the host's width less the left strip (both at the interface scale) and a little
        // room each side, its height as WindowService lets a window's content be (`contentHeight`) less the step strip's room above and below;
        // never past MostWidth x MostHeight.)
        internal static (double Width, double Height) Sizes(double hostWidth, double contentHeight, double factor)
        {
            factor = factor > 0 ? factor : 1;
            // ((Rework Q3.4) It opens over the scene only, the left strip collapsed: the whole width.)
            double width = Math.Max(400, (hostWidth - 2 * SideRoom) / factor), height = Math.Max(320, contentHeight - 2 * StepRoom);
            return (Math.Round(Math.Min(MostWidth, width)), Math.Round(Math.Min(MostHeight, height)));
        }

        // ((Rework Q3.3) The sides' columns, made once as the window opens.)
        private sealed class Builder
        {
            private readonly CampaignSim _sim;
            private readonly IFleetPictures _pictures;
            private readonly BattlePlan _plan;

            public Builder(CampaignSim sim, IFleetPictures pictures, BattlePlan plan)
            {
                _sim = sim;
                _pictures = pictures;
                _plan = plan;
            }

            // The enemy's units seen but not identified (the context line's).
            public int Unidentified;

            public OddsSide Ours(AutoResolve.SideEstimate side, (int Aaw, int Asuw, int Asw) enemy)
            {
                List<BattleUnit> units = _plan.Units.Where(u => u.SideId == side.SideId && BattleExit.Fights(u)).ToList();
                // (Our flag: the nation most of our force flies.)
                string nation = units.Where(u => !string.IsNullOrEmpty(u.Nation)).GroupBy(u => u.Nation).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault()
                                ?? _sim.State.Definition.Side(side.SideId)?.nations?.FirstOrDefault();
                OddsSide made = Side(side, nation, true);
                made.Rows.AddRange(Rows(units, true));
                made.Line = Counted(units, "");
                Ratings(made, (side.Aaw, side.Asuw, side.Asw), enemy);
                return made;
            }

            public OddsSide Theirs(AutoResolve.SideEstimate side, (int Aaw, int Asuw, int Asw) shown, AutoResolve.SideEstimate ours)
            {
                var other = (ours.Aaw, ours.Asuw, ours.Asw);
                CampaignState state = _sim.State;
                // (The enemy's flag: his side's first nation, as his name: nothing the fog hides.)
                OddsSide made = Side(side, state.Definition.Side(side.SideId)?.nations?.FirstOrDefault(), false);
                List<BattleUnit> all = _plan.Units.Where(u => u.SideId == side.SideId && BattleExit.Fights(u)).ToList();
                if (!state.Definition.fogOfWar)
                {
                    made.Rows.AddRange(Rows(all, false));
                    made.Line = Counted(all, "");
                    Ratings(made, shown, other);
                    return made;
                }
                // Under the fog of war the enemy's groups by class only once identified; the defences ashore are known. (0.22,
                // those we have no contact on aren't counted, AutoResolve.Assumed; they are only said to be possible, below.) (0.23)
                // Nor a field placed for a battle that failed to launch: it fights nothing (BattleExit.Fights).
                SideIntel intel = state.IntelOf(_plan.Engagement.PlayerSideId);
                var known = new List<BattleUnit>();
                var seen = new List<BattleUnit>();
                var unknown = new Dictionary<ContactKind, int>();
                // (Those of no group, so no contact to tell their kind: nothing said of what they are.)
                int noKind = 0;
                // ((Audit M20) Each group as its contact last showed it, as AutoResolve.Assumed weighs it: identified, the classes its contact holds
                // (an older save's contact holds none: the group's own); not, its contact's count (at least 1) by its contact's kind. What it took
                // on or lost out of sight isn't known, as the DEPLOY tab says.)
                var done = new HashSet<int>();
                foreach (BattleUnit unit in all)
                {
                    if (!AutoResolve.Seen(state, _plan, unit))
                        continue;
                    Mover group = (Mover)unit.TaskForce ?? unit.Flight;
                    Core.State.Contact c = null;
                    if (unit.Kind != BattleUnitKind.Land && group != null)
                        intel.Contacts.TryGetValue(group.Id, out c);
                    if (c == null)
                    {
                        if (AutoResolve.Known(state, _plan, unit))
                        {
                            known.Add(unit);
                            seen.Add(unit);
                        }
                        else
                        {
                            Unidentified++;
                            // (Apart in the count line too: no contact to tell its kind.)
                            noKind++;
                        }
                        continue;
                    }
                    if (!done.Add(group.Id))
                        continue;
                    if (c.Identified)
                    {
                        List<BattleUnit> pictured = c.Units.Count == 0
                            ? all.Where(u => ((Mover)u.TaskForce ?? u.Flight) == group).ToList()
                            : c.Units.Select(ini => new BattleUnit
                            {
                                UnitIni = ini, Nation = c.Nation ?? unit.Nation, SideId = unit.SideId,
                                Kind = c.Kind == ContactKind.Air ? BattleUnitKind.Aircraft : _sim.Catalog.IsSubmarine(ini) ? BattleUnitKind.Submarine : BattleUnitKind.Ship,
                            }).ToList();
                        known.AddRange(pictured);
                        seen.AddRange(pictured);
                        continue;
                    }
                    // (Its contact's kind, as the map shows it.)
                    int count = Math.Max(1, c.Count);
                    Unidentified += count;
                    unknown[c.Kind] = (unknown.TryGetValue(c.Kind, out int n) ? n : 0) + count;
                    BattleUnitKind asKind = c.Kind == ContactKind.Air ? BattleUnitKind.Aircraft : c.Kind == ContactKind.Submarine ? BattleUnitKind.Submarine : BattleUnitKind.Ship;
                    for (int i = 0; i < count; i++)
                        seen.Add(new BattleUnit { Kind = asKind, SideId = unit.SideId });
                }
                made.Rows.AddRange(Rows(known, false));
                foreach (ContactKind kind in new[] { ContactKind.Surface, ContactKind.Submarine, ContactKind.Air })
                {
                    if (!unknown.TryGetValue(kind, out int count))
                        continue;
                    string standIn = AutoResolve.MedianClass(state, _sim.Catalog, side.SideId, kind == ContactKind.Air ? BattleUnitKind.Aircraft
                        : kind == ContactKind.Submarine ? BattleUnitKind.Submarine : BattleUnitKind.Ship);
                    string what = kind == ContactKind.Air ? "aircraft" : kind == ContactKind.Submarine ? (count == 1 ? "submarine" : "submarines") : (count == 1 ? "surface ship" : "surface ships");
                    string typical = kind == ContactKind.Air ? "aircraft" : kind == ContactKind.Submarine ? "submarine" : "surface warship";
                    made.Rows.Add(new OddsUnitRow
                    {
                        Unknown = true, Name = $"{count} unidentified {what}", Sub = "taken as typical of their kind",
                        Tip = standIn == null ? "Not identified: counted in the odds as typical of their kind"
                            : $"Not identified: counted in the odds as the {_sim.Catalog.DisplayName(standIn)}, the enemy's typical {typical}",
                    });
                }
                if (noKind > 0)
                    made.Rows.Add(new OddsUnitRow { Unknown = true, Name = $"{noKind} unidentified", Sub = "taken as typical of their kind", Tip = "Not identified: counted in the odds as typical of their kind" });
                int unseen = AutoResolve.Unseen(_plan, state);
                // (0.22 R4: the enemy fields' sorties not seen, Battles.EnemySorties, among them.) (0.23: counted apart, in the line with the
                // unseen groups.) (No row of their own: the count line, the rest in its (i).)
                string groups = $"{unseen} group{(unseen == 1 ? "" : "s")}";
                string counted = seen.Count == 0 && noKind > 0 ? $"{noKind} unidentified" : Counted(seen, " seen") + (noKind > 0 ? $" · {noKind} unidentified" : "");
                made.Line = counted + (unseen > 0 ? $" · {groups} unseen nearby" : "");
                if (unseen > 0)
                    made.LineTip = $"Possible others: {groups} unseen, ships or aircraft from fields within reach. No contact on them: counted only in "
                                   + "\"Ours, with the unseen groups\", as typical units of theirs.";
                Ratings(made, shown, other);
                if (Unidentified > 0 || unseen > 0)
                {
                    made.RatingsNote = "Ratings partly unknown: unidentified ones counted as typical, unseen groups left out";
                    made.RatingsNoteVisibility = Visibility.Visible;
                }
                return made;
            }

            private OddsSide Side(AutoResolve.SideEstimate side, string nation, bool ours)
            {
                string name = _sim.State.Definition.Side(side.SideId)?.name ?? side.SideId;
                ImageSource flag = string.IsNullOrEmpty(nation) ? null : _pictures.Flag(nation);
                return new OddsSide(name, flag, ours) { Nation = nation };
            }

            // A row a class (and, with `fields`, for our aircraft, the field it flies from: the enemy's field is nothing the scene shows), the largest
            // first: the game's profile, the flag, "n × class", its type.
            private List<OddsUnitRow> Rows(List<BattleUnit> units, bool fields)
            {
                var rows = new List<OddsUnitRow>();
                foreach (var group in units.GroupBy(u => (u.UnitIni, Field: fields && u.Kind == BattleUnitKind.Aircraft ? u.Squadron?.BaseId : null)).OrderByDescending(g => g.Count()))
                {
                    BattleUnit first = group.First();
                    string ini = first.UnitIni;
                    var (abbreviation, type, _) = _pictures.TypeOf(ini);
                    string kind = first.Kind == BattleUnitKind.Aircraft ? "aircraft" : first.Kind == BattleUnitKind.Submarine ? "submarine" : first.Kind == BattleUnitKind.Land ? "defence ashore" : "ship";
                    string sub = string.IsNullOrEmpty(type) ? kind : type;
                    if (group.Key.Field != null && _sim.State.Base(group.Key.Field) is Core.Data.BaseDefinition field)
                        sub += $" · from {field.name}";
                    var row = new OddsUnitRow
                    {
                        Name = $"{group.Count()} × {_sim.Catalog.DisplayName(ini)}", Sub = sub, Ini = ini, Nation = first.Nation,
                        Profile = _pictures.Profile(ini),
                        Placeholder = !string.IsNullOrEmpty(abbreviation) ? abbreviation
                            : first.Kind == BattleUnitKind.Aircraft ? "AIR" : first.Kind == BattleUnitKind.Land ? "LAND" : first.Kind == BattleUnitKind.Submarine ? "SUB" : "SHIP",
                        Flag = string.IsNullOrEmpty(first.Nation) ? null : _pictures.Flag(first.Nation),
                    };
                    row.Tip = row.Name;
                    if (!string.IsNullOrEmpty(ini) && _pictures.HasReference(ini))
                        row.ReferenceCommand = Command("Unit reference", () => _pictures.OpenReference(ini));
                    rows.Add(row);
                }
                return rows;
            }

            // "7 ships · 8 aircraft" (`seen`: " seen" after the first figure).
            private static string Counted(List<BattleUnit> units, string seen)
            {
                int ships = units.Count(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine), aircraft = units.Count(u => u.Kind == BattleUnitKind.Aircraft),
                    ashore = units.Count(u => u.Kind == BattleUnitKind.Land);
                var parts = new List<string>();
                if (ships > 0)
                    parts.Add($"{ships} ship{(ships == 1 ? "" : "s")}");
                if (aircraft > 0)
                    parts.Add($"{aircraft} aircraft");
                if (ashore > 0)
                    parts.Add($"{ashore} ashore");
                if (parts.Count == 0)
                    return seen.Length > 0 ? "none seen" : "none";
                parts[0] += seen;
                return string.Join(" · ", parts);
            }

            // The three ratings as bars, each against the larger side's (so both columns' bars compare).
            private static void Ratings(OddsSide made, (int Aaw, int Asuw, int Asw) side, (int Aaw, int Asuw, int Asw) other)
            {
                made.Ratings.Add(new OddsRating("Anti-air", side.Aaw, Math.Max(side.Aaw, other.Aaw), made.Ours));
                made.Ratings.Add(new OddsRating("Anti-ship", side.Asuw, Math.Max(side.Asuw, other.Asuw), made.Ours));
                made.Ratings.Add(new OddsRating("Anti-submarine", side.Asw, Math.Max(side.Asw, other.Asw), made.Ours));
            }
        }
    }

    // ((Rework Q3.3) A side's column of the odds: its name (in its colour, Ours), flag, the count line, the order of battle as rows, the three
    // ratings, the fog's note under them.)
    public sealed class OddsSide
    {
        internal string Nation;
        internal OddsSide(string name, ImageSource flag, bool ours)
        {
            Name = name;
            Flag = flag;
            Ours = ours;
        }

        public string Name { get; }
        public ImageSource Flag { get; }
        public bool Ours { get; }
        public string Line { get; internal set; } = "";
        // (The count line's (i): what it says of the unseen groups; "" hides it.)
        public string LineTip { get; internal set; } = "";
        public Visibility LineTipVisibility => LineTip.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<OddsUnitRow> Rows { get; } = new List<OddsUnitRow>();
        public List<OddsRating> Ratings { get; } = new List<OddsRating>(3);
        public string RatingsNote { get; internal set; } = "";
        public Visibility RatingsNoteVisibility { get; internal set; } = Visibility.Collapsed;
    }

    // ((Rework Q3.3) A row of a side's order of battle: the game's profile (96 x 38), the flag, "n × class" (Name), its type (Sub), the unit
    // reference; an unidentified or unseen one a dashed "?" box (Unknown).)
    public sealed class OddsUnitRow : FleetPictureRow
    {
        internal string Ini, Nation;
        public string Sub { get; internal set; } = "";
        public string Tip { get; internal set; }
        public bool Unknown { get; internal set; }
        public Visibility KnownVisibility => Unknown ? Visibility.Collapsed : Visibility.Visible;
        public Visibility UnknownVisibility => Unknown ? Visibility.Visible : Visibility.Collapsed;
    }

    // ((Rework Q3.3) A rating as a bar: its name, the number, the fill against the larger side's (star columns).)
    public sealed class OddsRating
    {
        internal readonly int Count, Maximum;
        internal OddsRating(string name, int value, int most, bool ours)
        {
            Count = value;
            Maximum = most;
            Name = name;
            Ours = ours;
            Value = value.ToString();
            double share = most > 0 ? Math.Max(0, Math.Min(1, value / (double)most)) : 0;
            Fill = new GridLength((float)share, GridUnitType.Star);
            Rest = new GridLength((float)(1 - share), GridUnitType.Star);
        }

        public string Name { get; }
        public string Value { get; }
        public bool Ours { get; }
        public GridLength Fill { get; }
        public GridLength Rest { get; }
    }

    // ((Rework Q3.3) A side's losses as a range bar over the whole force (0-100 %): the low end to the high end (p10 to p90) filled, the typical
    // (median) marked, "2 · 8 · 19 %" beside; while working "…" and no bar. As star columns: the fill's (before the low end, the range, the
    // rest) and the mark's (up to it, the rest).)
    public sealed class OddsRange : Observable
    {
        internal OddsRange(string label, bool ours)
        {
            Label = label;
            Ours = ours;
        }

        private GridLength _before = new GridLength(0, GridUnitType.Star), _span = new GridLength(0, GridUnitType.Star), _after = new GridLength(1, GridUnitType.Star),
            _mark = new GridLength(0, GridUnitType.Star), _markRest = new GridLength(1, GridUnitType.Star);
        private string _figures = "";
        private bool _bar;

        public string Label { get; }
        public bool Ours { get; }
        // The fill's columns: up to the low end, the low end to the high end, the rest.
        public GridLength Before { get => _before; private set => Set(ref _before, value); }
        public GridLength Span { get => _span; private set => Set(ref _span, value); }
        public GridLength After { get => _after; private set => Set(ref _after, value); }
        // The typical mark's: up to it (then its 2 px), the rest.
        public GridLength Mark { get => _mark; private set => Set(ref _mark, value); }
        public GridLength MarkRest { get => _markRest; private set => Set(ref _markRest, value); }
        public string Figures { get => _figures; private set => Set(ref _figures, value); }
        public Visibility BarVisibility => _bar ? Visibility.Visible : Visibility.Collapsed;

        // A side's whole per cent of its force (as AutoResolveOdds.Share, never past 100).
        internal static int Percent(AutoResolve.SideEstimate side, double value) => (int)Math.Min(100, Math.Round((side.Value > 0 ? value / side.Value : 0) * 100));

        private static double ShareOf(AutoResolve.SideEstimate side, double value) => side.Value > 0 ? Math.Max(0, Math.Min(1, value / side.Value)) : 0;

        internal void Fill(AutoResolve.SideEstimate side)
        {
            double low = ShareOf(side, side.Loss.Low), typical = Math.Max(low, ShareOf(side, side.Loss.Typical)), high = Math.Max(typical, ShareOf(side, side.Loss.High));
            Before = Star(low);
            Span = Star(high - low);
            After = Star(1 - high);
            Mark = Star(typical);
            MarkRest = Star(1 - typical);
            Figures = $"{Percent(side, side.Loss.Low)} · {Percent(side, side.Loss.Typical)} · {Percent(side, side.Loss.High)} %";
            Bar(true);
        }

        internal void Clear(string figures)
        {
            Figures = figures;
            Bar(false);
        }

        internal void Restore(string figures, bool visible, double low, double span, double mark)
        {
            Figures = figures;
            Before = Star(low);
            Span = Star(span);
            After = Star(1 - low - span);
            Mark = Star(mark);
            MarkRest = Star(1 - mark);
            Bar(visible);
        }

        private void Bar(bool shown)
        {
            if (shown == _bar)
                return;
            _bar = shown;
            OnChanged(nameof(BarVisibility));
        }

        private static GridLength Star(double share) => new GridLength((float)Math.Max(0, share), GridUnitType.Star);
    }
}
