using System;
using System.IO;

// (Layout A) The right-click menu on a unit's own symbol. The patch and the menu need the game's UI, so they are pinned by reading them.
internal static class RightClickOwnMenuTests
{
    private static string Source(params string[] path)
    {
        string src = Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src");
        return File.ReadAllText(Path.Combine(src, Path.Combine(path)));
    }

    private static int At(string text, string what)
    {
        int at = text.IndexOf(what, StringComparison.Ordinal);
        Assert.True(at >= 0, $"(not found: {what})");
        return at;
    }

    // The other menus come first, so a group lying on another still gets the menu on that other; only then the unit's own, and a course last of all.
    public static void ItsOwnMenuComesAfterTheOthersAndBeforeACourse()
    {
        string patch = Source("Game", "Patches", "RightClickOrdersPatch.cs");
        int other = At(patch, "OrdersMenu.HasMenuOn(CampaignSession.Sim, mover, clicked)"), port = At(patch, "OrdersMenu.HasMenuOn(CampaignSession.Sim, mover, port)"),
            beach = At(patch, "OrdersMenu.HasBeachMenuOn("), own = At(patch, "!append && ReferenceEquals(_ownSymbol, args) && OrdersMenu.HasOwnMenu(CampaignSession.Sim, mover)"),
            course = At(patch, "CampaignSession.Mirror.PlotCourse(mover, at, append)");
        var mirror = Source("Game", "Mirror", "MapMirror.cs");
        Assert.True(patch.LastIndexOf("CampaignSession.Mirror.PlotCourse(mover, at, append)", StringComparison.Ordinal) > course &&
            mirror.Contains("_sim.Missions.Course(mover, at, append)") &&
            mirror.Contains("_selectedRoute.Plot(_sim, mover, host, at, append)"),
            "both seats plot through the displayed route and solo keeps the ordinary course action");
        Assert.True(other < port && port < beach && beach < own && own < course, "other, port, beach, its own, course");
        Assert.True(patch.Substring(At(patch, "if (ReferenceEquals(clicked, mover))"), 220).Contains("_ownSymbol = args"), "remembered as it is looked through");
        string ownBranch = patch.Substring(own, course - own);
        Assert.True(ownBranch.Contains("OrdersMenu.OpenOwnOnRelease(CampaignSession.Sim, mover)") && ownBranch.Contains("__result = HitTestResultBehavior.Stop") && ownBranch.Contains("return false"),
            "the menu and no course on the one click");
    }

    // Nothing selected: selected, then its menu, for a unit HasOwnMenu passes (any of ours: EveryUnitOfOursGetsTheMenu).
    public static void WithNothingSelectedItIsSelectedAndItsMenuOpens()
    {
        string patch = Source("Game", "Patches", "RightClickOrdersPatch.cs");
        string branch = patch.Substring(At(patch, "__instance.ViewModel?.SelectedGroup == null"), 480);
        Assert.True(!patch.Contains("&& mover == null") && branch.Contains("Input.GetKey(KeyCode.LeftShift)") && branch.Contains("OrdersMenu.HasOwnMenu(CampaignSession.Sim, own)")
                    && branch.Contains("MissionPick.Select(own)") && branch.Contains("OrdersMenu.OpenOwnOnRelease(CampaignSession.Sim, own)"), branch);
    }

    // The panel's own orders by kind; no EMCON; a size or Draw area opens the panel first, or the pick would be called off with no way to order it.
    public static void TheMenuIsThePanelsOrdersByKind()
    {
        string menu = Source("UI", "Map", "OrdersMenu.cs");
        string own = menu.Substring(At(menu, "private static List<OrderEntry> OwnEntries("));
        own = own.Substring(0, At(own, "// --- The right-click menu on an enemy port"));
        Assert.True(own.Contains("!e.Rule && e.Under == null && e.Class == kind") && own.Contains("TitleOf(kind)") && own.Contains("e.Rule && !e.Emcon") && own.Contains("Open MISSION panel"), "its rows");
        Assert.True(own.Contains("PanelFirstOnPicks(order, mover);") && own.Contains("MissionPanelOpened?.Invoke(mover, order.Class, order.Key) == true ? pick() : "), "the panel first, then the pick");
        Assert.True(menu.Contains("&& entry.Key != OwnPanelKey"), "opening the panel takes nothing from a commander");
        string ui = Source("UI", "CampaignUI.cs");
        Assert.True(ui.Contains("OrdersMenu.MissionPanelOpened ="), "CampaignUI answers it");
        string panel = Source("UI", "Mission", "MissionPanelViewModel.cs");
        string show = panel.Substring(At(panel, "internal void ShowOrder("), 260);
        Assert.True(show.Contains("_kind = kind") && show.Contains("_chipKey = chipKey"), "the panel on that order, so the draft is kept");
    }

