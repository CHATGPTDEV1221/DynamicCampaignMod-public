using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // A tab of the Options, one of the full-width row across the top (the game's Options page): orange when chosen.
    public sealed class OptionTab : Observable
    {
        public string Name { get; internal set; }
        public ICommand Command { get; internal set; }
        private bool _on;
        public bool On { get => _on; internal set => Set(ref _on, value); }
    }

    // A switch of the Clock and alerts table: on or off (ModOptions' PauseOn* or StopOn*), locked on where it always happens, nothing where the
    // event has no such switch.
    public sealed class SwitchCell : Observable
    {
        internal StandingOrders.Switch? Switch;
        internal bool Always;
        internal Action Changed;
        public bool On
        {
            get => Always || Switch is StandingOrders.Switch s && ModOptions.Current.Get(s);
            set
            {
                if (Always || !(Switch is StandingOrders.Switch s) || ModOptions.Current.Get(s) == value)
                    return;
                ModOptions.Current.Set(s, value);
                ModOptions.Current.Save();
                OnChanged(nameof(On));
                Changed?.Invoke();
            }
        }
        public bool Enabled => !Always;
        public Visibility Visibility => Switch != null || Always ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DashVisibility => Switch == null && !Always ? Visibility.Visible : Visibility.Collapsed;
        public string Tip => Always ? "Always: it can't be turned off" : null;
        internal void Update() => OnChanged(nameof(On));
    }

    // A line of the table: its event, its two switches and ((Rework M1g-3b) when it last stopped the clock, Core/Sim/LastStops; a
    // click shows only its kind in the Last stops panel).
    public sealed class EventRow : Observable
    {
        internal string Key;
        public string Name { get; internal set; }
        public string Detail { get; internal set; }
        public SwitchCell Pause { get; internal set; }
        public SwitchCell Stop { get; internal set; }
        private string _lastTime = "never", _lastTip;
        public string LastTime { get => _lastTime; internal set => Set(ref _lastTime, value); }
        public string LastTip { get => _lastTip; internal set => Set(ref _lastTip, value); }
        public ICommand ShowLastCommand { get; internal set; }
    }

    public sealed class EventGroup
    {
        public string Title { get; internal set; }
        public List<EventRow> Rows { get; internal set; }
    }

    // A choice to pick from (a preset, a speed, a size, a Last stops filter): the game's button, orange when it is the one.
    public sealed class OptionChip : Observable
    {
        internal Func<bool> IsOn;
        public string Name { get; internal set; }
        public string Tip { get; internal set; }
        public ICommand Command { get; internal set; }
        public bool On => IsOn();
        internal void Update() => OnChanged(nameof(On));
    }

    // ((Rework M1g-3b) A line of the Last stops panel: when, the event's name, paused or a fast-forward stopped, why.)
    public sealed class LastStopLine
    {
        public string When { get; internal set; }
        public string Kind { get; internal set; }
        public string How { get; internal set; }
        public string Text { get; internal set; }
    }

    // The Options (0.21: below the map's drawing tools, minimal like the Strike tool, with "Explain these options"): when the clock pauses
    // by itself (contacts always), what the map shows, battle and save settings. Each switch is the player's ModOptions, saved as it changes.
    // (Rework M1f-3b) A large window, five tabs:
    // - Clock and alerts: one table of events grouped Battle / Command / Bases, supply and fronts, each with its Pause and Stop fast-forward
    //   switches (Core/Sim/StandingOrders: every PauseOn* and StopOn* once; the always-on stops locked), the presets (Few interruptions,
    //   Standard, Hands-on, Custom), the clock's speed after a pause;
    // - Display: the interface scale's slider (75-150 %) with a live preview of the pending size, applied as the slider is let go (or Apply), so
    //   the window never rescales under the mouse; back to the game's scale; portraits Normal / Large; map labels Small / Normal / Large;
    // - Battles: the battle AI's warning ((Review TACTICAL-4) its switch gone), a decided battle ending by itself, ((Rework O2) the campaign's EMCON default,) the developer's
    //   battle AI tests;
    // - Saves and log: the daily autosave, the detailed log.
    // ((Rework M1g-3b) Titled "Options" again, in the game's Options look: the OPTIONS
    // header, the tabs across the top, section headers over the game's rule, label-and-control rows with 12 px hints, the game's tick boxes,
    // Back and Defaults at the foot; the chosen in the mod's orange, hover the game's red. Beside the page the campaign map shows through, with
    // the Last stops panel on the Clock tab (Core/Sim/LastStops: each kind's last stops, newest first, by group or one kind; a "last time"
    // cell on each row of the table) and the live scale preview on the Display tab.)
    public sealed class OptionsViewModel : ViewModel
    {
        private static ModOptions Options => ModOptions.Current;

        private static Brush Hex(string argb)
        {
            uint v = uint.Parse(argb.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
            return new SolidColorBrush(Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v));
        }

        public OptionsViewModel()
        {
            // (The map layers moved to the left strip's MAP flyout, Map/IntelLayers.)
            string[] names = { "Clock and alerts", "Display", "Battles", "Saves and log" };
            for (int i = 0; i < names.Length; i++)
            {
                int tab = i;
                Tabs.Add(new OptionTab { Name = names[i], Command = Command($"Options tab {names[i]}", () => Select(tab)) });
            }
            Select(0);

            // The table of events, grouped as Core/Sim/StandingOrders has them.
            foreach (var group in StandingOrders.Events.GroupBy(e => e.Group))
                EventGroups.Add(new EventGroup
                {
                    Title = group.Key,
                    Rows = group.Select(e => new EventRow
                    {
                        Key = e.Key, Name = e.Name, Detail = e.Detail, Pause = Cell(e.Pause), Stop = Cell(e.Stop),
                        ShowLastCommand = Command($"Last stops of {e.Name}", () => FilterKind(e.Key)),
                    }).ToList(),
                });
            foreach (StandingOrders.Preset preset in new[] { StandingOrders.Preset.FewInterruptions, StandingOrders.Preset.Standard, StandingOrders.Preset.HandsOn, StandingOrders.Preset.Custom })
                Presets.Add(new OptionChip
                {
                    Name = StandingOrders.Name(preset), Tip = StandingOrders.Tip(preset), IsOn = () => _preset == preset,
                    Command = Command($"Options preset {StandingOrders.Name(preset)}", () => ApplyPreset(preset)),
                });
            Matched();

            // How often the autosave comes.
            foreach (int hours in new[] { 3, 6, 12, 24 })
                AutosaveChips.Add(new OptionChip
                {
                    Name = hours == 24 ? "Daily" : $"{hours} h", Tip = hours == 24 ? "at the start of each campaign day" : $"every {hours} campaign hours",
                    IsOn = () => Options.AutosaveHours == hours, Command = Command($"Autosave every {hours} h", () => SetAutosaveHours(hours)),
                });

            // (0.22.1) The clock's speed when it runs again after a pause (GameClock.Track): "As it last ran", or a fixed one.
            Speeds.Add(SpeedChip(0, AsItLastRan));
            foreach (float speed in GameClock.Speeds)
                Speeds.Add(SpeedChip(speed, SpeedText(speed)));


            // Display.
            _pending = UiScale.Percent;
            foreach (UiScaling.PortraitSize size in new[] { UiScaling.PortraitSize.Normal, UiScaling.PortraitSize.Large })
                PortraitChips.Add(new OptionChip { Name = UiScaling.Name(size), IsOn = () => Options.PortraitSize == size, Command = Command($"Portraits {UiScaling.Name(size)}", () => LargePortraits = size == UiScaling.PortraitSize.Large) });
            foreach (UiScaling.LabelSize size in new[] { UiScaling.LabelSize.Small, UiScaling.LabelSize.Normal, UiScaling.LabelSize.Large })
                LabelChips.Add(new OptionChip { Name = UiScaling.Name(size), IsOn = () => Options.MapLabelSize == size, Command = Command($"Map labels {UiScaling.Name(size)}", () => LabelSize(size)) });

            // ((Rework O2) Battles: the side's EMCON default, Full / Off.)
            foreach (EmconMode mode in new[] { EmconMode.Full, EmconMode.Off })
                EmconChips.Add(new OptionChip
                {
                    Name = Core.Intel.Emcon.Name(mode), Tip = mode == EmconMode.Off ? EmconOffTip : EmconFullTip,
                    IsOn = () => CampaignSession.Sim?.State.EmconDefault == mode, Command = Command($"EMCON default {mode}", () => EmconDefault(mode)),
                });

            // ((Rework M1g-3b) The Last stops panel's filters: every kind, or one group of the table (a row's "last time" picks one kind).)
            LastFilters.Add(new OptionChip { Name = "All", Tip = "Every kind of stop", IsOn = () => _group == null && _kind == null, Command = Command("Last stops: all", () => FilterGroup(null)) });
            foreach (string group in StandingOrders.Events.Select(e => e.Group).Distinct())
                LastFilters.Add(new OptionChip
                {
                    Name = GroupName(group), Tip = $"Only the stops of the {GroupName(group).ToLowerInvariant()} events", IsOn = () => _group == group && _kind == null,
                    Command = Command($"Last stops: {group}", () => FilterGroup(group)),
                });
        }

        // ---- The tabs ----

        public List<OptionTab> Tabs { get; } = new List<OptionTab>();
        private int _tab;

        private void Select(int tab)
        {
            _tab = tab;
            for (int i = 0; i < Tabs.Count; i++)
                Tabs[i].On = i == tab;
            foreach (string name in new[] { nameof(ClockVisibility), nameof(DisplayVisibility), nameof(BattlesVisibility), nameof(SavesVisibility),
                         nameof(DefaultsTip) })
                OnChanged(name);
        }

        public Visibility ClockVisibility => _tab == 0 ? Visibility.Visible : Visibility.Collapsed;
        public string AwardScope => CampaignSession.Sim?.GuestView == true
            ? "This preference applies when you host or play solo. The host chooses which award windows appear in this campaign."
            : "Show a citation and pause for each medal. When off, the award goes straight to the Service Record.";
        public string SaveScope => CampaignSession.Sim?.GuestView == true
            ? "The host saves this campaign. Your autosave settings apply when you host or play solo."
            : "Keep the latest three scheduled autosaves. Battles also have their own checkpoints.";
        public string ClockScope => CampaignSession.Sim?.GuestView == true
            ? "The host controls pauses and speed in this session. Changes here apply when you host or play solo. Fast-forward is unavailable in co-op."
            : Core.Multiplayer.SharedRecovery.OwnsCampaign(CampaignSession.Sim)
                ? "Your pause rules apply to both players. While connected, speed is limited to ×100. Fast-forward settings apply only in solo play."
                : "Choose which events pause the clock or stop fast-forward. Faded boxes always apply. LAST shows the most recent occurrence.";
        public Visibility DisplayVisibility => _tab == 1 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BattlesVisibility => _tab == 2 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SavesVisibility => _tab == 3 ? Visibility.Visible : Visibility.Collapsed;

        // ---- The foot: Back and Defaults (the game's Options page's button row) ----

        // (CampaignUI.ToggleOptions sets it: the window closed.)
        internal Action Close;
        public ICommand BackCommand => _back ??= Command("Options: back", () => Close?.Invoke());
        // ((Rework M1g-3b) This tab's options as they first were (a new options file's: ModOptions' defaults; the Clock's are the Standard preset).)
        public ICommand DefaultsCommand => _defaults ??= Command("Options: defaults", Defaults);
        public string DefaultsTip => $"Puts the {Tabs[_tab].Name.ToLowerInvariant()} options back as they first were";
        private ICommand _back, _defaults;

        private void Defaults()
        {
            var first = new ModOptions();
            switch (_tab)
            {
                case 0:
                    ApplyPreset(StandingOrders.Preset.Standard);
                    Options.ResumeSpeed = first.ResumeSpeed;
                    foreach (OptionChip chip in Speeds)
                        chip.Update();
                    break;
                case 1:
                    UiScaleGameCommand.Execute(null);
                    LargePortraits = first.PortraitSize == UiScaling.PortraitSize.Large;
                    LabelSize(first.MapLabelSize);
                    ShowAwardWindows = first.ShowAwardWindows;
                    break;
                case 2:
                    AutoEndBattle = first.AutoEndBattle;
                    DisableFriendlyAi = first.DisableFriendlyAi;
                    AiTestBattles = first.AiTestBattles;
                    // ((Rework O2) And this campaign's EMCON default back to Full.)
                    EmconDefault(EmconMode.Full);
                    break;
                default:
                    DailyAutosave = first.DailyAutosave;
                    SetAutosaveHours(first.AutosaveHours);
                    VerboseLog = first.VerboseLog;
                    break;
            }
            Options.Save();
        }

        // ---- Clock and alerts ----

        public List<EventGroup> EventGroups { get; } = new List<EventGroup>();
        public List<OptionChip> Presets { get; } = new List<OptionChip>();
        private StandingOrders.Preset _preset;

        private SwitchCell Cell(StandingOrders.Cell cell) => new SwitchCell { Switch = cell.Switch, Always = cell.Always, Changed = Matched };

        // The preset the switches are now.
        private void Matched()
        {
            _preset = StandingOrders.Match(Options.Switches());
            foreach (OptionChip chip in Presets)
                chip.Update();
        }

        // A preset's switches, every cell told (Custom: nothing to apply).
        private void ApplyPreset(StandingOrders.Preset preset)
        {
            StandingOrders.Switches switches = StandingOrders.Of(preset);
            if (switches == null)
                return;
            Options.Apply(switches);
            Options.Save();
            foreach (EventRow row in EventGroups.SelectMany(g => g.Rows))
            {
                row.Pause.Update();
                row.Stop.Update();
            }
            Matched();
        }

        // The switches by name, as before (the table binds its cells; these stay for anything that reads them).
        private bool Change(ref bool field, bool value)
        {
            if (field == value)
                return false;
            field = value;
            Options.Save();
            return true;
        }

        public bool PauseOnAlerts { get => Options.PauseOnAlerts; set { if (Change(ref Options.PauseOnAlerts, value)) OnChanged(nameof(PauseOnAlerts)); } }
        // (0.22: a separate raid pause option.)
        public bool PauseOnRaids { get => Options.PauseOnRaids; set { if (Change(ref Options.PauseOnRaids, value)) OnChanged(nameof(PauseOnRaids)); } }
        public bool PauseOnAdmiralty { get => Options.PauseOnAdmiralty; set { if (Change(ref Options.PauseOnAdmiralty, value)) OnChanged(nameof(PauseOnAdmiralty)); } }
        public bool PauseOnBattles { get => Options.PauseOnBattles; set { if (Change(ref Options.PauseOnBattles, value)) OnChanged(nameof(PauseOnBattles)); } }
        public bool PauseOnSupply { get => Options.PauseOnSupply; set { if (Change(ref Options.PauseOnSupply, value)) OnChanged(nameof(PauseOnSupply)); } }
        public bool PauseOnFleet { get => Options.PauseOnFleet; set { if (Change(ref Options.PauseOnFleet, value)) OnChanged(nameof(PauseOnFleet)); } }
        public bool PauseOnAir { get => Options.PauseOnAir; set { if (Change(ref Options.PauseOnAir, value)) OnChanged(nameof(PauseOnAir)); } }
        // ((Rework E2)"Fast-forward stops": the top bar's FAST-FORWARD stops on those ticked, and always on the rest.)
        public bool StopOnImportantBattle { get => Options.StopOnImportantBattle; set { if (Change(ref Options.StopOnImportantBattle, value)) OnChanged(nameof(StopOnImportantBattle)); } }
        public bool StopOnAdmiralty { get => Options.StopOnAdmiralty; set { if (Change(ref Options.StopOnAdmiralty, value)) OnChanged(nameof(StopOnAdmiralty)); } }
        public bool StopOnBaseAttacked { get => Options.StopOnBaseAttacked; set { if (Change(ref Options.StopOnBaseAttacked, value)) OnChanged(nameof(StopOnBaseAttacked)); } }
        public bool StopOnRaids { get => Options.StopOnRaids; set { if (Change(ref Options.StopOnRaids, value)) OnChanged(nameof(StopOnRaids)); } }
        public bool StopOnAnyContact { get => Options.StopOnAnyContact; set { if (Change(ref Options.StopOnAnyContact, value)) OnChanged(nameof(StopOnAnyContact)); } }
        public bool StopOnConvoysAndLanes { get => Options.StopOnConvoysAndLanes; set { if (Change(ref Options.StopOnConvoysAndLanes, value)) OnChanged(nameof(StopOnConvoysAndLanes)); } }
        public bool StopOnGroups { get => Options.StopOnGroups; set { if (Change(ref Options.StopOnGroups, value)) OnChanged(nameof(StopOnGroups)); } }
        public bool StopOnDeliveries { get => Options.StopOnDeliveries; set { if (Change(ref Options.StopOnDeliveries, value)) OnChanged(nameof(StopOnDeliveries)); } }
        // ((Rework H4) The land fronts' two stops.)
        public bool StopOnFronts { get => Options.StopOnFronts; set { if (Change(ref Options.StopOnFronts, value)) OnChanged(nameof(StopOnFronts)); } }
        public bool StopOnBaseThreatened { get => Options.StopOnBaseThreatened; set { if (Change(ref Options.StopOnBaseThreatened, value)) OnChanged(nameof(StopOnBaseThreatened)); } }
        // ((Rework F1) A commander's mission done or impossible.)
        public bool StopOnCommanderNeedsOrders { get => Options.StopOnCommanderNeedsOrders; set { if (Change(ref Options.StopOnCommanderNeedsOrders, value)) OnChanged(nameof(StopOnCommanderNeedsOrders)); } }

        // (0.22.1) The clock's speed when it runs again after a pause (GameClock.Track): "As it last ran", or a fixed one; chips now.
        private const string AsItLastRan = "As it last ran";
        public List<OptionChip> Speeds { get; } = new List<OptionChip>();

        private OptionChip SpeedChip(float speed, string name) => new OptionChip
        {
            Name = name,
            Tip = speed <= 0 ? "Space or Play resumes the clock at the speed it last ran" : $"Space or Play resumes the clock at {name}, not at x1",
            IsOn = () => speed <= 0 ? !(Options.ResumeSpeed > 0 && GameClock.Speeds.Contains(Options.ResumeSpeed)) : Math.Abs(Options.ResumeSpeed - speed) < 0.001f,
            Command = Command($"Resume speed {name}", () =>
            {
                Options.ResumeSpeed = speed;
                Options.Save();
                foreach (OptionChip chip in Speeds)
                    chip.Update();
            }),
        };

        public string SelectedSpeed => Options.ResumeSpeed > 0 && GameClock.Speeds.Contains(Options.ResumeSpeed) ? SpeedText(Options.ResumeSpeed) : AsItLastRan;

        private static string SpeedText(float speed) => $"x{speed:0}";

        // ---- The Last stops ((Rework M1g-3b): Core/Sim/LastStops, kept in the campaign's state) ----

        public ObservableCollection<LastStopLine> LastStopLines { get; } = new ObservableCollection<LastStopLine>();
        public List<OptionChip> LastFilters { get; } = new List<OptionChip>();
        // Shown: one kind (a row's "last time" clicked), else one group, else every kind.
        private string _kind, _group;
        private string _shownStops;

        private static string GroupName(string group) => group == StandingOrders.Battle ? "Battle" : group == StandingOrders.Command ? "Command" : "Bases, supply and fronts";

        private void FilterGroup(string group)
        {
            _group = group;
            _kind = null;
            Filtered();
        }

        private void FilterKind(string kind)
        {
            _kind = _kind == kind ? null : kind;
            Filtered();
        }

        private void Filtered()
        {
            foreach (OptionChip chip in LastFilters)
                chip.Update();
            OnChanged(nameof(KindFilterText));
            OnChanged(nameof(KindFilterVisibility));
            _shownStops = null;
            LastStopsRefresh();
        }

        public string KindFilterText => _kind == null ? null : StandingOrders.Events.FirstOrDefault(e => e.Key == _kind)?.Name;
        public Visibility KindFilterVisibility => _kind != null ? Visibility.Visible : Visibility.Collapsed;
        public ICommand ClearKindCommand => _clearKind ??= Command("Last stops: every kind", () => FilterKind(_kind));
        private ICommand _clearKind;
        public Visibility NoStopsVisibility => LastStopLines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        public string NoStopsText => _kind != null || _group != null ? "None of these yet in this campaign." : "The clock hasn't stopped for anything yet in this campaign.";

        private bool Shown(string kind) =>
            _kind != null ? kind == _kind : _group == null || StandingOrders.Events.Any(e => e.Key == kind && e.Group == _group);

        // The table's "last time" cells and the panel's lines, again when the campaign's stops (or the day) changed.
        private void LastStopsRefresh()
        {
            CampaignState state = CampaignSession.Sim?.State;
            // ((M1g-3b) Keyed on LastStops.Revision, the campaign shown and its day.)
            string shown = state == null ? "" : $"{LastStops.Revision}|{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(state)}|{state.Now.Date:o}|{_kind}|{_group}";
            if (shown == _shownStops)
                return;
            _shownStops = shown;
            foreach (EventRow row in EventGroups.SelectMany(g => g.Rows))
            {
                ClockStop last = state == null ? null : LastStops.Last(state, row.Key);
                row.LastTime = state == null ? "never" : LastStops.Cell(state, row.Key);
                row.LastTip = last == null ? "It hasn't stopped the clock yet in this campaign"
                    : $"{LastStops.WhenWhere(state, last)}: {last.Text}\nClick: only these in the Last stops";
            }
            LastStopLines.Clear();
            if (state != null)
                foreach (ClockStop stop in LastStops.Newest(state, Shown))
                    LastStopLines.Add(new LastStopLine
                    {
                        When = LastStops.WhenWhere(state, stop),
                        Kind = LastStops.Name(stop.Kind),
                        How = LastStops.How(stop),
                        Text = stop.Text,
                    });
            OnChanged(nameof(NoStopsVisibility));
            OnChanged(nameof(NoStopsText));
        }

        // ---- How often the autosave comes ----

        public List<OptionChip> AutosaveChips { get; } = new List<OptionChip>();

        private void SetAutosaveHours(int hours)
        {
            Options.AutosaveHours = hours;
            Options.Save();
            foreach (OptionChip chip in AutosaveChips)
                chip.Update();
        }

        // ---- Display ----

        // The slider's value (75-150 %): the pending size, shown in the preview; applied as the slider is let go (the view's mouse up:
        // ApplyPending) or with Apply, never while it is dragged (the window would rescale under the mouse).
        private int _pending;
        public double PendingScale
        {
            get => _pending;
            set
            {
                int clamped = UiScaling.Clamp(value);
                if (clamped == _pending)
                    return;
                _pending = clamped;
                Pended();
            }
        }

        private void Pended()
        {
            foreach (string name in new[] { nameof(PendingScale), nameof(PendingText), nameof(PreviewWidth), nameof(PreviewHeight), nameof(PreviewTitle), nameof(ApplyVisibility), nameof(UiScaleTip) })
                OnChanged(name);
        }

        public string PendingText => $"{_pending} %";
        public string PreviewTitle => $"PREVIEW AT {_pending} %";
        // The preview card drawn at the pending size against the size now (the window around it is at the size now).
        public const double PreviewBaseWidth = 480, PreviewBaseHeight = 100;
        public double PreviewWidth => PreviewBaseWidth * _pending / Math.Max(1, UiScale.Percent);
        public double PreviewHeight => PreviewBaseHeight * _pending / Math.Max(1, UiScale.Percent);
        public Visibility ApplyVisibility => _pending != UiScale.Percent ? Visibility.Visible : Visibility.Collapsed;
        public int Least => UiScaling.Least;
        public int Most => UiScaling.Most;
        public int Step => UiScaling.Step;
        public string UiScaleText => $"{UiScale.Percent} %" + (UiScale.Following ? " (the game's)" : "");
        public string UiScaleTip => UiScale.Following ? $"Follows the game's own UI scale ({UiScale.GameScale * 100:0} %) until you move it."
            : $"Set by you; the game's own UI scale is {UiScale.GameScale * 100:0} %.";
        public ICommand ApplyScaleCommand => _applyScale ??= Command("Interface scale: apply", ApplyPending);
        public ICommand UiScaleGameCommand => _uiGame ??= Command("Interface scale: the game's", () =>
        {
            UiScale.Follow();
            _pending = UiScale.Percent;
            Pended();
            OnChanged(nameof(UiScaleText));
        });
        private ICommand _applyScale, _uiGame;

        // (The slider let go, or Apply.)
        internal void ApplyPending()
        {
            if (_pending == UiScale.Percent)
                return;
            UiScale.Set(_pending);
            Pended();
            OnChanged(nameof(UiScaleText));
        }

        public List<OptionChip> PortraitChips { get; } = new List<OptionChip>();
        public List<OptionChip> LabelChips { get; } = new List<OptionChip>();

        // Large portraits (the commander cards, the Career panel, the top bar's card), from the next time each opens.
        public bool LargePortraits
        {
            get => Options.PortraitSize == UiScaling.PortraitSize.Large;
            set
            {
                UiScaling.PortraitSize size = value ? UiScaling.PortraitSize.Large : UiScaling.PortraitSize.Normal;
                if (Options.PortraitSize == size)
                    return;
                Options.PortraitSize = size;
                Options.Save();
                OnChanged(nameof(LargePortraits));
                foreach (OptionChip chip in PortraitChips)
                    chip.Update();
                PortraitsChanged?.Invoke();
            }
        }
        internal Action PortraitsChanged;

        private void LabelSize(UiScaling.LabelSize size)
        {
            if (Options.MapLabelSize == size)
                return;
            Options.MapLabelSize = size;
            Options.Save();
            Map.MapLabels.Apply();
            foreach (OptionChip chip in LabelChips)
                chip.Update();
        }

        // ---- Battles ----

        // ((Rework O2: EMCON default Full, a side default in Options' standing orders and a per-group setting) The player's
        // side's EMCON default (CampaignState.EmconDefault: the campaign's, saved with it, not the options file's), for its groups left at Default
        // in their MISSION panel. Shown while a campaign is loaded. (P8 X, wording only: Full's "and enemy ESM hears them from half as far
        // again beyond" dropped, as no enemy ESM listens on the campaign map: Detection gives the AI's side no ESM set.)
        private const string EmconFullTip = "Your groups' radars on on the campaign map: they see as far as their radars reach. Battles choose their own emissions";
        private const string EmconOffTip = "Your groups' radars silent on the campaign map: they see by eyes, ESM and sonar only, unheard by enemy ESM. Battles, played or auto-resolved, choose their own emissions";
        public List<OptionChip> EmconChips { get; } = new List<OptionChip>();
        public Visibility EmconVisibility => CampaignSession.Sim != null ? Visibility.Visible : Visibility.Collapsed;
        private EmconMode? _emconShown;

        private void EmconDefault(EmconMode mode)
        {
            CampaignState state = CampaignSession.Sim?.State;
            if (state == null || state.EmconDefault == mode)
                return;
            if (state.Command?.HumanOnly == true && _emconShown != state.EmconDefault)
            {
                EmconShown();
                Game.Session.GameAlerts.Raise(Core.Multiplayer.MapOrders.SettingChanged);
                return;
            }
            // ((Tutorial lessons: Options never locked, an order reachable from it still refused) The default is an order
            // to his groups: refused while the lessons have not opened EMCON (the MISSION panel's own key), with their line.)
            if (Core.Sim.Lessons.Refused(state, Tutorial.LessonGates.Order("emcon:" + mode), "Changing the EMCON default") is string locked)
            {
                Game.Session.GameAlerts.Raise(locked);
                return;
            }
            if (CampaignSession.Sim.GuestView)
            {
                var error = CampaignSession.Sim.Decide(new Core.Multiplayer.Decision { Kind = "emcon-default", Count = (int)mode });
                if (error != null) Game.Session.GameAlerts.Raise(error);
                return;
            }
            state.EmconDefault = mode;
            EmconShown();
        }

        // (The chips lit anew when the default changed, here or with another campaign loaded: Refresh.)
        private void EmconShown()
        {
            EmconMode? now = CampaignSession.Sim?.State.EmconDefault;
            if (now == _emconShown)
                return;
            _emconShown = now;
            foreach (OptionChip chip in EmconChips)
                chip.Update();
            OnChanged(nameof(EmconVisibility));
        }

        public bool AutoEndBattle { get => Options.AutoEndBattle; set { if (Change(ref Options.AutoEndBattle, value)) OnChanged(nameof(AutoEndBattle)); } }
        // ((1.0.1 package 7, item 4) The Display tab's "Show award windows": Core/Sim/Awards.Quiet reads it.)
        public bool ShowAwardWindows { get => Options.ShowAwardWindows; set { if (Change(ref Options.ShowAwardWindows, value)) OnChanged(nameof(ShowAwardWindows)); } }
        // ((1.0.1 package 7, item 9) "Disable friendly AI in battle": Core/Sim/BattleSides.FriendlyAiOff reads it.)
        public bool DisableFriendlyAi { get => Options.DisableFriendlyAi; set { if (Change(ref Options.DisableFriendlyAi, value)) OnChanged(nameof(DisableFriendlyAi)); } }
        // ((Review TACTICAL-4) The battle AI's switch is gone from the Options (the developer file keeps the classic battle:
        // Game/Session/CampaignDriver.ClassicBattles).)
        // ((0.25.0, the battle AI's first test: a session's battles ran the classic AI, told in the log alone) The game members it can't run
        // without, missing with this game version (Game/GameFacts.BattleAiMissing): a warning on the Battles tab, its tooltip naming them; its
        // parts' missing members in the tooltip too.)
        private const string BattleAiAbout = "The battle AI: the enemy's surface groups close, stand off, shadow or withdraw by their odds and their navy's doctrine";
        public string BattleAiWarning => Game.GameFacts.BattleAiMissing.Count > 0 ? "Unavailable with this game version: every battle uses the classic AI (see the tooltip)" : null;
        public Visibility BattleAiWarningVisibility => BattleAiWarning != null ? Visibility.Visible : Visibility.Collapsed;
        public string BattleAiTip
        {
            get
            {
                var missing = Game.GameFacts.BattleAiMissing;
                var parts = Game.GameFacts.BattleAiPartsMissing;
                string tip = BattleAiAbout + ".";
                if (missing.Count > 0)
                    tip += $"\nUNAVAILABLE with this game version, every battle is the classic AI's: the game has no {string.Join(", ", missing)}.";
                if (parts.Count > 0)
                    tip += $"\nWith this game version the game's own AI keeps: {string.Join("; ", parts)}.";
                return tip;
            }
        }
        // (0.25, Battle AI overhaul, package G) The developer's Battle AI tests: on, a button beside it opens their list (CampaignUI sets
        // OpenAiTests).
        public bool AiTestBattles
        {
            get => Options.AiTestBattles;
            set
            {
                if (!Change(ref Options.AiTestBattles, value))
                    return;
                OnChanged(nameof(AiTestBattles));
                OnChanged(nameof(AiTestsVisibility));
            }
        }
        public Visibility AiTestsVisibility => Options.AiTestBattles && Game.Session.CampaignDriver.DevTools &&
            CampaignSession.Sim?.GuestView != true && !Core.Multiplayer.SharedRecovery.OwnsCampaign(CampaignSession.Sim) ? Visibility.Visible : Visibility.Collapsed;
        // (The tick, its hint and its button only with the developer tools (a Debug build), as F7 (CampaignDriver.DevTools).)
        public Visibility DevToolsVisibility => Game.Session.CampaignDriver.DevTools ? Visibility.Visible : Visibility.Collapsed;
        internal Action OpenAiTests;
        public ICommand OpenAiTestsCommand => _openAiTests ??= Command("Open the Battle AI tests", () => OpenAiTests?.Invoke());
        private ICommand _openAiTests;

        // ---- Saves and log ----

        public bool DailyAutosave { get => Options.DailyAutosave; set { if (Change(ref Options.DailyAutosave, value)) OnChanged(nameof(DailyAutosave)); } }
        // (0.22) The log's detail.
        public bool VerboseLog { get => Options.VerboseLog; set { if (Change(ref Options.VerboseLog, value)) OnChanged(nameof(VerboseLog)); } }

        // ((M1f-3b) The view's size held to the host: at a larger interface scale on a small screen it shrinks rather than scrolling
        // both ways (its pages scroll within it). ((Rework M1g-3b) The page a column of PageWidth as the game's menu page's, the map beside it
        // as wide as the host leaves.)
        public const double PageWidth = 640, ViewMostWidth = 1600, ViewMostHeight = 860;
        private double _viewWidth = ViewMostWidth, _viewHeight = ViewMostHeight;
        public double ViewWidth { get => _viewWidth; private set => Set(ref _viewWidth, value); }
        public double ViewHeight { get => _viewHeight; private set => Set(ref _viewHeight, value); }

        // ((Rework M1f-3) The game's own UI scale may move while the window is open: told only when the text changed; ((M1f-3b) while
        // the scale follows the game's, the slider follows it too.)
        private string _uiScaleShown;

        public override void Refresh()
        {
            ViewWidth = Math.Round(Math.Min(ViewMostWidth, Math.Max(900, (WindowService.HostSize().Width - 24) / UiScale.Factor)));
            ViewHeight = Math.Round(Math.Min(ViewMostHeight, Math.Max(500, WindowService.ContentMaxHeight())));
            LastStopsRefresh();
            EmconShown();
            string text = UiScaleText;
            if (text == _uiScaleShown)
                return;
            _uiScaleShown = text;
            if (UiScale.Following)
                _pending = UiScale.Percent;
            OnChanged(nameof(UiScaleText));
            OnChanged(nameof(UiScaleTip));
            Pended();
        }
    }
}
