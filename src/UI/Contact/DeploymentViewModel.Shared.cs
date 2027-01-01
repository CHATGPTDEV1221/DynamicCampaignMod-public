using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using SeaPower;
using SeapowerUI;

namespace DynamicCampaignMod.UI.Contact
{
    public sealed partial class DeploymentViewModel
    {
        // Project the visible rows. Never serialize Engagement.Contacts, hidden patrols,
        // true enemy positions, the battle plan or the host's local mission file.
        internal sealed class Screen
        {
            public int Id;
            public DateTime At;
            public GeoPoint Point, His, Theirs;
            public double Ring, Ships, Air, Contact, Apart;
            public string Side, Other, Key, Title, Subtitle, Context, Conditions, OurName, EnemyName, Intro,
                EnemyHint, EnemyNote, JoinNote, FightNote, FightHint, CanJoinNote, CanJoinRule, Ashore, Help,
                AvoidText, AvoidTip, LeaveText, LeaveTip, Message, OutsideCommand;
            public bool Insertion, Avoid, CanAvoid, Leave, Commanders, HiddenSub;
            public Briefing Briefing;
            public List<Row> Groups, Enemies;
            public List<Field> Fields;

            public Engagement ContactFor(CampaignSim sim)
            {
                var e = new Engagement
                {
                    Id = Id, Point = Point, At = At, PlayerSideId = Side, EnemySideId = Other,
                    RingNm = Ring, HisAt = His, TheirShownAt = Theirs, ShipJoinNm = Ships,
                    AirJoinNm = Air, ApartNm = Apart, Insertion = Insertion ? new Insertion() : null,
                    Ranges = new ContactRanges(Contact, 0, 0, Ships, Air, "sea")
                };
                foreach (var row in Groups.Where(r => !r.CanChange))
                    if (sim.State.Mover(row.Id) is Mover mover) e.Contacts.Add(mover);
                if (HiddenSub) e.Contacts.Add(new TaskForce { SideId = Other, HiddenSub = true });
                return e;
            }
        }

        internal sealed class Row
        {
            public string Version;
            public int Id;
            public string Name, Nation, Profile, Distance, Summary, Status, Age, Tip, RingLine, Beside;
            public bool Unknown, Flight, Sub, CanJoin, Ticked, CanChange, Deploy, Dispersed, Yours;
            public GeoPoint At, Waypoint;
            public Dictionary<int, GeoPoint> Ships;
            public double Zone, Speed;
            public double? Course;
        }

        internal sealed class Field
        {
            public string Version;
            public int Squadron, Armed, Ready, Count, Most;
            public string Name, Summary, Unit, Loadout, Tip;
            public bool Reaches;
            public List<string> Loadouts;
            public Dictionary<string, int> Limits;
        }

        internal string SharedKey() => MapLayers.Hash(DeploymentKey());

        private static string GroupVersion(DeployGroup g) => DecisionGuard.Stamp(new
        {
            g.Ticked, g.Deploy, g.Dispersed, g.Position, g.Waypoint,
            Formation = DecisionGuard.Formation(g.Mover as TaskForce),
            Ships = g.Dispersed ? g.Ships.Select(s => s.Position).ToArray() : null
        });

