using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Session;
using Noesis;
using SeaPower;
using SeapowerUI;
using UnityEngine;
using Window = SeapowerUI.Window;

namespace DynamicCampaignMod.UI.Kit
{
    // Where a window goes and how it sizes, as the in-battle window of the same role.
    internal sealed class WindowLayout
    {
        // Like the flight deck: docked in the bottom-right corner above the bottom bar, sized to its content,
        // and kept there as the content changes size until the player drags it.
        public static readonly WindowLayout DockedBottomRight = new WindowLayout { Docked = true };
        // In the middle of the screen, sized to its content (a decision to take now).
        public static readonly WindowLayout Centered = new WindowLayout { Docked = true, Center = true };
        // (0.25, the MISSION panel) Docked at the bottom, beside the windows docked in the corner rather than on them: its
        // "Air ops" opened AIR OPS over it, and opened from the task force panel it covered that panel. AIR OPS (760 wide, and its
        // margin and frame) and the task force panel (560) fit to its right.
        public static readonly WindowLayout DockedBesideCorner = new WindowLayout { Docked = true, DockRightGap = 800 };
        // ((Rework Q4.2) Centred, its view sizing itself to the room and scrolling inside: Merge and the escort stations.)
        public static readonly WindowLayout CenteredFixed = new WindowLayout { Docked = true, Center = true, NoScroll = true };
        // (Header vs. content window size) Centred with no frame or title bar, for a page that draws its own (the
        // Options: the bar ran the whole window over a page a third as wide). The view holds the template, as BareWindow. Nothing to drag it by, so no spot.
        public static readonly WindowLayout CenteredBare = new WindowLayout { Docked = true, Center = true, Bare = true };

        public bool Docked;
        public bool Center;
        // Docked (not centred): this far left of the host's right edge (host units; 0: in the corner).
        public float DockRightGap;
        // ((Rework Q1.0) Centred: in what is left right of this band (the content's units, at the interface scale: the left strip's width).)
        public float CenterLeftGap;
        // Otherwise a fixed place and a size the player can change (host units, 1080-pixel-high design).
        public float X, Y, Width, Height, MinWidth, MinHeight, MaxWidth = float.PositiveInfinity, MaxHeight = float.PositiveInfinity;
        public bool CanResize;
        // The game's window template without its own scroll bars, for content that scrolls itself.
        public bool NoScroll;
        // No frame or title bar: the view's own BareWindow template. ((Tutorial fixes) Placed by the window's own transform, never
        // by its Margin: Kit/BareWindowPlace.)
        public bool Bare;
        // ((Rework G4: the promotion paper's X removed) The game's frame without its close button: the
        // view's own buttons answer it (WindowService.HideClose).
        public bool NoClose;
    }

    // Opens the mod's windows in the campaign screen's window host, the way game windows are hosted:
    // - one window per kind (key); showing a kind that's open swaps its content in place;
    // - placed and sized by its WindowLayout (game windows default to top-left);
    // - aligned top-left (the host stretches windows that don't);
    // - the X works: the host closes the entry equal to the window's DataContext, so that is the window
    //   itself, and the view gets the view model as its own DataContext;
    // - (0.24.1, F6) always fully on screen: placed again each time its real size is known (Place: on load, on each size change,
    //   and on each Tick, which also follows a change of resolution or UI scale) and capped to the host (a window larger than the
    //   screen scrolls its content); dragged by its title bar (the game's header thumb); and reopened where the player last left
    //   that kind of window (ModOptions.WindowSpots, saved a second after the last move; a spot off screen is pulled back);
    // - ((Tutorial fixes) a window with no frame (WindowLayout.Bare: the lesson card, the Options) is put at that place by its
    //   own TranslateTransform (Kit/BareWindowPlace), the game's frame being what reads X and Y; its place goes to the log when it is first
    //   placed and when it is a new one, and a warning once if it is open with no size or drawn outside the host (Tell, Watch).
    internal static class WindowService
    {
        private sealed class Entry
        {
            public Window Window;
            public FrameworkElement View;
            public ViewModel Model;
            public WindowLayout Layout;
            // The window's kind, for its remembered spot: the key and the view (the panel window shows AIR OPS or a carrier's).
            public string SpotId;
            // The player dragged or resized it: its place is his now (no docking by size), and is remembered.
            public bool Touched;
            // Not docked by size: the player moved it, or it opened at a remembered spot.
            public bool Placed;
            // ((Rework M1f-3) The interface scale its sizes were set at.)
            public double Factor = 1;
            // (Its key, for the log.)
            public string Key;
            // ((Tutorial fixes: the lesson card not shown) A frameless window's own transform, the one thing that places it (Kit/
            // BareWindowPlace); null for a window on the game's frame, which X and Y place through the game's template.
            public TranslateTransform Move;
            // (Being dragged by its handle: its place is told in the log at the release, not on each move of the mouse.)
            public bool Dragging;
            // (What the log was last told of its place and size, and how often; the ticks it has gone without a size; the warnings given.)
            public bool Told, WarnedSize, WarnedPlace;
            public float ToldX, ToldY, ToldWidth, ToldHeight;
            public int ToldLines, SizelessTicks;
        }

