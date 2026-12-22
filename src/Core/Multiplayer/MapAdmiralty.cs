using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Copy the player's briefing data. Never copy the enemy's internal target IDs,
    // target hull lists, hidden operations or the simulation's planning state.
    internal sealed class MapAdmiralty
    {
        public List<AdmiraltyOrder> Orders = new List<AdmiraltyOrder>();
        public List<AdmiraltyOperation> Operations = new List<AdmiraltyOperation>();
        public List<SharedPlanning.Choice> Fleet = new List<SharedPlanning.Choice>();
        public int Done { get; set; }
        public int Failed { get; set; }
        public int Renown { get; set; }
        public DateTime NextRescue { get; set; }
        public DateTime NextPlanned { get; set; }
        public Dictionary<string, DateTime> PlanTypeNext { get; set; }

        public static string Capture(CampaignState state, List<SharedPlanning.Choice> fleet = null)
        {
            var friendly = new HashSet<int>(state.TaskForces.Where(t => state.IsPlayerSide(t.SideId)).Select(t => t.Id));
            var history = state.AdmiraltyPruned;
            return GuestProjection.Pack(new
            {
                Fleet = fleet?.Count > 0 ? fleet : null,
                Orders = state.AdmiraltyOrders.Where(o => state.IsPlayerSide(o.SideId)).Select(o => new
                {
                    o.Id, o.SideId, o.Title, o.Briefing, o.Kind, o.Status, o.Offered, o.OfferLapses, o.Issued, o.Deadline,
                    o.DurationHours, o.RewardPoints, o.RewardRenown, o.PenaltyRenown, o.Required, o.Progress, o.EscortHours,
                    o.OperationId, o.Phase, o.Optional, o.BaseId, o.Area, o.AreaNm, o.AreaEastNm, o.ThreatArea, o.ThreatNm,
                    TargetId = friendly.Contains(o.TargetId) ? o.TargetId : 0,
                    o.TargetShips, o.IntelSource, o.IntelReport, o.CourseDeg, o.SegmentId, o.OnLanes, o.HoldShips,
                    o.BeachLanded, o.TookPart, o.MoreTimeGiven, o.StrikeTarget, o.StrikeChip, o.StrikeChip2, o.StrikeResult,
                    o.StrikeWhy, o.StrikeWeight, o.StrikeCounted, o.StrikeCountedSince, o.StrikeLanded, o.SiteName, o.SiteType,
                    o.SiteBy, o.SiteEffect, o.SiteDid, o.SiteHolder, o.SiteBaseId, o.SiteRailId, o.SiteFrontOver, o.CoastCut,
                    o.AirDays, o.AirLost, o.AirMost, o.RescuePlace, o.RescueCrews, o.SealGroupId, o.SealRing,
                    o.SealBeach, o.SealWayOut, o.SealSiteAt, o.SealTeam, o.SealStoodOff, o.SealPart, o.SealBy,
                    o.TapHullId, o.PartOf, o.PartOfDetail, o.WarPlan, o.WarPlanKey
                }),
                Operations = state.Operations.Where(o => state.IsPlayerSide(o.SideId)).Select(o => new
                {
                    o.Id, o.SideId, o.Name, o.Summary, o.Template, o.Status, o.Offered, o.OfferLapses, o.Issued,
                    o.BonusPoints, o.BonusRenown, o.PenaltyRenown, o.Warning, o.Planned, o.Phases
                }),
                history.Done, history.Failed, history.Renown, state.NextRescue, state.NextPlanned, state.PlanTypeNext
            });
        }

        internal static MapAdmiralty Decode(CampaignState state, string data)
        {
            var book = GuestProjection.Unpack<MapAdmiralty>(data);
            if (book == null || book.PlanTypeNext == null || book.Orders.Count > 32768 || book.Operations.Count > 8192 ||
                book.Orders.Any(o => o == null || !state.IsPlayerSide(o.SideId) ||
                    !MapValidation.Finite(o.AreaNm) || !MapValidation.Coordinate(o.Area.Lat, o.Area.Lon)) ||
                book.Operations.Any(o => o == null || !state.IsPlayerSide(o.SideId)) ||
                book.Orders.Select(o => o.Id).Distinct().Count() != book.Orders.Count ||
                book.Operations.Select(o => o.Id).Distinct().Count() != book.Operations.Count)
                throw new InvalidDataException("Invalid Admiralty orders.");
            var phases = book.Orders.ToDictionary(o => o.Id, o => o.OperationId);
            foreach (var operation in book.Operations)
                if (operation.Phases.Count > 128 || operation.Phases.Distinct().Count() != operation.Phases.Count ||
                    operation.Phases.Any(id => !phases.TryGetValue(id, out int parent) || parent != operation.Id))
                    throw new InvalidDataException("Invalid operation phases.");
            return book;
        }

        internal static void Apply(CampaignState state, MapAdmiralty book, Sim.Admiralty staff)
        {
            state.AdmiraltyOrders.Clear();
            if (staff != null) staff.SharedFleet = book.Fleet ?? new List<SharedPlanning.Choice>();
            state.AdmiraltyOrders.AddRange(book.Orders);
            state.Operations.Clear();
            state.Operations.AddRange(book.Operations);
            state.AdmiraltyPruned = new AdmiraltyPruned { Done = book.Done, Failed = book.Failed, Renown = book.Renown };
            state.NextRescue = book.NextRescue;
            state.NextPlanned = book.NextPlanned;
            state.PlanTypeNext.Clear();
            foreach (var item in book.PlanTypeNext) state.PlanTypeNext.Add(item.Key, item.Value);
        }
    }
}