        private static string AirVersion(AirfieldRow row) => DecisionGuard.Stamp(new
        {
            row.Squadron.Id, row.UnitIni, Armed = row.Armed?.Id, row.SelectedLoadout, row.SelectedCount, row.Ready, row.Most
        });
        internal string Share() => Share(out _);
        internal string Share(out string deployment, bool includeMessage = true)
        {
            deployment = SharedKey();
            var e = _engagement;
            var area = _sim.Battles.JoinArea(e);
            Row Display(DeployGroup g) => new Row
            {
                Version = g.IsEnemy ? null : GroupVersion(g),
                Id = g.IsEnemy ? 0 : g.Mover.Id, Name = g.Name, Nation = g.Unknown ? null : g.Mover.Nation,
                Profile = g.Unknown ? null : g.PictureUnit, Flight = g.Mover is Flight, Unknown = g.Unknown,
                Sub = !g.Unknown && g.VisualType == MapVisualType.Submarine,
                At = g.Position, Zone = g.ZoneNm, Waypoint = g.IsEnemy ? default : g.Waypoint,
                Course = g.CourseDeg, Speed = g.SpeedKnots, Summary = g.Summary, Status = g.Status,
                Distance = g.Distance, Age = g.Age, Tip = g.Tip, RingLine = g.RingLine, Beside = g.Beside,
                CanJoin = g.CanJoin, Ticked = g.Ticked, CanChange = g.CanChange, Deploy = g.Deploy,
                Dispersed = g.Dispersed, Yours = g.Yours,
                Ships = g.IsEnemy || !g.Dispersed ? null : g.Ships.ToDictionary(x => x.Hull.Id, x => x.Position)
            };
            return GuestProjection.Pack(new Screen
            {
                Id = e.Id, Key = deployment, Point = e.Point, At = e.At, Side = e.PlayerSideId, Other = e.EnemySideId,
                His = area.His, Theirs = area.Theirs, Ships = area.ShipsNm, Air = area.AircraftNm,
                Contact = e.Ranges.ContactNm, Ring = e.RingNm, Apart = e.ApartNm, HiddenSub = Battles.HiddenSub(e),
                Insertion = e.Insertion != null, Title = Title, Subtitle = Subtitle, Context = Context, Conditions = Conditions,
                OurName = OurName, EnemyName = EnemyName, Intro = Intro, EnemyHint = EnemyHint, EnemyNote = EnemyNote,
                JoinNote = JoinNote, FightNote = FightNote, FightHint = FightHint, CanJoinNote = CanJoinNote,
                CanJoinRule = _canJoinRule, Ashore = Ashore, Help = Help, Message = includeMessage ? Message : null, OutsideCommand = OutsideCommand,
                Avoid = AvoidVisibility == Visibility.Visible, CanAvoid = AvoidEnabled, AvoidText = AvoidText, AvoidTip = AvoidTip,
                Leave = LeaveVisibility == Visibility.Visible, LeaveText = LeaveText, LeaveTip = LeaveTip,
                Commanders = Commanders, Briefing = _briefing, Groups = Groups.Select(Display).ToList(),
                Enemies = Enemies.Select(Display).ToList(),
                Fields = Airfields.Select(a => new Field
                {
                    Version = AirVersion(a),
                    Limits = a.Loadouts.Distinct().ToDictionary(l => l, l => Math.Min(a.Ready, a.Armable(l))),
                    Squadron = a.Squadron.Id, Armed = a.Armed?.Id ?? 0, Unit = a.UnitIni, Name = a.Name, Summary = a.Summary,
                    Ready = a.Ready, Count = a.SelectedCount, Most = a.Most, Loadouts = a.Loadouts, Loadout = a.SelectedLoadout,
                    Tip = a.ArmingTip, Reaches = a.Reaches?.Invoke(a.SelectedLoadout) != false
                }).ToList()
            });
        }

        private readonly Screen _shared;
        private readonly long _displayedSync;
        internal string DisplayedKey => _shared?.Key;
        // A repair can replace the hull and squadron objects without changing
        // the serialized deployment. Map markers hold references to those hulls.
        internal bool NeedsRebind
        {
            get
            {
                if (_shared == null) return false;
                if (!SameView || _inheritedLocks && _sim.RemoteSeat?.Pending.EditingDeployment != true) return true;
                foreach (var group in Groups)
                {
                    if (group.Mover is not TaskForce force) continue;
                    if (force.Ships.Count != group.Ships.Count) return true;
                    for (int i = 0; i < force.Ships.Count; i++)
                        if (group.Ships[i].Hull != force.Ships[i]) return true;
                }
                return false;
            }
        }
        private bool _inheritedLocks;
        private readonly int _phase;
        private bool SameView => (_sim.RemoteSeat?.Frame?.PhaseId ?? 0) == _phase &&
            _displayedSync == (_sim.RemoteSeat?.VerifiedSync ?? 0);
        private bool _invalidDrag;
        private Decision _drag;

        // Don't take mouse capture away for another group's edit. Keep the
        // original version until release, even when the host moves it back.
        internal bool KeepGesture(Screen next)
        {
            if (_editingGroup == 0 || _shared == null || next == null || next.Id != _shared.Id) return false;
            var prior = _shared.Groups.FirstOrDefault(g => g.Id == _editingGroup);
            var row = next.Groups.FirstOrDefault(g => g.Id == _editingGroup);
            if (!SameView || prior?.Version == null || row?.Version != prior.Version || !row.Deploy)
            {
                _invalidDrag = true;
                Message = "This group changed. Release and check its new position.";
            }
            return true;
        }