        // ((Rework M1f-3)A size of a WindowLayout (the 1080-high design, the content at 100 %) at the mod's interface scale; NaN and
        // infinity as they are.)
        private static float Scaled(float size) => float.IsNaN(size) || float.IsInfinity(size) ? size : size * (float)UiScale.Factor;

        // ((Rework M1f-3) The interface scale moved (UiScale.Update): each open window's set sizes and limits follow (its content is drawn
        // larger or smaller), then it is placed again (on screen, under the top bar).)
        internal static void Rescaled()
        {
            double factor = UiScale.Factor;
            foreach (Entry entry in Open.Values)
            {
                if (!IsHosted(entry.Window) || Math.Abs(entry.Factor - factor) < 1e-6)
                    continue;
                float ratio = (float)(factor / entry.Factor);
                entry.Factor = factor;
                Window window = entry.Window;
                if (!float.IsNaN(window.Width) && window.Width > 0)
                    window.Width *= ratio;
                if (!float.IsNaN(window.Height) && window.Height > 0)
                    window.Height *= ratio;
                window.MinWidth = Scaled(entry.Layout.MinWidth);
                window.MinHeight = Scaled(entry.Layout.MinHeight);
                try
                {
                    Place(entry);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Window scaled: {e.Message}");
                }
            }
        }

        private static string SpotIdOf(string key, string viewFile) => key + "/" + System.IO.Path.GetFileNameWithoutExtension(viewFile);

        // The remembered spots changed and are not on disk yet: written once the window has stopped for a second, or when it closes.
        private static bool _spotsDirty;
        private static float _spotsChangedAt;
        private const float SaveAfterSeconds = 1f;

        private static readonly Dictionary<string, Entry> Open = new Dictionary<string, Entry>();

