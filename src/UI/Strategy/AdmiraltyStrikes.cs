using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework G7)A strike's own lines in the Orders view, apart from the view models they join: the card's place and reason, the
    // briefing's WHAT A HIT DOES, WHY IT IS OFFERED, WHO CAN REACH IT and HOW, the amphibious plan's Strike first, the land strike plan's reach and its targets on the chart.)

    // One of WHO CAN REACH IT's rows: the command, its weapons, how far.
    public sealed class ReachRow
    {
        public string From { get; internal set; }
        public string What { get; internal set; }
        public string Distance { get; internal set; }
    }

    public sealed partial class OrderBrief
    {
        private string _chartCaption = "Area of the order", _effect = "", _why = "", _reachNote = "", _how = "", _howNote = "", _phasesNote = "";
        private Visibility _effectVisibility = Visibility.Collapsed, _whyVisibility = Visibility.Collapsed, _reachVisibility = Visibility.Collapsed, _reachNoteVisibility = Visibility.Collapsed,
            _howVisibility = Visibility.Collapsed, _phasesNoteVisibility = Visibility.Collapsed;
        public string ChartCaption { get => _chartCaption; internal set => Set(ref _chartCaption, value); }
        // ((Rework G10) The front on a front target's chart; null: none.)
        private Geometry _frontLine;
        public Geometry FrontLine { get => _frontLine; internal set => Set(ref _frontLine, value); }
        public string Effect { get => _effect; internal set => Set(ref _effect, value); }
        // ((Rework G10)Its head: air support's isn't a hit.)
        private string _effectHead = "WHAT A HIT DOES";
        public string EffectHead { get => _effectHead; internal set => Set(ref _effectHead, value); }
        public Visibility EffectVisibility { get => _effectVisibility; internal set => Set(ref _effectVisibility, value); }
        public string Why { get => _why; internal set => Set(ref _why, value); }
        public Visibility WhyVisibility { get => _whyVisibility; internal set => Set(ref _whyVisibility, value); }
        public ObservableCollection<ReachRow> Reach { get; } = new ObservableCollection<ReachRow>();
        public Visibility ReachVisibility { get => _reachVisibility; internal set => Set(ref _reachVisibility, value); }
        public string ReachNote { get => _reachNote; internal set => Set(ref _reachNote, value); }
        public Visibility ReachNoteVisibility { get => _reachNoteVisibility; internal set => Set(ref _reachNoteVisibility, value); }
        public string How { get => _how; internal set => Set(ref _how, value); }
        public string HowNote { get => _howNote; internal set => Set(ref _howNote, value); }
        public Visibility HowVisibility { get => _howVisibility; internal set => Set(ref _howVisibility, value); }
        public string PhasesNote { get => _phasesNote; internal set => Set(ref _phasesNote, value); }
        public Visibility PhasesNoteVisibility { get => _phasesNoteVisibility; internal set => Set(ref _phasesNoteVisibility, value); }
    }

    // (The planner's rows and card: a land strike's reach, a landing's Strike first.)
    public sealed partial class PlanTargetRow
    {
        private GridLength _timeWidth = new GridLength(98);
        public GridLength TimeWidth { get => _timeWidth; internal set => Set(ref _timeWidth, value); }
    }

    public sealed partial class PlanPhaseRow
    {
        private string _under = "";
        private Visibility _underVisibility = Visibility.Collapsed;
        // The line under an optional strike phase.
        public string Under { get => _under; internal set => Set(ref _under, value ?? ""); }
        public Visibility UnderVisibility { get => _underVisibility; internal set => Set(ref _underVisibility, value); }
    }

    // (One of what can reach a planned strike, on the draft's chart: a diamond, its name, a dashed line to the target; off the chart, only the line, from the edge.)
    public sealed class PlanForce
    {
        public Visibility MarkVisibility { get; internal set; } = Visibility.Visible;
        public double Left { get; internal set; }
        public double Top { get; internal set; }
        public double NameLeft { get; internal set; }
        public double NameTop { get; internal set; }
        // (A name left of its diamond ends at the diamond, whatever the font's width: the box its room was claimed at, the words at the box's right. To the right of it, the words' own width.)
        public double NameWidth { get; internal set; } = double.NaN;
        public TextAlignment NameAlign { get; internal set; } = TextAlignment.Left;
        public string Name { get; internal set; }
        // (What the chart prints beside the diamond; empty where it has no room or a pin of the chart already names it, the diamond's tooltip naming it.)
        public string Label { get; internal set; }
        public Geometry Line { get; internal set; }
    }

    // A base to pick on the chart: its pin and name, the one chosen in sand. Where the bases crowd only the pin shows (Label empty), its tooltip naming it; the chosen one takes no click, so its
    // name never hides a pin beneath it.
    public sealed class PlanChartTarget
    {
        public double Left { get; internal set; }
        public double Top { get; internal set; }
        public string Name { get; internal set; }
        public string Label { get; internal set; }
        public bool HasName => !string.IsNullOrEmpty(Label);
        public double ButtonHeight => HasName ? 16 : 10;
        public bool Selected { get; internal set; }
        public bool Pickable => !Selected;
        public ICommand SelectCommand { get; internal set; }
        public string Tip { get; internal set; }
    }

    public sealed partial class PlanCard
    {
        private string _timeHead = "IN TIME", _phasesHead = "PHASES", _chartNote = " · the areas of its phases, numbered", _rewardNote = "", _strikeFirstNote = "", _strikeFirstTip = "";
        private GridLength _timeWidth = new GridLength(98);
        private Visibility _rewardNoteVisibility = Visibility.Collapsed, _strikeFirstVisibility = Visibility.Collapsed;
        private bool _strikeFirstOn, _strikeFirstEnabled;
        internal System.Action<bool> StrikeFirstTurned;
        public string TimeHead { get => _timeHead; internal set => Set(ref _timeHead, value); }
        public GridLength TimeWidth { get => _timeWidth; internal set => Set(ref _timeWidth, value); }
        public string PhasesHead { get => _phasesHead; internal set => Set(ref _phasesHead, value); }
        // ((Rework G10)The front on a Front support plan's chart; null: none.)
        private Geometry _frontLine;
        public Geometry FrontLine { get => _frontLine; internal set => Set(ref _frontLine, value); }
        public string ChartNote { get => _chartNote; internal set => Set(ref _chartNote, value); }
        public string RewardNote { get => _rewardNote; internal set => Set(ref _rewardNote, value ?? ""); }
        public Visibility RewardNoteVisibility { get => _rewardNoteVisibility; internal set => Set(ref _rewardNoteVisibility, value); }
        public ObservableCollection<PlanForce> Forces { get; } = new ObservableCollection<PlanForce>();
        public ObservableCollection<PlanChartTarget> ChartTargets { get; } = new ObservableCollection<PlanChartTarget>();
        // The Strike first tick: ticked or not by the player, the draft is drawn again at once.
        public Visibility StrikeFirstVisibility { get => _strikeFirstVisibility; internal set => Set(ref _strikeFirstVisibility, value); }
        public bool StrikeFirstEnabled { get => _strikeFirstEnabled; internal set => Set(ref _strikeFirstEnabled, value); }
        public string StrikeFirstNote { get => _strikeFirstNote; internal set => Set(ref _strikeFirstNote, value ?? ""); }
        public string StrikeFirstTip { get => _strikeFirstTip; internal set => Set(ref _strikeFirstTip, value ?? ""); }
        public bool StrikeFirstOn
        {
            get => _strikeFirstOn;
            set
            {
                if (Set(ref _strikeFirstOn, value))
                    StrikeFirstTurned?.Invoke(value);
            }
        }

        // (Read back without turning it.)
        internal void ShowStrikeFirst(bool on) => Set(ref _strikeFirstOn, on, nameof(StrikeFirstOn));
    }

    public sealed partial class AdmiraltyViewModel
    {
        private readonly ViewSignature _reachSignature = new ViewSignature();
        private bool _strikeFirst = true;

        // ---- The offer's card ----

        private void FillStrikeOffer(OrderCard card, AdmiraltyOrder order)
        {
            card.Situation = $"{_sim.Admiralty.CardPlace(order)} · up to {AdmiraltyList.Takes(order.DurationHours)}";
            // ((Rework G10)A SAM site's two: where they were seen, and the front it serves.)
            card.Chips = new[] { order.StrikeChip, order.StrikeChip2 }.Where(chip => chip != null).ToList();
        }

        // ---- The briefing ----

        // A value of a fact already listed.
        private static void SetFact(List<FactLine> facts, string label, string value)
        {
            foreach (FactLine fact in facts)
                if (fact.Label == label)
                    fact.Value = value;
        }

        // A strike's lines among the facts: the DEFENCES fact last ("never seen" for a land site: its SAM cover may come from a far base and must not read as
        // though those SAMs stood at it); an operation that has lost its strike phase, what is left to earn (in Career an operation pays the same whatever became of it).
        private void StrikeFacts(CampaignState state, List<FactLine> facts, AdmiraltyOrder order, AdmiraltyOperation operation)
        {
            Admiralty admiralty = _sim.Admiralty;
            if (operation != null)
            {
                if (!Career.On(state) && admiralty.StrikePhaseLost(operation) != null)
                {
                    List<AdmiraltyOrder> left = admiralty.PhasesOf(operation).Where(p => !p.Optional && p.Status != OrderStatus.Completed).ToList();
                    SetFact(facts, "REWARD", $"+{left.Sum(p => p.RewardRenown) + operation.BonusRenown} renown · +{left.Sum(p => p.RewardPoints) + operation.BonusPoints} points left to earn");
                }
                if (PlannedStrike(operation) is AdmiraltyOrder planned)
                    facts.Add(Fact("Defences", admiralty.StrikeDefences(planned), null));
                return;
            }
            // (Rework G10)
            if (order.IsAirSupport)
                facts.Add(Fact("Needed", $"{order.Required} days of aircraft at the front", null));
            if (order.Kind != OrderKind.LandStrike)
                return;
            facts.Add(Fact("Defences", order.IsSite ? admiralty.SiteDefences(order) : admiralty.StrikeDefences(order), null));
        }

        // A land strike planned by the player is one phase: its briefing tells how to fly it, who can reach it and the defences, as an order's does.
        private AdmiraltyOrder PlannedStrike(AdmiraltyOperation operation) =>
            operation?.Template == OperationTemplate.LandStrike ? _sim.Admiralty.PhasesOf(operation).FirstOrDefault(p => p.Kind == OrderKind.LandStrike) : null;

        // ((Rework G10)A Front support operation on offer, or at its air support phase: the phase whose how and reach the briefing tells. Its rail phase under way has only its line (6e).)
        private AdmiraltyOrder FrontPhaseShown(AdmiraltyOperation operation, bool offered) => operation?.Template != OperationTemplate.FrontSupport ? null
            : offered ? _sim.Admiralty.PhasesOf(operation).LastOrDefault() : _sim.Admiralty.PhasesOf(operation).FirstOrDefault(p => p.Status == OrderStatus.Active && p.IsAirSupport);

        // The briefing's own lines for a strike order; for an operation that lost its strike phase, the line under its phases. Who can reach it weighed as it is opened, then at most hourly:
        // never each minute the briefing is told again (BaseStrikes.ReachOf: "never each step").
        private void FillStrikeBrief(CampaignState state, AdmiraltyOrder order, AdmiraltyOperation operation, bool offered)
        {
            OrderBrief b = Brief;
            // ((Rework G11, CSAR) A rescue has its own: AdmiraltyRescues.cs.)
            if (FillRescueBrief(state, order ?? PlannedTapPhase(operation), offered))
                return;
            Admiralty admiralty = _sim.Admiralty;
            order ??= PlannedStrike(operation) ?? FrontPhaseShown(operation, offered);
            bool front = operation?.Template == OperationTemplate.FrontSupport;
            bool air = order?.IsAirSupport == true, strike = order?.Kind == OrderKind.LandStrike || air, career = Career.On(state);
            b.ChartCaption = air ? "Front of the order" : strike || front ? "Target of the order" : "Area of the order";
            b.EffectHead = air ? "WHAT IT DOES" : "WHAT A HIT DOES";
            if (strike && career && !front && Career.SuperiorName(state) is string superior)
                b.Kind = $"{AdmiraltyList.KindTag(order.Kind)} · from {superior}";
            if (operation?.Planned == true)
                b.Kind = $"{AdmiraltyList.OperationTag} · {OrderBriefing.TemplateName(operation.Template)} · {(front && career ? $"your plan, approved by {SuperiorPost(state)}" : "your plan, under way")}";
            // ((Rework G10)On offer an operation says what it is, not what a day of its aircraft buys.)
            b.Effect = strike && (order.IsSite || air) && !(front && offered) ? order.SiteEffect ?? "" : "";
            b.EffectVisibility = b.Effect.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            b.Why = strike && offered ? order.StrikeWhy ?? "" : "";
            b.WhyVisibility = b.Why.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            b.PhasesNote = operation != null ? admiralty.StrikePhaseLost(operation) ?? admiralty.FrontPhasesNote(operation) ?? "" : "";
            b.PhasesNoteVisibility = b.PhasesNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            b.How = strike ? Admiralty.StrikeHowOf(order) : "";
            b.HowNote = strike ? Admiralty.StrikeHowNoteOf(order, career) : "";
            b.HowVisibility = strike ? Visibility.Visible : Visibility.Collapsed;
            b.ReachVisibility = strike ? Visibility.Visible : Visibility.Collapsed;
            if (!strike)
            {
                b.Reach.Clear();
                _reachSignature.Reset();
                return;
            }
            if (!_reachSignature.Begin().Add(order.Id).Add((int)order.Status).Add(state.Now.Ticks / System.TimeSpan.TicksPerHour).Changed())
                return;
            Built("who can reach it");
            var rows = admiralty.StrikeReachOf(order).Forces.Select(f => new ReachRow { From = f.From, What = f.What, Distance = $"{f.Nm.ToString("N0", CultureInfo.InvariantCulture)} nm" }).ToList();
            Replace(b.Reach, rows);
            b.ReachNote = admiralty.StrikeReachNote(order) ?? "";
            b.ReachNoteVisibility = b.ReachNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // Whether the briefing's chart leaves this base out, or says it with its neighbour (a target's own name alone at Kadena AB; "White Beach, Kadena AB" for a landing that strikes there first).
        private string ChartPinName(CampaignState state, AdmiraltyOrder focus, AdmiraltyOperation operation, BaseDefinition b)
        {
            BaseDefinition port = state.Definition.ColocatedPort(b), field = state.Definition.ColocatedAirfield(b);
            bool strikeFirst = operation?.Template == OperationTemplate.Amphibious && _sim.Admiralty.PhasesOf(operation).Any(p => p.Optional);
            if (focus.Kind == OrderKind.LandStrike && !focus.IsSite && (port?.id == focus.BaseId || field?.id == focus.BaseId) && !strikeFirst)
                return null;
            if (strikeFirst)
            {
                if (port != null)
                    return null;
                if (field != null)
                    return $"{b.name}, {field.name}";
            }
            return b.name;
        }

        // ---- The planner: a land strike's targets and who can reach them on the chart, the Strike first tick ----

        private void HookStrikeFirst(PlanCard card) => card.StrikeFirstTurned = StrikeFirstClicked;

        // Whether this target's amphibious plan opens with the strike: ticked and possible (on a staff offer changed, never: no tick there).
        private bool WantsFirst(PlanTarget target) => _planType == OperationTemplate.Amphibious && _changing == null && _strikeFirst && target != null && _sim.Admiralty.StrikeFirstOn(target).Field != null;

        private void FillStrikeFirst()
        {
            PlanCard card = Planner;
            PlanDraft d = _draft;
            bool shown = d?.Template == OperationTemplate.Amphibious && _changing == null;
            card.StrikeFirstVisibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (!shown)
                return;
            var (field, off) = _sim.Admiralty.StrikeFirstOn(d.Target);
            bool can = field != null;
            card.StrikeFirstEnabled = can && !AwaitingPlan;
            card.ShowStrikeFirst(can && d.Phases.Any(p => p.Optional));
            card.StrikeFirstNote = can ? "an optional first phase, while aircraft can reach" : off;
            card.StrikeFirstTip = can ? "An optional first phase: if it fails or runs out of time the landing goes on, only its reward lost." : off;
        }

        // The tick turned: the draft written again with the strike or without, the times he set on the other phases kept.
        private void StrikeFirstClicked(bool on)
        {
            if (!_planning || AwaitingPlan || _draft == null || _draft.Template != OperationTemplate.Amphibious || _planRow == null)
                return;
            _strikeFirst = on;
            PlanDraft old = _draft, again = _sim.Admiralty.Draft(_planType, _planRow.Target, WantsFirst(_planRow.Target));
            if (again == null)
                return;
            List<AdmiraltyOrder> kept = old.Phases.Where(p => !p.Optional).ToList();
            int at = 0;
            for (int i = 0; i < again.Phases.Count && at < kept.Count; i++)
                if (!again.Phases[i].Optional)
                    _sim.Admiralty.SetHours(again, i, kept[at++].DurationHours);
            _planRow.Draft = again;
            _draft = again;
            FillTargetRow(_planRow);
            FillDraft();
            PaintPlanChart(_sim.State);
        }

        // A land strike's reach on its row, in aircraft and missiles.
        private static void FillStrikeRow(PlanTargetRow row, PlanDraft d)
        {
            row.InTime = d.Strike.Counted;
            row.InTimeBrush = d.Strike.Any ? Ink : WarnText;
            row.TimeWidth = new GridLength(140);
            row.InTimeVisibility = Visibility.Visible;
            row.ShortVisibility = d.Strike.Any ? Visibility.Collapsed : Visibility.Visible;
            row.WarnVisibility = Visibility.Collapsed;
            row.MarkTip = d.Strike.Any ? "" : "Nothing of yours can reach it now.";
            row.Tip = d.Template == OperationTemplate.FrontSupport ? Capital(d.Operation.Summary) : Admiralty.StrikePlanGoal(d.Target.StrikeKind, d.Target.Name);
        }

        // The planner's words for a land strike plan, or the usual ones.
        private void FillPlanHeads(PlanDraft d)
        {
            PlanCard card = Planner;
            bool front = d?.Template == OperationTemplate.FrontSupport, strike = d?.Template == OperationTemplate.LandStrike;
            card.TimeHead = strike || front ? "IN REACH" : "IN TIME";
            card.TimeWidth = new GridLength(strike || front ? 140 : 98);
            // ((Rework G8) An insertion's one phase too.)
            card.PhasesHead = strike || front && d.Phases.Count == 1 || d?.Template == OperationTemplate.SealInsertion ? "PHASE" : "PHASES";
            // ((Rework G10)Each variant its own.)
            card.ChartNote = front ? (d.Phases.Count > 1 ? " · the front; the rail target is picked as its phase begins" : " · the front; air support alone, no rail target to pick")
                : strike ? " · click a base on the chart to choose it" : " · the areas of its phases, numbered";
            // (A landing's tile says what the tick made of it while it is up, and its usual two phases once another type is; ((Rework G10) a front's too.)
            foreach (OperationTemplate type in new[] { OperationTemplate.Amphibious, OperationTemplate.FrontSupport })
                if (Planner.Types.FirstOrDefault(t => t.Template == type) is PlanTypeTile tile && tile.Enabled)
                    tile.Count = d?.Template == type ? AdmiraltyList.PhaseCount(d.Phases.Count) : CountOf(type);
        }

        // The facts' strike lines: a plan's reach in the staff's estimate, what of a landing's reward the strike is.
        private void FillPlanStrikeFacts(CampaignState state, PlanDraft d, string shipsEstimate)
        {
            PlanCard card = Planner;
            Admiralty admiralty = _sim.Admiralty;
            // ((Rework G10)Aircraft on the front, not a strike's weight.)
            if (d.Template == OperationTemplate.FrontSupport)
            {
                card.RewardNote = "";
                card.RewardNoteVisibility = Visibility.Collapsed;
                card.Estimate = Admiralty.FrontEstimate(d.Strike);
                card.EstimateBrush = d.Strike.Any ? White : WarnText;
                return;
            }
            AdmiraltyOrder strike = d.Phases.FirstOrDefault(p => p.Kind == OrderKind.LandStrike);
            bool career = Career.On(state);
            card.RewardNote = strike?.Optional == true && !career ? $"of which the strike: +{strike.RewardRenown * Admiralty.RewardMultiplier} renown · +{strike.RewardPoints * Admiralty.RewardMultiplier} points" : "";
            card.RewardNoteVisibility = card.RewardNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (strike == null)
                return;
            string estimate = admiralty.StrikeEstimate(state.PlayerSideId, strike.StrikeTarget, d.Strike);
            if (strike.Optional)
                card.Estimate = $"{shipsEstimate} {estimate}";
            else
            {
                card.Estimate = estimate;
                card.EstimateBrush = d.Strike.Any ? White : WarnText;
            }
        }

        // The strike ring on a landing's chart, smaller than the order ring so the blockade's shows round it.
        private const double StrikeFirstChartNm = 25;

        // The draft's chart: a land strike's framed round all its targets and what can reach any of them, the frame the same whichever is chosen (a fixed chart); who strikes, a dashed line
        // to the target; the targets to click.
        private StartMap.Frame StrikeChartFrame(GeoBounds bounds)
        {
            var points = new List<GeoPoint>();
            foreach (PlanTargetRow row in Planner.Targets)
            {
                points.Add(row.Target.At);
                // ((Rework G8) An insertion's base, whose pin is clicked, beside its ring.)
                points.Add(PinAt(row));
                if (row.Draft?.Strike != null)
                    foreach (StrikeForce force in row.Draft.Strike.Forces)
                        points.Add(force.At);
            }
            return AdmiraltyList.ChartFrameRound(points, bounds);
        }

        private static string Number(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

        // Who can strike, on the chart. Each name keeps clear of what is already there (taken: the badges, a land strike's pins and chosen name, a landing's pins and their names) and of every diamond: to
        // the right of its diamond, else to its left, else no name, the diamond, its line and its tooltip staying. A field that is one of the landing's pins (pinned) is named there, not twice.
        private void PaintStrikeForces(StartMap.Frame frame, PlanDraft d, List<ChartBox> taken, HashSet<string> pinned)
        {
            PlanCard card = Planner;
            // ((Rework G10) A front's: to the middle of its line, the air support phase's place.)
            AdmiraltyOrder strike = d.Template == OperationTemplate.FrontSupport ? d.Phases.LastOrDefault() : d.Phases.FirstOrDefault(p => p.Kind == OrderKind.LandStrike);
            if (strike == null || d.Strike == null)
                return;
            (double tx, double ty) = AdmiraltyList.Place(frame, strike.Area.Lat, strike.Area.Lon);
            List<StrikeForce> forces = d.Strike.Forces.Where(f => !strike.Optional || f.Aircraft > 0).GroupBy(f => f.From).Select(g => g.First()).ToList();
            bool OnChart(StrikeForce f)
            {
                (double fx, double fy) = AdmiraltyList.Place(frame, f.At.Lat, f.At.Lon);
                return fx >= 0 && fx <= AdmiraltyList.ChartWidth && fy >= 0 && fy <= AdmiraltyList.ChartHeight;
            }
            // (The landing chart, framed round the landing: with none on it the nearest's line comes in from the edge, no diamond or name.)
            StrikeForce fromEdge = forces.Any(OnChart) ? null : forces.FirstOrDefault();
            foreach (StrikeForce force in forces.Where(OnChart))
            {
                (double x, double y) = AdmiraltyList.Place(frame, force.At.Lat, force.At.Lon);
                taken.Add(new ChartBox(x - 6, y - 8, 12));
            }
            foreach (StrikeForce force in forces)
            {
                (double x, double y) = AdmiraltyList.Place(frame, force.At.Lat, force.At.Lon);
                if (force == fromEdge)
                {
                    (double ex, double ey) = AdmiraltyList.ChartEdge(tx, ty, x, y);
                    card.Forces.Add(new PlanForce { MarkVisibility = Visibility.Collapsed, Name = force.From, Line = Geometry.Parse($"M{Number(ex)},{Number(ey)} L{Number(tx)},{Number(ty)}") });
                    continue;
                }
                if (!OnChart(force))
                    continue;
                double width = force.From.Length * PinCharWidth;
                var right = new ChartBox(x + 10, y - 8, width);
                var left = new ChartBox(x - 10 - width, y - 8, width);
                ChartBox? name = pinned.Contains(force.From) ? (ChartBox?)null : HasRoom(right, taken) ? right : HasRoom(left, taken) ? left : (ChartBox?)null;
                if (name.HasValue)
                    taken.Add(name.Value);
                bool onLeft = name.HasValue && name.Value.Left < x;
                card.Forces.Add(new PlanForce
                {
                    Left = x - 6, Top = y - 6, NameLeft = name?.Left ?? x + 10, NameTop = y - 8, NameWidth = onLeft ? width : double.NaN, NameAlign = onLeft ? TextAlignment.Right : TextAlignment.Left,
                    Name = force.From, Label = name.HasValue ? force.From : "", Line = Geometry.Parse($"M{Number(x)},{Number(y)} L{Number(tx)},{Number(ty)}"),
                });
            }
        }

        // A pin's button on the chart, its name's gap from the pin's left (the chosen one's pin is bigger), the width of a character of the 11 px names, set at the widest font the tests lay out with (over
        // the game's own, so that two names judged apart are apart), and a numbered badge.
        private const double PinWidth = 10, PinHeight = 16, PinNameGap = 14, ChosenNameGap = 21, PinCharWidth = 7.2, BadgeSize = 17;

        private readonly struct ChartBox
        {
            private readonly double _top, _bottom;
            public ChartBox(double left, double top, double width, double height = PinHeight) { Left = left; _top = top; Right = left + width; _bottom = top + height; }
            public double Left { get; }
            public double Right { get; }
            public bool Hits(ChartBox other) => Left < other.Right && other.Left < Right && _top < other._bottom && other._top < _bottom;
            // (All of it on the canvas, which would clip the rest.)
            public bool OnChart => Left >= 0 && Right <= AdmiraltyList.ChartWidth && _top >= 0 && _bottom <= AdmiraltyList.ChartHeight;
        }

        private static bool HasRoom(ChartBox box, List<ChartBox> taken) => box.OnChart && !taken.Any(box.Hits);

        // A target's name on the chart, from its pin's right edge: the gap before the words is the button's too.
        private static ChartBox StrikeNameBox(double left, double top, string name, bool chosen) =>
            new ChartBox(left + PinWidth, top, (chosen ? ChosenNameGap : PinNameGap) - PinWidth + name.Length * PinCharWidth);

        // ((Rework G7: "click a base on the chart"; the frame stays) The real theatre puts a dozen targets from Java to Sakhalin on one chart, and they crowd. The chart's
        // names share one room, in this order: the chosen target's, who can reach it (PaintStrikeForces), then the other targets' as far as they fit, so the names read and no name's button lies over a
        // pin to take its click. A pin without its name keeps its tooltip, and the list beside the chart names them all.)
        private List<(PlanTargetRow Row, double Left, double Top)> ClaimStrikePins(StartMap.Frame frame, List<ChartBox> taken)
        {
            List<(PlanTargetRow Row, double Left, double Top)> pins = Planner.Targets.OrderByDescending(r => r == _planRow).Select(r =>
            {
                GeoPoint at = PinAt(r);
                (double x, double y) = AdmiraltyList.Place(frame, at.Lat, at.Lon);
                return (Row: r, Left: x - 5, Top: y - 8);
            }).ToList();
            taken.AddRange(pins.Select(p => new ChartBox(p.Left, p.Top, PinWidth)));
            if (pins.Count > 0 && pins[0].Row == _planRow)
                taken.Add(StrikeNameBox(pins[0].Left, pins[0].Top, pins[0].Row.Name, chosen: true));
            return pins;
        }

        private void PaintStrikeTargets(List<(PlanTargetRow Row, double Left, double Top)> pins, List<ChartBox> taken)
        {
            PlanCard card = Planner;
            var drawn = new List<PlanChartTarget>(pins.Count);
            foreach (var pin in pins)
            {
                bool chosen = pin.Row == _planRow;
                ChartBox name = StrikeNameBox(pin.Left, pin.Top, pin.Row.Name, chosen);
                bool named = chosen || HasRoom(name, taken);
                if (named && !chosen)
                    taken.Add(name);
                // (A bare pin's button is the dot's size, centred where the named one's is, so a neighbour's dot stays clickable.)
                drawn.Add(new PlanChartTarget { Left = pin.Left, Top = named ? pin.Top : pin.Top + 3, Name = pin.Row.Name, Label = named ? pin.Row.Name : "", Selected = chosen, SelectCommand = pin.Row.SelectCommand, Tip = pin.Row.Tip });
            }
            // (Later items lie on top: the chosen one last.)
            for (int i = drawn.Count - 1; i >= 0; i--)
                card.ChartTargets.Add(drawn[i]);
        }
    }
}