        internal void ShowHint(string message)
        {
            if (_shared == null || _shared.Message == message) return;
            _shared.Message = message;
            if (!EditingDeployment) Message = message ?? "";
        }
        private int _editingGroup, _submitting;
        internal bool RefreshFromHost { get; private set; }
        internal bool EditingDeployment => _editingGroup != 0 || _drag != null || _submitting != 0 || RefreshFromHost;
        internal void BeginDrag(DeployGroup group)
        {
            _invalidDrag = false;
            _editingGroup = group.Mover.Id;
        }
        internal void CancelDrag()
        {
            _editingGroup = 0;
            if (_drag != null || _invalidDrag) RefreshFromHost = true;
            _invalidDrag = false;
            _drag = null;
        }

        internal void FinishDrag()
        {
            _editingGroup = 0;
            if (_invalidDrag || _shared != null && !SameView)
            {
                _drag = null;
                _invalidDrag = false;
                Message = "Deployment changed. Check the group before moving it again.";
                RefreshFromHost = true;
                return;
            }
            if (_drag == null) return;
            Send(_drag);
            _drag = null;
        }

        private void Send(Decision d)
        {
            if (!StillPending || _shared == null) return;
            if (!SameView && _sim.RemoteSeat?.Frame != null)
            {
                RefreshFromHost = true;
                Message = "The map was refreshed. Check deployment again.";
                return;
            }
            d.Id = _shared.Id;
            d.Key = _shared.Key;
            bool edit = d.Kind.StartsWith("deploy-", StringComparison.Ordinal);
            if (d.Kind == "deploy-air")
            {
                var row = Airfields.FirstOrDefault(f => f.SharedIndex == d.Index);
                if (row?.CanEdit != true) return;
                row.CanEdit = false;
                d.Expected = _shared.Fields.ElementAtOrDefault(d.Index)?.Version;
            }
            else if (edit)
            {
                var group = Groups.FirstOrDefault(g => g.Mover.Id == d.Target);
                if (group?.CanEdit != true) return;
                group.CanEdit = false;
                d.Expected = _shared.Groups.FirstOrDefault(g => g.Id == d.Target)?.Version;
            }
            else if (EditingDeployment || _sim.RemoteSeat?.Pending.EditingDeployment == true)
            {
                Message = "Wait for the host to confirm the previous change.";
                return;
            }
            _submitting++;
            Message = "Waiting for the host to confirm.";
            void Done(string error)
            {
                _submitting--;
                if (edit)
                {
                    // A rejected or snapped edit can leave the authoritative
                    // picture unchanged even though the local preview moved.
                    RefreshFromHost = true;
                }
                Message = error ?? (_submitting > 0 ? "Waiting for the host to confirm." : _shared.Message ?? "");
            }
            string refused = _sim.Decide(d, Done);
            if (refused != null) Done(refused);
        }

