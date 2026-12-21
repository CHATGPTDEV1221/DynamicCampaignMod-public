using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework G9-5) A commander in the picker: portrait, rank and name, fleet (or sector) and base, stance, how many of his task
    // forces can be there in time, the staff's line and its mark; or greyed, with the reason.)
    public sealed class HandRow : Observable
    {
        internal string Key;
        internal int NodeId;
        private bool _selected;
        private string _name = "", _post = "", _stance = "", _inTime = "", _estimate = "", _greyed = "";
        private Brush _inTimeBrush;
        private Visibility _liveVisibility = Visibility.Visible, _offVisibility = Visibility.Collapsed, _warnVisibility = Visibility.Collapsed, _shortVisibility = Visibility.Collapsed;
        public CommanderPicture Picture { get; } = new CommanderPicture();
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public string Name { get => _name; internal set => Set(ref _name, value ?? ""); }
        public string Post { get => _post; internal set => Set(ref _post, value ?? ""); }
        public string Stance { get => _stance; internal set => Set(ref _stance, value ?? ""); }
        public string InTime { get => _inTime; internal set => Set(ref _inTime, value ?? ""); }
        public Brush InTimeBrush { get => _inTimeBrush; internal set => Set(ref _inTimeBrush, value); }
        public string Estimate { get => _estimate; internal set => Set(ref _estimate, value ?? ""); }
        public string Greyed { get => _greyed; internal set => Set(ref _greyed, value ?? ""); }
        public Visibility LiveVisibility { get => _liveVisibility; internal set => Set(ref _liveVisibility, value); }
        public Visibility OffVisibility { get => _offVisibility; internal set => Set(ref _offVisibility, value); }
        public Visibility WarnVisibility { get => _warnVisibility; internal set => Set(ref _warnVisibility, value); }
        public Visibility ShortVisibility { get => _shortVisibility; internal set => Set(ref _shortVisibility, value); }
        public ICommand SelectCommand { get; internal set; }
    }

    // (View 1) The picker, in the chart's place in the column: its commanders, the line that he stays answerable in this operation's numbers, Cancel and the confirm that names him.
    public sealed class HandPicker : Observable
    {
        private Visibility _visibility = Visibility.Collapsed;
        private string _heading = "", _answer = "", _confirmText = "";
        private bool _confirmEnabled;
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
        public string Heading { get => _heading; internal set => Set(ref _heading, value ?? ""); }
        public ObservableCollection<HandRow> Rows { get; } = new ObservableCollection<HandRow>();
        public string Answer { get => _answer; internal set => Set(ref _answer, value ?? ""); }
        public ObservableCollection<FactLine> Facts { get; } = new ObservableCollection<FactLine>();
        public string ConfirmText { get => _confirmText; internal set => Set(ref _confirmText, value ?? ""); }
        public bool ConfirmEnabled { get => _confirmEnabled; internal set => Set(ref _confirmEnabled, value); }
        public ICommand ConfirmCommand { get; internal set; }
        public ICommand CancelCommand { get; internal set; }
    }

    // (View 2) CARRIED OUT BY, beside the chart: his portrait, fleet, rank, stance, what he is doing now.
    public sealed class CarriedBy : Observable
    {
        private Visibility _visibility = Visibility.Collapsed;
        private string _since = "", _name = "", _post = "", _rank = "", _stance = "", _doing = "";
        private Brush _stanceBrush;
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
        public string Since { get => _since; internal set => Set(ref _since, value ?? ""); }
        public CommanderPicture Picture { get; } = new CommanderPicture();
        public string Name { get => _name; internal set => Set(ref _name, value ?? ""); }
        public string Post { get => _post; internal set => Set(ref _post, value ?? ""); }
        public string Rank { get => _rank; internal set => Set(ref _rank, value ?? ""); }
        public string Stance { get => _stance; internal set => Set(ref _stance, value ?? ""); }
        public Brush StanceBrush { get => _stanceBrush; internal set => Set(ref _stanceBrush, value); }
        public string Doing { get => _doing; internal set => Set(ref _doing, value ?? ""); }
    }

    // ((View 2) Under way: HANDED DOWN beside the phase's kind.)
    public sealed partial class OrderCard
    {
        private Visibility _handedVisibility = Visibility.Collapsed;
        public Visibility HandedVisibility { get => _handedVisibility; internal set => Set(ref _handedVisibility, value); }
    }

    // ((Views 1 and 2) The card's action and what takes the chart's place or stands beside it: HAND TO COMMANDER (orange while the picker is open: On, PlanToggle's), TAKE BACK in
    // place of More time and it.)
    public sealed partial class OrderBrief
    {
        private static readonly GridLength Half = new GridLength(1, GridUnitType.Star), Gap = new GridLength(10), None = new GridLength(0);
        private Visibility _moreTimeVisibility = Visibility.Collapsed, _handVisibility = Visibility.Collapsed, _takeBackVisibility = Visibility.Collapsed, _chartRowVisibility = Visibility.Visible, _diffVisibility = Visibility.Collapsed;
        private GridLength _carriedWidth = None, _carriedGap = None;
        private bool _on;
        private ICommand _handCommand, _takeBackCommand;
        public HandPicker Picker { get; } = new HandPicker();
        public CarriedBy Carried { get; } = new CarriedBy();
        public Visibility MoreTimeVisibility { get => _moreTimeVisibility; internal set => Set(ref _moreTimeVisibility, value); }
        public Visibility HandVisibility { get => _handVisibility; internal set => Set(ref _handVisibility, value); }
        public ICommand HandCommand { get => _handCommand; internal set => Set(ref _handCommand, value); }
        public bool On { get => _on; internal set => Set(ref _on, value); }
        public Visibility TakeBackVisibility { get => _takeBackVisibility; internal set => Set(ref _takeBackVisibility, value); }
        public ICommand TakeBackCommand { get => _takeBackCommand; internal set => Set(ref _takeBackCommand, value); }
        public Visibility ChartRowVisibility { get => _chartRowVisibility; internal set => Set(ref _chartRowVisibility, value); }
        public Visibility DiffVisibility { get => _diffVisibility; internal set => Set(ref _diffVisibility, value); }
        public GridLength CarriedWidth { get => _carriedWidth; private set => Set(ref _carriedWidth, value); }
        public GridLength CarriedGap { get => _carriedGap; private set => Set(ref _carriedGap, value); }
        public string TakeBackTip => "Take it back: free. You carry on from the phase under way, deadline unchanged, its groups back to their sector's work.";

        internal void ShowCarried(bool shown)
        {
            Carried.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            CarriedWidth = shown ? Half : None;
            CarriedGap = shown ? Gap : None;
        }
    }

    // (Rework G9-5) Handing an operation down, on the ADMIRALTY window's Orders tab: hooked in by RefreshOrders (RefreshPicker), BuildBrief (FillHanded), FillUnderWay (HandedPhaseLine) and
    // Select. The engine is Sim/AdmiraltyHanded. The picker is built when it opens and when its signature changes (the orders, the tree, the commanders' own operations, the hour);
    // the 0.25 s refresh compares integers and makes nothing while they stand.
    public sealed partial class AdmiraltyViewModel
    {
        private readonly ViewSignature _pickerSignature = new ViewSignature();
        private bool _picking;
        private AdmiraltyOperation _pickingOp;
        private int _pickingOperation, _pickedNode;

        // ((View 2) "VAdm Hollister, 7th Fleet North · 2 of 3 warships on station"; his own operation's as ever.)
        private string HandedPhaseLine(AdmiraltyOperation operation, AdmiraltyOrder focus)
        {
            Admiralty admiralty = _sim.Admiralty;
            return admiralty.HandedHolder(operation) is CommandNode holder && focus.Status == OrderStatus.Active
                ? $"{Commanders.Who(_sim.State, holder)}, {holder.Commander} · {admiralty.HandedStation(focus)}" : admiralty.ProgressOf(focus);
        }

        private static string WarWillLost(CampaignState state, AdmiraltyOperation operation) =>
            operation != null && operation.Template != OperationTemplate.CableTap && WarWill.On(state) ? $" · war will −{WarWill.Rules(state).operation:0}" : "";

        // The card's actions by what it is about; handed down, who carries it out.
        private void FillHanded(CampaignState state, AdmiraltyOperation operation, CommandNode carrying)
        {
            OrderBrief b = Brief;
            if (_sim.GuestView)
            {
                b.HandVisibility = b.TakeBackVisibility = Visibility.Collapsed;
                b.MoreTimeVisibility = operation?.Status == OrderStatus.Active ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            Admiralty admiralty = _sim.Admiralty;
            bool under = operation != null && operation.Status == OrderStatus.Active && state.IsPlayerSide(operation.SideId), handed = under && carrying != null;
            b.MoreTimeVisibility = under && !handed ? Visibility.Visible : Visibility.Collapsed;
            b.HandVisibility = admiralty.CanHandDown(operation) ? Visibility.Visible : Visibility.Collapsed;
            b.HandCommand ??= Command("Admiralty hand to commander", TogglePicker);
            b.TakeBackVisibility = handed ? Visibility.Visible : Visibility.Collapsed;
            b.TakeBackCommand ??= Command("Admiralty take back", AskTakeBack);
            b.DiffVisibility = handed ? Visibility.Visible : Visibility.Collapsed;
            b.ShowCarried(handed);
            if (!handed)
                return;
            CarriedBy c = b.Carried;
            CommanderPerson person = Commanders.PersonOf(state, carrying);
            c.Since = $"since {TimeText.At(operation.HandedAt, state.Now)}";
            c.Picture.Show(state, person, _pictures);
            c.Name = Commanders.Who(state, carrying);
            string port = admiralty.BaseOfPost(carrying)?.name;
            c.Post = port != null ? $"{carrying.Commander} · {port}" : carrying.Commander;
            c.Rank = person != null ? $"{Commanders.RankName(state, person)}, {Commanders.NavyOf(state, person).name}" : "";
            c.Stance = CommandRules.Describe(CommanderTraits.StanceOf(state, carrying));
            c.StanceBrush = DefensiveBrush;
            c.Doing = admiralty.HandedDoing(operation);
        }

        private void TogglePicker()
        {
            if (_picking)
            {
                ClosePicker();
                Refresh();
                return;
            }
            AdmiraltyOperation operation = SelectedOperation;
            // ((Tutorial lessons 7 to 10) Handing down shut while the lessons have not opened it ("admiralty.plan", by none).)
            if (LessonRefuses(Tutorial.LessonGates.AdmiraltyPlan))
                return;
            if (!_sim.Admiralty.CanHandDown(operation))
            {
                _pictures?.Alert("That operation can't be handed down now.");
                return;
            }
            _picking = true;
            _pickingOp = operation;
            _pickingOperation = operation.Id;
            _pickedNode = 0;
            HideAnswer();
            Brief.On = true;
            Brief.ChartRowVisibility = Visibility.Collapsed;
            Brief.Picker.Visibility = Visibility.Visible;
            Brief.Picker.ConfirmCommand ??= Command("Admiralty hand confirm", ConfirmHand);
            Brief.Picker.CancelCommand ??= Command("Admiralty hand cancel", () =>
            {
                ClosePicker();
                Refresh();
            });
            _pickerSignature.Reset();
            Refresh();
        }

        private void ClosePicker()
        {
            _picking = false;
            _pickingOp = null;
            _pickingOperation = 0;
            _pickedNode = 0;
            Brief.On = false;
            Brief.ChartRowVisibility = Visibility.Visible;
            Brief.Picker.Visibility = Visibility.Collapsed;
        }

        // ((The 0.25 s refresh: integers and fields only, nothing made on an idle tick.))
        private void RefreshPicker(CampaignState state)
        {
            if (!_picking)
                return;
            AdmiraltyOperation operation = _pickingOp;
            // (The operation over, handed down from elsewhere, another card chosen, or the planner taking the column: closed.)
            if (_planning || _selectedOperation != operation.Id || operation.Status != OrderStatus.Active || operation.HandedTo != 0)
            {
                ClosePicker();
                return;
            }
            if (!_pickerSignature.Begin().Add(_ordersHash).Add(_contentHash).Add(state.Command?.Held.Count ?? 0).Add((int)(state.Now.Ticks / TimeSpan.TicksPerHour)).Add(_pickedNode).Changed())
                return;
            if (_sim.Admiralty.CanHandDown(operation))
                BuildPicker(state, operation);
            else
                ClosePicker();
        }

        private void BuildPicker(CampaignState state, AdmiraltyOperation operation)
        {
            Built("hand to commander");
            Admiralty admiralty = _sim.Admiralty;
            HandPicker p = Brief.Picker;
            List<HandDownChoice> choices = admiralty.HandDownChoices(operation);
            // (The one chosen stays while he can take it; else the first who can.)
            HandDownChoice picked = choices.FirstOrDefault(c => c.Node.Id == _pickedNode && c.Greyed == null) ?? choices.FirstOrDefault(c => c.Greyed == null);
            _pickedNode = picked?.Node.Id ?? 0;
            _pickerSignature.Begin().Add(_ordersHash).Add(_contentHash).Add(state.Command?.Held.Count ?? 0).Add((int)(state.Now.Ticks / TimeSpan.TicksPerHour)).Add(_pickedNode).Changed();
            AdmiraltyOrder phase = admiralty.PhasesOf(operation).FirstOrDefault(o => o.Status == OrderStatus.Active);
            p.Heading = $"Operation {operation.Name} · from phase {phase?.Phase ?? 1}, the one under way";
            RowSync.Sync(p.Rows, choices, r => r.Key, c => $"n{c.Node.Id}", MakeRow, FillRow);
            p.Answer = $"{picked?.Who ?? "He"} carries it out; it stays your operation. You are paid or penalised as if you had done it yourself.";
            var facts = new List<FactLine> { Fact("If done", DoneTerms(state, operation), null), Fact("If failed or called off", FailedTerms(state, operation), null), Fact("Take back", "Free, at any time. You carry on from the phase under way, deadline unchanged.", null) };
            Sync(p.Facts, facts);
            p.ConfirmEnabled = picked != null;
            p.ConfirmText = picked == null ? "HAND TO COMMANDER" : $"HAND TO {ConfirmName(state, picked)}";
        }

        private HandRow MakeRow(HandDownChoice choice)
        {
            var row = new HandRow { Key = $"n{choice.Node.Id}", NodeId = choice.Node.Id };
            row.SelectCommand = Command("Admiralty hand choose", () =>
            {
                _pickedNode = row.NodeId;
                Refresh();
            });
            FillRow(row, choice);
            return row;
        }

        private void FillRow(HandRow row, HandDownChoice choice)
        {
            row.Picture.Show(_sim.State, choice.Person, _pictures);
            row.Name = choice.Who;
            row.Post = choice.Base != null ? $"{choice.Post} · {choice.Base}" : choice.Post;
            row.Selected = choice.Node.Id == _pickedNode;
            bool off = choice.Greyed != null;
            row.LiveVisibility = off ? Visibility.Collapsed : Visibility.Visible;
            row.OffVisibility = off ? Visibility.Visible : Visibility.Collapsed;
            row.Greyed = choice.Greyed;
            row.Stance = choice.Stance;
            row.InTime = $"{choice.InTime} of {choice.TaskForces} task force{(choice.TaskForces == 1 ? "" : "s")}";
            row.InTimeBrush = choice.Mark == HandDownMark.Nothing ? WarnText : choice.Mark == HandDownMark.Thin ? Strained : Ink;
            row.Estimate = choice.Estimate;
            row.WarnVisibility = choice.Mark == HandDownMark.Thin ? Visibility.Visible : Visibility.Collapsed;
            row.ShortVisibility = choice.Mark == HandDownMark.Nothing ? Visibility.Visible : Visibility.Collapsed;
        }

        // ("HAND TO VADM HOLLISTER": his short rank and surname; a vacant post by its name.)
        private static string ConfirmName(CampaignState state, HandDownChoice choice)
        {
            if (choice.Person == null)
                return choice.Post.ToUpperInvariant();
            string surname = choice.Person.Name.Substring(choice.Person.Name.LastIndexOf(' ') + 1);
            return $"{Commanders.RankName(state, choice.Person, true)} {surname}".ToUpperInvariant();
        }

        // This operation's own numbers, as its card has them.
        private string DoneTerms(CampaignState state, AdmiraltyOperation operation)
        {
            if (operation.Template == OperationTemplate.CableTap)
                return Admiralty.TapReward;
            Admiralty admiralty = _sim.Admiralty;
            int points = admiralty.PhasesOf(operation).Sum(p => p.RewardPoints) + operation.BonusPoints, renown = admiralty.PhasesOf(operation).Sum(p => p.RewardRenown) + operation.BonusRenown;
            return (Career.On(state) ? $"+{Admiralty.OperationPoints} promotion points" : $"+{renown} renown · +{points} points")
                   + (WarWill.On(state) ? $" · war will +{WarWill.Rules(state).operation:0}" : "");
        }

        private static string FailedTerms(CampaignState state, AdmiraltyOperation operation)
        {
            if (operation.Template == OperationTemplate.CableTap)
                return "Nothing is lost.";
            return (Career.On(state) ? $"−{Admiralty.OperationPoints} promotion points" : $"−{operation.PenaltyRenown} renown") + WarWillLost(state, operation);
        }

        private void ConfirmHand()
        {
            AdmiraltyOperation operation = SelectedOperation;
            if (operation == null)
                return;
            string refused = _sim.Admiralty.HandDown(operation, _pickedNode);
            if (refused != null)
                _pictures?.Alert(refused);
            ClosePicker();
            ResetSignatures();
            Refresh();
        }

        private void AskTakeBack()
        {
            AdmiraltyOperation operation = SelectedOperation;
            if (operation == null)
                return;
            // ((Tutorial fixes) As handing down: shut while the lessons run ("admiralty.plan").)
            if (LessonRefuses(Tutorial.LessonGates.AdmiraltyPlan))
                return;
            string refused = _sim.Admiralty.TakeBack(operation);
            if (refused != null)
                _pictures?.Alert(refused);
            ResetSignatures();
            Refresh();
        }
    }
}