        public static void Show(string key, string title, string viewFile, ViewModel model, WindowLayout layout = null)
        {
            layout = layout ?? WindowLayout.DockedBottomRight;
            if (Open.TryGetValue(key, out Entry entry) && IsHosted(entry.Window))
            {
                entry.Window.Header = title;
                if (entry.Model.GetType() != model.GetType())
                {
                    entry.View = XamlLoader.Load(viewFile);
                    // ((Rework M1f-3)At the mod's interface scale.)
                    UiScale.Apply("window:" + key, entry.View);
                    entry.Window.Content = entry.View;
                }
                entry.View.DataContext = model;
                entry.Model = model;
                // (Another kind of content in the same window: it stays where it is, and is remembered as that kind from now on.)
                entry.SpotId = SpotIdOf(key, viewFile);
                model.Refresh();
                return;
            }

            FrameworkElement view = XamlLoader.Load(viewFile);
            view.DataContext = model;
            // ((Rework M1f-3: one slider for all the mod's screens) The window's content at the mod's interface scale; its frame and
            // title bar stay the game's.)
            UiScale.Apply("window:" + key, view);
            var window = new Window
            {
                Header = title,
                Content = view,
                CanResize = layout.CanResize,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            window.DataContext = window;
            if (layout.NoScroll && CampaignView.Instance.TryFindResource("WindowLayoutNoScroll") is ControlTemplate noScroll)
                window.Template = noScroll;
            bool frameless = false;
            if (layout.Bare && view.Resources["BareWindow"] is ControlTemplate bare)
            {
                window.Template = bare;
                frameless = true;
            }
            // (0.24.1, F6) Dragged by its title: the game's header thumb, on unless a template turns it off.
            window.Draggable = true;
            string spotId = SpotIdOf(key, viewFile);
            WindowSpot spot = null;
            if (!layout.Bare)
                ModOptions.Current.WindowSpots.TryGetValue(spotId, out spot);
            var opened = new Entry { Key = key, Window = window, View = view, Model = model, Layout = layout, SpotId = spotId, Placed = spot != null };
            // ((Tutorial fixes) On the frameless template nothing reads X and Y: the window's own transform places it (Place).
            if (frameless)
                opened.Move = BareWindowPlace.Attach(window);
            window.Dragged += (sender, args) => opened.Touched = opened.Placed = true;
            window.Resized += (sender, args) => opened.Touched = true;
            // Placed once loaded, and again each time its size changes: its real size is only known after layout, and the content
            // grows and shrinks (0.24.1, F6: docked by its first size, AIR OPS ran off the screen).
            window.Loaded += (sender, args) => Place(opened);
            window.SizeChanged += (sender, args) => Place(opened);
            if (layout.NoClose)
                window.Loaded += (sender, args) => HideClose(window, view);
            // ((Tutorial lessons; a card, a small movable window) A frameless window has no
            // header thumb: dragged by the view's own strips named DragHandle (and FoldedDragHandle, its folded line), as framed ones by their title.
            if (layout.Bare)
            {
                DragBy(opened, view.FindName("DragHandle") as FrameworkElement);
                DragBy(opened, view.FindName("FoldedDragHandle") as FrameworkElement);
            }
            var (hostWidth, hostHeight) = HostSize();
            if (layout.Docked)
            {
                if (spot != null)
                {
                    window.X = spot.X;
                    window.Y = spot.Y;
                }
            }
            else
            {
                window.X = spot?.X ?? layout.X;
                window.Y = spot?.Y ?? layout.Y;
                // (A size the player gave it, within its limits.) ((Rework M1f-3)The layout's sizes and limits, and a remembered size
                // (kept in the content's units, Remember), at the mod's interface scale: the content is drawn at it.)
                bool sized = layout.CanResize && spot != null && spot.Width > 0 && spot.Height > 0;
                // (A size left at 0 means "fit the content", NaN: a window of no size opened unseen, the fast-forward menu's case.)
                window.Width = sized ? Math.Max(Scaled(layout.MinWidth), Math.Min(Scaled(spot.Width), Scaled(layout.MaxWidth))) : layout.Width > 0 ? Scaled(layout.Width) : float.NaN;
                window.Height = sized ? Math.Max(Scaled(layout.MinHeight), Math.Min(Scaled(spot.Height), Scaled(layout.MaxHeight))) : layout.Height > 0 ? Scaled(layout.Height) : float.NaN;
                window.MinWidth = Scaled(layout.MinWidth);
                window.MinHeight = Scaled(layout.MinHeight);
            }
            opened.Factor = UiScale.Factor;
            // (Never larger than the host: a window that is scrolls its content instead.)
            window.MaxWidth = WindowPlacement.Cap(Scaled(layout.MaxWidth), hostWidth);
            // ((Rework F6) Nor over the top bar.)
            window.MaxHeight = WindowPlacement.Cap(Scaled(layout.MaxHeight), hostHeight - TopBarHeight);
            model.Refresh();
            Open[key] = opened;
            WindowHostCommands.OpenWindowCommand.Execute(window, CampaignView.Instance);
        }

        // Puts the window where it belongs now that its size is known (0.24.1, F6): docked by its size until the player has
        // moved it, and always fully inside the host (a remembered or dragged place that no longer fits is pulled back, a window
        // larger than the host capped to it). Cheap, and idempotent: it changes nothing that is already right.
        private static void Place(Entry entry)
        {
            Window window = entry.Window;
            if (window.Maximized)
                return;
            var (hostWidth, hostHeight) = HostSize();
            float maxWidth = WindowPlacement.Cap(Scaled(entry.Layout.MaxWidth), hostWidth), maxHeight = WindowPlacement.Cap(Scaled(entry.Layout.MaxHeight), hostHeight - TopBarHeight);
            if (Differs(window.MaxWidth, maxWidth))
                window.MaxWidth = maxWidth;
            if (Differs(window.MaxHeight, maxHeight))
                window.MaxHeight = maxHeight;
            float width = window.ActualWidth, height = window.ActualHeight;
            // (No size yet: nothing to place by. A frameless window left so is warned of once, at the tick: Watch.)
            if (width <= 0 || height <= 0)
                return;
            // ((Rework F6: WindowChrome = 48 was a guess) The frame measured: the window's height less its view's (the title bar,
            // the template's borders and the view's own margin), kept as the largest seen.)
            float view = (float)(entry.View?.ActualHeight ?? 0);
            // (Only windows sized to their content: a resizable one can be larger than its view.)
            if (!entry.Layout.CanResize && view > 0 && height > view && height - view < 120)
                _chrome = Math.Max(_chrome, height - view);
            var place = WindowPlacement.Place(window.X, window.Y, width, height, hostWidth, hostHeight, entry.Layout.Docked && !entry.Placed, entry.Layout.Center,
                entry.Layout.DockRightGap, TopBarHeight, Scaled(entry.Layout.CenterLeftGap));
            if (Differs(window.X, place.X))
                window.X = place.X;
            if (Differs(window.Y, place.Y))
                window.Y = place.Y;
            // ((Tutorial fixes: the lesson card not shown) X and Y only act through the game's template, a TranslateTransform in it. A
            // frameless window goes by its own transform and by nothing else (Kit/BareWindowPlace: by its Margin, as it went before, a window
            // docked at the right lost 30 of width a round to the game's narrower panel until it had none). X and Y stay its place as the
            // service knows it (a drag starts from them).
            if (entry.Move != null)
            {
                BareWindowPlace.Move(window, entry.Move, place.X, place.Y);
                Tell(entry, place.X, place.Y, hostWidth, hostHeight);
            }
            Remember(entry);
        }

        private static bool Differs(float a, float b) => !(Math.Abs(a - b) < 0.5f);

        // The most "placed again" lines one opening of a window writes: a bound, far above a whole tutorial's (the lesson card is placed anew a
        // few times a lesson: a new text's height, the contact screen up and gone, a drag, Hide and Show; never on a tick).
        private const int MostPlaceLines = 200;
        // The ticks (about 4 a second) a frameless window may stay without a size before the log is warned: its first layout takes one or two.
        private const int SizelessTicksAllowed = 4;

        private static string Kind(Entry entry) =>
            (entry.Layout.Center ? "frameless, centred" : "frameless, docked") + (entry.Placed ? ", placed by the player" : "");

        private static string Described(Entry entry, float x, float y, float hostWidth, float hostHeight) =>
            BareWindowPlace.Describe(entry.Window, entry.Move, entry.View, Host()?.AssociatedObject as UIElement, x, y, hostWidth, hostHeight, IsHosted(entry.Window), UiScale.Factor);

        // ((Tutorial fixes) A frameless window's place in the log: once as it is first placed with a size, and again only when its
        // place or size is a new one (half a unit or more), at a drag's release rather than on its every move. Never on a tick that changes
        // nothing: four floats compared.
        private static void Tell(Entry entry, float x, float y, float hostWidth, float hostHeight)
        {
            if (entry.Dragging || entry.ToldLines > MostPlaceLines)
                return;
            float width = entry.Window.ActualWidth, height = entry.Window.ActualHeight;
            if (entry.Told && !Differs(entry.ToldX, x) && !Differs(entry.ToldY, y) && !Differs(entry.ToldWidth, width) && !Differs(entry.ToldHeight, height))
                return;
            bool first = !entry.Told;
            entry.Told = true;
            (entry.ToldX, entry.ToldY, entry.ToldWidth, entry.ToldHeight) = (x, y, width, height);
            if (++entry.ToldLines > MostPlaceLines)
            {
                Plugin.Log.LogInfo($"Window '{entry.Key}': placed {MostPlaceLines} times since it opened; its further places are not logged.");
                return;
            }
            try
            {
                Plugin.Log.LogInfo($"Window '{entry.Key}' ({Kind(entry)}) {(first ? "first placed" : "placed again")}: {Described(entry, x, y, hostWidth, hostHeight)}.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Window '{entry.Key}' placed at {x:0},{y:0}; describing it failed: {e.Message}");
            }
        }

        // ((Tutorial fixes; the line that would have named the lost lesson card) At the UI's tick (about 4 a second, the lessons'
        // own), after Place: a frameless window that is open but has no size for a second, or whose corner as drawn lies outside the host
        // (over the bottom bar or off an edge), is warned of once an opening each. On a tick that finds nothing: its size read and its corner
        // asked through its few parents (BareWindowPlace.CornerIn), for the one or two frameless windows open; nothing per frame.
        private static void Watch(Entry entry)
        {
            if (entry.Move == null || entry.Dragging || entry.Window.Maximized || (entry.WarnedSize && entry.WarnedPlace))
                return;
            Window window = entry.Window;
            float width = window.ActualWidth, height = window.ActualHeight;
            var (hostWidth, hostHeight) = HostSize();
            if (width <= 0 || height <= 0)
            {
                if (++entry.SizelessTicks < SizelessTicksAllowed || entry.WarnedSize)
                    return;
                entry.WarnedSize = true;
                Plugin.Log.LogWarning($"Window '{entry.Key}' ({Kind(entry)}) is open but has no size, so nothing of it is drawn: {Described(entry, window.X, window.Y, hostWidth, hostHeight)}.");
                return;
            }
            entry.SizelessTicks = 0;
            if (entry.WarnedPlace)
                return;
            // (Where it is drawn, through its transform, when that can be asked; else where the service put it.)
            Point? drawn = BareWindowPlace.CornerIn(window, Host()?.AssociatedObject as UIElement);
            float x = drawn?.X ?? window.X, y = drawn?.Y ?? window.Y;
            if (BareWindowPlace.Fault(x, y, width, height, hostWidth, hostHeight) is string fault)
            {
                entry.WarnedPlace = true;
                Plugin.Log.LogWarning($"Window '{entry.Key}' ({Kind(entry)}) {fault} (drawn at {x:0.#},{y:0.#}): {Described(entry, window.X, window.Y, hostWidth, hostHeight)}.");
            }
        }

        // ((Tutorial lessons) A frameless window dragged by `handle`: pressed, it follows the mouse (in the host's units, from
        // where it was) until release, then is the player's place (Placed: no docking by size) and kept on screen by Place. Not remembered (a bare
        // window has no spot: it opens docked each time). Only the handle takes the press; the map round the window never sees it.
        private static void DragBy(Entry entry, FrameworkElement handle)
        {
            if (handle == null)
                return;
            bool dragging = false;
            Point from = default;
            float x0 = 0, y0 = 0;
            UIElement Area() => Host()?.AssociatedObject as UIElement ?? CampaignView.Instance;
            handle.MouseLeftButtonDown += (sender, args) =>
            {
                UIElement area = Area();
                if (area == null)
                    return;
                from = args.GetPosition(area);
                (x0, y0) = (entry.Window.X, entry.Window.Y);
                dragging = handle.CaptureMouse();
                entry.Dragging = dragging;
                args.Handled = true;
            };
            // (The drag over: where it was left goes to the log once, Tell.)
            void Released()
            {
                if (!entry.Dragging)
                    return;
                entry.Dragging = false;
                try
                {
                    Place(entry);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Window '{entry.Key}' after its drag: {e.Message}");
                }
            }
            handle.MouseMove += (sender, args) =>
            {
                UIElement area = Area();
                if (!dragging || area == null)
                    return;
                Point at = args.GetPosition(area);
                var (x, y) = WindowPlacement.Dragged(x0, y0, at.X - from.X, at.Y - from.Y);
                entry.Placed = true;
                entry.Window.X = x;
                entry.Window.Y = y;
                Place(entry);
                args.Handled = true;
            };
            handle.MouseLeftButtonUp += (sender, args) =>
            {
                if (!dragging)
                    return;
                dragging = false;
                handle.ReleaseMouseCapture();
                Released();
                args.Handled = true;
            };
            handle.LostMouseCapture += (sender, args) =>
            {
                dragging = false;
                Released();
            };
        }

        // ((Tutorial lessons: the docked spot is the starting place and the place it returns to while the contact screen
        // is up) A window the player moved goes back to its dock (its layout's corner and gap), placed there at the next tick.
        public static void Redock(string key)
        {
            if (Open.TryGetValue(key, out Entry entry))
                entry.Placed = false;
        }

        // A window the player has dragged or resized is remembered under its kind (kept in memory at once, written a second after it
        // stops: a drag moves it on every frame).
        private static void Remember(Entry entry)
        {
            if (!entry.Touched)
                return;
            Window window = entry.Window;
            bool size = entry.Layout.CanResize;
            // ((Rework M1f-3) A size in the content's units, so that it opens at the same size for its content at another interface scale.)
            float width = size ? window.ActualWidth / (float)UiScale.Factor : 0, height = size ? window.ActualHeight / (float)UiScale.Factor : 0;
            Dictionary<string, WindowSpot> spots = ModOptions.Current.WindowSpots;
            if (spots.TryGetValue(entry.SpotId, out WindowSpot known) && !Differs(known.X, window.X) && !Differs(known.Y, window.Y)
                && !Differs(known.Width, width) && !Differs(known.Height, height))
                return;
            spots[entry.SpotId] = new WindowSpot { X = window.X, Y = window.Y, Width = width, Height = height };
            _spotsDirty = true;
            _spotsChangedAt = Time.unscaledTime;
        }

        private static void SaveSpots(bool now)
        {
            if (!_spotsDirty || (!now && Time.unscaledTime - _spotsChangedAt < SaveAfterSeconds))
                return;
            _spotsDirty = false;
            ModOptions.Current.Save();
        }

        // ((Rework G4) WindowLayout.NoClose) The game's frame's close button collapsed, once the template is built: a button of the frame (the
        // view's own left alone) bound to the host's close command, else one named for closing. None found: said in the log, the X stays.
        internal static void EnableClose(string key, ViewModel model, bool enabled)
        {
            if (Open.TryGetValue(key, out Entry entry) && ReferenceEquals(entry.Model, model) &&
                !entry.Layout.NoClose && IsHosted(entry.Window))
                HideClose(entry.Window, entry.View, enabled);
        }

        private static void HideClose(Window window, FrameworkElement view, bool? enabled = null)
        {
            int hidden = 0;
            void Walk(DependencyObject at)
            {
                if (at == null || at == view)
                    return;
                if (at is Button button && (button.Command == WindowHostCommands.CloseWindowCommand
                                            || (button.Name ?? "").IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    if (enabled.HasValue) button.IsEnabled = enabled.Value;
                    else button.Visibility = Visibility.Collapsed;
                    hidden++;
                    return;
                }
                int count = VisualTreeHelper.GetChildrenCount(at);
                for (int i = 0; i < count; i++)
                    Walk(VisualTreeHelper.GetChild(at, i));
            }
            try
            {
                Walk(window);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Window's close button: {e.Message}");
            }
            if (hidden == 0)
                Plugin.Log.LogWarning("Could not locate the window close control.");
        }

        public static void Close(string key)
        {
            if (!Open.TryGetValue(key, out Entry entry))
                return;
            Open.Remove(key);
            UiScale.Forget("window:" + key);
            if (!IsHosted(entry.Window))
                return;
            // (0.24.1, F6) Where the player left it is kept before the window goes.
            Place(entry);
            SaveSpots(true);
            WindowHostCommands.CloseWindowCommand.Execute(entry.Window, CampaignView.Instance);
        }

        public static bool IsOpen(string key) => Open.TryGetValue(key, out Entry entry) && IsHosted(entry.Window);

        public static ViewModel ModelOf(string key) => IsOpen(key) ? Open[key].Model : null;

        // The view shown in a window (for views that draw in code).
        public static FrameworkElement ViewOf(string key) => IsOpen(key) ? Open[key].View : null;

        // The window itself, as it is now (moved or resized by the player), or null.
        public static Window WindowOf(string key) => IsOpen(key) ? Open[key].Window : null;

        // The host's size in its units, less the bottom bar: the screen as the game scales it (a 1080-pixel-high design, times the UI
        // scale), and (0.24.1, F6) never more than the window host's own measured size, the area windows are positioned in, when
        // it is known.
        public static (float Width, float Height) HostSize()
        {
            float uiScale = Singleton<OptionsManager>.InstanceExists() ? Singleton<OptionsManager>.Instance.UIScale : 1f;
            float scale = uiScale * Screen.height / 1080f;
            float width = Screen.width / scale, height = Screen.height / scale - BottomBarHeight;
            try
            {
                FrameworkElement area = Host()?.AssociatedObject as FrameworkElement;
                // (Only when it looks like the screen's area: at least half the computed size each way.) (0.24.2: at
                // another resolution than 1080p AIR OPS could not be dragged past the middle-right of the screen, pulled back to a
                // corner 3/4 of the way: the computed size was the smaller, and taken over the host's real one.) The host's own size
                // is the area windows are positioned in, as the game's Window.GetHostSize takes it: it stands, less the bottom bar when
                // the host covers it too.
                if (area != null && area.ActualWidth >= width / 2 && area.ActualHeight >= height / 2)
                {
                    float computedWidth = width, computedHeight = height;
                    width = area.ActualWidth;
                    height = area.ActualHeight;
                    // ((Rework Q4.1)Whether the host covers the game's row or not: above the overlaid bar.)
                    if (CampaignView.Instance is FrameworkElement view && view.ActualHeight > 0)
                        height = Math.Min(height, view.ActualHeight - BottomBarHeight);
                    if (!_toldHostSize && (Math.Abs(width - computedWidth) > 2 || Math.Abs(height - computedHeight) > 2))
                    {
                        _toldHostSize = true;
                        Plugin.Log.LogInfo($"Window host {width:0}x{height:0} (computed {computedWidth:0}x{computedHeight:0}: screen {Screen.width}x{Screen.height}, UI scale {uiScale:0.##}).");
                    }
                }
            }
            catch (Exception)
            {
                // (The computed size stands.)
            }
            return (width, height);
        }

        // Refresh open windows and forget the ones closed with their X.
        public static void Tick()
        {
            foreach (string key in Open.Keys.ToList())
            {
                Entry entry = Open[key];
                if (!IsHosted(entry.Window))
                {
                    Open.Remove(key);
                    UiScale.Forget("window:" + key);
                    continue;
                }
                try
                {
                    entry.Model.Refresh();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Refreshing window {key}: {e}");
                }
                // (0.24.1, F6) Placed again: the content may have grown, the resolution or UI scale changed.
                try
                {
                    Place(entry);
                    Watch(entry);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Placing window {key}: {e}");
                }
            }
            SaveSpots(false);
        }

        public static void CloseAll()
        {
            foreach (string key in Open.Keys.ToList())
                Close(key);
            // (The medal and paper pictures stay: a launch that fails after this goes on with the screen, whose models keep
            // theirs (the messages' and INTELLIGENCE's paper, the top bar's ribbons). Freed when the screen goes: ForgetAll.)
        }

        // The campaign scene unloaded: its view and window host are gone with it, so the windows are only forgotten.
        public static void ForgetAll()
        {
            SaveSpots(true);
            foreach (string key in Open.Keys)
                UiScale.Forget("window:" + key);
            Open.Clear();
            // ((Rework M1e) The campaign screen torn down: the medal pictures freed.)
            MedalArt.ReleaseAll();
            _hostOf = null;
            _host = null;
        }

        private static bool IsHosted(Window window)
        {
            WindowHost host = Host();
            return host != null && host.Windows.Contains(window);
        }

        // The campaign view's own window host, where our windows open (OpenWindowCommand is routed from CampaignView.Instance).
        // (0.22.1, "the continue button on the battle report doesn't work") Not the game's CurrentHost: every WindowHost sets
        // itself as CurrentHost when made, and nothing sets it back. Esc on our map makes the game's PauseMenuView, whose own
        // host then stays CurrentHost until the campaign scene reloads; our windows were then never "hosted", Tick forgot them
        // and CONTINUE closed nothing. Found by name, as the game finds its load screen's (LoadScreen.WindowHost).
        private static WindowHost Host()
        {
            CampaignView view = CampaignView.Instance;
            if (view != _hostOf)
            {
                _hostOf = view;
                _host = null;
                _toldOtherHost = false;
                try
                {
                    _host = view?.FindName("WindowHost") as WindowHost;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Finding the campaign view's window host: {e.Message}.");
                }
                if (_host == null && view != null)
                    Plugin.Log.LogWarning("The campaign view's window host wasn't found by name; using the game's current one.");
            }
            WindowHost current = Singleton<WindowHostManager>.InstanceExists() ? Singleton<WindowHostManager>.Instance.CurrentHost : null;
            if (_host == null)
                return current;
            if (current != _host && !_toldOtherHost)
            {
                _toldOtherHost = true;
                Plugin.Log.LogInfo($"Another window host ({current?.AssociatedObject?.GetType().Name ?? "none"}) is now the game's current one; our windows stay in the campaign view's.");
            }
            return _host;
        }

        private static CampaignView _hostOf;
        private static WindowHost _host;
        private static bool _toldOtherHost;
        // (0.24.2) The host's size told once in the log when it isn't the computed one.
        private static bool _toldHostSize;

        // ((Rework Q4.1)The campaign screen's bottom bar is an overlay (Kit/BottomBarOverlay), at the game's scale: windows and the
        // strip clear its 52; the game's row under it stays 30, so 22 px of the map's foot are covered.)
        private const float BottomBarHeight = BottomBarOverlay.Height;
        internal const float BottomBarCover = BottomBarOverlay.Height - BottomBarOverlay.Row;

        // ((Rework F6: the MISSION panel's title sat over the top bar's Rank Captain…) Height of the campaign screen's top bar
        // (TopBar.xaml; the strategy bar starts under it, CampaignUI.PlaceUnderTopBar): no window is placed over it. ((Rework M1f-3) The v5 bar,
        // Core/Sim/TopBarView.BarHeight, at the mod's interface scale, in the host's units.)
        public static float TopBarHeight => (float)(Core.Sim.TopBarView.BarHeight * UiScale.Factor);

        // ((Rework F6: the bottom of the MISSION panel was cut off and did not scroll) The most a window's content can be tall and stay
        // on screen: the host less the top bar and the window's own title bar and frame, for a view that scrolls itself. (The frame
        // as measured on our windows (Place), WindowChrome until one has been; and a little room to spare, ChromeMargin.)
        public const float WindowChrome = 48, ChromeMargin = 8;
        private static float _chrome = WindowChrome;
        // ((Rework M1f-3) In the content's own units: the content is drawn at the mod's interface scale, the frame not.)
        public static float ContentMaxHeight() => (float)(Math.Max(200, HostSize().Height - TopBarHeight - _chrome - ChromeMargin) / UiScale.Factor);
    }
}