        internal DeploymentViewModel(CampaignSim sim, Engagement contact, Screen screen, IFleetPictures pictures,
            IPaperPictures paper, DeployLook ours, DeployLook enemy, Action<DeployGroup> show,
            Action<TaskForce> formation, Func<bool> refused)
        {
            _sim = sim;
            _engagement = contact;
            _shared = screen;
            _displayedSync = sim.RemoteSeat?.VerifiedSync ?? 0;
            _phase = sim.RemoteSeat?.Frame?.PhaseId ?? 0;
            _pictures = pictures;
            _show = show;
            _formation = formation;
            _refused = refused;
            _ourLook = ours;
            _enemyLook = enemy;
            Title = screen.Title;
            Subtitle = screen.Subtitle;
            Conditions = screen.Conditions;
            Context = screen.Context;
            OurName = screen.OurName;
            EnemyName = screen.EnemyName;
            Intro = screen.Intro;
            EnemyHint = screen.EnemyHint;
            EnemyNote = screen.EnemyNote;
            JoinNote = screen.JoinNote;
            FightNote = screen.FightNote;
            FightHint = screen.FightHint;
            CanJoinNote = screen.CanJoinNote;
            _canJoinRule = screen.CanJoinRule;
            _airJoinNm = screen.Air;
            Help = screen.Insertion ? "The host starts the insertion battle. Either commander can select Break off to leave the order open."
                : screen.Help?.Replace("6. PLAY BATTLE, or Auto-resolve to settle it without playing.",
                "6. The host starts tactical battles. Either commander can request auto-resolve.");
            Ashore = screen.Ashore;
            Message = screen.Message ?? "";
            OutsideCommand = screen.OutsideCommand;
            Commanders = screen.Commanders;
            LeaveVisibility = screen.Leave ? Visibility.Visible : Visibility.Collapsed;
            LeaveText = screen.LeaveText;
            LeaveTip = screen.LeaveTip;
            AvoidText = screen.AvoidText;
            AvoidTip = screen.AvoidTip;
            AvoidEnabled = screen.CanAvoid;
            _briefing = screen.Briefing;
            if (_briefing != null)
                Paper = PaperViewModel.OnPaper(_briefing, PaperViewModel.NavyIdOf(sim.State, screen.Side), paper, out _);
            foreach (var row in screen.Groups)
            {
                Mover mover = sim.State.Mover(row.Id);
                if (mover == null || !sim.State.IsPlayerSide(mover.SideId)) continue;
                var g = OurRow(mover, row.CanJoin, 0, row.Ticked);
                g.CanChange = row.CanChange;
                g.Position = row.At;
                g.Waypoint = row.Waypoint;
                g.ZoneNm = row.Zone;
                g.RingLine = row.RingLine;
                g.Distance = row.Distance;
                g.Summary = row.Summary;
                g.Yours = row.Yours;
                g.Beside = row.Beside;
                g.Changed = null;
                g.Deploy = row.Deploy;
                g.ShowTicked(row.Ticked);
                if (row.Dispersed && g.Disposition != null)
                {
                    g.Dispersed = true;
                    g.Disposition[0].On = false;
                    g.Disposition[1].On = true;
                    foreach (var ship in g.Ships)
                        if (row.Ships != null && row.Ships.TryGetValue(ship.Hull.Id, out var point)) ship.Position = point;
                }
                g.CanEdit = sim.RemoteSeat?.Pending.Blocked(Decision.DeploymentKey(screen.Id, row.Id)) != true;
                _inheritedLocks |= !g.CanEdit;
                g.Changed = () => Send(new Decision { Kind = "deploy-group", Target = row.Id, On = g.Deploy });
                g.TickChanged = (group, tick) => Send(new Decision { Kind = "deploy-join", Target = row.Id, On = tick });
                Groups.Add(g);
                (g.CanJoin ? JoinGroups : FightGroups).Add(g);
            }
            foreach (var row in screen.Enemies)
            {
                Mover marker = row.Flight ? new Flight() : new TaskForce();
                marker.Position = row.At;
                marker.SideId = screen.Other;
                marker.Name = row.Name;
                var g = Group(marker, enemy);
                g.IsEnemy = true;
                g.VisualType = row.Flight ? MapVisualType.Air : row.Sub ? MapVisualType.Submarine : MapVisualType.Surface;
                g.Unknown = row.Unknown;
                g.ZoneNm = row.Zone;
                g.CourseDeg = row.Course;
                g.SpeedKnots = row.Speed;
                g.Summary = row.Summary;
                g.Tip = row.Tip;
                g.Age = row.Age;
                g.Status = row.Status;
                g.Distance = row.Distance;
                if (!row.Unknown)
                {
                    g.Flag = pictures.Flag(row.Nation);
                    Picture(g, row.Profile);
                }
                Enemies.Add(g);
            }
            var nation = screen.Groups.Where(g => g.Nation != null).GroupBy(g => g.Nation).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key
                ?? sim.State.Definition.Side(screen.Side)?.nations?.FirstOrDefault();
            OurFlag = nation == null ? null : pictures.Flag(nation);
            var other = sim.State.Definition.Side(screen.Other)?.nations?.FirstOrDefault();
            EnemyFlag = other == null ? null : pictures.Flag(other);
            for (int i = 0; i < screen.Fields.Count; ++i)
            {
                var item = screen.Fields[i];
                var sq = sim.State.Squadron(item.Squadron);
                if (sq == null) continue;
                var row = new AirfieldRow
                {
                    Squadron = sq, UnitIni = item.Unit, Name = item.Name, Summary = item.Summary,
                    Armed = sim.State.PendingFlights.FirstOrDefault(p => p.Id == item.Armed),
                    Loadouts = item.Loadouts, Ready = item.Ready, Reaches = _ => item.Reaches,
                    Armable = l => l != null && item.Limits?.TryGetValue(l, out int limit) == true ? limit : item.Most,
                    Lacking = _ => item.Tip
                };
                Stepper(row);
                row.SelectedLoadout = item.Loadout;
                row.SelectedCount = item.Count;
                int index = row.SharedIndex = i;
                row.CanEdit = sim.RemoteSeat?.Pending.Blocked(Decision.DeploymentKey(screen.Id, sq.Id, index)) != true;
                _inheritedLocks |= !row.CanEdit;
                row.Changed = a => Send(new Decision { Kind = "deploy-air", Index = index, Target = sq.Id,
                    Type = item.Unit, Text = a.SelectedLoadout, Count = a.SelectedCount });
                Airfields.Add(row);
            }
            Tabs.Chosen = RefreshDeploymentButtons;
            DeployCommand = Command("Deploy", () => Tabs.Choose(DeployTab));
            PlayCommand = Command("Host starts battle", () => Message = CampaignDecisions.HostLaunchOnly);
            AutoResolveCommand = Command("Auto-resolve", () =>
            {
                if (screen.Insertion) { Message = Help; return; }
                Send(new Decision { Kind = "odds" });
            });
            LeaveCommand = Command("Leave to commander", () => Send(new Decision { Kind = "leave" }));
            AvoidCommand = Command("Avoid", () => Send(new Decision { Kind = "avoid" }));
            UpdateSummary();
        }

