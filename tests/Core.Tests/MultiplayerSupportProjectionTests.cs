using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Pair = MultiplayerJointOrdersTests.Pair;

internal static class MultiplayerSupportProjectionTests
{
    public static void AirOpsCanSelectAnActiveFrontAndRejectsAReplacedOrder()
    {
        var previous = FixedCatalog.ExtraLoadouts;
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim World() => LandOutcomeTests.Fresh("east_asia_1985", fixedCatalog: true).Sim;
            var host = World();
            var s = host.State;
            const string front = "korea", field = "tsuiki", type = "usaf_b-52g";
            var wing = s.Squadrons.First(q => q.SideId == s.PlayerSideId && q.Airframes.Any(a => a.UnitIni == type));
            wing.BaseId = field;
            foreach (var a in wing.Airframes) a.Status = AirframeStatus.Ready;
            var order = host.Admiralty.RaiseAirSupport(front).Order;
            Assert.True(order?.Status == OrderStatus.Active, "active support order");
            var pair = new Pair(host, World());
            var guest = pair.Guest;
            FrontChoice Choice(CampaignSim sim) => sim.Supports.Choices(s.PlayerSideId, s.Position(s.Base(field)),
                1200, 540, 1).Single(row => row.FrontId == front);
            Assert.True(guest.Supports.OrderOn(s.PlayerSideId, front)?.Id == order.Id &&
                Choice(host).Can && Choice(guest).Can && Choice(host).Order == Choice(guest).Order,
                "the guest can select the same front in Air Ops");

            MapRequest Assign() => pair.Decide(new Decision
            {
                Kind = "support", Id = wing.Id, Type = type, Key = front, Text = "StrikeHeavy", Count = 1, Callsign = "Support 1"
            });
            var pending = Assign();
            order.Status = OrderStatus.Cancelled;
            var replacement = host.Admiralty.RaiseAirSupport(front).Order;
            Assert.True(replacement != null && replacement.Id != order.Id, "a new order on the same front");
            pair.Refuse(new[] { pending }, DecisionGuard.Conflict, conflict: true, refresh: true);
            pair.Sync();
            pair.Accept(Assign());
            Assert.True(s.FrontSupports.Single().OrderId == replacement.Id &&
                guest.State.FrontSupports.Single().OrderId == replacement.Id, "only the newly reviewed order is assigned");

            // A front can become quiet without the guest's cached theatre changing.
            foreach (var theatre in host.Fronts.Battle.Theatres.Where(t => t.Key.Id == front))
                theatre.Divisions.RemoveAll(d => d.SideId != s.PlayerSideId);
            pair.Sync();
            Assert.True(!Choice(host).Can && !Choice(guest).Can &&
                guest.Admiralty.FoughtFronts().SetEquals(host.Admiralty.FoughtFronts()),
                "a quiet front is disabled before the next watch withdraws its order");
        }
        finally { FixedCatalog.ExtraLoadouts = previous; }
    }

    public static void AirfieldCreditExpiresOnBothSeatsWithoutSharingEnemyRunwayData()
    {
        var host = TestWorld.NewSim();
        var s = host.State;
        var field = s.Base("longtian");
        var window = BaseStrikes.Window(s, field);
        window.Weight = 252;
        s.RunwayDamagedUntil[field.id] = s.Now.AddHours(BaseStrikes.RunwayHours(window.Weight));
        var order = new AdmiraltyOrder
        {
            Id = s.NextId(), Kind = OrderKind.LandStrike, SideId = s.PlayerSideId, BaseId = field.id,
            Status = OrderStatus.Active, StrikeTarget = LandTargetKind.Airfield, Required = 24,
            StrikeCountedSince = window.Since, StrikeCounted = 252, StrikeWeight = 252, StrikeLanded = true,
            Issued = s.Now, Deadline = s.Now.AddDays(5), Area = s.Position(field)
        };
        s.AdmiraltyOrders.Add(order);
        var pair = new Pair(host);
        var guest = pair.Guest;
        void Check(bool enough)
        {
            var shown = guest.State.AdmiraltyOrders.Single(o => o.Id == order.Id);
            var preview = guest.Admiralty.StrikeVerdict(shown, 252, true, 0, 0);
            Assert.True(preview.Enough == enough && preview == host.Admiralty.StrikeVerdict(order, 252, true, 0, 0) &&
                host.Admiralty.ProgressOf(order) == guest.Admiralty.ProgressOf(shown), "same strike preview and progress");
            Assert.True(!guest.State.RunwayDamagedUntil.ContainsKey(field.id) && guest.State.StrikesTaken.Count == 0,
                "only the player's current order receives credit");
        }
        Check(true);
        s.Now = window.Since.AddHours(BaseStrikes.WindowHours - 1);
        pair.Sync();
        Check(true);
        s.Now = window.Since.AddHours(BaseStrikes.WindowHours);
        pair.Sync();
        Check(false);
        order.Optional = true;
        order.Status = OrderStatus.Failed;
        s.RunwayDamagedUntil[field.id] = s.Now.AddHours(12);
        pair.Sync();
        var past = guest.State.AdmiraltyOrders.Single(o => o.Id == order.Id);
        Assert.True(guest.Admiralty.StrikePhaseFailed(past) == host.Admiralty.StrikePhaseFailed(order) &&
            guest.Admiralty.SharedAirfields[order.Id].Credit == 0 && !guest.State.RunwayDamagedUntil.ContainsKey(field.id),
            "the completed phase shares the public explanation without private runway data or further credit");
        order.Status = OrderStatus.Cancelled;
        pair.Sync();
        Assert.True(guest.Admiralty.SharedAirfields.Count == 0, "closed orders retain no preview");
    }
}
