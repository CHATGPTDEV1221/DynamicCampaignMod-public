using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;
using UnityEngine;
using Entry = DynamicCampaignMod.Core.State.SaveEntry;

namespace DynamicCampaignMod.Game.Session
{
    // Saved campaigns (0.17: named slots from the Escape menu, autosaves, Continue on the start screen): each in the
    // game's user folder, DynamicCampaignMod/saves/<campaign>/, as <slot>.json (the header and the state, Core/State/
    // CampaignSave) and <slot>.meta.json (its header again, for the list without reading every state). Slots:
    // Core/State/SaveSlots (a name saved again replaces its save; two names never share a file). Written to a temporary file
    // first, then moved over the old one, so a failed save never breaks the slot it replaces; the state first, its header's
    // file after, and that file is only a cache: one missing or older than its state is made again from the state's own
    // header (0.22: a failure between the two left a list entry that wasn't its save). Autosaves: at 00:00Z every day and
    // before and (0.25) after every battle, the newest KeptAutosaves kept and the newest before a battle too. An autosave's
    // state is turned into text on the game's thread (the state can't change under it there); only its files are written off
    // the game's main thread (0.22: the daily one stalled a frame); the periodic ones at most one in MinAutosaveGapSeconds of real
    // time. Saving never throws (an autosave must not stop a battle): what went wrong comes back as a sentence.
    internal static class Saves
    {
        public const int KeptAutosaves = 3;
        // Save & Exit's save: one slot, replaced each time.
        public const string OnLeavingName = "Saved on leaving";
        private const string MetaSuffix = SaveFolder.MetaSuffix, StateSuffix = SaveFolder.StateSuffix;

        // One writer and reader of the save folders at a time (autosaves are written in the background).
        private static readonly object Disk = new object();
        private static Task _writing = Task.CompletedTask;

        // Found once, on the game's thread (0.22: Unity's persistentDataPath throws on any other, and an autosave's pruning
        // ran on the background writer: autosaves were never pruned). Every Save resolves its folder before writing, so the
        // background writer only ever sees it found. One folder for every build (a Debug build is the same mod).
        private static string _root;
        private static string Root => _root ?? (_root = Path.Combine(Application.persistentDataPath, "DynamicCampaignMod", "saves"));

        // ((Rework M1d: any PNG or JPG put in a My portraits folder next to the saves) Beside the saves' folder; the game's
        // thread only, as Root.
        public static string MyPortraits => Path.Combine(Application.persistentDataPath, "DynamicCampaignMod", Core.Sim.PlayerCommander.MyPortraitsFolder);

        // ((1.0.1 package 7, item 6) The pictures in My portraits the commanders may show (Core/Sim/CommanderView.MinePictures): their file names,
        // sorted, as the setup screen lists them (the first MyPicturesMost, none over UI/Start/MyPortraits.MaxBytes); none when the folder can't be
        // read. (Read once a campaign is started or loaded (Reset), and again only when a commander's kept picture is not
        // in the list (MyPictureMissing), once for each such picture: never on the clock, never per frame.)
        private static List<string> _myPictures;
        private static readonly HashSet<string> MyPicturesMissing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public const int MyPicturesMost = 40;

        public static IReadOnlyList<string> MyPictureNames() => _myPictures ?? ScanMyPictures();

        // (Core/Sim/CommanderView.MinePictureMissing) A commander's kept picture not in the list: the folder read again, once for that picture.
        public static void MyPictureMissing(string name)
        {
            if (name != null && MyPicturesMissing.Add(name))
                ScanMyPictures();
        }

        private static IReadOnlyList<string> ScanMyPictures()
        {
            try
            {
                string folder = MyPortraits;
                _myPictures = !Directory.Exists(folder) ? new List<string>()
                    : Directory.GetFiles(folder).Where(Core.Sim.PlayerCommander.IsPicture).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(MyPicturesMost)
                        .Where(f => new FileInfo(f).Length <= UI.Start.MyPortraits.MaxBytes).Select(Path.GetFileName).ToList();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"My portraits can't be read for the commanders: {e.Message}");
                _myPictures = new List<string>();
            }
            return _myPictures;
        }

