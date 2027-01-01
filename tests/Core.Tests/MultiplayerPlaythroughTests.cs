using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerPlaythroughTests
{
    internal const string Version = "1.0.5";

    internal sealed class World : IDisposable
    {
        internal readonly string Root = Path.Combine(Path.GetTempPath(), "shared-" + Guid.NewGuid().ToString("N"));
        internal readonly CampaignState A = TestWorld.NewSim().State, B = TestWorld.NewSim().State;
        internal World()
        {
            Directory.CreateDirectory(Path.Combine(Root, "multiplayer"));
        }

        internal CampaignSlots Slots(CampaignState state) => new CampaignSlots(Root, true, CampaignSlots.EnsureRun(state));
        internal List<SaveEntry> All() => new CampaignSlots(Root, true).All(null, null);

        internal SaveEntry Write(CampaignState state, string name, bool auto = false, bool before = false,
            bool exit = false, SaveEntry selected = null, string writer = Version, Action<string, string> write = null)
        {
            var slots = Slots(state);
            var entries = All();
            var h = new CampaignSave.Header
            {
                Name = name, ModVersion = writer, CampaignId = state.Definition.Id, PlayerSideId = state.PlayerSideId,
                CampaignTime = state.Now, SavedAt = state.Now, Autosave = auto,
                Note = before ? "battle" : exit ? CampaignSlots.ExitNote : null,
                Publication = CampaignSlots.NextPublication(entries, state.Now)
            };
            SaveList.FillRun(h, state);
            SaveEntry prior = null;
            var slot = auto ? slots.NextAuto(state.Now, before, CampaignSlots.Existing(entries, Version, state.Definition))
                : slots.Choose(entries, state.Definition, writer, name, exit, selected, out prior);
            string text = CampaignSave.Write(state, h), meta = CampaignSave.WriteHeader(h);
            if (before)
                SaveFolder.PublishCheckpoint(slots.Folder, slot, text, meta, write ?? File.WriteAllText,
                    (saved, info) => Assert.True(CampaignSave.Read(saved, state.Definition, out _, out _) != null &&
                        CampaignSave.ReadHeader(info).SharedRun == slots.Run, "checkpoint verified before rotation"));
            else SaveRevision.Write(slots.Folder, slot, prior, text, meta, write ?? File.WriteAllText);
            if (auto)
                foreach (var old in slots.Rotation(All(), null, 3, slot, writer, state.Definition))
                    SaveRevision.Delete(old);
            return All().Single(e => e.Slot == slot);
        }

        internal CampaignState Load(SaveEntry entry)
        {
            var state = CampaignSave.Read(SaveRevision.Read(entry), A.Definition, out var h, out string error);
            Assert.True(state != null && h.SharedRun == state.SharedRun && SharedRecovery.SameHeader(entry.Header, h), error ?? "reload");
            return state;
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    private static void Result(CampaignState state, int id) =>
        state.Reports.Add(new BattleReport { PlayerSideId = state.PlayerSideId, EngagementId = id, At = state.Now, AutoResolved = true });

    public static void ExitAndBattleRotationKeepOtherRunsWithIdenticalOrMissingSeeds()
    {
        foreach (int seed in new[] { 0, 792 })
        {
            using var w = new World();
            var a = w.A;
            var b = w.B;
            a.GroupSeed = b.GroupSeed = seed;
            w.Write(a, "Checkpoint", true, true);
            Result(a, 11);
            w.Write(a, "Result", true);
            var first = w.Write(a, CampaignSlots.ExitName, exit: true);
            var originals = Directory.GetFiles(first.Folder).ToDictionary(p => p, File.ReadAllBytes);
            var next = w.Write(b, CampaignSlots.ExitName, exit: true);
            Assert.True(originals.Count == 6 && first.Slot != next.Slot && first.Header.SharedRun != next.Header.SharedRun,
                "three original states and sidecars plus a separate exit slot");
            for (int battle = 1; battle <= 2; battle++)
            {
                b = w.Load(next);
                w.Write(b, "Checkpoint", true, true);
                Result(b, 20 + battle);
                w.Write(b, "Result", true);
                if (seed != 0)
                    for (int i = 0; i < 3; i++) w.Write(b, "Daily", true);
                next = w.Write(b, CampaignSlots.ExitName, exit: true);
                Assert.True(originals.All(file => File.ReadAllBytes(file.Key).SequenceEqual(file.Value)),
                    "neither rotation nor exit touched the first campaign");
            }
            var mine = w.Slots(b).Ordinary(null, null);
            Assert.True(mine.Count(e => e.Header.Note == CampaignSlots.ExitNote) == 1 &&
                mine.Count(e => e.Header.Autosave) == (seed == 0 ? 3 : 4) &&
                mine.Count(e => e.Header.Note == "battle") == 1, "the current run still rotates and keeps its last pre-battle save");
            var all = w.All();
            Assert.True(all.First().Slot == next.Slot && SaveList.Runs(all, a.Definition).Count == 2 &&
                w.Load(first).Reports.Single().EngagementId == 11 &&
                w.Load(next).Reports.Select(r => r.EngagementId).SequenceEqual(new[] { 21, 22 }),
                "two independent cold loads with folder-wide publication order");
            var one = w.Write(a, "Manual");
            var two = w.Write(b, "Manual");
            Assert.True(one.Slot != two.Slot && w.Load(one).SharedRun == a.SharedRun, "equal manual names across runs");
        }
    }

    public static void LegacyAndNewerFilesSurviveHostingAndForking()
    {
        using var w = new World();
        var a = w.A;
        var h = new CampaignSave.Header { Name = CampaignSlots.ExitName, CampaignId = a.Definition.Id,
            PlayerSideId = a.PlayerSideId, CampaignTime = a.Now, SavedAt = a.Now };
        string solo = CampaignSave.Write(a, h);
        Assert.True(!solo.Contains("SharedRun") && !CampaignSave.WriteHeader(h).Contains("SharedRun"), "solo layout");
        var legacy = Path.Combine(w.Root, "multiplayer", "old.json");
        File.WriteAllText(legacy, solo);
        var copy = w.Load(w.All().Single());
        var newer = w.Write(copy, CampaignSlots.ExitName, exit: true, writer: "1.0.7");
        byte[] bytes = File.ReadAllBytes(SaveRevision.PathOf(newer));
        var older = w.Write(copy, CampaignSlots.ExitName, exit: true);
        Assert.True(older.Slot != newer.Slot && File.ReadAllBytes(SaveRevision.PathOf(newer)).SequenceEqual(bytes),
            "downgrade does not replace the newer exit");
        MultiplayerSaveIdentityTests.Refused(() => w.Write(copy, CampaignSlots.ExitName, exit: true, writer: "1.0.7"));
        MultiplayerSaveIdentityTests.Refused(() => w.Write(copy, CampaignSlots.ExitName));
        string previous = copy.SharedRun;
        CampaignSlots.EnsureRun(copy, fork: true);
        for (int i = 0; i < 5; ++i) w.Write(copy, "Daily", true);
        Assert.True(w.Load(older).SharedRun == previous && copy.SharedRun != previous && File.ReadAllText(legacy) == solo,
            "fork, downgrade and rotation preserve the ambiguous original");
    }

    public static void DelayedWriterRetainsItsCapturedRun()
    {
        using var w = new World();
        var a = w.A;
        var b = w.B;
        var exit = w.Write(a, CampaignSlots.ExitName, exit: true);
        for (int i = 0; i < 3; ++i) w.Write(a, "Daily", true);
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var job = Task.Run(() => w.Write(b, "Daily", true, write: (path, data) =>
        {
            entered.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(15))) throw new IOException("writer stalled");
            File.WriteAllText(path, data);
        }));
        bool ready = entered.Wait(TimeSpan.FromSeconds(15));
        var active = w.Slots(a);
        resume.Set();
        var result = job.GetAwaiter().GetResult();
        Assert.True(ready && result.Header.SharedRun == b.SharedRun && active.Ordinary(null, null).Count == 4 &&
            w.Load(exit).SharedRun == a.SharedRun, "a delayed write cannot rotate the current session's saves");
    }
}
