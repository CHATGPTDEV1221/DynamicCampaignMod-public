using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.Game.Units;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Saves;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI.Start
{
    // Shows the start screen as a page of the game's menu (MenuSystemViewModel.CurrentWindow, a UserControl
    // whose DataContext is the page, IMenuSystemPage): Back returns to the Campaign menu, Continue loads the newest save, All saves opens the
    // save list, a page of its own (Game/Session/Saves, UI/Saves). ((Rework M1d) NEXT opens the setup screen (CareerSetup.xaml: Career's whole setup, Theatre Commander's commander
    // part), whose Back returns to the start screen as it was and whose START starts the campaign with every choice.)
    internal static class StartScreen
    {
        public static void Show(CampaignDefinition campaign)
        {
            MenuSystemViewModel menu = Singleton<MenuSystemViewModel>.Instance;
            object campaignMenu = menu.CurrentWindow;
            // ((Rework Q4.3) The saves and the theatre's chart read off the frame, shown as they are done.)
            var store = new GameSaveStore(campaign);
            ITheatreChart chart = TheatreChart.For(campaign);
            StartScreenViewModel model = null;
            UserControl page = null;
            // ((Audit L61) One unit catalogue for every setup screen of this stay on the start screen (each NEXT made its own, and Core/Sim/
            // CareerStarts' catalogues, cached per catalogue, added up while NEXT and Back were pressed), made when first asked.)
            UnitCatalog setupCatalog = null;
            UnitCatalog SetupCatalog() => setupCatalog ?? (setupCatalog = new UnitCatalog(campaign.start.Year, campaign.airWings, campaign.values, campaign.loadouts, campaign.loadoutDates));
            model = new StartScreenViewModel(campaign,
                options => ShowSetup(campaign, options, page, model, SetupCatalog),
                // ((M1f) The Campaign menu captured on opening, never PreviousWindow: the game's CurrentWindow setter writes the page left into
                // the new page's PreviousWindow, so returning from the setup screen made the setup the start screen's "previous" page and Back
                // looped between the two forever. The Campaign menu's own Back makes a new main menu, so its overwritten PreviousWindow is unused.)
                () =>
                {
                    if (CampaignSession.Loading) return;
                    MedalArt.Release(StartPictures.Owner);
                    menu.CurrentWindow = campaignMenu;
                },
                store, chart, StartPictures.Game, () => System.DateTime.Now,
                // ((Audit L22) Read and made under the game's load screen: the pictures let go once it is loading, else why not on this page.)
                () =>
                {
                    Game.Session.Saves.LoadLatest(campaign, failed =>
                    {
                        if (failed == null)
                            MedalArt.Release(StartPictures.Owner);
                        else
                            model.Refused(failed);
                    });
                    return null;
                },
                () => ShowSaves(campaign, store, chart, page, model),
                () => SharedCampaign.HostRequirements(campaign),
                () => ShowSetup(campaign, model.SharedOptions(), page, model, SetupCatalog, multiplayer: true),
                () => ShowSaves(campaign, store, chart, page, model, hosting: true));
            FrameworkElement view = XamlLoader.Load("StartScreen.xaml");
            // ((Rework Q4.3) The game's theme keys the screen asks for, as the Career setup's.)
            GameTheme.Fallbacks(view, "start screen");
            // ((Rework M1f-3: one slider for all the mod's screens) The start screen at the mod's interface scale: its layout root,
            // the veil over the backdrop still the whole screen.)
            UiScale.Apply("start", view.FindName("StartRoot") as FrameworkElement);
            // ((Rework Q4.3) Narrow at a large UI scale: its margins and left column give way.)
            if (view.FindName("StartRoot") is FrameworkElement root)
                root.SizeChanged += (sender, args) => model.Sized(root.ActualWidth, root.ActualHeight);
            page = new UserControl { Content = view, DataContext = model };
            // ((Rework Q4.3, as the setup screen) The game's own loading-screen backdrop behind the page.)
            if (!menu.BackgroundImageVisible)
                menu.BackgroundImageVisible = true;
            menu.CurrentWindow = page;
            Tick(page, model.Refresh);
            // ((Rework M1g) The developer tools' probe (a Debug build): the game's theme from our menu screen, the game's views loaded in the menu.)
            UiProbe.Log("menu, start screen", view);
        }

        // ((Rework Q4.3) The start screen's All saves: the save list on a menu page, Back to the start screen, its Continue read again.)
        private static void ShowSaves(CampaignDefinition campaign, ISaveStore store, ITheatreChart chart, UserControl startPage, StartScreenViewModel start, bool hosting = false)
        {
            MenuSystemViewModel menu = Singleton<MenuSystemViewModel>.Instance;
            if (CampaignSession.Loading) return;
            // ((Audit L22) Its Load as CONTINUE's, under the game's load screen (StartLoads): the ribbons freed there once it is loading, else
            // why not on the page.)
            var loads = new StartLoads(hosting ? new GameSaveStore(campaign, hosting: true) : store, campaign, hosting);
            var saves = new SaveLoadViewModel(false, campaign, loads, chart, () => campaign.start, () => System.DateTime.Now, () => { }, null, hosting: hosting);
            loads.Page = saves;
            var model = new SavesPageViewModel(saves, start.ModVersion, () =>
            {
                if (CampaignSession.Loading) return;
                menu.CurrentWindow = startPage;
                start.ReloadSaves();
                Tick(startPage, start.Refresh);
            }) { PreviousWindow = startPage };
            FrameworkElement view = XamlLoader.Load("SavesPage.xaml");
            GameTheme.Fallbacks(view, "saves page");
            UiScale.Apply("saves page", view.FindName("PageRoot") as FrameworkElement);
            SaveListScroll.Attach(view, saves);
            var page = new UserControl { Content = view, DataContext = model };
            menu.CurrentWindow = page;
            Tick(page, saves.Refresh);
            UiProbe.Log("menu, saves page", view);
        }

        // ((Audit L22) The All saves page's saves: as the game's store, but a save loaded under the game's load screen (Saves.LoadUnder, as
        // CONTINUE): Load answers at once (nothing to say yet), the page told why later if the save is refused.)
        private sealed class StartLoads : ISaveStore
        {
            private readonly ISaveStore _store;
            private readonly CampaignDefinition _campaign;
            internal SaveLoadViewModel Page;

            private readonly bool _hosting;

            internal StartLoads(ISaveStore store, CampaignDefinition campaign, bool hosting)
            {
                _hosting = hosting;
                _store = store;
                _campaign = campaign;
            }

            public System.Threading.Tasks.Task<System.Collections.Generic.List<SaveEntry>> List() => _store.List();
            public string Save(string name, SaveEntry expected) => _store.Save(name, expected);
            public string Delete(SaveEntry entry) => _store.Delete(entry);

            public string Load(SaveEntry entry)
            {
                void Completed(string failed)
                {
                    if (failed == null)
                        MedalArt.Release(StartPictures.Owner);
                    else
                        Page?.Refused(failed);
                }
                if (_hosting) Game.Session.Saves.LoadShared(_campaign, entry, Completed, Page?.Confirming(entry) == true);
                else Game.Session.Saves.LoadUnder(entry, _campaign, Completed);
                return null;
            }
        }

        // ((Rework Q4.3) A menu page has no window to refresh it: its model refreshed four times a second while it shows.)
        private static void Tick(object page, System.Action refresh) => Singleton<BackgroundSceneController>.Instance.StartCoroutine(Ticking(page, refresh));

        private static System.Collections.IEnumerator Ticking(object page, System.Action refresh)
        {
            MenuSystemViewModel menu = Singleton<MenuSystemViewModel>.Instance;
            var wait = new UnityEngine.WaitForSecondsRealtime(0.25f);
            while (ReferenceEquals(menu.CurrentWindow, page))
            {
                try
                {
                    refresh();
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogError($"Menu page: {e}");
                    yield break;
                }
                yield return wait;
            }
        }

        // ((Rework M1d) The setup screen: its catalogue made when first asked (Career's section 4; the campaign's start makes its own), its map
        // from the campaign's heightmap (the grid kept for the start: CampaignSession.HeightsFor), the mod's portraits and "My portraits".)
        private static void ShowSetup(CampaignDefinition campaign, StartOptions options, UserControl startPage, StartScreenViewModel start, System.Func<UnitCatalog> catalog, bool multiplayer = false)
        {
            MenuSystemViewModel menu = Singleton<MenuSystemViewModel>.Instance;
            if (CampaignSession.Loading) return;
            CareerSetupViewModel setup = null;
            // ((M1g-1) The screen's own window host: the game's reference windows closed and disposed as the screen is left.)
            SeapowerUI.WindowHost host = null;
            setup = new CareerSetupViewModel(campaign, options, catalog,
                () => CampaignSession.HeightsFor(campaign),
                (campaign.commanders ?? CommanderBook.Builtin).PortraitsPath,
                Game.Session.Saves.MyPortraits,
                chosen =>
                {
                    if (CampaignSession.Loading) return;
                    if (multiplayer && SharedCampaign.HostRequirements(campaign) is string reason)
                    {
                        setup.StartRefused(reason);
                        return;
                    }
                    UnitReference.CloseAll(host);
                    // ((Audit L22) Made under the game's load screen: the setup's map and the start screen's ribbons freed once it is made,
                    // else why not on this screen, the ribbons still there for the start screen behind it.)
                    CampaignSession.Start(campaign, chosen, failed =>
                    {
                        if (failed == null)
                        {
                            MedalArt.Release(StartPictures.Owner);
                            setup.FreeMap();
                        }
                        else
                            setup.StartRefused(failed);
                    }, shared: multiplayer);
                },
                () =>
                {
                    if (CampaignSession.Loading) return;
                    UnitReference.CloseAll(host);
                    setup.FreeMap();
                    menu.CurrentWindow = startPage;
                    Tick(startPage, start.Refresh);
                },
                // (The map drawn a frame later, its "Drawing the map..." line shown first.)
                act => Singleton<BackgroundSceneController>.Instance.StartCoroutine(NextFrame(act)),
                () => CampaignSession.HeightsReady(campaign)) { PreviousWindow = startPage };
            FrameworkElement view = XamlLoader.Load("CareerSetup.xaml");
            // ((Rework M1g-1) The game's theme keys the screen asks for: the game's own where its application resources have them,
            // else the game's values as fallbacks in the screen's resources (Kit/GameTheme), before it shows.)
            GameTheme.Fallbacks(view, "career setup");
            // ((Rework M1f-3) The setup screen at the mod's interface scale: its layout root (SetupRoot) scaled as one, the backdrop
            // the whole screen.)
            UiScale.Apply("setup", view.FindName("SetupRoot") as FrameworkElement);
            // ((M1g-1) Narrow at a large UI scale: step 01's name panel stacks (CareerSetupViewModel.Sized).)
            if (view.FindName("SetupRoot") is FrameworkElement root)
                root.SizeChanged += (sender, args) => setup.Sized(root.ActualWidth);
            // ((Rework M1g-1) The game's unit reference from the builder: the screen's own window host for the game's windows
            // (Kit/UnitReference.Host), else the button greyed with why.)
            host = UnitReference.Host(view, view.FindName("WindowLayer") as ItemsControl);
            FrameworkElement from = view.FindName("SetupRoot") as FrameworkElement ?? view;
            setup.ReferenceFrom((unit, loadout) => UnitReference.OpenFrom(from, unit, loadout), host != null ? null : UnitReference.HostProblem);
            // ((Over a game loading-screen backdrop) The game's menu shows its own random loading screen behind its pages (a new one
            // with each page, the one before purged: its own memory care); on, as its campaign menu leaves it.)
            if (!menu.BackgroundImageVisible)
                menu.BackgroundImageVisible = true;
            // ((Custom weapons) The WEAPONS tab's editor: the wheel over a number steps it (Kit/StoresWheel, on the element named
            // StoresEditorPlace), Shift steps by ten (the game's keyboard: the campaign's UI isn't made yet), a refusal put away by the screen's tick.)
            StoresWheel.Attach(view);
            StoresEditor.ShiftHeld = () => UnityEngine.Input.GetKey(UnityEngine.KeyCode.LeftShift) || UnityEngine.Input.GetKey(UnityEngine.KeyCode.RightShift);
            var setupPage = new UserControl { Content = view, DataContext = setup };
            menu.CurrentWindow = setupPage;
            Tick(setupPage, setup.Tick);
            UiProbe.Log("menu, career setup", view);
        }

        // Two frames on (the line drawn in the first), then `act`; a failure logged.
        private static System.Collections.IEnumerator NextFrame(System.Action act)
        {
            yield return null;
            yield return null;
            try
            {
                act();
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogError($"Career setup: {e}");
            }
        }
    }
}
