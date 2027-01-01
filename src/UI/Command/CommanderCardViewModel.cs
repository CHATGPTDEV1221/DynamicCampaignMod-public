using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Command
{
    // ((Rework F4b) A trait as a chip (its name, its kind's colour, what it does in its tooltip), or an assignable one to pick (Command).
    // Kept by its key (RowSync).)
    public sealed class TraitChip : Observable
    {
        internal string Key;
        private string _name, _tip;
        private Brush _brush;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        public Brush Brush { get => _brush; internal set => Set(ref _brush, value); }
        public ICommand Command { get; internal set; }
    }

    // ((Rework F4b) One of a vacant post's three candidates: who, grade and traits; Pick. Kept by its person (RowSync).)
    public sealed class CandidateChip : Observable
    {
        internal int PersonId;
        private string _title, _detail, _tip;
        public string Title { get => _title; internal set => Set(ref _title, value); }
        public string Detail { get => _detail; internal set => Set(ref _detail, value); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        public ICommand Command { get; internal set; }
    }

    // (Rework F4b) A commander block's card, the same in the MISSION panel and the
    // base's Command tab (bound as "Card"): the portrait (mod/portraits, when one fits) or an empty dark frame, NO PHOTO (the rank's short
    // form under it), the title, rank, navy and grade, the experience bar, the traits as chips with what each
    // does, the record, Relieve; a vacant post's three candidates and the countdown to the first's taking over; a Veteran's assigned trait to
    // pick (only under the player, once). What it shows is Core/Sim/CommanderView's (tested); this only binds it. Its rows kept by key (RowSync).
    public sealed class CommanderCardViewModel : ViewModel
    {
        public const double XpBarWidth = 150;
        // ((Rework M1f-3) The portrait at the Options' portrait size (Core/Sim/UiScaling), read as the card is made.)
        public double PortraitWidth { get; } = 84 * UiScaling.PortraitFactor(Game.Session.ModOptions.Current.PortraitSize);
        public double PortraitHeight { get; } = 108 * UiScaling.PortraitFactor(Game.Session.ModOptions.Current.PortraitSize);
        public double PortraitColumn => PortraitWidth + 4;
        private static readonly Brush PersonalityBrush = new SolidColorBrush(Color.FromArgb(255, 0x9E, 0xC3, 0xE6));
        private static readonly Brush FlawBrush = new SolidColorBrush(Color.FromArgb(255, 0xE0, 0x8A, 0x70));
        private static readonly Brush EarnedBrush = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xC0, 0x50));
        private static readonly Brush AssignedBrush = new SolidColorBrush(Color.FromArgb(255, 0x78, 0xCD, 0x78));

        // (Its node, when it is one of a list's cards: the Admiralty's posts to fill, kept by node.)
        internal int NodeKey;
        private readonly CampaignSim _sim;
        private readonly Func<CommandNode> _node;
        private readonly Action _changed;
        private string _signature;

        // ((Rework F5) By person (the Commanders tab's roster): `person` given, the card is theirs wherever they are (CommanderView.CardOfPerson);
        // `node` their post, for Relieve and the trait to assign.)
        private readonly Func<CommanderPerson> _person;

        internal CommanderCardViewModel(CampaignSim sim, Func<CommandNode> node, Action changed = null, Func<CommanderPerson> person = null)
        {
            _sim = sim;
            _node = node;
            _person = person;
            _changed = changed;
            // ((F4b) Two clicks: the first arms it ("Relieve? Click again"), a second within TwoClick.ConfirmSeconds acts.)
            RelieveCommand = Command("Relieve commander", () =>
            {
                CommandNode now = _node();
                if (_sim.State.Command?.HumanOnly == true &&
                    (now?.PersonId != _shownOfficer || _identity != Core.Multiplayer.DecisionGuard.Appointment(Commanders.PersonOf(_sim.State, now))))
                {
                    _relieve.Disarm();
                    Message = Core.Multiplayer.DecisionGuard.Conflict;
                    Changed();
                    return;
                }
                if (!_relieve.Click(DateTime.UtcNow, now?.Id ?? 0, now?.PersonId ?? 0))
                {
                    RelieveText = ConfirmText;
                    return;
                }
                RelieveText = RelieveLabel;
                string refused = _sim.GuestView ? _sim.Decide(new Core.Multiplayer.Decision
                    { Kind = "relieve", Id = now?.Id ?? 0, Target = now?.PersonId ?? 0, Expected = _identity },
                    error => Message = error ?? "Commander relieved.") ?? "Waiting for host." : Commanders.Relieve(_sim.State, now);
                Message = refused ?? "Relieved: to the reserve pool. Pick the new commander below.";
                Changed();
            });
        }

        public const string RelieveLabel = "Relieve", ConfirmText = "Relieve? Click again";
        private readonly TwoClick _relieve = new TwoClick();
        private string _relieveText = RelieveLabel;
        // (The node shown last: another one, and its message and armed Relieve are gone.)
        private int _shownNode = -1;
        private int _shownOfficer;
        private string _identity;
        public string RelieveText { get => _relieveText; private set => Set(ref _relieveText, value); }
        private string _title, _rankLine, _rankShort, _xpText, _record, _since, _vacantText, _countdown, _assignText, _message = "", _relieveTip;
        private TextureSource _portrait;
        private double _xpWidth;
        private Visibility _visibility = Visibility.Collapsed, _noPhotoVisibility = Visibility.Visible, _portraitVisibility = Visibility.Collapsed, _personVisibility = Visibility.Collapsed,
            _vacantVisibility = Visibility.Collapsed, _assignVisibility = Visibility.Collapsed, _relieveVisibility = Visibility.Collapsed;

        public Visibility Visibility { get => _visibility; private set => Set(ref _visibility, value); }
        public string Title { get => _title; private set => Set(ref _title, value); }
        // "Captain · US Navy · Seasoned".
        public string RankLine { get => _rankLine; private set => Set(ref _rankLine, value); }
        public string RankShort { get => _rankShort; private set => Set(ref _rankShort, value); }
        public Visibility NoPhotoVisibility { get => _noPhotoVisibility; private set => Set(ref _noPhotoVisibility, value); }
        public TextureSource Portrait { get => _portrait; private set => Set(ref _portrait, value); }
        public Visibility PortraitVisibility { get => _portraitVisibility; private set => Set(ref _portraitVisibility, value); }
        public Visibility PersonVisibility { get => _personVisibility; private set => Set(ref _personVisibility, value); }

        private static readonly Dictionary<string, Geometry> Geometries = new Dictionary<string, Geometry>();

        // (A path parsed once, for the drawn insignia; null or a bad one: nothing drawn, logged once.)
        internal static Geometry Parsed(string data)
        {
            if (string.IsNullOrEmpty(data))
                return null;
            if (!Geometries.TryGetValue(data, out Geometry geometry))
            {
                try
                {
                    geometry = Geometry.Parse(data);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"A drawn path doesn't parse ({e.Message}): {data}");
                    geometry = null;
                }
                Geometries[data] = geometry;
            }
            return geometry;
        }

        public string XpText { get => _xpText; private set => Set(ref _xpText, value); }
        public double XpWidth { get => _xpWidth; private set => Set(ref _xpWidth, value); }
        public double XpBarTotal => XpBarWidth;
        public string Record { get => _record; private set => Set(ref _record, value); }
        public string Since { get => _since; private set => Set(ref _since, value); }
        public ObservableCollection<TraitChip> Traits { get; } = new ObservableCollection<TraitChip>();
        public ICommand RelieveCommand { get; }
        public string RelieveTip { get => _relieveTip; private set => Set(ref _relieveTip, value); }
        public Visibility RelieveVisibility { get => _relieveVisibility; private set => Set(ref _relieveVisibility, value); }
        public Visibility VacantVisibility { get => _vacantVisibility; private set => Set(ref _vacantVisibility, value); }
        public string VacantText { get => _vacantText; private set => Set(ref _vacantText, value); }
        public string Countdown { get => _countdown; private set => Set(ref _countdown, value); }
        public ObservableCollection<CandidateChip> Candidates { get; } = new ObservableCollection<CandidateChip>();
        public Visibility AssignVisibility { get => _assignVisibility; private set => Set(ref _assignVisibility, value); }
        public string AssignText { get => _assignText; private set => Set(ref _assignText, value); }
        public ObservableCollection<TraitChip> Assignable { get; } = new ObservableCollection<TraitChip>();
        public string Message { get => _message; private set => Set(ref _message, value); }

        private void Changed()
        {
            _signature = null;
            Refresh();
            _changed?.Invoke();
        }

        public static Brush KindBrush(string kind) => kind switch
        {
            "Flaw" => FlawBrush,
            "Earned" => EarnedBrush,
            "Assigned" => AssignedBrush,
            _ => PersonalityBrush,
        };


        public override void Refresh()
        {
            CommandNode node = _node();
            // ((F4b) Another node: the last one's message and armed Relieve dropped.)
            int shown = _person != null ? -(_person()?.Id ?? 0) : node?.Id ?? 0;
            if (shown != _shownNode)
            {
                _shownNode = shown;
                Message = "";
                _relieve.Disarm();
            }
            if (!_relieve.Armed(DateTime.UtcNow))
                RelieveText = RelieveLabel;
            CommanderView.Card card = _person != null ? CommanderView.CardOfPerson(_sim.State, _person()) : CommanderView.CardOf(_sim.State, node);
            _shownOfficer = card?.PersonId ?? 0;
            bool shared = _sim.State.Command?.HumanOnly == true;
            string identity = !shared ? null : card?.Vacant == true
                ? Core.Multiplayer.DecisionGuard.Vacancy(_sim.State, node?.Id ?? 0)
                : Core.Multiplayer.DecisionGuard.Appointment(_sim.State.Command.Staff.Person(_shownOfficer));
            if (_identity != identity)
            {
                _identity = identity;
                _signature = null;
                _relieve.Disarm();
                RelieveText = RelieveLabel;
                Assignable.Clear();
                Candidates.Clear();
            }
            Visibility = card == null ? Visibility.Collapsed : Visibility.Visible;
            if (card == null)
                return;
            // (Made again only when what it shows has changed; the countdown, every refresh.)
            Countdown = card.Countdown;
            string signature = $"{card.PersonId}|{card.Vacant}|{card.Title}|{card.Grade}|{card.XpText}|{card.Record}|{string.Join(",", card.Traits.Select(t => t.Id))}|"
                               + $"{string.Join(",", card.Candidates.Select(c => c.PersonId))}|{card.AssignOpen}|{card.PortraitFile}|{card.CanRelieve}|{card.Since}";
            if (signature == _signature)
                return;
            _signature = signature;
            Title = card.Title;
            RankLine = card.Vacant ? card.Navy : $"{card.Rank} · {card.Navy} · {card.Grade}";
            RankShort = card.RankShort;
            Portrait = card.PortraitFile != null ? UnitImages.Portrait(card.PortraitFile) : null;
            PortraitVisibility = Portrait != null ? Visibility.Visible : Visibility.Collapsed;
            NoPhotoVisibility = Portrait != null ? Visibility.Collapsed : Visibility.Visible;
            PersonVisibility = card.Vacant ? Visibility.Collapsed : Visibility.Visible;
            XpText = card.XpText;
            XpWidth = XpBarWidth * card.XpShare;
            Record = card.Record;
            Since = card.Since;
            RelieveVisibility = card.CanRelieve ? Visibility.Visible : Visibility.Collapsed;
            RelieveTip = card.RelieveTip;
            // (RowSync fills only the rows it keeps: a new one is filled as it is made.)
            void FillTrait(TraitChip row, CommanderView.TraitLine t)
            {
                row.Name = t.Name;
                row.Tip = t.Tip;
                row.Brush = KindBrush(t.Kind);
            }
            RowSync.Sync(Traits, card.Traits, r => r.Key, t => t.Id, t =>
            {
                var row = new TraitChip { Key = t.Id };
                FillTrait(row, t);
                return row;
            }, FillTrait);
            VacantVisibility = card.Vacant ? Visibility.Visible : Visibility.Collapsed;
            VacantText = card.VacantText;
            void FillCandidate(CandidateChip row, CommanderView.CandidateLine c)
            {
                row.Title = c.Title;
                row.Detail = $"{c.Grade} · {c.Traits}";
                row.Tip = c.Tip;
            }
            RowSync.Sync(Candidates, card.Candidates, r => r.PersonId, c => c.PersonId, c =>
            {
                CandidateChip row = MakeCandidate(c.PersonId, identity);
                FillCandidate(row, c);
                return row;
            }, FillCandidate);
            AssignVisibility = card.AssignOpen ? Visibility.Visible : Visibility.Collapsed;
            AssignText = card.AssignText;
            void FillAssignable(TraitChip row, CommanderView.TraitLine t)
            {
                row.Name = t.Name;
                row.Tip = t.Tip;
                row.Brush = AssignedBrush;
            }
            RowSync.Sync(Assignable, card.Assignable, r => r.Key, t => t.Id, t =>
            {
                TraitChip row = MakeAssignable(t.Id, card.PersonId, identity);
                FillAssignable(row, t);
                return row;
            }, FillAssignable);
        }

        private int _request;
        private Action<string> ReviewResult(string action)
        {
            if (!_sim.GuestView) return null;
            int request = ++_request, node = _shownNode;
            return error =>
            {
                if (error != null && request == _request && node == _shownNode)
                    Message = action + " · " + error;
            };
        }

        private CandidateChip MakeCandidate(int personId, string identity) => new CandidateChip
        {
            PersonId = personId,
            Command = Command("Pick commander", () =>
            {
                string refused = Core.Multiplayer.DecisionGuard.Appoint(_sim, _node(), personId, identity, ReviewResult("Appointment"));
                Message = refused ?? "";
                Changed();
            }),
        };

        private TraitChip MakeAssignable(string traitId, int officerId, string identity) => new TraitChip
        {
            Key = traitId,
            Command = Command("Assign trait", () =>
            {
                CommanderPerson person = Commanders.PersonOf(_sim.State, _node());
                if (person == null || person.Id != officerId)
                {
                    Message = Core.Multiplayer.DecisionGuard.Conflict;
                    Changed();
                    return;
                }
                string refused = Core.Multiplayer.DecisionGuard.Assign(_sim, person, traitId, identity, ReviewResult("Trait"));
                Message = refused ?? "";
                Changed();
            }),
        };
    }
}
