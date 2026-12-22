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

        internal static TaskForce RenameGroup(CampaignState state, int id)
        {
            // Mover intentionally excludes ships in port. Never loosen navigation
            // eligibility to permit a name change.
            var group = state.TaskForces.FirstOrDefault(t => t.Id == id);
            return group != null && group.Ships.Count != 0 && CommandTree.DirectlyCommanded(state, group) &&
                Career.MayOrder(state, group) && (group.AtSea || state.IsPlayerSide(state.OwnerOf(group.PortId)))
                ? group : null;
        }

        public static string Expected(CampaignState s, Decision d)
        {
            var node = s.Command?.Node(d.Id);
            switch (d.Kind)
            {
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
                case "stance": return Stamp(node?.Steering?.Stance);
                case "call-me": return Stamp(node?.Steering?.CallMe);
                case "priority": return Stamp(node?.Steering?.Priorities);
                case "fleet-base": return Stamp(node?.HomePortId);
                case "sector": return Stamp(s.Command.Nodes.FirstOrDefault(n => n.MoverId == d.Id)?.SectorId);
                case "yard":
                    return Stamp(s.BuildOrders.Where(o => o.SideId == s.PlayerSideId && !o.Defence &&
                        (d.Place != null && o.YardId == d.Place || d.Key != null && o.FleetId == d.Key ||
                         d.Id > 0 && o.SquadronId == d.Id))
                        .Select(o => o.Id).OrderBy(id => id).ToArray());
                case "form": case "transfer": case "decommission": case "split":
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