    // (Air ops out of the Group submenu, in its own block right under the
    // unit's name with a line under it, carrier groups only as before; the MISSION panel keeps it under Group.
    public static void AirOpsStandsAtTheTopUnderTheUnitsName()
    {
        string menu = Source("UI", "Map", "OrdersMenu.cs");
        string own = menu.Substring(At(menu, "private static List<OrderEntry> OwnEntries("));
        own = own.Substring(0, At(own, "// A size, Draw area… or Orbit a point…"));
        int title = At(own, "new OrderEntry { Kind = OrderEntryKind.Label, Header = mover.Name, Title = true }"),
            airOps = At(own, "OrderEntry airOps = all.FirstOrDefault(e => e.Kind == OrderEntryKind.Item && e.Key == AirOpsKey);"),
            added = At(own, "menu.Add(airOps);"), line = own.IndexOf("menu.Add(new OrderEntry { Kind = OrderEntryKind.Separator });", added, StringComparison.Ordinal),
            kinds = At(own, "foreach (MissionClass kind in Enum.GetValues(typeof(MissionClass)))");
        Assert.True(title < airOps && airOps < added && added < line && line < kinds, "the name, Air ops, a line, then the kinds");
        Assert.True(own.Substring(airOps, added - airOps).Contains("if (airOps != null)"), "only when the unit has it (a carrier group)");
        Assert.True(own.Contains("&& e.Class == kind && e.Key != AirOpsKey"), "left out of the Group row");
        Assert.True(menu.Contains("internal const string OwnDetailsKey = \"details\", AirOpsKey = \"airops\";"), "(the keys)");
        // (Still made for a carrier group alone, under Group for the MISSION panel.)
        string entry = menu.Substring(At(menu, "if (sim.Deck.Carriers(taskForce).Count > 0)"), 620);
        Assert.True(entry.Contains("E(taskForce, \"airops\", \"Air ops\"") && entry.Contains(".In(MissionClass.Group,"), "the panel keeps Air ops under Group");
    }

    // "Details…" directly under "Open MISSION panel", for a task force or a flight, also when the panel's entry is not shown (a flight going home
    // that can only be refuelled). It opens the unit's DETAILS panel and is not an order: not through Give (which refuses a unit that can take no
    // mission), not in the detach rule, and made after the lessons' grey pass (looking at a unit is never locked: LessonGatesTests has the passes).
    public static void DetailsStandsUnderTheMissionPanelAndIsNoOrder()
    {
        string menu = Source("UI", "Map", "OrdersMenu.cs");
        string own = menu.Substring(At(menu, "private static List<OrderEntry> OwnEntries("));
        own = own.Substring(0, At(own, "// A size, Draw area… or Orbit a point…"));
        int panel = At(own, "Header = \"Open MISSION panel\""), grey = At(own, "Tutorial.LessonGates.GreyMenu(sim.State, mover, panel);"), added = At(own, "menu.AddRange(panel);"),
            details = At(own, "menu.Add(new OrderEntry { By = mover, Key = OwnDetailsKey, Header = \"Details…\", Look = () => DetailsRequested?.Invoke(mover) });");
        Assert.True(panel < grey && grey < added && added < details, "under Open MISSION panel, after the lessons' grey pass");
        Assert.True(own.Substring(added, details - added).Contains("if (details)") && own.Contains("bool details = CanLook(sim, mover);")
                    && own.Contains("if (panelShown || details)") && own.Contains("if (panelShown)"), "for a task force or a flight, with or without the panel's entry");
        Assert.True(!own.Substring(details).Contains("Order ="), "no Order: nothing for Give");
        // Its click: the menu closed, then the look; Give is for orders only.
        string item = menu.Substring(At(menu, "private static object MenuItemOf("));
        item = item.Substring(0, At(item, "// A new menu at the pointer"));
        int give = At(item, "Give(sim, entry);"), look = At(item, "else if (entry.Look != null)");
        Assert.True(give < look && item.Substring(look).Contains("menu.IsOpen = false;") && item.Substring(look).Contains("Look(entry);") && !item.Substring(look).Contains("Give("),
            "a Look closes the menu and looks, never through Give");
        string looks = menu.Substring(At(menu, "private static void Look(OrderEntry entry)"), 420);
        Assert.True(looks.Contains("Game.Session.FastForwarding.Active") && looks.Contains("entry.Look();") && !looks.Contains("CanTakeMission"), "nothing in a fast-forward; no mission check");
        string detach = menu.Substring(At(menu, "private static bool DetachesOn(OrderEntry entry)"), 900);
        Assert.True(detach.Contains("&& entry.Key != OwnDetailsKey && entry.Look == null"), "kept out of the detach rule");
        Assert.True(menu.Contains("DetailsRequested = null;"), "(the hook let go with the screen)");
        string ui = Source("UI", "CampaignUI.cs");
        Assert.True(ui.Contains("OrdersMenu.DetailsRequested = mover => SetDetailsOpen(mover, true);"), "CampaignUI opens DETAILS, as the bottom bar's button");
        string entryClass = Source("UI", "Map", "OrderEntry.cs");
        Assert.True(entryClass.Contains("public Action Look;") && entryClass.Contains("Order == null && Look == null;"), "a Look is no group of choices");
        // The Guide says where they are.
        Assert.True(Source("UI", "Strategy", "GuideViewModel.cs").Contains("Air ops at the top for a carrier group, its orders by kind, then Open MISSION panel and Details…."), "the Guide's line");
    }

