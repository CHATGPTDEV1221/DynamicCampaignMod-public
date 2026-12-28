using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Compare just the value the player edited. Position and clock changes must
    // never invalidate a base setting, a formation or a purchase.
    internal static class DecisionGuard
    {
        public const string Conflict = "Another commander changed this selection. Check the latest orders.";
        internal static string Stamp(object value) => MapLayers.Hash(GuestProjection.Pack(value));

        internal static string PriorityOrder(CommandNode node) =>
            Stamp(new { Id = node?.Id, Values = node?.Steering?.Priorities, Locked = node?.Locked.Contains(CommandRules.PrioritiesKey) });

        // A ship strike spends missiles without changing the group's mission or
        // waypoints. Check the firing ships and their land-attack rounds separately.
        internal static string StrikeTerms(CampaignSim sim, TaskForce group) => Stamp(new
        {
            group.Id,
            Magazines = group.Ships.SelectMany(h => h.Ammo
                .Where(a => a.Value > 0 && BaseStrikes.LandAttack(sim.Catalog.Weapon(a.Key)))
                .OrderBy(a => a.Key, System.StringComparer.Ordinal)
                .Select(a => new { h.Id, a.Key, a.Value }))
        });

        // The nearest qualifying coast can change while an orders menu is open,
        // even though the ship's own mission and inventory have not changed.
        internal static string HarbourTerms(string cell, Geo.GeoPoint beach) =>
            Stamp(new { Cell = cell, beach.Lat, beach.Lon, Cost = Invasions.HarbourPoints });

        internal static string HarbourTerms(CampaignSim sim, TaskForce group)
        {
            if (group.Mission?.Kind == MissionKind.SupplyHarbour && sim.Invasions.HarbourOf(group) != null)
                return null;
            var site = sim.Invasions.HarbourSite(group);
            return site.Cell == null ? null : HarbourTerms(site.Cell.Id, site.Beach);
        }

        internal static string ReliefTerms(ReliefStation station)
        {
            if (station == null) return null;
            var mission = GuestProjection.VisibleMission(station.Mission);
            return Stamp(new
            {
                station.Id, station.BaseId, station.SquadronId, station.CarrierHullId, station.UnitIni,
                station.LoadoutName, station.Count, Kind = mission?.Kind, TargetId = mission?.TargetId,
                Point = mission?.Point, AreaNm = mission?.AreaNm, Area = mission?.Area, SegmentId = mission?.SegmentId
            });
        }

        internal static string HomeTerms(CampaignState state, Squadron sq) => sq == null ? null : Stamp(new
        {
            sq.Id, sq.SideId, sq.BaseId, sq.LeftHullId, sq.ParentId,
            Destination = sq.LeftHullId == 0 ? state.Squadron(sq.ParentId)?.BaseId : null,
            Ready = sq.Airframes.Where(a => a.Status == AirframeStatus.Ready).Select(a => new { a.Id, a.UnitIni })
        });

        internal static TaskForce RenameGroup(CampaignState state, int id)
        {
            // Mover intentionally excludes ships in port. Never loosen navigation
            // eligibility to permit a name change.
            var group = state.TaskForces.FirstOrDefault(t => t.Id == id);
            return group != null && group.Ships.Count != 0 && CommandTree.DirectlyCommanded(state, group) &&
                Career.MayOrder(state, group) && (group.AtSea || state.IsPlayerSide(state.OwnerOf(group.PortId)))
                ? group : null;
        }

        internal static string Expected(CampaignSim sim, Decision d)
        {
            var s = sim.State;
            if (d.Kind == "defence" && d.Place != null && s.Base(d.Place) is Data.BaseDefinition place)
            {
                string site = sim.Invasions.PlaceKey(place);
                return Stamp(s.BuildOrders.Where(o => o.SideId == s.PlayerSideId && o.Defence && o.BaseId == site &&
                    o.UnitIni == d.Type).Select(o => o.Id).OrderBy(id => id).ToArray());
            }
            if (d.Kind == "rebase")
            {
                int? room = null;
                if (d.Key != null && d.Key.StartsWith("#", System.StringComparison.Ordinal))
                {
                    if (int.TryParse(d.Key.Substring(1), out int id) && sim.Deck.HullOf(id, out var carrier) is Hull deck &&
                        carrier.SideId == s.PlayerSideId && d.Type != null)
                        room = sim.Deck.Room(deck, d.Type);
                }
                else if (d.Key != null && s.Base(d.Key) is Data.BaseDefinition field && s.IsPlayerSide(s.OwnerOf(field.id)))
                    room = FieldLimits.Of(field, sim.Catalog) - FieldLimits.Count(FieldLimits.Based(s, s.PlayerSideId), field.id);
                return RebaseTerms(s, d, room);
            }
            if (d.Kind == "mission" && d.Key == "redraw") return PatrolEdit.Stamp(s.Mover(d.Id)?.Mission);
            if (d.Kind == "mission" && d.Key == "harbour" && s.Mover(d.Id) is TaskForce supply && s.IsPlayerSide(supply.SideId))
                return HarbourTerms(sim, supply);
            if (d.Kind == "mission" && d.Key is "seastrike" or "seastrike-site" or "seastrikerail" &&
                s.Mover(d.Id) is TaskForce shooter && s.IsPlayerSide(shooter.SideId))
                return StrikeTerms(sim, shooter);
            if (d.Kind is "refit" or "cancel-refit")
            {
                var group = s.TaskForces.FirstOrDefault(t => t.Id == d.Id && t.PortId == d.Place && t.SideId == s.PlayerSideId);
                var hull = group?.Ships.FirstOrDefault(h => h.Id == d.Target);
                if (hull == null) return null;
                var offer = d.Kind == "refit" ? sim.Refits.Quote(group, hull, d.Text, d.Fit) : null;
                return RefitTerms(sim.Refits, hull, d, offer);
            }
            if (d.Kind != "decommission") return Expected(s, d);
            if (d.Place == null || d.Items == null || d.Items.Length == 0 || d.Items.Distinct().Count() != d.Items.Length)
                return null;
            var ships = s.TaskForces.Where(t => t.PortId == d.Place && t.SideId == s.PlayerSideId)
                .SelectMany(t => t.Ships.Select(h => (Group: t, Ship: h))).ToDictionary(p => p.Ship.Id);
            if (d.Items.Any(id => !ships.ContainsKey(id))) return null;
            return Stamp(sim.Shipyards.QuoteDecommission(d.Items.Select(id => ships[id]).ToList()));
        }

        internal static string RefitKey(int hull) => "refit/" + hull;

        internal static string RebaseTerms(CampaignState s, Decision d, int? room) =>
            Stamp(new { d.Id, d.Target, d.Type, d.Key, Origin = s.Squadron(d.Id)?.BaseId, Room = room });

        // Arming progress is not a player edit. Deletion and absolute settings
        // must refer to the configuration the commander actually reviewed.
        internal static string AlertTerms(AlertLine line) => Stamp(line == null ? null : new
        {
            line.Id, line.BaseId, line.UnitIni, line.LoadoutName, line.Count, line.SendPerRaid, line.AutoIntercept
        });

        internal static string RefitTerms(Refits refits, Hull hull, Decision d, RefitOffer offer = null)
        {
            // Elapsed work is irrelevant until it changes the actual refund.
            if (d.Kind == "cancel-refit")
                return Stamp(new
                {
                    d.Id, d.Place, d.Target, hull.RefitGeneration, hull.RefitPort, hull.RefitTo,
                    hull.RefitFit, hull.RefitOrdered, hull.RefitPaid,
                    Held = hull.RefitHeld?.OrderBy(p => p.Key, System.StringComparer.Ordinal).ToArray(),
                    Refund = hull.RefitPaid > 0 && refits.Refundable(hull)
                });
            return Stamp(new
            {
                d.Id, d.Place, d.Target, hull.RefitGeneration, hull.RefitTo, hull.Loadout, hull.Fit,
                TargetFit = d.Fit, d.Text, Price = offer?.Points, Hours = offer?.Hours,
                Need = offer?.Need.OrderBy(p => p.Key, System.StringComparer.Ordinal).ToArray()
            });
        }

        public static string Expected(CampaignState s, Decision d)
        {
            var node = s.Command?.Node(d.Id);
            switch (d.Kind)
            {
                case "terms": return Stamp(new { s.WarWill.OffersMade, Current = s.WarWill.Offer?.Id });
                case "fly-home": return HomeTerms(s, s.Squadron(d.Id));
                case "stop-relief": return ReliefTerms(s.ReliefStations.FirstOrDefault(r => r.Id == d.Id));
                case "mission" when d.Key == "stoprelief":
                    return ReliefTerms(s.ReliefStations.FirstOrDefault(r => r.FlightId == d.Id || r.ReliefFlightId == d.Id));
                case "alert-line" when d.Text is "on" or "off" or "remove":
                    return AlertTerms(s.AlertLines.FirstOrDefault(l => l.Id == d.Id));
                case "alert":
                    return Stamp(s.AlertLines.Where(l => l.BaseId == d.Place && l.UnitIni == d.Type)
                        .Select(l => l.Id).OrderBy(id => id).ToArray());
                case "support":
                    return Stamp(new { d.Id, d.Target, Origin = s.Squadron(d.Id)?.BaseId,
                        Order = s.AdmiraltyOrders.FirstOrDefault(o => o.IsAirSupport && o.Status == OrderStatus.Active &&
                            o.SideId == s.PlayerSideId && o.SiteFrontId == d.Key)?.Id,
                        Assignments = s.FrontSupports.Where(f => f.SquadronId == d.Id && f.CarrierHullId == d.Target &&
                            f.UnitIni == d.Type).Select(f => f.Id).OrderBy(id => id).ToArray() });
                case "cancel-build":
                    var build = s.BuildOrders.FirstOrDefault(o => o.Id == d.Id && o.SideId == s.PlayerSideId);
                    return Stamp(build == null ? null : new { build.Id, build.UnitIni, build.YardId, build.Cost, build.Count, build.Ordered });
                case "let-steer": return Stamp(new { Steering = node?.Steering, Locked = node?.Locked });
                case "let-base" when d.Place != null:
                    s.SeaLanes.Limits.TryGetValue(d.Place, out var limits);
                    return Stamp(new { Priority = s.PriorityOf(d.Place), Limits = limits, Locked = BaseOrders.Locked(s, d.Place, d.Text) });
                case "trait":
                    var officer = s.Command.Staff.Person(d.Id);
                    return Stamp(officer == null ? null : new { officer.Id, officer.NodeId, officer.Assigned });
                case "call-off": case "more-time":
                    return Stamp(s.AdmiraltyOrders.Where(o => o.SideId == s.PlayerSideId && o.OperationId == d.Id)
                        .OrderBy(o => o.Id).Select(o => new { o.Id, o.Status, o.Deadline, o.MoreTimeGiven }).ToArray());
                case "supply-priority" when d.Place != null: return Stamp(s.PriorityOf(d.Place));
                case "supply-source" when d.Place != null:
                    s.SupplySources.TryGetValue(d.Place, out var source);
                    return Stamp(source);
                case "escort-level" when d.Key != null:
                    s.SeaLanes.Escorts.TryGetValue(d.Key, out var escort);
                    return Stamp(escort?.Level);
                case "rename": return Stamp(RenameGroup(s, d.Id)?.Name);
                case "emcon-default": return Stamp(s.EmconDefault);
                case "appoint": case "relieve": return Stamp(node?.PersonId);
                case "stance": return Stamp(new { Value = node?.Steering?.Stance, Locked = node?.Locked.Contains(CommandRules.StanceKey) });
                case "call-me": return Stamp(new { Value = node?.Steering?.CallMe, Locked = node?.Locked.Contains(CommandRules.CallMeKey) });
                case "priority": return PriorityOrder(node);
                case "fleet-base":
                    var fleet = node?.FleetId == null ? null : s.Definition.Fleet(node.FleetId);
                    if (fleet == null) return null;
                    s.FleetBaseChoices.TryGetValue(SupplyChain.Key(s.PlayerSideId, fleet), out string selected);
                    return Stamp(new { node.Id, node.FleetId, selected, Hub = SupplyChain.HubOf(s, s.PlayerSideId, fleet)?.id });
                case "sector": return Stamp(s.Command.NodeOf(d.Id)?.ParentId);
                case "yard":
                    return Stamp(s.BuildOrders.Where(o => o.SideId == s.PlayerSideId && !o.Defence &&
                        (d.Place != null && o.YardId == d.Place || d.Key != null && o.FleetId == d.Key ||
                         d.Id > 0 && o.SquadronId == d.Id))
                        .Select(o => o.Id).OrderBy(id => id).ToArray());
                case "form": case "transfer": case "split":
                    if (d.Items == null) return null;
                    var ids = new System.Collections.Generic.HashSet<int>(d.Items);
                    return Stamp(s.TaskForces.Where(t => t.SideId == s.PlayerSideId &&
                        (d.Kind == "transfer" && t.Id == d.Target || t.Ships.Any(h => ids.Contains(h.Id))))
                        .OrderBy(t => t.Id).Select(t => new { t.Id, t.PortId, Ships = t.Ships.Select(h => h.Id).ToArray() }).ToArray());
                case "deploy-station": case "deploy-lead": case "deploy-reset-formation":
                    return Stamp(Formation(s.Mover(d.Target) as TaskForce));
                default: return null; // Relative operations apply to the current value after validation.
            }
        }

        public static object Formation(TaskForce t) => t == null ? null : new
        {
            Hulls = t.Ships.Select(h => h.Id).ToArray(),
            Stations = t.Stations.OrderBy(p => p.Key).Select(p => new { p.Key, p.Value.Right, p.Value.Ahead }).ToArray()
        };
    }
}
