using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Report
{
    // ((Rework Q3.1) The papers' pictures from the game (Report/PaperPictures): its paper, a navy's emblem, an order's chart painted from its mask,
    // the map's symbol of a unit's kind; a seam so the view models run in the UI tests.)
    internal interface IPaperPictures
    {
        // The game's paper picture (Kit/PaperArt), or null (the paper keeps its own colour).
        ImageSource Paper();
        // The game's emblem of a navy (Core/Sim/CareerRecord.EmblemPath), or null (no crest).
        ImageSource Emblem(string navyId);
        // The chart's pixels (AdmiraltyList.ChartMask) painted into the papers' own texture, or null (no chart).
        ImageSource Chart(byte[] mask, int width, int height);
        // The game's map symbol of a unit's kind ('S' surface, 'U' submarine, 'A' air, 'L' installation), ours or theirs, or null.
        object KindIcon(char kind, bool ours);
    }

    // ((Rework Q3.1: one paper template for Briefing, Sitrep, Outcome and Peace, today four copies) What the
    // docked papers' one window (Report/Paper.xaml) binds, each paper's view model filling it:
    // - the heading line: the paper's kind (Heading) in its Tone (the window's shared brushes pick its colour: Kit/PaperStyles.xaml's
    //   ToneHeading, no colour in the view models), "n more waiting" where more papers wait (Waiting);
    // - the paper: its naval message (Core/Sim/BriefingPaper.Paper) parsed once, on the game's paper picture, the issuing navy's crest at its head
    //   where the game has the emblem (none for a navy without one), and the order's area as a small chart pinned beside the text where the
    //   paper is about an order with an area (the ADMIRALTY window's painter: Core/Sim/AdmiraltyList's frame and mask, its own texture);
    // - the buttons: Show on map on the left (ShowCommand), one short line with its (i) (Note, NoteTip: the rule the footer used to spell out),
    //   then the paper's own on the right: Second and Third (grey) and Main (sand), each hidden without a command.
    // Each paper's Refresh (4 times a second, paused or not) changes what it shows only when the integers it reads change; an idle tick makes
    // nothing (Builds counts what was made, for the tests).
    public abstract class PaperViewModel : ViewModel
    {
        // The chart pinned beside the text (square, the paper's own units).
        public const int ChartSide = 220;

        private readonly IPaperPictures _pictures;

        private protected PaperViewModel(IPaperPictures pictures)
        {
            _pictures = pictures;
        }

        // ---- The heading line ----
        private string _heading = "", _tone = "", _waiting = "";
        public string Heading { get => _heading; protected set => Set(ref _heading, value ?? ""); }
        // "Good", "Bad", "Warn", "Ended", "Ours", "Sand" (Kit/PaperStyles.xaml's ToneHeading); else the game's white.
        public string Tone { get => _tone; protected set => Set(ref _tone, value ?? ""); }
        public string Waiting
        {
            get => _waiting;
            protected set
            {
                if (Set(ref _waiting, value ?? ""))
                    OnChanged(nameof(WaitingVisibility));
            }
        }
        public Visibility WaitingVisibility => _waiting.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ---- The paper ----
        public FrameworkElement Paper { get; private set; }

        private protected void NoticeOnly(string text)
        {
            HasChart = HasCrest = false;
            Paper = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
            OnChanged(nameof(Paper));
        }
        // (For the tests: what the paper was given.)
        internal bool HasCrest { get; private set; }
        internal bool HasChart { get; private set; }

        // ---- The line and its (i) ----
        private string _note = "", _noteTip = "";
        public string Note
        {
            get => _note;
            protected set
            {
                if (Set(ref _note, value ?? ""))
                    OnChanged(nameof(NoteVisibility));
            }
        }
        public string NoteTip { get => _noteTip; protected set => Set(ref _noteTip, value ?? ""); }
        public Visibility NoteVisibility => _note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ---- The buttons ----
        private ICommand _show, _second, _third, _main;
        private string _showTip = "", _secondText = "", _secondTip = "", _thirdText = "", _thirdTip = "", _mainText = "", _mainTip = "";
        public ICommand ShowCommand
        {
            get => _show;
            protected set
            {
                if (Set(ref _show, value))
                    OnChanged(nameof(ShowVisibility));
            }
        }
        public Visibility ShowVisibility => _show != null ? Visibility.Visible : Visibility.Collapsed;
        public string ShowTip { get => _showTip; protected set => Set(ref _showTip, value ?? ""); }
        public string SecondText { get => _secondText; protected set => Set(ref _secondText, value ?? ""); }
        public string SecondTip { get => _secondTip; protected set => Set(ref _secondTip, value ?? ""); }
        public ICommand SecondCommand
        {
            get => _second;
            protected set
            {
                if (Set(ref _second, value))
                    OnChanged(nameof(SecondVisibility));
            }
        }
        public Visibility SecondVisibility => _second != null ? Visibility.Visible : Visibility.Collapsed;
        public string ThirdText { get => _thirdText; protected set => Set(ref _thirdText, value ?? ""); }
        public string ThirdTip { get => _thirdTip; protected set => Set(ref _thirdTip, value ?? ""); }
        public ICommand ThirdCommand
        {
            get => _third;
            protected set
            {
                if (Set(ref _third, value))
                    OnChanged(nameof(ThirdVisibility));
            }
        }
        public Visibility ThirdVisibility => _third != null ? Visibility.Visible : Visibility.Collapsed;
        public string MainText { get => _mainText; protected set => Set(ref _mainText, value ?? ""); }
        public string MainTip { get => _mainTip; protected set => Set(ref _mainTip, value ?? ""); }
        public ICommand MainCommand
        {
            get => _main;
            protected set
            {
                if (Set(ref _main, value))
                    OnChanged(nameof(MainVisibility));
            }
        }
        public Visibility MainVisibility => _main != null ? Visibility.Visible : Visibility.Collapsed;

        // ---- For the tests: what a refresh made ----
        internal int Builds { get; private set; }
        internal string LastBuilt { get; private set; }

        private protected void Built(string what)
        {
            Builds++;
            LastBuilt = what;
        }

        // The navy whose papers a side's are (its first nation's, as the paper's department: OrderBriefing.SideNavy), or null.
        internal static string NavyIdOf(CampaignState state, string sideId)
        {
            string nation = state?.Definition?.Side(sideId)?.nations?.FirstOrDefault();
            return Commanders.Book(state).NavyOfNation(nation)?.id;
        }

        // The naval message parsed, on the game's paper, the navy's crest at its head. ((Rework Q3.4) The contact's Briefing tab too.)
        internal static FrameworkElement OnPaper(Briefing briefing, string navyId, IPaperPictures pictures, out bool hasCrest)
        {
            hasCrest = false;
            FrameworkElement paper = XamlLoader.Parse(BriefingPaper.Paper(briefing));
            if (paper is Border border && pictures?.Paper() is ImageSource picture)
                border.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            if (navyId != null && paper.FindName(BriefingPaper.CrestName) is Image crest && pictures?.Emblem(navyId) is ImageSource emblem)
            {
                crest.Source = emblem;
                crest.Visibility = Visibility.Visible;
                hasCrest = true;
            }
            return paper;
        }

        // The paper, made once: the naval message parsed, on the game's paper, the navy's crest at its head, the order's area beside the text
        // (`area`: an order with an area, else none); a paper that can't be made says `failed` instead (and the log why).
        private protected void MakePaper(Briefing briefing, string navyId, CampaignSim sim, AdmiraltyOrder area, string failed)
        {
            Built("paper");
            HasChart = HasCrest = false;
            try
            {
                if (briefing == null)
                    throw new InvalidOperationException("no paper");
                FrameworkElement paper = OnPaper(briefing, navyId, _pictures, out bool crest);
                HasCrest = crest;
                if (area != null && paper.FindName(BriefingPaper.AsideName) is Border aside && Chart(sim, area) is FrameworkElement chart)
                {
                    aside.Child = chart;
                    aside.Visibility = Visibility.Visible;
                    HasChart = true;
                }
                Paper = paper;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{GetType().Name}: the paper not laid out: {e}");
                Paper = new TextBlock { Text = failed, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
            }
            OnChanged(nameof(Paper));
        }

        // The order's area on a small chart (as the ADMIRALTY window's: the heightmap's sea and land round it, the area in sand, the threat
        // reported in red, the bases near it, ours blue and theirs red with their names), a little askew as if pinned to the paper, "AREA OF
        // THE ORDER" under it; null without an area, a heightmap or the picture.
        private FrameworkElement Chart(CampaignSim sim, AdmiraltyOrder focus)
        {
            if (!AdmiraltyList.HasArea(focus) || sim?.Nav?.Heights == null || _pictures == null)
                return null;
            CampaignState state = sim.State;
            GeoBounds bounds = state.Definition.bounds;
            // ((Rework G10) A front's chart is the line and its name, no circle, framed round the stretch being fought, and reads as the briefing's.)
            bool front = focus.IsAirSupport;
            StartMap.Frame frame = AdmiraltyList.ChartFrame(focus.Area, Math.Max(focus.AreaNm, focus.AreaEastNm), focus.ThreatArea, focus.ThreatNm, bounds, ChartSide, ChartSide);
            byte[] mask = AdmiraltyList.ChartMask(frame, sim.Nav.Heights.At, bounds, ChartSide, ChartSide);
            if (!(_pictures.Chart(mask, ChartSide, ChartSide) is ImageSource image))
                return null;
            string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
            double perNm = AdmiraltyList.PerNm(frame, ChartSide);
            var x = new StringBuilder();
            x.Append("<StackPanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"")
                .Append($" Width=\"{ChartSide + 6}\">");
            x.Append($"<Grid Width=\"{ChartSide}\" Height=\"{ChartSide}\" HorizontalAlignment=\"Left\" RenderTransformOrigin=\"0.5,0.5\">");
            x.Append("<Grid.RenderTransform><RotateTransform Angle=\"1.2\"/></Grid.RenderTransform>");
            x.Append("<Border Background=\"#59000000\" Margin=\"4,5,-4,-5\"/>");
            x.Append($"<Canvas Width=\"{ChartSide}\" Height=\"{ChartSide}\" ClipToBounds=\"True\">");
            x.Append($"<Image x:Name=\"PaperChartImage\" Width=\"{ChartSide}\" Height=\"{ChartSide}\" Stretch=\"Fill\"/>");
            void Circle(double lat, double lon, double nm, string fill, string stroke, string dash)
            {
                (double cx, double cy) = AdmiraltyList.Place(frame, lat, lon, ChartSide, ChartSide);
                double size = Math.Max(14, 2 * nm * perNm);
                x.Append($"<Ellipse Canvas.Left=\"{F(cx - size / 2)}\" Canvas.Top=\"{F(cy - size / 2)}\" Width=\"{F(size)}\" Height=\"{F(size)}\" Fill=\"{fill}\""
                         + $" Stroke=\"{stroke}\" StrokeThickness=\"1.5\"{dash}/>");
            }
            if (focus.ThreatNm > 0)
                Circle(focus.ThreatArea.Lat, focus.ThreatArea.Lon, focus.ThreatNm, "#33D35B55", "{DynamicResource Brush.Theirs}", " StrokeDashArray=\"4,3\"");
            if (!front)
                Circle(focus.Area.Lat, focus.Area.Lon, Math.Max(10, focus.AreaNm), "#30C8B07A", "{DynamicResource Brush.Foreground.Emphasis}", "");
            else
            {
                if (sim.Fronts?.On == true && AdmiraltyList.FrontLineOnChart(sim.Fronts, frame, ChartSide, ChartSide) is string line)
                    x.Append($"<Path Data=\"{line}\" Stroke=\"#FFD35B55\" StrokeThickness=\"2\" IsHitTestVisible=\"False\"/>");
                (double fx, double fy) = AdmiraltyList.Place(frame, focus.Area.Lat, focus.Area.Lon, ChartSide, ChartSide);
                x.Append($"<TextBlock Canvas.Left=\"{F(Math.Max(4, fx - 34))}\" Canvas.Top=\"{F(Math.Max(4, fy - 40))}\" Text=\"{System.Security.SecurityElement.Escape(focus.SiteName)}\" FontSize=\"11\""
                         + " Foreground=\"{DynamicResource Brush.Foreground.Highlight}\" TextWrapping=\"NoWrap\"/>");
            }
            int pins = 0;
            // ((Rework G7) A strike's: its target's own name alone at a place of two, and few others.)
            bool strike = focus.Kind == OrderKind.LandStrike;
            foreach (BaseDefinition b in state.Definition.bases.OrderBy(b => Core.Geo.GeoPoint.DistanceNm(new Core.Geo.GeoPoint(b.lat, b.lon), focus.Area)))
            {
                (double px, double py) = AdmiraltyList.Place(frame, b.lat, b.lon, ChartSide, ChartSide);
                if (px < 8 || px > ChartSide - 60 || py < 8 || py > ChartSide - 14)
                    continue;
                if (strike && !focus.IsSite && (state.Definition.ColocatedPort(b)?.id == focus.BaseId || state.Definition.ColocatedAirfield(b)?.id == focus.BaseId))
                    continue;
                string brush = state.OwnerOf(b.id) == state.PlayerSideId ? "{DynamicResource Brush.Ours}" : "{DynamicResource Brush.Theirs}";
                x.Append($"<Ellipse Canvas.Left=\"{F(px - 4)}\" Canvas.Top=\"{F(py - 4)}\" Width=\"8\" Height=\"8\" Fill=\"{brush}\" Stroke=\"#FF0E1216\" StrokeThickness=\"1\"/>");
                x.Append($"<TextBlock Canvas.Left=\"{F(px + 6)}\" Canvas.Top=\"{F(py - 8)}\" Text=\"{System.Security.SecurityElement.Escape(b.name)}\" FontSize=\"11\""
                         + " Foreground=\"{DynamicResource Brush.Foreground.Highlight}\" TextWrapping=\"NoWrap\"/>");
                if (++pins >= (strike ? 2 : 5))
                    break;
            }
            x.Append("</Canvas></Grid>");
            x.Append($"<TextBlock Text=\"{(front ? "FRONT" : strike ? "TARGET" : "AREA")} OF THE ORDER\" FontSize=\"11\" TextAlignment=\"Center\" HorizontalAlignment=\"Center\" Margin=\"0,10,0,0\"/>");
            x.Append("</StackPanel>");
            FrameworkElement chart = XamlLoader.Parse(x.ToString());
            if (chart.FindName("PaperChartImage") is Image picture)
                picture.Source = image;
            return chart;
        }
    }
}
