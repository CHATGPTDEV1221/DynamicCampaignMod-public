using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Honours;
using DynamicCampaignMod.UI.Report;
using Noesis;

namespace DynamicCampaignMod.UI.Ending
{
    // A block of the front page: its heading and lines (Core/Sim/WarEndPage).
    public sealed class EndBlock
    {
        public string Title { get; internal set; }
        public List<string> Lines { get; internal set; }
    }

    // A figure beside the front page: key, value, the line under it, the recap's full text in its tip.
    public sealed class EndTile
    {
        public string Key { get; internal set; }
        public string Value { get; internal set; }
        public string Sub { get; internal set; }
        public string Tip { get; internal set; }
    }

    // ((Rework G6) A line of "Your career": its label and value.)
    public sealed class EndFact
    {
        public string Label { get; internal set; }
        public string Value { get; internal set; }
    }

    // The end of the campaign (0.21, Sim/Victory; the new rules' tiers, Rework D2), shown once by CampaignUI.ShowVictory, Continue closing it: the
    // campaign goes on.
    // ((Rework Q4.4: the ending as a full end-of-war screen on the game's paper) As drawn: the front page
    // on the game's paper (Kit/PaperStyles.xaml, IPaperPictures): newspaper and date, headline, the line under it, how it ended beside the war will
    // chart of the whole war (hourly, as the Victory window's; the talks' level), the end-of-war paper's sections in two columns. Under the
    // classic rules the campaign's story, the objectives held in the chart's place, the figures. Beside it the result in its tone, its line, the
    // recap's four figures, "Your honours" with the game's ribbons, the one line with its (i) and CONTINUE in sand. All the words and figures are
    // Core/Sim/WarEndPage's, made once; a page that can't be made says so (the log has why). The view's size follows the room (at most the
    // designed size): the only thing a refresh looks at, two numbers compared, nothing made.
    // ((Rework G6) In Career "Your career" beside the honours (portrait, final and highest
    // rank, last post, promotions, reliefs, declines, his command's battles and losses, points, a closing line in his superior's voice), built once with the
    // page; and in every mode the choice: the player decides whether to continue or to end the game (CONTINUE THE AFTERMATH,
    // today's Continue; END THE CAMPAIGN: the main menu, the saves kept).
    public sealed class VictoryViewModel : PaperViewModel
    {
        public const double MostWidth = 1400, MostHeight = 930;
        public const double RibbonWidth = 60, RibbonHeight = 15;
        // Who holds the ribbons' pictures (Kit/MedalArt, released as the page goes: CampaignUI.ShowVictory).
        public const string RibbonOwner = "end of the war";
        // The chart's box in the paths' units; stretched to its place (Stretch="Fill").
        public const double ChartWidth = 780, ChartHeight = 120;

        private readonly Func<(double Width, double Height)> _size;
        private double _viewWidth, _viewHeight;

