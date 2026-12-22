using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Fleet Action plans depend on real enemy forces. Only send what the staff
    // actually displays. The host keeps the mapping for this connection alone.
    internal sealed class SharedPlanning
    {
        internal sealed class Choice
        {
            public string Handle, Name, Title, Briefing, Summary;
            public GeoPoint At;
            public double Nm, Radius, Standard, Hours;
            public int Offer, Points, Renown, Bonus, BonusRenown, Penalty;

            internal PlanTarget Target() => new PlanTarget { Key = Handle, Name = Name, At = At, Nm = Nm };

            internal PlanDraft Preview(Admiralty staff, string side)
            {
                var draft = new PlanDraft
                {
                    Template = OperationTemplate.FleetAction, Target = Target(),
                    Operation = new AdmiraltyOperation { SideId = side, Template = OperationTemplate.FleetAction,
                        Summary = Summary, BonusPoints = Bonus, BonusRenown = BonusRenown, PenaltyRenown = Penalty },
                    Phases = { new AdmiraltyOrder { Kind = OrderKind.FleetAction, SideId = side, Title = Title,
                        Briefing = Briefing, Area = At, AreaNm = Radius, DurationHours = Hours,
                        RewardPoints = Points, RewardRenown = Renown } },
                    Standard = { Standard }
                };
                staff.Estimate(draft);
                return draft;
            }
        }

        private readonly Dictionary<string, string> _handles = new();
        public List<Choice> Capture(CampaignSim sim)
        {
            var result = new List<Choice>();
            var staff = sim.Admiralty;
            void Add(string key, PlanDraft draft, int offer)
            {
                if (draft?.Phases.Count != 1) return;
                if (!_handles.TryGetValue(key, out string handle))
                    _handles[key] = handle = Guid.NewGuid().ToString("N");
                var phase = draft.Phases[0];
                result.Add(new Choice
                {
                    Handle = handle, Offer = offer, Name = draft.Target.Name, At = phase.Area, Nm = draft.Target.Nm,
                    Title = phase.Title, Briefing = phase.Briefing, Radius = phase.AreaNm, Hours = phase.DurationHours,
                    Standard = draft.Standard[0], Points = phase.RewardPoints, Renown = phase.RewardRenown,
                    Summary = draft.Operation.Summary, Bonus = draft.Operation.BonusPoints,
                    BonusRenown = draft.Operation.BonusRenown, Penalty = draft.Operation.PenaltyRenown
                });
            }
            foreach (var target in staff.PlanTargets(OperationTemplate.FleetAction))
                Add(target.Key, staff.Draft(OperationTemplate.FleetAction, target), 0);
            foreach (var op in sim.State.Operations.Where(o => o.SideId == sim.State.PlayerSideId &&
                o.Status == OrderStatus.Offered && o.Template == OperationTemplate.FleetAction))
                Add("staff/" + op.Id, staff.ChangeDraft(op), op.Id);
            if (_handles.Count > result.Count)
                foreach (var pair in _handles.ToArray())
                    if (!result.Any(c => c.Handle == pair.Value)) _handles.Remove(pair.Key);
            return result;
        }

        internal bool Matches(string key, string handle) =>
            key != null && _handles.TryGetValue(key, out var value) && value == handle;
    }
}
