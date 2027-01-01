using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Merge
{
    // A ship on the sorting panel: the Fleet's picture row (profile or its type's letters; Ref), its name; one line of what it is and its state, all
    // of it in the row's tooltip; "moves" when it changes group on Confirm; and the arrow that moves it to the other side.
    public sealed class MergeShip : FleetPictureRow
    {
        // ((Rework Q4.2: one line under the name) "CG · leader · damaged 12 % · fuel 72 % · ammo 80 %".)
        public string Line { get; internal set; }
        // Its name whole, its class and type, whether it leads, its state in full.
        public string Tip { get; internal set; }
        public string Tag { get; internal set; }
        public Visibility TagVisibility => string.IsNullOrEmpty(Tag) ? Visibility.Collapsed : Visibility.Visible;
        public string Arrow { get; internal set; }
        public string MoveTip { get; internal set; }
        public ICommand MoveCommand { get; internal set; }
    }

    // The sorting panel, centred over the map, the clock stopped while it is open: two of our groups met at sea to merge
    // (0.20: merging opens a panel to sort a split or merge everything; CampaignState.PendingMerge: the one
    // that sailed to join, From, on the left, the one it joined, Into, on the right), or one of our groups at sea split
    // (0.21, a task force split at sea: the group on the left, the new one, empty, on the right, its name
    // to give). Their ships side by side, each with an arrow moving it to the other side; nothing changes until Confirm
    // (0.21: the merge confirmed in the panel, which never closes by itself): a side may be emptied (that group
    // is then merged away), the panel stays open, the moves are tagged, Reset puts them back. Confirm applies them all
    // at once (Orders.Sort; a split: Orders.SplitAtSea) and closes; Cancel (or the X) leaves the groups as they were, the two
    // met sailing on with their own orders. Refusals are shown on the panel. Opened and closed by CampaignUI (ShowMerge,
    // ShowSplit). Bound by Merge.xaml. ((Rework Q4.2) Refresh runs 4 times a second, the clock held or not: it compares integer signatures of what
    // the draft rests on (the two groups' ships) and of everything shown (rounded as shown), allocates nothing, and makes the panel again only when
    // one moves. Its size is its design size (900 x 620), less what the host lacks: a lower or narrower room shrinks it, with no scroll round it.)
    public sealed class MergeViewModel : ViewModel
    {
        private readonly CampaignSim _sim;
        private readonly IFleetPictures _pictures;
        // The panel closes (with the group to select on the map then, or null).
        private readonly Action<TaskForce> _close;
        // The room a view has on this screen, in its own units (the host less the frame, at the interface scale).
        private readonly Func<(double Width, double Height)> _room;
        // The group split (a split), else null.
        private readonly TaskForce _splitting;
        // Where each ship is to be: left (From, or the group split), right (Into, or the new group).
        private readonly List<Hull> _left = new List<Hull>(), _right = new List<Hull>();
        // The real groups' ships when the draft was made (a change beneath it starts the sorting again), and each ship's place
        // then (left's first, then right's): a side's draft keeps that order, its own ships first, whatever went back and forth.
        private int _real;
        private bool _submitting;
        public bool CanEdit => !_submitting;
        internal Action<bool> EnableClose;
        private void Submitting(bool waiting)
        {
            if (!Set(ref _submitting, waiting, nameof(CanEdit))) return;
            OnChanged(nameof(CanConfirm));
            EnableClose?.Invoke(!waiting);
        }
        private readonly Dictionary<Hull, int> _order = new Dictionary<Hull, int>();
        // How many of `_order` were the left group's.
        private int LeftCount;
        // What the panel was last shown from (Shown).
        private int _shown;
        // A test's count of the panel made again.
        internal int Builds;

        internal readonly PendingMerge Merge;

        internal MergeViewModel(CampaignSim sim, PendingMerge merge, IFleetPictures pictures, Action<TaskForce> close, Func<(double Width, double Height)> room)
            : this(sim, pictures, close, room)
        {
            Merge = merge;
            Reset();
        }

        internal MergeViewModel(CampaignSim sim, TaskForce splitting, IFleetPictures pictures, Action<TaskForce> close, Func<(double Width, double Height)> room)
            : this(sim, pictures, close, room)
        {
            _splitting = splitting;
            Reset();
        }

        private MergeViewModel(CampaignSim sim, IFleetPictures pictures, Action<TaskForce> close, Func<(double Width, double Height)> room)
        {
            _sim = sim;
            _pictures = pictures;
            _close = close;
            _room = room;
            Fit();
            AllRightCommand = Command("All to the right", () => { if (!_submitting) { MoveAll(_left, _right); Message = ""; Show(); } });
            ResetCommand = Command("Reset the sorting", () => { if (!_submitting) { Reset(); Message = ""; } });
            ConfirmCommand = Command("Confirm the sorting", Confirm);
            CancelCommand = Command("Cancel the sorting", Cancel);
        }

        public bool Splitting => _splitting != null;
        internal TaskForce SplitGroup => _splitting;

        // The left group (the one that sailed to join, or the one split) and the right one (the one joined; none: a split).
        private TaskForce Left => Splitting ? _splitting : _sim.State.Mover(Merge.FromId) as TaskForce;
        private TaskForce Right => Splitting ? null : _sim.State.Mover(Merge.IntoId) as TaskForce;

        internal static TaskForce Remaining(CampaignState state, (int FromId, int IntoId) meeting, TaskForce selected)
        {
            if (selected == null || state.PendingMerge != null ||
                selected.Id != meeting.FromId && selected.Id != meeting.IntoId) return null;
            if (state.Mover(selected.Id) is TaskForce current) return current;
            int other = selected.Id == meeting.FromId ? meeting.IntoId : meeting.FromId;
            return state.Mover(other) is TaskForce survivor && state.IsPlayerSide(survivor.SideId) ? survivor : null;
        }

        private bool Alive(TaskForce taskForce) => taskForce != null && _sim.State.TaskForces.Contains(taskForce) && taskForce.Ships.Count > 0;

        // The window's design size, 900 x 620, less the window's strip (26).
        internal const double MostWidth = 900, MostHeight = 594;

        private double _viewWidth, _viewHeight;
        public double ViewWidth { get => _viewWidth; private set => Set(ref _viewWidth, value); }
        public double ViewHeight { get => _viewHeight; private set => Set(ref _viewHeight, value); }

        private void Fit()
        {
            var (width, height) = _room();
            ViewWidth = Math.Min(MostWidth, width);
            ViewHeight = Math.Min(MostHeight, height);
        }

        // The window's title (CampaignUI follows it: a group renamed).
        public string Title { get; private set; }
        public string Intro { get; private set; }
        public string IntroTip { get; private set; }
        public string LeftName { get; private set; }
        public string LeftSummary { get; private set; }
        public string RightName { get; private set; }
        public string RightSummary { get; private set; }
        public List<MergeShip> LeftShips { get; private set; } = new List<MergeShip>();
        public List<MergeShip> RightShips { get; private set; } = new List<MergeShip>();
        public string AllRightText { get; private set; }
        public string AllRightTip { get; private set; }
        public Visibility AllRightVisibility => Splitting ? Visibility.Collapsed : Visibility.Visible;
        public string ConfirmTip { get; private set; }
        private bool _mayConfirm;
        public bool CanConfirm => CanEdit && _mayConfirm;
        public string CancelTip => _sim.GuestView
            ? Splitting ? "Discard this draft. The host controls the clock." : "Ask the host to leave both groups unchanged."
            : "Leave the groups as they are and resume the campaign.";
        public Visibility NameVisibility => Splitting ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RightNameVisibility => Splitting ? Visibility.Collapsed : Visibility.Visible;

        // The new group's name (a split; empty: "Task Force n").
        private string _newName = "";
        public string NewName
        {
            get => _newName;
            set
            {
                if (_submitting) { OnChanged(nameof(NewName)); return; }
                if (Set(ref _newName, value ?? ""))
                    Show();
            }
        }

        private string _message;
        public string Message
        {
            get => _message;
            private set
            {
                if (Set(ref _message, value))
                    OnChanged(nameof(MessageVisibility));
            }
        }

        public Visibility MessageVisibility => string.IsNullOrEmpty(_message) ? Visibility.Collapsed : Visibility.Visible;

        public ICommand AllRightCommand { get; }
        public ICommand ResetCommand { get; }
        public ICommand ConfirmCommand { get; }
        public ICommand CancelCommand { get; }

        // Each tick (CampaignUI): the draft made again if the real groups changed beneath it (gone: CampaignUI closes), the panel shown again if
        // anything it shows moved.
        public override void Refresh()
        {
            Fit();
            if (_submitting) return;
            TaskForce left = Left, right = Right;
            if (!Alive(left) || (!Splitting && !Alive(right)))
                return;
            if (RealShips(left, right) != _real)
            {
                Reset();
                Message = "The groups changed meanwhile: the sorting starts again.";
            }
            else if (RebindDraft(left, right) || Shown(left, right) != _shown)
            {
                Show();
            }
        }

        // A verified refresh can replace every hull without altering the
        // two rosters. Keep the draft on the same ships and use current data.
        private bool RebindDraft(TaskForce left, TaskForce right)
        {
            if (!_sim.GuestView) return false;
            foreach (var hull in left.Ships)
                if (!_order.ContainsKey(hull)) return ReplaceDraftHulls(left, right);
            if (right != null)
                foreach (var hull in right.Ships)
                    if (!_order.ContainsKey(hull)) return ReplaceDraftHulls(left, right);
            return false;
        }

        private bool ReplaceDraftHulls(TaskForce left, TaskForce right)
        {
            var current = left.Ships.Concat(right == null ? Enumerable.Empty<Hull>() : right.Ships).ToDictionary(h => h.Id);
            if (current.Count != _order.Count || _order.Keys.Any(h => !current.ContainsKey(h.Id)))
            {
                Reset();
                Message = "The groups changed meanwhile: the sorting starts again.";
                return true;
            }
            for (int i = 0; i < _left.Count; i++) _left[i] = current[_left[i].Id];
            for (int i = 0; i < _right.Count; i++) _right[i] = current[_right[i].Id];
            _order.Clear();
            foreach (var ship in left.Ships) _order[ship] = _order.Count;
            if (right != null)
                foreach (var ship in right.Ships) _order[ship] = _order.Count;
            return true;
        }

        // The real groups' ships, in order.
        private static int RealShips(TaskForce left, TaskForce right)
        {
            int hash = 17;
            if (left != null)
                foreach (Hull ship in left.Ships)
                    hash = Signature.Mix(hash, ship.Id);
            hash = Signature.Mix(hash, -1);
            if (right != null)
                foreach (Hull ship in right.Ships)
                    hash = Signature.Mix(hash, ship.Id);
            return hash;
        }

        // Everything the panel shows of the real groups, rounded as it shows it.
        private int Shown(TaskForce left, TaskForce right)
        {
            int hash = Group(Signature.Mix(0, Signature.Minute(_sim.State.Now)), left);
            hash = Signature.Mix(hash, _sim.State.ReliefStations.Count);
            if (right != null)
                hash = Signature.Mix(Group(hash, right), GeoPoint.DistanceNm(left.Position, right.Position), 10);
            return hash;
        }

        private int Group(int hash, TaskForce group)
        {
            hash = Signature.Mix(Signature.Mix(hash, group.Name), group.Mission);
            hash = Signature.Mix(hash, _sim.State.Mover(group.Mission?.TargetId ?? 0)?.Name);
            hash = Signature.Mix(Signature.Mix(hash, Movement.SpeedOf(group), 1), Movement.HeldByWeather(group));
            foreach (Hull ship in group.Ships)
            {
                hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, ship.Name), ship.Fuel, 100), ship.Damage, 100);
                // (In any order, a magazine's value with its name: its level, made by LINQ, is only worked out when this moves.)
                int magazines = 0;
                foreach (KeyValuePair<string, int> magazine in ship.Ammo)
                    magazines = unchecked(magazines + magazine.Key.GetHashCode() * (2 * magazine.Value + 1));
                hash = Signature.Mix(Signature.Mix(hash, magazines), ship.Loadout);
            }
            return hash;
        }

        // The draft back to the groups as they are.
        private void Reset()
        {
            _left.Clear();
            _right.Clear();
            if (Alive(Left))
                _left.AddRange(Left.Ships);
            if (!Splitting && Alive(Right))
                _right.AddRange(Right.Ships);
            _order.Clear();
            LeftCount = _left.Count;
            foreach (Hull ship in _left.Concat(_right))
                _order[ship] = _order.Count;
            _real = RealShips(Left, Right);
            Show();
        }

        private void MoveAll(List<Hull> from, List<Hull> to)
        {
            to.AddRange(from);
            from.Clear();
            Order(to);
        }

        // A side's own ships first (its leader stays its leader), those moved to it after them, each in their former order.
        private void Order(List<Hull> side)
        {
            bool isLeft = side == _left;
            int count = _order.Count;
            int Key(Hull h) => ((_order[h] < LeftCount) == isLeft ? 0 : count) + _order[h];
            side.Sort((a, b) => Key(a).CompareTo(Key(b)));
        }

        // The panel shown from the draft.
        private void Show()
        {
            TaskForce left = Left, right = Right;
            if (!Alive(left) || (!Splitting && !Alive(right)))
                return;
            Builds++;
            string rightName = Splitting ? (string.IsNullOrWhiteSpace(NewName) ? "The new task force" : NewName.Trim()) : right.Name;
            Title = Splitting ? $"Split {left.Name}" : $"{left.Name} meets {right.Name}";
            Intro = Splitting ? "Move the new task force's ships to the right, name it if you wish; CONFIRM to apply."
                : $"{GeoPoint.DistanceNm(left.Position, right.Position):0.0} nm apart. Move ships between the two groups; CONFIRM to apply.";
            IntroTip = Splitting ? $"It forms where {left.Name} is, stopped and without orders. The clock stands still until you confirm or cancel."
                : "A group left without ships merges into the other. The clock stands still until you confirm or cancel.";
            if (Splitting && _sim.GuestView)
            {
                Intro = "Move ships to the right and name the new group. The host clock keeps its current setting.";
                IntroTip = $"Opening this panel does not pause time. The new group forms where {left.Name} is when the host accepts, stopped and without orders.";
            }
            LeftName = left.Name;
            LeftSummary = Summary(_left, left, Splitting ? "no mission" : "sailed to join");
            RightName = rightName;
            RightSummary = Summary(_right, right, Splitting ? "stopped, no orders" : "no mission");
            LeftShips = _left.Select(s => Row(s, _left, _right, rightName, "→")).ToList();
            RightShips = _right.Select(s => Row(s, _right, _left, left.Name, "←")).ToList();
            AllRightText = Splitting ? "" : $"All to {right.Name}";
            AllRightTip = Splitting ? "" : $"Every ship of {left.Name} to {right.Name}, which keeps its name, course and mission (then Confirm)";
            int changed = Changed();
            _mayConfirm = Splitting ? _left.Count > 0 && _right.Count > 0 : changed > 0;
            ConfirmTip = Splitting
                ? (_right.Count == 0 ? "Move at least one ship to the right" : _left.Count == 0 ? $"Keep at least one ship in {left.Name}" : $"{rightName} forms with {_right.Count} ship{(_right.Count == 1 ? "" : "s")}")
                : changed == 0 ? "Nothing moved yet: Cancel to sail on as you are" : Outcome(left, right);
            _shown = Shown(left, right);
            foreach (string name in new[] { nameof(Title), nameof(Intro), nameof(IntroTip), nameof(LeftName), nameof(LeftSummary), nameof(RightName), nameof(RightSummary),
                         nameof(LeftShips), nameof(RightShips), nameof(AllRightText), nameof(AllRightTip), nameof(AllRightVisibility),
                         nameof(CanConfirm), nameof(ConfirmTip), nameof(NameVisibility), nameof(RightNameVisibility) })
                OnChanged(name);
        }

        // How many ships change group on Confirm.
        private int Changed() =>
            Splitting ? _right.Count : _right.Count(s => Left.Ships.Contains(s)) + _left.Count(s => Right.Ships.Contains(s));

        // "CTG 70.1 merges into CVBG Midway", or "2 ships change group".
        private string Outcome(TaskForce left, TaskForce right) =>
            _left.Count == 0 ? $"{left.Name} merges into {right.Name}"
            : _right.Count == 0 ? $"{right.Name} merges into {left.Name}"
            : Changed() == 1 ? "1 ship changes group" : $"{Changed()} ships change group";

        // "3 ships (now 4) · 18 kn · following CTG 70.1" (`idle` with no mission; `real` null: the new group).
        private string Summary(List<Hull> ships, TaskForce real, string idle)
        {
            if (ships.Count == 0)
                return real == null ? "No ships yet" : "No ships left: merged into the other on Confirm";
            string count = $"{ships.Count} ship{(ships.Count == 1 ? "" : "s")}";
            if (real != null && real.Ships.Count != ships.Count)
                count += $" (now {real.Ships.Count})";
            return real == null ? $"{count} · {idle}" : $"{count} · {Movement.SpeedText(real)} · {_sim.Missions.Describe(real) ?? idle}";
        }

        private MergeShip Row(Hull ship, List<Hull> side, List<Hull> other, string otherName, string arrow)
        {
            var (abbreviation, type, className) = _pictures.TypeOf(ship.UnitIni);
            ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
            string kind = string.IsNullOrEmpty(type) ? className : $"{className} · {type}";
            string leader = side.IndexOf(ship) == 0 ? " · leader" : "";
            string fuel = spec.Nuclear ? "nuclear" : $"fuel {100 * ship.Fuel:0} %";
            double ammoLevel = spec.Unarmed ? 0 : 100 * _sim.Logistics.AmmoLevel(ship);
            string ammo = spec.Unarmed ? "unarmed" : $"ammunition {ammoLevel:0} %";
            string damage = ship.Damage < 0.005 ? "" : $"damaged {100 * ship.Damage:0} %";
            bool moved = side == _left ? !Left.Ships.Contains(ship) : Splitting || !Right.Ships.Contains(ship);
            string unit = ship.UnitIni;
            return new MergeShip
            {
                Name = ship.Name,
                Line = $"{(string.IsNullOrEmpty(abbreviation) ? className : abbreviation)}{leader}{(damage.Length > 0 ? " · " + damage : "")} · {fuel} · {(spec.Unarmed ? ammo : $"ammo {ammoLevel:0} %")}",
                Tip = $"{ship.Name}\n{kind}{leader}\n{char.ToUpperInvariant(fuel[0])}{fuel.Substring(1)} · {ammo}{(damage.Length > 0 ? " · " + damage : "")}",
                Placeholder = string.IsNullOrEmpty(abbreviation) ? "?" : abbreviation,
                Profile = _pictures.Profile(unit),
                ReferenceCommand = _pictures.HasReference(unit) ? Command("Unit reference", () => _pictures.OpenReference(unit)) : null,
                Tag = moved ? "moves" : "",
                Arrow = arrow,
                MoveTip = $"To {otherName}",
                MoveCommand = Command("Move a ship", () =>
                {
                    if (_submitting) return;
                    if (side.Remove(ship))
                    {
                        other.Add(ship);
                        Order(other);
                    }
                    Message = "";
                    Show();
                }),
            };
        }

        private void Confirm()
        {
            TaskForce left = Left, right = Right;
            if (!Alive(left) || (!Splitting && (!Alive(right) || _sim.State.PendingMerge != Merge)))
                return;
            if (_submitting) return;
            if (RealShips(left, right) != _real)
            {
                Refresh();
                return;
            }
            if (_sim.GuestView)
            {
                Submitting(true);
                int[] ordered = (Splitting ? _right : _left.Concat(_right)).Select(h => h.Id).ToArray();
                string refusal = _sim.Decide(new Core.Multiplayer.Decision
                {
                    Kind = Splitting ? "split" : "merge", Id = left.Id, Target = right?.Id ?? 0,
                    On = true, Index = _left.Count, Text = Splitting ? NewName : null,
                    Items = ordered
                }, error =>
                {
                    Submitting(false);
                    if (error != null) Message = error;
                    else if (Splitting)
                    {
                        // Use the exact submitted batch, not the first new group
                        // or the (possibly duplicated) name requested for it.
                        var made = _sim.State.TaskForces.FirstOrDefault(t => t.AtSea && t.Id != left.Id &&
                            _sim.State.IsPlayerSide(t.SideId) && t.Ships.Count == ordered.Length &&
                            t.Ships.All(h => ordered.Contains(h.Id)));
                        _close(made);
                    }
                    else _close(Alive(Right) ? Right : Alive(Left) ? Left : null);
                });
                if (refusal != null) Submitting(false);
                Message = refusal ?? "Sorting sent to the host.";
                return;
            }
            if (Splitting)
            {
                var (made, refused) = _sim.Orders.SplitAtSea(left, _right.Select(s => left.Ships.IndexOf(s)).ToList(), NewName);
                if (refused != null)
                {
                    Message = refused;
                    return;
                }
                _close(made);
                return;
            }
            string outcome = Outcome(left, right);
            // (All at once, Orders.Sort: a swap empties neither group half-way.)
            string failed = _sim.Orders.Sort(left, right, _left.ToList(), _right.ToList());
            if (failed != null)
            {
                Reset();
                Message = failed;
                return;
            }
            _sim.Orders.EndMerge();
            TaskForce kept = Alive(right) ? right : Alive(left) ? left : null;
            if (kept != null)
                _sim.State.Tell(kept.SideId, $"{left.Name} and {right.Name} sorted at sea: {outcome}.", MessageKind.Fleet, MessageLevel.Routine, kept.Position, kept.Id);
            _close(kept);
        }


        private void Cancel()
        {
            if (_submitting || !Splitting && _sim.State.PendingMerge != Merge) return;
            if (!Splitting)
            {
                if (_sim.GuestView)
                {
                    string error = _sim.Decide(new Core.Multiplayer.Decision { Kind = "merge", Id = Merge.FromId, Target = Merge.IntoId });
                    if (error != null)
                    {
                        Message = error;
                        return;
                    }
                }
                else _sim.Orders.EndMerge();
            }
            _close(null);
        }
    }
}