        internal VictoryViewModel(CampaignSim sim, IPaperPictures pictures, Func<AwardDefinition, int, ImageSource> ribbon, Func<(double Width, double Height)> size, Action close,
                                  Func<ImageSource> portrait = null, Action endCampaign = null)
            : base(pictures)
        {
            _size = size;
            CampaignState state = sim.State;
            WarEndPage page;
            ImageSource face = null;
            // (All that can fail in here: VictoryShown is set as this is made, a throw would lose the page for good.)
            try
            {
                page = WarEndPage.Of(state);
                if (state.NewRules)
                    Chart(state);
                Honours(state, ribbon);
                if (page.YourCareer != null)
                    face = portrait?.Invoke();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"End of the war not laid out: {e}");
                page = WarEndPage.Plain(state);
                Failed = true;
                OurLine = TheirLine = TalksLine = null;
                OurLineData = TheirLineData = "";
                Honours(new List<(AwardDefinition Definition, Award Latest, int Count)>(), state, null);
            }
            Heading = page.Result;
            Tone = page.Tone;
            Masthead = page.Masthead;
            Headline = page.Headline;
            Deck = page.Deck;
            DeckVisibility = Shown(!string.IsNullOrEmpty(page.Deck));
            ResultLine = page.ResultLine;
            Lead = page.Lead;
            Left = Blocks(page.Left);
            Right = Blocks(page.Right);
            Closing = page.Closing ?? "";
            ClosingVisibility = Shown(Closing.Length > 0);
            Signed = page.Signed ?? "";
            SignedVisibility = Shown(Signed.Length > 0);
            Tiles = page.Tiles.Select(t => new EndTile { Key = t.Key, Value = t.Value, Sub = t.Sub, Tip = t.Tip }).ToList();
            FiguresVisibility = Shown(Tiles.Count > 0);
            RecapTip = page.RecapBasis ?? "";
            if (pictures?.Paper() is ImageSource picture)
                PaperBrush = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            ChartVisibility = Shown(state.NewRules && !Failed);
            ObjectivesVisibility = Shown(!state.NewRules && !Failed);
            ObjectivesText = $"{page.ObjectivesHeld} of {page.ObjectivesNeeded}";
            HeldWidth = new GridLength(Math.Max(0, page.ObjectivesHeld), GridUnitType.Star);
            RestWidth = new GridLength(Math.Max(0, page.ObjectivesNeeded - page.ObjectivesHeld), GridUnitType.Star);
            WarEndPage.CareerEnd career = page.YourCareer;
            CareerVisibility = Shown(career != null);
            CareerName = career?.Name ?? "";
            CareerFacts = Facts(career?.Facts);
            CareerFigures = Facts(career?.Figures);
            CareerClosing = career?.Closing ?? "";
            CareerSigned = career?.Signed ?? "";
            CareerPortrait = face;
            CareerPortraitVisibility = Shown(face != null);
            if (sim.GuestView)
            {
                MainText = "CLOSE OUTCOME";
                MainTip = "Return to the shared map. The host controls the clock.";
                MainCommand = Command("Close outcome", close);
                if (endCampaign != null)
                {
                    SecondText = "LEAVE CAMPAIGN";
                    SecondTip = "Leave the session and return to the main menu. The host keeps campaign progress.";
                    SecondCommand = Command("Leave campaign", endCampaign);
                }
                Note = "The war is over. The host can continue the campaign.";
                NoteTip = "Closing this page only affects your view. The host controls saves and time.";
                Refresh();
                return;
            }
            MainText = "CONTINUE THE AFTERMATH";
            MainTip = state.NewRules ? "Close this page: the campaign goes on as a sandbox" : "Close this page: the campaign goes on";
            MainCommand = Command("Continue the campaign", close);
            if (endCampaign != null)
            {
                SecondText = "END THE CAMPAIGN";
                SecondTip = "Back to the main menu; your last save is kept";
                SecondCommand = Command("End the campaign", endCampaign);
            }
            // (The game is paused as the page opens (0.25, audit F51): CampaignUI.ShowVictory.)
            Note = "The war is over. Carry on in its aftermath, or end the campaign here.";
            NoteTip = state.NewRules
                ? "Continue: this page closes and the campaign goes on as a sandbox, the war will frozen and the result kept. End: back to the main menu, your last save kept."
                : "Continue: this page closes and the campaign goes on. End: back to the main menu, your last save kept.";
            Refresh();
        }

        private static List<EndFact> Facts(List<(string Label, string Value)> lines) =>
            lines == null ? new List<EndFact>() : lines.Select(l => new EndFact { Label = l.Label, Value = l.Value }).ToList();

        private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

        private static List<EndBlock> Blocks(List<WarEndPage.Block> blocks) => blocks.Select(b => new EndBlock { Title = b.Title, Lines = b.Lines }).ToList();

        // Both sides' lines over the whole war, as the Victory window's chart, the talks' level dashed. (Written once: the meters are frozen.)
        private void Chart(CampaignState state)
        {
            string player = state.PlayerSideId, enemy = WarEnding.EnemyOf(state, player);
            double scale = WarWill.Scale(state), talks = WarWill.TalksAt(state);
            OurLineData = VictoryList.LineData(WarWillView.Hourly(state, player), ChartWidth, ChartHeight, scale);
            TheirLineData = VictoryList.LineData(WarWillView.Hourly(state, enemy), ChartWidth, ChartHeight, scale);
            OurLine = Line(OurLineData);
            TheirLine = Line(TheirLineData);
            TalksLine = Geometry.Parse(VictoryList.LevelData(talks, ChartWidth, ChartHeight, scale));
            TalksCaption = $"TALKS AT {talks:0}";
            LastDay = $"DAY {WarPapers.DayOfWar(state, state.VictoryAt)}";
        }