    // (The menu opens for any task force or flight of ours (CanLook), also one with
    // no order to take today (a convoy, a group in port, an airlift or unarmed flight, a flight going home with no tanker in reach): its name, a line and
    // Details…; one with orders as before; never the enemy's. The patch's four ways in all ask HasOwnMenu, so each now opens it for such a unit: on the
    // selected unit's own symbol (where a course right beside it was plotted), on one with nothing selected (where nothing happened). In Career one outside
    // his command, selected and right-clicked on its own symbol, gets the menu after the line why (Shift: the line alone, as anywhere else).
    public static void EveryUnitOfOursGetsTheMenu()
    {
        string menu = Source("UI", "Map", "OrdersMenu.cs");
        Assert.True(menu.Contains("public static bool HasOwnMenu(CampaignSim sim, Mover mover) => mover != null && (CanLook(sim, mover) || Entries(sim, mover).Count > 0);"),
            "any of ours, or one with an order to take");
        Assert.True(menu.Contains("TaskForce taskForce => sim.State.IsPlayerSide(taskForce.SideId) && sim.State.TaskForces.Contains(taskForce),")
                    && menu.Contains("Flight flight => sim.State.IsPlayerSide(flight.SideId) && sim.State.Flights.Contains(flight),"),
            "a task force or a flight of the player's side still in the campaign, ordered or not");
        string open = menu.Substring(At(menu, "private static void OpenOwn("), 360);
        Assert.True(open.Contains("!HasOwnMenu(sim, mover)") && open.Contains("OwnEntries(sim, mover)"), "the menu opened by the same test");
        // (Its rows for one with no order: the name, then a line and Details…, nothing in between; the panel's entry only with a mission to take.)
        string own = menu.Substring(At(menu, "private static List<OrderEntry> OwnEntries("));
        own = own.Substring(0, At(own, "// A size, Draw area… or Orbit a point…"));
        Assert.True(own.Contains("if (panelShown || details)") && own.Contains("bool panelShown = CanTakeMission(sim, mover) || locked && TakesMissions(sim, mover);"), "the line and Details… without the panel's entry");

        string patch = Source("Game", "Patches", "RightClickOrdersPatch.cs");
        int line = At(patch, "Core.Sim.Career.OutsideText(CampaignSession.Sim.State, mover) is string outside");
        string outside = patch.Substring(line, At(patch, "&& Core.Sim.Career.MayOrder(CampaignSession.Sim.State, mover)") - line);
        int raised = At(outside, "GameAlerts.Raise(outside);"), opened = At(outside, "OrdersMenu.OpenOwnOnRelease(CampaignSession.Sim, mover);");
        Assert.True(raised < opened && outside.Contains("ReferenceEquals(CampaignSession.Mirror.MoverOf(v) ?? v as TaskForce, mover) && OrdersMenu.HasOwnMenu(CampaignSession.Sim, mover)")
                    && outside.Contains("!Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.RightShift)") && outside.Contains("__result = HitTestResultBehavior.Stop;"),
            "Career, outside his command: the line, then on its own symbol its menu; no course");
        Assert.True(Count(patch, "OrdersMenu.HasOwnMenu(CampaignSession.Sim, ") == 4 && Count(patch, "OrdersMenu.OpenOwnOnRelease(CampaignSession.Sim, ") == 4,
            "the lessons' grey menu, Career's outside unit, the selected unit's own symbol, nothing selected: each asks HasOwnMenu");
        Assert.True(Source("UI", "Strategy", "GuideViewModel.cs").Contains("Every unit of yours has it: one with no order to take (a convoy, a flight going home) shows its name and Details…. "
                                                                           + "In Career, orders only for units in your command; any other of yours has Details…."), "the Guide's line");
    }

    private static int Count(string text, string what)
    {
        int n = 0;
        for (int at = text.IndexOf(what, StringComparison.Ordinal); at >= 0; at = text.IndexOf(what, at + what.Length, StringComparison.Ordinal))
            n++;
        return n;
    }
}