        // A campaign's saves' folder, by its id. A campaign that has been given an id (0.22, campaign.json "id") finds the saves
        // made under its folder's name: that folder is renamed once.
        public static string FolderOf(CampaignDefinition definition)
        {
            string folder = Path.Combine(Root, definition.Id), legacy = Path.Combine(Root, definition.FolderName);
            lock (Disk)
            {
                try
                {
                    // ((Campaign editor on the globe) Never a player's own campaign's (id "mine.<folder>"): it never had saves under
                    // its folder's name, and saves found there would be another campaign's.)
                    if (definition.Id != definition.FolderName && !MyCampaigns.IsMine(definition) && !Directory.Exists(folder) && Directory.Exists(legacy))
                    {
                        Directory.Move(legacy, folder);
                        Plugin.Log.LogInfo($"Saves folder migrated: the saves of {definition.name} moved from saves/{definition.FolderName} to saves/{definition.Id}.");
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Saves of {definition.name} not moved to saves/{definition.Id}: {e.Message}");
                    return legacy;
                }
            }
            return folder;
        }

        // HumanOnly is set on the active simulation at Host New or Host Saved,
        // independent of the lobby, and is never inferred from a saved commander.
        private static CampaignSlots Slots(CampaignDefinition definition)
        {
            var sim = CampaignSession.Sim;
            bool shared = SharedRecovery.OwnsCampaign(sim);
            return new CampaignSlots(FolderOf(definition), shared, shared ? CampaignSlots.EnsureRun(sim.State) : null);
        }

        private static List<Entry> ListIn(CampaignSlots slots, bool hosting = false, bool pin = false)
        {
            lock (Disk)
                return hosting ? slots.ForHosting(Plugin.Log.LogWarning) :
                    slots.Ordinary(Files.WriteSafely, Plugin.Log.LogWarning, Plugin.Log.LogInfo, pin);
        }

        public static List<Entry> List(CampaignDefinition definition)
        {
            _writing.Wait();
            return ListIn(Slots(definition)).Where(e => !e.Retained).ToList();
        }

        public static Task<List<Entry>> ListOffFrame(CampaignDefinition definition, bool hosting = false)
        {
            var slots = Slots(definition);
            return Task.Run(() => ListIn(slots, hosting, pin: true));
        }

        // ((1.0.1 oldSavesGrey) Neither ever a 0.25 save, which can't be loaded.)
        private static Entry LatestEntry(CampaignDefinition definition, bool autosave)
        {
            var slots = Slots(definition);
            lock (Disk)
            {
                var entry = ListIn(slots).FirstOrDefault(e => !e.Retained && (!autosave || e.Header.Autosave) &&
                    !CampaignSave.Old(e.Header) && (!e.Shared || !CampaignSlots.Reserved(e, Plugin.Version, definition)));
                if (entry != null) entry.Revision = SaveRevision.Capture(entry);
                return entry;
            }
        }

        public static Entry Latest(CampaignDefinition definition) => LatestEntry(definition, false);

        // The newest autosave (the error panel's way back, 0.22).
        public static Entry LatestAutosave(CampaignDefinition definition) => LatestEntry(definition, true);

        // The running campaign saved as `name` (the save of that name replaced); null, or why it failed. An autosave's files
        // are written in the background: only what fails before shows here (the rest is logged).
        // (`shownSince`: the state's messages not yet shown left out of the save (the autosave after a battle, made before the
        // map's first frame shows them: loaded, its battle's toasts came up again).)
        public static string Save(string name, bool autosave = false, bool beforeBattle = false, bool aiTest = false, bool shownSince = false, bool verify = false) =>
            Write(name, autosave, beforeBattle, aiTest, shownSince, verify, tactical: false);

        internal static string SaveSelected(string name, Entry selected) =>
            Write(name, false, false, false, false, false, false, selected);

        internal static string SaveOnExit() =>
            Write(OnLeavingName, false, false, false, false, false, false, exit: true);

        private static string Write(string name, bool autosave, bool beforeBattle, bool aiTest, bool shownSince, bool verify,
            bool tactical, Entry selected = null, bool exit = false)
        {
            try
            {
                if (CampaignSession.GuestDisplay) return "Only the host can save a shared campaign.";
                if ((!CampaignSession.Active && !tactical) || CampaignSession.Sim == null || CampaignSession.Definition == null)
                    return "No campaign to save.";
                string blocked = CampaignSession.Sim.Recovery.SaveRefusal(verify && autosave && !beforeBattle);
                if (blocked != null) return blocked;
                name = (name ?? "").Trim();
                if (name.Length == 0)
                    return "Give the save a name.";
                CampaignDefinition definition = CampaignSession.Definition;
                CampaignState state = CampaignSession.Sim.State;
                // (With the developer tools (a Debug build): the timing of the part on the game's thread.)
                var timer = BuildInfo.DevTools ? System.Diagnostics.Stopwatch.StartNew() : null;
                // (One autosave still being written: done first, so slots and pruning see it.)
                _writing.Wait();
                var recovery = CampaignSession.Sim.Recovery;
                if (verify && !beforeBattle && recovery.PendingResult?.Moved == true)
                {
                    // A previous publication reached its final path. Reconcile
                    // those exact bytes even if other saves have appeared since.
                    lock (Disk) recovery.PendingResult.Check();
                    return null;
                }
                var slots = Slots(definition);
                string folder = slots.Folder;
                string lastGood = _lastGood;
                List<Entry> listed;
                Entry replace = null;
                string slot;
                lock (Disk)
                {
                    listed = slots.All(Files.WriteSafely, Plugin.Log.LogWarning, pin: false);
                    if (autosave)
                    {
                        var existing = CampaignSlots.Existing(listed, Plugin.Version, definition);
                        if (aiTest && slots.Run == null)
                        {
                            slot = SaveSlots.AiTestSlot;
                            replace = listed.FirstOrDefault(e => e.Slot == slot && e.Header.Note == SaveSlots.AiTestNote);
                            if (replace != null) replace.Revision = SaveRevision.Capture(replace);
                        }
                        else slot = slots.NextAuto(state.Now, beforeBattle, existing);
                    }
                    else slot = slots.Choose(listed, definition, Plugin.Version, name, exit, selected, out replace);
                }
                var savedAt = DateTime.Now;
                var header = new CampaignSave.Header
                {
                    ModVersion = Plugin.Version,
                    CampaignId = definition.Id,
                    CampaignName = definition.name,
                    Name = name,
                    SavedAt = savedAt,
                    Publication = CampaignSlots.NextPublication(listed, savedAt),
                    CampaignTime = state.Now,
                    PlayerSideId = state.PlayerSideId,
                    // ((Rework M1d) His rank as his title shows it: Theatre Commander's Admiral, in his navy's words.)
                    Rank = Core.Sim.PlayerCommander.RankName(state),
                    Points = state.PointsOf(state.PlayerSideId),
                    Renown = state.RenownOf(state.PlayerSideId),
                    Autosave = autosave,
                    Note = beforeBattle ? "battle" : aiTest ? SaveSlots.AiTestNote : exit && slots.Run != null ? CampaignSlots.ExitNote : null,
                };
                // ((Rework Q4.3) What only the list reads: failing, the save goes on without it (a broken state is when a save matters most).)
                Core.Sim.SaveList.FillSafely(header, state, Plugin.Log.LogWarning);
                Directory.CreateDirectory(folder);
                // The map's drawings with it (0.19.1).
                // During a tactical debrief the map is unloaded. The protected
                // pre-battle capture already copied its drawings into the state.
                if (!tactical) DynamicCampaignMod.UI.Map.DrawingTools.Snapshot(state);
                // (The state turned into text here, on the game's thread, as it is now; only the writing waits. WriteFiles
                // makes no Unity call: it may run on another thread, with the folder found above.)
                long serialiseFrom = timer?.ElapsedMilliseconds ?? 0;
                List<SideMessage> unshown = shownSince && state.Messages.Count > 0 ? new List<SideMessage>(state.Messages) : null;
                string text;
                try
                {
                    if (unshown != null)
                        state.Messages.Clear();
                    text = CampaignSave.Write(state, header);
                }
                finally
                {
                    if (unshown != null)
                        state.Messages.AddRange(unshown);
                }
                string meta = CampaignSave.WriteHeader(header);
                _lastSave = Time.realtimeSinceStartup;
                if (timer != null)
                    Plugin.Log.LogInfo($"Save '{name}' on the game's thread: {timer.ElapsedMilliseconds} ms ({timer.ElapsedMilliseconds - serialiseFrom} ms turning the state into {text.Length / 1024} KB of text).");
                void WriteFiles()
                {
                    lock (Disk)
                    {
                        if (SharedCheckpoint.Protected(folder, slot))
                            throw new IOException("This save is reserved for shared battle recovery.");
                        if (verify)
                        {
                            var result = new SaveFolder.Result(folder, slot, text, meta);
                            if (!beforeBattle && recovery.AwaitingSave) recovery.PendingResult = result;
                            result.Publish(Files.WriteSafely, (saved, info) =>
                            {
                                var index = CampaignSave.ReadHeader(info);
                                var loaded = CampaignSave.Read(saved, definition, out var embedded, out string refused);
                                if (loaded == null || index?.CampaignId != definition.Id || embedded?.CampaignId != definition.Id ||
                                    !SharedRecovery.SameHeader(index, header) || !SharedRecovery.SameHeader(embedded, header) ||
                                    loaded.SharedRun != slots.Run || loaded.Now != state.Now || loaded.PlayerSideId != state.PlayerSideId ||
                                    loaded.PendingEngagement?.Id != state.PendingEngagement?.Id ||
                                    !loaded.Reports.Select(r => r.EngagementId).SequenceEqual(state.Reports.Select(r => r.EngagementId)) ||
                                    loaded.Drawings.Count != state.Drawings.Count)
                                    throw new InvalidDataException(refused ?? "The checkpoint did not retain the campaign and encounter.");
                            }, published => PruneAutosaves(slots, definition, lastGood, published), Plugin.Log.LogWarning);
                        }
                        else
                        {
                            SaveRevision.Write(folder, slot, replace, text, meta, Files.WriteSafely);
                            if (autosave) PruneAutosaves(slots, definition, lastGood, slot);
                        }
                    }
                    Plugin.Log.LogInfo($"Saved '{name}' ({slot}), {header.CampaignTime:yyyy-MM-dd HH:mm}Z.");
                }
                if (!autosave || verify)
                {
                    WriteFiles();
                    if (verify && beforeBattle)
                        CampaignSession.Sim.Recovery.Remember(new Entry { Slot = slot, Folder = folder, Header = header, Shared = slots.Run != null },
                            text, state.PendingEngagement);
                    return null;
                }
                _writing = Task.Run(() =>
                {
                    try
                    {
                        WriteFiles();
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogError($"Autosave '{name}' not written: {e}");
                    }
                });
                return null;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Saving '{name}' failed: {e}");
                return $"The campaign could not be saved: {e.Message}";
            }
        }

        // A save of the campaign loaded, replacing the one running if any; null, or why it can't be (then nothing changed).
        // `note`: told to the player once the campaign is up (why an older save was loaded, say).
        public static string Load(Entry entry, CampaignDefinition definition, string note = null)
        {
            if (CampaignSession.GuestDisplay) return "Leave the shared campaign first.";
            var recovery = CampaignSession.Sim?.Recovery;
            if (recovery?.ReplacementRefusal(entry) is string blocked) return blocked;
            bool restoring = recovery?.Failed == true;
            CampaignState state = Read(entry, definition, note, out string failed, shared: restoring, recovery: restoring);
            if (state == null)
                return failed;
            try
            {
                CampaignSession.Load(definition, state, recovery?.Failed == true ? entry : null);
                return null;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Loading '{entry.Header.Name}' failed: {e}");
                return $"'{entry.Header.Name}' can't be loaded: {e.Message}";
            }
        }

        // A save's state read (Load, LoadLatest, LoadUnder): null with why it can't be.
        private static CampaignState Read(Entry entry, CampaignDefinition definition, string note, out string failed, bool shared = false, bool recovery = false)
        {
            failed = null;
            try
            {
                _writing.Wait();
                if (CampaignSession.Sim?.Recovery.ReplacementRefusal(recovery ? entry : null) is string blocked)
                {
                    failed = blocked;
                    return null;
                }
                var slots = Slots(definition);
                string json;
                lock (Disk)
                {
                    if (!shared && !slots.CanLoad(entry) ||
                        SharedCheckpoint.Protected(entry.Folder, entry.Slot) != recovery ||
                        (entry.RecoveryDigest != null) != recovery)
                    {
                        failed = "This save is unavailable here. Use Multiplayer → Host Saved for battle recovery.";
                        return null;
                    }
                    // Host Saved also lists solo and legacy slots. Always load the selected bytes.
                    if (recovery && CampaignSession.Sim?.Recovery.Checkpoint == entry)
                        json = File.ReadAllText(SaveRevision.PathOf(entry), Encoding.UTF8);
                    else
                    {
                        if ((shared || entry.Shared) && entry.Revision == null) throw new IOException(SaveRevision.Changed);
                        entry.Revision ??= SaveRevision.Capture(entry);
                        json = SaveRevision.Read(entry);
                    }
                }
                if ((CampaignSession.Sim?.Recovery.Failed == true && !CampaignSession.Sim.Recovery.Matches(json)) ||
                    (entry.RecoveryDigest != null && !SharedCheckpoint.Matches(entry, json)))
                {
                    failed = "The verified pre-battle save has changed. Exit without saving and choose another save.";
                    return null;
                }
                if ((shared || entry.Shared || SharedRecovery.OwnsCampaign(CampaignSession.Sim)) &&
                    SharedRecovery.NewerSave(entry.Header, json, Plugin.Version))
                {
                    failed = SharedRecovery.NewerSaveMessage;
                    return null;
                }
                CampaignState state = CampaignSave.Read(json, definition, out CampaignSave.Header header, out string refused);
                if (state == null)
                {
                    failed = $"'{entry.Header.Name}' can't be loaded: {refused}.";
                    return null;
                }
                if (!SharedRecovery.SameHeader(entry.Header, header) ||
                    shared && (state.Now != header.CampaignTime || state.PlayerSideId != header.PlayerSideId ||
                        state.Mode != CampaignMode.TheatreCommander) ||
                    recovery && (!header.Autosave || header.Note != "battle" || state.PendingEngagement == null))
                {
                    failed = "This save changed or is incompatible. Reopen the save list.";
                    return null;
                }
                if (header?.ModVersion != null && Version.TryParse(header.ModVersion, out Version written) && Version.TryParse(Plugin.Version, out Version running) && written > running)
                    Plugin.Log.LogWarning($"'{entry.Header.Name}' was saved by a newer version of the mod ({header.ModVersion}); what this one doesn't know of is left out.");
                if (!entry.Shared) state.SharedRun = null;
                if (note != null)
                    state.Tell(state.PlayerSideId, note, MessageKind.Other, MessageLevel.Notice);
                return state;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Loading '{entry.Header.Name}' failed: {e}");
                failed = $"'{entry.Header.Name}' can't be loaded: {e.Message}";
                return null;
            }
        }

        // Host only the chosen save. A changed or unreadable slot must never start another game.
        public static void LoadShared(CampaignDefinition definition, Entry selected, Action<string> done, bool confirmedRecovery = false)
        {
            CampaignSession.Continue(definition, () =>
            {
                if (SharedCampaign.HostRequirements(definition) is string missing) return missing;
                var entry = selected;
                if (!SharedRecovery.CanHost(definition, entry) || entry.Revision == null ||
                    entry.Folder != new CampaignSlots(FolderOf(definition), entry.Shared).Folder)
                    return "This save changed or is unavailable. Reopen Host Saved and choose a Theatre Commander save.";
                var state = Read(entry, definition, null, out string failed, shared: true, recovery: confirmedRecovery);
                if (state == null) return failed;
                try
                {
                    CampaignSlots.EnsureRun(state, fork: !entry.Shared);
                    var loaded = CampaignSession.MakeLoaded(definition, state, forContinue: true);
                    SharedRecovery.RestoreHost(loaded);
                    if (entry.RecoveryDigest != null) loaded.Recovery.Restoring = entry;
                    return null;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning("Shared save unavailable: " + e.GetType().Name);
                    return "This campaign could not be hosted. " + e.Message;
                }
            }, done, shared: true);
        }

        // The newest save that loads (the start screen's CONTINUE). (Read and made under the game's load screen
        // (CampaignSession.Continue): `done` is told null once one is loading, else why the newest can't.)
        // ((1.0.1 oldSavesGrey) 0.25 saves passed over by their header, their files never read.)
        public static void LoadLatest(CampaignDefinition definition, Action<string> done) =>
            CampaignSession.Continue(definition, () =>
                SaveSlots.Continue(List(definition).Where(e => !CampaignSave.Old(e.Header)), entry => entry.Header.Name, (entry, note) => Made(entry, definition, note),
                    failed => Plugin.Log.LogWarning($"Continue: {failed}")), done);

        // (A save of the start screen's All saves page loaded as CONTINUE's, under the game's load screen: `done` told null once it
        // is loading, else why not.)
        public static void LoadUnder(Entry entry, CampaignDefinition definition, Action<string> done) =>
            CampaignSession.Continue(definition, () => Made(entry, definition, null), done);

        // A save read and made into the campaign's simulation for CampaignSession.Continue's next step: null, or why it can't be.
        private static string Made(Entry entry, CampaignDefinition definition, string note)
        {
            CampaignState state = Read(entry, definition, note, out string failed);
            if (state == null)
                return failed;
            try
            {
                CampaignSession.MakeLoaded(definition, state, forContinue: true);
                return null;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Loading '{entry.Header.Name}' failed: {e}");
                return $"'{entry.Header.Name}' can't be loaded: {e.Message}";
            }
        }

        internal static void ProtectCheckpoint()
        {
            lock (Disk) CampaignSession.Sim.Recovery.Protect(Files.WriteSafely);
        }

        internal static void ReleaseCheckpoint(Entry entry)
        {
            try { lock (Disk) SharedCheckpoint.Release(entry); }
            catch (Exception e) { Plugin.Log.LogWarning("Battle recovery record retained: " + e.GetType().Name); }
        }

        public static string Delete(Entry entry)
        {
            if (CampaignSession.GuestDisplay) return "Leave the shared campaign first.";
            if (CampaignSession.Sim?.Recovery.ReplacementRefusal() is string blocked) return blocked;
            if (CampaignSession.Active && !Slots(CampaignSession.Definition).CanLoad(entry))
                return "This save belongs to another mode or is protected for battle recovery.";
            return DeleteFiles(entry);
        }

        private static string DeleteFiles(Entry entry)
        {
            try
            {
                lock (Disk)
                {
                    if (SharedCheckpoint.Protected(entry.Folder, entry.Slot))
                        return "This pre-battle save is protected. Finish saving the result or recover the battle in Multiplayer.";
                    if (entry.Shared && CampaignSlots.Reserved(entry, Plugin.Version, CampaignSession.Definition))
                        return "This shared save is protected.";
                    SaveRevision.Delete(entry);
                }
                Plugin.Log.LogInfo($"Deleted save '{entry.Header.Name}' ({entry.Slot}).");
                return null;
            }
            catch (Exception e)
            {
                return $"'{entry.Header.Name}' could not be deleted: {e.Message}";
            }
        }

        // Only the completed host result may be published without an active map.
        // A failed retry leaves the original generation protected and never runs settlement.
        internal static bool CommitTacticalResult()
        {
            var sim = CampaignSession.Sim;
            if (!SharedRecovery.OwnsCampaign(sim) || !sim.Recovery.AwaitingSave ||
                sim.Recovery.Checkpoint == null || sim.State.PendingEngagement != null) return false;

            var now = sim.State.Now;
            string error = Write("Shared battle " + Core.Sim.TimeText.Dated(now), autosave: true, beforeBattle: false,
                aiTest: false, shownSince: false, verify: true, tactical: true);
            if (error != null)
            {
                sim.Recovery.WriteFailed();
                return false;
            }
            ReleaseCheckpoint(sim.Recovery.Checkpoint);
            sim.Recovery.Saved();
            SaveSlots.NewPeriod(ref _autosavedDay, now, ModOptions.Current.AutosaveHours);
            _autosaveDue = false;
            return true;
        }

        // --- Autosaves -------------------------------------------------------------------------------------

        private static DateTime _autosavedDay;

        // Every frame: once a new campaign day has begun, an autosave (SaveSlots.NewDay), unless the player turned them off
        // (ModOptions.DailyAutosave, 0.21).
        // ((Rework E2) Whether a new day began (an autosave made, the option allowing; not when the real-time
        // gap held it back). `skip`: the day noted and no
        // autosave (a fast-forward keeps its first day's alone, FastForwarding: a run of days would push the player's older autosaves out).)
        // Every ModOptions.AutosaveHours (3, 6, 12 or 24).
        public static bool Daily(DateTime now, bool skip = false)
        {
            // (3 hours at the fastest clock would be a save on the frame every few seconds: at most one in MinAutosaveGapSeconds of real time.)
            // (Counted from the last save of any kind (a manual one, before or after a battle): the state is turned into text on the
            // game's thread, a stall of the frame in the big campaigns. False while the gap holds it back, so a fast-forward begun within the gap
            // still makes its one autosave.)
            // (A period begun inside the gap is no longer lost: it is due (_autosaveDue) and made on the first
            // frame after the gap (SaveSlots.Autosave), one at most; an autosave made meanwhile (before or after a battle) stands for it. Only
            // on the campaign map's frames: never in a battle or its hand-over.)
            var (save, period) = SaveSlots.Autosave(ref _autosavedDay, ref _autosaveDue, now, ModOptions.Current.AutosaveHours, ModOptions.Current.DailyAutosave, skip,
                                                    Time.realtimeSinceStartup - _lastSave, MinAutosaveGapSeconds);
            if (save)
                Autosave($"Autosave, {Core.Sim.TimeText.Dated(now)}");
            return save || period && !_autosaveDue;
        }

        private static bool _autosaveDue;

        // (30 s until then: at x3000 a day's autosave every 29 s of real time.)
        private const float MinAutosaveGapSeconds = 300;
        private static float _lastSave = -MinAutosaveGapSeconds;

        // Before a battle (its deployment chosen): loaded, the contact waits again.
        public static void BeforeBattle(string where, DateTime now) =>
            Autosave($"Autosave before the battle {where}, {Core.Sim.TimeText.Dated(now)}", beforeBattle: true);

        // (0.25, Battle AI overhaul, package G) Before a Battle AI test battle (Game/Battle/AiTestBattles): the campaign as it stands, which
        // the test never changes; the way back should the game drop the test's battle at its main menu (the campaign then closes). In its
        // one slot out of the autosaves' rotation (SaveSlots.AiTestSlot): tests never push the player's own autosaves out.
        public static void BeforeTest(DateTime now) =>
            Autosave($"Autosave before a Battle AI test, {Core.Sim.TimeText.Dated(now)}", aiTest: true);

        // (0.25) Back on the campaign map after a battle, its result applied: until this, the newest save on disk was the
        // one before the battle, so a crash or Alt-F4 before the next day's autosave lost the battle's outcome (Continue loaded the
        // contact waiting again). Made whatever the daily option (as the one before a battle), not while the simulation fails
        // (Autosave); it stands for the day's when the battle took the clock past midnight (no second autosave the next frame).
        public static void AfterBattle(string where, DateTime now)
        {
            SaveSlots.NewPeriod(ref _autosavedDay, now, ModOptions.Current.AutosaveHours);
            if (Battle.BattleSession.NeedsVerifiedSave(CampaignSession.Sim))
            {
                string error = Save("Shared battle " + Core.Sim.TimeText.Dated(now), autosave: true, shownSince: true, verify: true);
                if (error != null)
                {
                    CampaignSession.Sim.Recovery.WriteFailed();
                    GameClock.StartPaused();
                    GameAlerts.Raise(error);
                }
                else
                {
                    ReleaseCheckpoint(CampaignSession.Sim.Recovery.Checkpoint);
                    Battle.BattleSession.Saved(CampaignSession.Sim);
                }
                return;
            }
            // (Made in the load screen's last step, before the map's first frame shows the battle's messages: saved without them.)
            Autosave(string.IsNullOrEmpty(where) ? $"Autosave after the battle, {Core.Sim.TimeText.Dated(now)}"
                : $"Autosave after the battle {where}, {Core.Sim.TimeText.Dated(now)}", shownSince: true);
        }

        // (0.22: the broken state's daily autosaves pushed out the good ones) None while the simulation
        // fails (Failing, set by CampaignDriver), daily or before a battle.
        private static void Autosave(string name, bool beforeBattle = false, bool aiTest = false, bool shownSince = false)
        {
            if (Failing)
            {
                Plugin.Log.LogWarning($"Autosave '{name}' not made: the campaign's simulation is failing.");
                return;
            }
            // (R1) Made with the simulation working again (Failing goes off as soon as a step moves the clock
            // on after a failure, so a single one doesn't hold back the next battle's autosave), this is a newer good one: the one
            // kept from before the failures may be pruned as any other from now on. ((Package G) Not a Battle AI test's, out of the rotation.)
            if (!aiTest)
                _lastGood = null;
            string failed = Save(name, autosave: true, beforeBattle, aiTest, shownSince);
            if (failed != null)
                Plugin.Log.LogWarning($"Autosave: {failed}");
            // (An autosave made (before or after a battle too) stands for a period's held back by the gap.)
            else if (!aiTest)
                _autosaveDue = false;
        }

        // The campaign's simulation failing (CampaignDriver): no autosave meanwhile.
        public static volatile bool Failing;

        // The newest autosave from before the simulation first failed (by its file): never pruned while this session runs, the
        // "last good" one to go back to (KeepLastGood, called as it first fails).
        private static volatile string _lastGood;

        public static void KeepLastGood()
        {
            if (_lastGood != null || CampaignSession.Definition == null)
                return;
            _writing.Wait();
            Entry latest = LatestAutosave(CampaignSession.Definition);
            if (latest != null)
            {
                _lastGood = Path.Combine(latest.Folder ?? FolderOf(CampaignSession.Definition), latest.Slot);
                Plugin.Log.LogInfo($"Autosave '{latest.Header.Name}' kept as the last good one (the simulation is failing).");
            }
        }

        // In the folder Save found on the game's thread (this runs on the background writer). (Not the last good one: KeepLastGood;
        // (0.25) nor the newest made before a battle: SaveSlots.Pruned.)
        private static void PruneAutosaves(CampaignSlots slots, CampaignDefinition definition, string lastGood, string published)
        {
            // Caller holds Disk. Retention is optional when the inventory is
            // incomplete, another publication has won the race or an old slot
            // is locked. The result is independently checked after this step.
            bool incomplete = false;
            var entries = slots.All(Files.WriteSafely, _ => incomplete = true, pin: false);
            if (incomplete || entries.FirstOrDefault(e => !e.Retained && slots.InRun(e))?.Slot != published)
            {
                Plugin.Log.LogWarning("Autosave retention deferred until the next complete save listing.");
                return;
            }
            foreach (Entry old in slots.Rotation(entries, lastGood, KeptAutosaves, published, Plugin.Version, definition))
            {
                old.Revision = SaveRevision.Capture(old);
                SaveRevision.Delete(old);
            }
        }

        // A new campaign session: the day's autosave counted from its start (not at once); nothing failing, no last good one kept.
        public static void Reset()
        {
            _autosavedDay = default;
            // (Nor an autosave left due by the session before: it would be made on this one's first frame.)
            _autosaveDue = false;
            _lastSave = -MinAutosaveGapSeconds;
            Failing = false;
            _lastGood = null;
            // ((1.0.1 package 7, item 6) My portraits read again for the campaign started or loaded.)
            _myPictures = null;
            MyPicturesMissing.Clear();
        }
    }
}