        private static Geometry Line(string data) => data.Length == 0 ? null : Geometry.Parse(data);

        // His awards in the Career panel's order, each with its count, the game's ribbon at its designed size, and the names under them.
        private void Honours(CampaignState state, Func<AwardDefinition, int, ImageSource> ribbon) =>
            Honours(state.Service == null ? new List<(AwardDefinition Definition, Award Latest, int Count)>() : Awards.Rack(state), state, ribbon);

        private void Honours(List<(AwardDefinition Definition, Award Latest, int Count)> rack, CampaignState state, Func<AwardDefinition, int, ImageSource> ribbon)
        {
            Ribbons = rack.Select(r => new RibbonModel(state, r.Definition.id, ribbon?.Invoke(r.Definition, (int)Math.Ceiling(RibbonWidth * 2)), RibbonWidth, RibbonHeight, r.Count,
                                                       string.IsNullOrEmpty(r.Latest.Deed) ? r.Latest.Name : $"{r.Latest.Name}\n{r.Latest.Deed}")).ToList();
            HonourNames = string.Join(" · ", rack.Select(r => r.Count > 1 ? $"{r.Latest.Name} x{r.Count}" : r.Latest.Name));
            HonoursVisibility = Shown(rack.Count > 0);
            NoHonoursVisibility = Shown(rack.Count == 0);
        }

        internal bool Failed { get; }
        // (For the tests: what each side's line was made from.)
        internal string OurLineData { get; private set; } = "";
        internal string TheirLineData { get; private set; } = "";

        // ---- The front page ----
        public Brush PaperBrush { get; }
        public string Masthead { get; }
        public string Headline { get; }
        public string Deck { get; }
        public Visibility DeckVisibility { get; }
        public List<string> Lead { get; }
        public List<EndBlock> Left { get; }
        public List<EndBlock> Right { get; }
        public string Closing { get; }
        public Visibility ClosingVisibility { get; }
        public string Signed { get; }
        public Visibility SignedVisibility { get; }
        // The war will chart (new rules)
        public Visibility ChartVisibility { get; }
        public Geometry OurLine { get; private set; }
        public Geometry TheirLine { get; private set; }
        public Geometry TalksLine { get; private set; }
        public string TalksCaption { get; private set; } = "";
        public string LastDay { get; private set; } = "";
        // The objectives held in its place (classic rules)
        public Visibility ObjectivesVisibility { get; }
        public string ObjectivesText { get; }
        public GridLength HeldWidth { get; }
        public GridLength RestWidth { get; }

        // ---- Beside it ----
        public string ResultLine { get; }
        public List<EndTile> Tiles { get; }
        public Visibility FiguresVisibility { get; }
        public string RecapTip { get; }
        public List<RibbonModel> Ribbons { get; private set; }
        public string HonourNames { get; private set; }
        public Visibility HonoursVisibility { get; private set; }
        public Visibility NoHonoursVisibility { get; private set; }
        // ((Rework G6) Your career, Career only: set once in the constructor.)
        public Visibility CareerVisibility { get; }
        public ImageSource CareerPortrait { get; }
        public Visibility CareerPortraitVisibility { get; }
        public string CareerName { get; }
        public List<EndFact> CareerFacts { get; }
        public List<EndFact> CareerFigures { get; }
        public string CareerClosing { get; }
        public string CareerSigned { get; }

        // ---- The view's size, in the content's units ----
        public double ViewWidth { get => _viewWidth; private set => Set(ref _viewWidth, value); }
        public double ViewHeight { get => _viewHeight; private set => Set(ref _viewHeight, value); }

        public override void Refresh()
        {
            if (_size == null)
                return;
            var (width, height) = _size();
            ViewWidth = Math.Min(MostWidth, width);
            ViewHeight = Math.Min(MostHeight, height);
        }
    }
}
