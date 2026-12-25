using System;
using System.Collections.Generic;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // A base on a classic objective's card: its flag, its name, who holds it, and Show (the map centred on it, the window put away).
    public sealed class ObjectiveBase
    {
        public string Name { get; internal set; }
        public string Holder { get; internal set; }
        public ImageSource Flag { get; internal set; }
        public Visibility FlagVisibility => Flag != null ? Visibility.Visible : Visibility.Collapsed;
        public ICommand ShowCommand { get; internal set; }
    }

    // One side's objective (classic rules): what it must hold, how far it is (a bar in the side's colour, as wide as its card), and the
    // bases that still stand in its way.
    public sealed class ObjectiveCard
    {
        public string Title { get; internal set; }
        public string Condition { get; internal set; }
        public string Progress { get; internal set; }
        // The bar: its done and left parts as star widths (the card's width from the window).
        public GridLength Done { get; internal set; }
        public GridLength Left { get; internal set; }
        public Brush ProgressBrush { get; internal set; }
        public string ListTitle { get; internal set; }
        public List<ObjectiveBase> Bases { get; internal set; } = new List<ObjectiveBase>();
    }

    // The Victory window (0.21: a panel with the victory conditions and progress; (0.25, Batch 10) the logs unit by
    // unit; (0.26) the battle history; (rework D3) the war will under the new rules).
    // ((Rework Q1.4: the window's width to wider columns) Its tabs: War will (new rules:
    // WarWillPanel) or Objectives (classic: both sides' objective cards side by side, each its own scroll), then Losses, Kills, Honours and
    // Battles (CampaignLogViewModel: one table look), each with its count. The header: one line of context for the tab ("War will · talks open
    // when a side falls to 25"; the war's result once decided) and its KPI boxes from the state, only what the top bar doesn't show:
    // - War will: OURS 24 H and THEIRS 24 H (the change, red when ours fell; its biggest cause, theirs as our side knows it), TALKS (the
    //   threshold; where theirs is and, only where the state has a weariness rate, in how long), WEARINESS (ours / theirs a day);
    // - Objectives (classic): OURS and THEIRS (bases held of those needed, how many to take);
    // - Losses and Kills: SHIPS (submarines among them), AIRCRAFT, ASHORE; Honours: UNITS (lost since), TOP (its kills); Battles: BATTLES (won,
    //   lost, as the war counted them), STRIKES.
    // The cuts: the Summary paragraph and the outcome plate (the context line says it), the Campaign recap card (the end screen has it), the
    // log's Note (the (i)). Refresh runs four times a second, paused or not: each part rebuilt only when an integer signature of what it shows
    // changes (Core/Sim/ViewSignature); the 24-hour figures on a new clock minute of their own.
    public sealed class VictoryPanelViewModel : ViewModel, IStripPanel
    {
        private static readonly Brush Ours = new SolidColorBrush(Color.FromArgb(255, 0x27, 0x7D, 0xCD));
        private static readonly Brush Theirs = new SolidColorBrush(Color.FromArgb(255, 0xD3, 0x5B, 0x55));

        private PanelHeader _header;
        public PanelHeader Header => _header ?? (_header = new PanelHeader("Victory", StripGlyphs.Cup, "", Tabs));

        private readonly CampaignSim _sim;
        private readonly IFleetPictures _pictures;
        private readonly Action<GeoPoint> _center;
        private readonly string _player, _enemy;
        private readonly ViewSignature _headerSignature = new ViewSignature(), _objectivesSignature = new ViewSignature(), _countsSignature = new ViewSignature();
        // The bases' holders as last seen, and how many times one changed (the War will tab's base cards and the classic cards).
        private string[] _holders;
        private int _owners;
        private int _chosen;
        // (How many parts were rebuilt: the tests' idle-tick check, with the tabs' own.)
        private int _builds;
        internal int Builds => _builds + WarWill.Builds + Log.Builds;

        internal VictoryPanelViewModel(CampaignSim sim, IFleetPictures pictures, Action<GeoPoint> center)
        {
            _sim = sim;
            _pictures = pictures;
            _center = center;
            _player = sim.State.PlayerSideId;
            _enemy = WarEnding.EnemyOf(sim.State, _player);
            Log = new CampaignLogViewModel(sim, pictures) { Changed = Refresh };
            WarWill = new WarWillPanel(sim, pictures, center);
            if (sim.State.NewRules)
            {
                FirstTab.Name = "War will";
                FirstTab.ToolTip = "Both sides' war will hour by hour, what moved it, the bases by weight and where the talks stand";
            }
            Tabs.Chosen = () =>
            {
                _chosen = Chosen();
                WarWill.Reset();
                Log.ForTab(_chosen);
                _headerSignature.Reset();
                OnChanged(nameof(WarWillVisibility));
                OnChanged(nameof(ObjectivesVisibility));
                OnChanged(nameof(LogVisibility));
                Refresh();
            };
        }

        public TabStrip Tabs { get; } = new TabStrip(("Objectives", "How the campaign is won and how far each side is"),
                                                     ("Losses", "Our ships, submarines, aircraft and defences ashore lost, one by one: when, where and in what"),
                                                     ("Kills", "The enemy units we destroyed and who of ours got the credit: ships and submarines by class, aircraft as our reports knew them"),
                                                     ("Honours", "Our ships, squadrons and carriers' air wings ranked by kills, with the weapons they fired and the battles they fought"),
                                                     ("Battles", "Our battles and air strikes, newest first: each one's report again, salvo by salvo where it was auto-resolved"));
        public PanelTab FirstTab => Tabs[0];
        public PanelTab LossesTab => Tabs[CampaignLogViewModel.LossesTab];
        public PanelTab KillsTab => Tabs[CampaignLogViewModel.KillsTab];
        public PanelTab HonoursTab => Tabs[CampaignLogViewModel.HonoursTab];
        public PanelTab BattlesTab => Tabs[CampaignLogViewModel.BattlesTab];
        public CampaignLogViewModel Log { get; }
        public WarWillPanel WarWill { get; }
        public Visibility WarWillVisibility => _chosen == 0 && _sim.State.NewRules ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ObjectivesVisibility => _chosen == 0 && !_sim.State.NewRules ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LogVisibility => _chosen > 0 ? Visibility.Visible : Visibility.Collapsed;

        // (0.26, auto-resolve step 4) Opens a report again (CampaignUI.OpenReport: the battle report's window, the Victory window put away).
        internal Action<BattleReport> OpenReport
        {
            get => Log.OpenReport;
            set => Log.OpenReport = value;
        }

        public ObjectiveCard Our { get; private set; }
        public ObjectiveCard Their { get; private set; }

        private int Chosen()
        {
            List<PanelTab> items = Tabs.Items;
            for (int i = 0; i < items.Count; i++)
                if (items[i].On)
                    return i;
            return 0;
        }

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            int tab = _chosen;
            // The bases' holders: a count of their changes (no list made: the last ones kept in an array).
            List<BaseDefinition> bases = state.Definition.bases;
            if (_holders == null || _holders.Length != bases.Count)
            {
                _holders = new string[bases.Count];
                _owners++;
            }
            for (int i = 0; i < bases.Count; i++)
            {
                string holder = state.OwnerOf(bases[i].id);
                if (!string.Equals(holder, _holders[i], StringComparison.Ordinal))
                {
                    _holders[i] = holder;
                    _owners++;
                }
            }
            // The log's totals (the tabs' counts and the log tabs' boxes), the chosen tab's page.
            Log.Refresh(tab);
            if (_countsSignature.Begin().Add(Log.TotalsVersion).Changed())
            {
                _builds++;
                LossesTab.Count = Log.LossLines == 0 ? "" : $"{Log.LossLines}";
                KillsTab.Count = Log.KillLines == 0 ? "" : $"{Log.KillLines}";
                HonoursTab.Count = Log.UnitsFought == 0 ? "" : $"{Log.UnitsFought}";
                BattlesTab.Count = Log.ReportsKept == 0 ? "" : $"{Log.ReportsKept}";
            }
            if (tab == 0)
            {
                if (state.NewRules)
                    WarWill.Refresh(_owners);
                else
                    RefreshObjectives(state);
            }
            RefreshHeader(state, tab);
        }

        // ---- The header: the tab's context line and boxes ----

        private void RefreshHeader(CampaignState state, int tab)
        {
            ViewSignature signature = _headerSignature.Begin().Add(tab).Add(state.Decided).Add(_owners).Add(Log.TotalsVersion);
            bool newRules = state.NewRules;
            if (tab == 0 && newRules)
            {
                // (The 24-hour sums slide with the clock: on a new minute of the header's own, or a change logged.)
                long minute = state.Now.Ticks / TimeSpan.TicksPerMinute;
                WarWillState will = state.WarWill;
                signature.Add(will.Changes.Count).Add(will.Dropped).Add(Core.Sim.WarWill.Of(state, _player), 10).Add(Core.Sim.WarWill.Of(state, _enemy), 10)
                    .Add(will.Offer?.Id ?? 0).Add(minute);
                if (!signature.Changed())
                    return;
                _builds++;
                WarWillHeader(state);
                return;
            }
            if (!signature.Changed())
                return;
            _builds++;
            PanelHeader header = Header;
            for (int i = 0; i < PanelHeader.MostKpis; i++)
                header[i].Clear();
            string result = state.Decided ? $" · {Outcome(state)}" : "";
            switch (tab)
            {
                case 0:
                {
                    var (held, needed) = Victory.Progress(state, _player);
                    var (theirsHeld, theirsNeeded) = _enemy == null ? (0, 0) : Victory.Progress(state, _enemy);
                    header.Context = $"Objectives · hold every base outside the enemy's home soil, and your own{result}";
                    header[0].Fill("Ours", $"{held} / {needed}", needed - held == 0 ? "all held" : $"{needed - held} to take", tip: "Of the bases our objective needs, held now");
                    if (_enemy != null)
                        header[1].Fill("Theirs", $"{theirsHeld} / {theirsNeeded}", theirsNeeded - theirsHeld == 0 ? "all held" : $"{theirsNeeded - theirsHeld} to take",
                                       warn: theirsNeeded > 0 && theirsNeeded - theirsHeld <= 2, tip: "Of the bases the enemy's objective needs, held by it now");
                    break;
                }
                case CampaignLogViewModel.LossesTab:
                case CampaignLogViewModel.KillsTab:
                {
                    bool losses = tab == CampaignLogViewModel.LossesTab;
                    var (ships, subs, aircraft, ashore) = losses ? Log.LostUnits : Log.KilledUnits;
                    header.Context = (losses ? "Our losses" : "The enemy's losses to us") + $" · {Count(ships + subs, "ship")}, {Count(aircraft, "aircraft")}, {ashore} ashore{result}";
                    header[0].Fill("Ships", $"{ships + subs}", subs == 0 ? "" : $"{Count(subs, "submarine")} of them",
                                   tip: losses ? "Our ships and submarines lost" : "The enemy's ships and submarines we destroyed, by class");
                    header[1].Fill("Aircraft", $"{aircraft}", "", tip: losses ? "Our aircraft lost, in battle and out of it" : "The enemy's aircraft we destroyed, aloft and on the ground");
                    header[2].Fill("Ashore", $"{ashore}", "", tip: losses ? "Our defences and units ashore lost" : "The enemy's defences and units ashore we destroyed");
                    break;
                }
                case CampaignLogViewModel.HonoursTab:
                    header.Context = $"Our units by kills · {Count(Log.UnitsFought, "unit")} fought, {Log.UnitsLost} lost since{result}";
                    header[0].Fill("Units", $"{Log.UnitsFought}", Log.UnitsLost == 0 ? "none lost" : $"{Log.UnitsLost} lost", tip: "Our ships, squadrons and air wings that have fought");
                    if (Log.Top != null && Log.Top.Kills > 0)
                        header[1].Fill("Top", Log.Top.Name, Count(Log.Top.Kills, "kill"), tip: CampaignLogs.Label(Log.Top));
                    break;
                default:
                {
                    WarRecord war = state.War;
                    header.Context = _sim.GuestView
                        ? $"Our battles and air strikes · latest {Core.Multiplayer.MapBriefing.SharedReports} shared reports{result}"
                        : $"Our battles and air strikes · the last {Core.Sim.Battles.ReportsKept} kept{result}";
                    header[0].Fill("Battles", $"{war.Battles}", $"{war.Won} won · {war.Lost} lost", tip: "Every battle of ours this war (the table keeps the reports of the last ones)");
                    header[1].Fill("Air strikes", $"{war.Strikes}", "", tip: "Every air strike on a base this war, both sides'");
                    break;
                }
            }
        }

        private static string Count(int n, string what) => n == 1 ? $"1 {what}" : what == "aircraft" ? $"{n} aircraft" : $"{n} {what}s";

        // The war's result as the context line says it: "Marginal victory, 12 May 1985 14:00Z"; classic "Victory" or "Defeat".
        private string Outcome(CampaignState state) =>
            state.NewRules ? $"{WarEnding.Name(WarEnding.TierOf(state, _player))}, {TimeText.Dated(state.VictoryAt)}"
            : $"{(state.Victor == _player ? "Victory" : "Defeat")}, {TimeText.Dated(state.VictoryAt)}";

        private void WarWillHeader(CampaignState state)
        {
            PanelHeader header = Header;
            header.Context = state.Decided ? $"War will · {Outcome(state)}; the campaign goes on if you wish" : $"War will · talks open when a side falls to {Core.Sim.WarWill.TalksAt(state):0}";
            // (The change as the top bar's trend counts it, now against 24 hours ago, weariness hour by hour: one figure on the screen; its
            // cause the biggest change logged in those hours.)
            double ours = TopBarView.Trend(state, _player), theirs = TopBarView.Trend(state, _enemy);
            VictoryList.Last24(state, _player, out int ourCount, out WarWillChange ourBiggest);
            VictoryList.Last24(state, _enemy, out int theirCount, out WarWillChange theirBiggest);
            header[0].Fill("Ours, 24 h", TopBarView.TrendText(ours), Cause(state, ourCount, ourBiggest), warn: TopBarView.TrendText(ours).StartsWith("-"),
                           tip: $"Our war will's change over the last 24 hours: {Core.Sim.WarWill.Signed(Math.Round(ours, 1))}, war weariness with {Count(ourCount, "change")} logged");
            header[1].Fill("Theirs, 24 h", TopBarView.TrendText(theirs), Cause(state, theirCount, theirBiggest),
                           tip: $"The enemy's war will's change over the last 24 hours: {Core.Sim.WarWill.Signed(Math.Round(theirs, 1))}, war weariness with {Count(theirCount, "change")} logged (their causes as our side knows them)");
            if (state.Decided)
                header[2].Fill("Talks", "over", WarEnding.Name(WarEnding.TierOf(state, _player)));
            else if (WarEnding.Standing(state) is PeaceKind standing)
                header[2].Fill("Talks", "open", standing == PeaceKind.OurTerms ? "we can offer terms" : standing == PeaceKind.TheirTerms ? "the enemy leads" : "an armistice",
                               tip: WarWillView.Talks(state));
            else
            {
                double? days = VictoryList.TalksInDays(state, out bool oursFirst);
                string where = $"theirs {Core.Sim.WarWill.Shown(Core.Sim.WarWill.Of(state, _enemy))}";
                header[2].Fill("Talks", $"at {Core.Sim.WarWill.TalksAt(state):0}", days is double d ? $"{where} · {(d < 1 ? "within a day" : $"in ~{Math.Round(d):0} days")} at this rate" : where,
                               tip: days == null ? "When a side's war will falls to this, the talks open. No estimate: this campaign has no war weariness."
                                   : $"When a side's war will falls to this, the talks open: at the weariness rates now, {(oursFirst ? "ours" : "theirs")} first (weariness alone; what the war does is not foreseen)");
            }
            if (state.Decided)
                header[3].Fill("Weariness", "frozen", "the war is over");
            else
                header[3].Fill("Weariness", $"-{VictoryList.Rate(Core.Sim.WarWill.WearinessRate(state, _player))} / -{VictoryList.Rate(Core.Sim.WarWill.WearinessRate(state, _enemy))}",
                               "a day, us / them", tip: $"War weariness a day: ours {WarWillView.RateText(state, _player)}, theirs {WarWillView.RateText(state, _enemy)}");
        }

        // A box's sub line: its biggest change's cause ("+ 2 more"), "no change".
        private string Cause(CampaignState state, int count, WarWillChange biggest) =>
            biggest == null ? "no change" : biggest.CauseFor(_player) + (count > 1 ? $" + {count - 1} more" : "");

        // ---- The classic objectives ----

        private void RefreshObjectives(CampaignState state)
        {
            if (!_objectivesSignature.Begin().Add(_owners).Add(state.Decided).Changed())
                return;
            _builds++;
            SideDefinition us = state.Definition.Side(_player), them = _enemy == null ? null : state.Definition.Side(_enemy);
            Our = Card(us, them, Ours, "Our objective", "Still to take or retake");
            Their = them == null ? null : Card(them, us, Theirs, "The enemy's objective", "Of what it needs, still in our hands");
            OnChanged(nameof(Our));
            OnChanged(nameof(Their));
        }

        // The bases a side's objective leaves out, by name (Pacific 1985's 14 of the Soviet and Chinese mainland, Pearl Harbor and Hickam
        // among Australia's 9); (Atlantic 1972: Hold the Gap's 29 bases of the Warsaw Pact's home soil made a block of names) more
        // than LeftOutNames, counted: "(left out: the enemy's home soil, 29 bases)", "(left out: the enemy's home soil, 6 bases, and 24
        // others it doesn't need)".
        public const int LeftOutNames = 16;

        private static string LeftOut(CampaignState state, SideDefinition enemy, List<string> home)
        {
            if (home.Count == 0)
                return ".";
            if (home.Count <= LeftOutNames)
                return $" (left out: {string.Join(", ", home)}).";
            int soil = 0;
            foreach (BaseDefinition b in state.Definition.bases)
                if (b.homeland && b.side == enemy?.id)
                    soil++;
            int others = home.Count - soil;
            return $" (left out: the enemy's home soil, {soil} bases" + (others > 0 ? $", and {others} other{(others == 1 ? "" : "s")} it doesn't need" : "") + ").";
        }

        private ObjectiveCard Card(SideDefinition side, SideDefinition enemy, Brush brush, string title, string listTitle)
        {
            CampaignState state = _sim.State;
            var (held, needed) = Victory.Progress(state, side.id);
            // (And the bases exempt for it, 0.22: Pearl Harbor and Hickam for the enemy.)
            var home = new List<string>();
            foreach (BaseDefinition b in state.Definition.bases)
                if (b.homeland && b.side == enemy?.id || b.IsObjectiveExemptFor(side.id))
                    home.Add(b.name);
            List<BaseDefinition> missing = Victory.ToTake(state, side.id);
            double share = needed == 0 ? 0 : (double)held / needed;
            var bases = new List<ObjectiveBase>();
            foreach (BaseDefinition b in missing)
            {
                BaseDefinition shown = b;
                bases.Add(new ObjectiveBase
                {
                    Name = b.name, Holder = state.Definition.Side(state.OwnerOf(b.id))?.name ?? "", Flag = _pictures.Flag(b.nation),
                    ShowCommand = Command("Show base", () => _center(state.Position(shown))),
                });
            }
            return new ObjectiveCard
            {
                Title = $"{title}: {side.name}",
                Condition = $"Hold all {needed} bases outside the enemy's home soil" + LeftOut(state, enemy, home),
                Progress = $"{held} of {needed} held" + (missing.Count == 0 ? ": done." : $", {missing.Count} to go."),
                Done = new GridLength((float)Math.Max(0.0001, share), GridUnitType.Star),
                Left = new GridLength((float)Math.Max(0.0001, 1 - share), GridUnitType.Star),
                ProgressBrush = brush,
                ListTitle = missing.Count == 0 ? "" : listTitle,
                Bases = bases,
            };
        }
    }
}
