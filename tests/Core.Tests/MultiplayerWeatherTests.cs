using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerWeatherTests
{
    // Use the real weather model. TestWorld.NewSim normally pins calm weather.
    private static CampaignSim World(int seed)
    {
        var catalog = new FixedCatalog();
        var state = StateFactory.Create(TestWorld.Campaign, catalog, new StartOptions { GroupSeed = seed });
        var sim = new CampaignSim(state, TestWorld.Nav, catalog);
        GuestProjection.UseDirectCommand(sim);
        return sim;
    }

    public static void ForecastAndWeatherEffectsMatchFromFirstPictureThroughRejoin()
    {
        foreach (int seed in new[] { 77, 0 })
        {
            var host = World(seed);
            host.State.Difficulty = seed == 0 ? Difficulty.Easy : Difficulty.Hard;
            var link = new CampaignLink(host, () => 0);
            var stream = new MapUpdates();
            var seat = new MapClient(() => 0);
            var guest = World(42);
            guest.GuestView = true;
            guest.RemoteSeat = seat;
            var projection = new GuestProjection();
            var point = new GeoPoint(27.5, 125);
            var localModel = WeatherModel.For(guest.State);
            guest.Weather.At(point);
            Assert.True(localModel.Seed != WeatherModel.SeedOf(host.State), "different local starting weather");

            void Sync(bool full)
            {
                var packet = stream.Publish(link.Capture("Map", true, 0), 0);
                Assert.True((packet.Previous == 0) == full, "expected update type");
                Assert.True(seat.Apply(MultiplayerLagTests.Transfer(packet, true, out _)), "verified campaign frame");
                projection.Apply(guest, seat.Frame);
                Assert.True(guest.State.GroupSeed == seed && guest.State.Difficulty == host.State.Difficulty &&
                    guest.State.Now == host.State.Now &&
                    guest.Weather.At(point).Equals(host.Weather.At(point)), "current weather including a prewarmed cache");
                var forecast = WeatherModel.For(guest.State);
                foreach (int hours in new[] { 0, 24, 48, 72 })
                {
                    var at = WeatherTimeline.HourOf(host.State.Now).AddHours(hours);
                    var expected = WeatherModel.For(host.State).Grid(host.State.Definition.bounds, 5, at);
                    var actual = forecast.Grid(guest.State.Definition.bounds, 5, at);
                    Assert.True(expected.Samples.Length > 0 && actual.Samples.SequenceEqual(expected.Samples),
                        "matching weather overlay at +" + hours);
                }
            }

            Sync(true);
            host.State.Now = host.State.Now.AddHours(1);
            Sync(false);
            guest.State.GroupSeed = 42;
            link.Refresh(stream, seat.RequestRefresh().SyncId);
            Sync(true);
            guest = World(seat.Frame.GroupSeed.Value);
            guest.GuestView = true;
            guest.RemoteSeat = seat = new MapClient(() => 0);
            projection = new GuestProjection();
            link = new CampaignLink(host, () => 0);
            stream = new MapUpdates();
            Sync(true);

            if (seed == 0) continue;
            var storm = WeatherModel.For(host.State).TropicalSeason("wpac", 1985).First(s => s.Track.Max(p => p.Vmax) >= 90);
            var peak = Array.IndexOf(storm.Track, storm.Track.OrderByDescending(p => p.Vmax).First());
            host.State.Now = storm.Born.AddHours(peak * WeatherModel.StepHours);
            var eye = storm.At(host.State.Now);
            point = GeoPoint.Offset(new GeoPoint(eye.Lat, eye.Lon), 0, eye.R * 1.2);
            Sync(false);
            var weather = guest.Weather.At(point);
            Assert.True(weather.Typhoon && WeatherRules.DeckClosed(weather) && WeatherRules.FieldClosed(weather),
                "the guest sees the same typhoon closure as the host");
        }
    }

    public static void InvalidSeedCannotChangeAnExistingCampaign()
    {
        var host = World(17);
        var guest = World(0);
        guest.GuestView = true;
        var link = new CampaignLink(host);
        var seat = new MapClient();
        var projection = new GuestProjection();
        var first = link.Capture("Map", true, 0);
        Assert.True(seat.Receive(first, true), "initial seed");
        projection.Apply(guest, first);
        foreach (int? invalid in new int?[] { null, 0, 18 })
        {
            var changed = link.Capture("Map", true, 0);
            changed.GroupSeed = invalid;
            changed.Points++;
            Assert.True(!seat.Receive(changed, true) && seat.Frozen && seat.Frame == first, "invalid seed refused");
            bool rejected = false;
            try { projection.Apply(guest, changed); }
            catch (InvalidDataException) { rejected = true; }
            Assert.True(rejected && guest.State.GroupSeed == 17 && projection.AppliedRevision == first.Revision &&
                guest.State.PointsOf(first.Side) == first.Points, "no partial application");
        }
        var message = new MapUpdates().Publish(link.Capture("Map", true, 0));
        message.Frame.GroupSeed = 91;
        Assert.True(MapUpdates.Rebuild(message, null) == null, "seed covered by full frame digest");
        var invalidDifficulty = link.Capture("Map", true, 0);
        invalidDifficulty.Difficulty = (Difficulty)99;
        Assert.True(!seat.Receive(invalidDifficulty, true) && seat.Frame == first, "unknown difficulty refused");
    }

    public static void RoutineGuestStatusIsQuietAndWarningsAreNotRepeated()
    {
        var seat = new MapClient();
        var link = new CampaignLink(World(77));
        Assert.True(seat.Receive(link.Capture("Map", true, 0), true) &&
            seat.TakeWarning(false, false) == null, "no paused banner");
        Assert.True(seat.Receive(link.Capture("Map", false, 30), false) &&
            seat.TakeWarning(false, false) == null, "no speed banner");
        Assert.True(seat.TakeWarning(false, true)?.Split("Ctrl+F6").Length == 2 &&
            seat.TakeWarning(false, true) == null, "one shortcut in a single connection alert");
        Assert.True(seat.TakeWarning(false, false) == null && seat.TakeWarning(false, true) != null, "warn on recurrence");
        seat.Pending.Feedback.Refused("Order changed");
        Assert.True(seat.TakeWarning(false, false) != null && seat.TakeWarning(false, false) == null &&
            seat.Pending.Feedback.Issues == 1, "review notice stays in the panel");
        seat.Pending.Feedback.Refused("Different order");
        Assert.True(seat.TakeWarning(false, false) != null && seat.TakeWarning(false, false) == null &&
            seat.Pending.Feedback.Issues == 2, "a different order receives one notice even before acknowledgement");
    }
}