        internal string ApplyDecision(Decision d)
        {
            const string stale = "Deployment changed. Check the latest positions.";
            if (_sim.GuestView || !StillPending || DecisionBlocked || d.Id != _engagement.Id || _refused?.Invoke() == true) return stale;
            if (d.Kind == "play") return CampaignDecisions.HostLaunchOnly;
            if (_editingGroup != 0 && (d.Target == _editingGroup || d.Kind is "odds" or "avoid" or "leave"))
                return stale;
            if (d.Kind is "odds" or "avoid" or "leave")
            {
                if (d.Key != SharedKey()) return stale;
                if (d.Kind == "odds" && _engagement.Insertion == null)
                {
                    if (!CheckDeployment()) return Message;
                    AutoResolveBattle();
                }
                else if (d.Kind == "avoid" && AvoidVisibility == Visibility.Visible && AvoidEnabled) AvoidCommand.Execute(null);
                else if (d.Kind == "leave" && LeaveVisibility == Visibility.Visible) LeaveCommand.Execute(null);
                else return stale;
                return null;
            }
            if (d.Kind == "deploy-air")
            {
                if (d.Index < 0 || d.Index >= Airfields.Count) return stale;
                var a = Airfields[d.Index];
                if (d.Expected != AirVersion(a)) return stale;
                if (a.Squadron.Id != d.Target || a.UnitIni != d.Type || d.Count < 0 || d.Count > a.Ready ||
                    d.Text == null || !a.Loadouts.Contains(d.Text) || d.Count > a.Armable(d.Text)) return stale;
                a.SelectedLoadout = d.Text;
                a.SelectedCount = d.Count;
                return null;
            }
            var group = Groups.FirstOrDefault(g => g.Mover.Id == d.Target);
            if (group == null || !d.ValidPoint) return stale;
            if (d.Kind is "deploy-lead" or "deploy-station" or "deploy-reset-formation")
            {
                if (d.Expected != DecisionGuard.Expected(_sim.State, d)) return stale;
            }
            else if (d.Expected != GroupVersion(group)) return stale;
            if (Battles.DeployLocked(_engagement) && d.Kind is "deploy-position" or "deploy-ship") return stale;
            var point = new GeoPoint(d.Lat, d.Lon);
            switch (d.Kind)
            {
                case "deploy-join" when group.CanJoin:
                    group.Ticked = d.On;
                    if (group.Ticked != d.On) return "This group must stay with the aircraft or carrier it supports.";
                    break;
                case "deploy-group" when group.CanChange && !Ringed: group.Deploy = d.On; break;
                case "deploy-spread" when group.Disposition != null: SetDispersed(group, d.On); break;
                case "deploy-reset-formation" when group.Mover is TaskForce reset:
                    _sim.Orders.ResetFormation(reset);
                    break;
                case "deploy-lead":
                case "deploy-station":
                    if (!(group.Mover is TaskForce task)) return stale;
                    var hull = task.Ships.FirstOrDefault(h => h.Id == d.Index);
                    if (hull == null || hull == task.Ships[0]) return stale;
                    if (d.Kind == "deploy-lead") _sim.Orders.SetLeader(task, hull);
                    else if (Math.Abs(d.Lat) <= Formations.MaxNm && Math.Abs(d.Lon) <= Formations.MaxNm)
                        _sim.Orders.SetStation(task, hull, new Core.State.Station { Right = d.Lat, Ahead = d.Lon });
                    else return stale;
                    break;
                case "deploy-position" when group.Deploy: MoveGroup(group, point); break;
                case "deploy-heading" when group.Deploy: MoveWaypoint(group, point); break;
                case "deploy-ship" when group.Deploy && group.Dispersed:
                    var ship = group.Ships.FirstOrDefault(s => s.Hull.Id == d.Index);
                    if (ship == null) return stale;
                    MoveShip(group, ship, point);
                    break;
                default: return stale;
            }
            return null;
        }
    }
}
