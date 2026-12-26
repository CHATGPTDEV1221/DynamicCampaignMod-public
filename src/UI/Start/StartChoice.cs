using System.Collections.Generic;
using System.Windows.Input;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Start
{
    // ((Rework M1d) One option of the start and setup screens' choices: a mode card (Career, Theatre Commander), a segment of a
    // segmented choice (the delegation preset, the background, the nation). The chosen one is told by its orange edge, fill and text only (no
    // dot marks a chosen option). Explicit colours: the game's menu has no campaign-screen brushes.
    public class StartChoice : Observable
    {
        internal static readonly Color Orange = Color.FromArgb(255, 240, 160, 48);
        private static readonly Brush OrangeBrush = new SolidColorBrush(Orange), ChosenFill = new SolidColorBrush(Color.FromArgb(255, 46, 37, 22)),
            PlainFill = new SolidColorBrush(Color.FromArgb(255, 34, 38, 43)), PlainEdge = new SolidColorBrush(Color.FromArgb(255, 70, 76, 84)),
            PlainInk = new SolidColorBrush(Color.FromArgb(255, 232, 232, 232));

        public string Id { get; internal set; }
        public string Name { get; internal set; }
        // A mode card's line under its name.
        public string Text { get; internal set; }
        public string Tip { get; internal set; }
        // A nation's flag (null: none).
        public TextureSource Flag { get; internal set; }
        public Visibility FlagVisibility => Flag != null ? Visibility.Visible : Visibility.Collapsed;
        public ICommand Command { get; internal set; }
        public bool Enabled { get; internal set; } = true;
        public float Opacity => Enabled ? 1f : 0.55f;

        private bool _selected;
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                {
                    OnChanged(nameof(Fill));
                    OnChanged(nameof(Edge));
                    OnChanged(nameof(Ink));
                    OnChanged(nameof(On));
                    OnChanged(nameof(ChosenVisibility));
                    OnChanged(nameof(EdgeThickness));
                }
            }
        }

        public Brush Fill => Selected ? ChosenFill : PlainFill;
        public Brush Edge => Selected ? OrangeBrush : PlainEdge;
        public Brush Ink => Selected ? OrangeBrush : PlainInk;
        // ((Rework Q4.3) A segment of the shared switch (Kit/StripStyles' SegmentItem); a mode card's CHOSEN and frame, 2 px chosen, 1 not.)
        // ((Rework Q4.3) Orange is for what is chosen: a filled star in the game's sand.)
        private static readonly Brush SandBrush = new SolidColorBrush(Color.FromArgb(255, 0xd5, 0xa8, 0x76));
        internal static Brush Star(bool filled) => filled ? SandBrush : PlainEdge;
        public bool On => Selected;
        public Visibility ChosenVisibility => Selected ? Visibility.Visible : Visibility.Collapsed;
        public Thickness EdgeThickness => new Thickness(Selected ? 2 : 1);

        // The one of `choices` whose Id is `id` chosen, the others not.
        internal static void Pick(IEnumerable<StartChoice> choices, string id)
        {
            foreach (StartChoice choice in choices)
                choice.Selected = choice.Id == id;
        }
    }

    // ((Rework Q4.3) A mode card of the start screen: what it means in a line and three, and its picture. (No ships,
    // something new inside the cards.) Career's photograph with its caption beside
    // the ladder RANK IS COMMAND (Rungs); Theatre Commander's chart of the theatre with its bases, his rank, fleets, bases and fronts in a line
    // under his flag, and THEY REPORT TO YOU (Admirals).
    public sealed class StartMode : StartChoice
    {
        public string Sub { get; internal set; }
        public Visibility DescriptionVisibility { get; internal set; } = Visibility.Visible;
        // A narrow screen: a line each, trimmed (their whole words on hover), less room round them.
        private bool _compact;
        public bool Compact { get => _compact; internal set { if (Set(ref _compact, value)) OnChanged(nameof(LinesMargin)); } }
        public Thickness LinesMargin => Compact ? new Thickness(14, 6, 14, 6) : new Thickness(20, 12, 20, 14);
        public List<string> Lines { get; internal set; } = new List<string>();
        public ImageSource Photo { get; internal set; }
        public Visibility PhotoVisibility => Photo != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoPhotoVisibility => Photo != null ? Visibility.Collapsed : Visibility.Visible;
        // ("Captain, US Navy": the caption's one line; no second line with the kind of command.)
        public string PhotoRank { get; internal set; }
        public Geometry OursMarks { get; internal set; }
        public Geometry TheirsMarks { get; internal set; }
        private ImageSource _chart;
        public ImageSource Chart { get => _chart; internal set => Set(ref _chart, value); }

        // Career: the ladder, top rank first, the start at its foot. (The fixer's round) The line joining its dots is drawn in the rungs, each
        // its halves above and below its own dot (StartRung.LineAboveVisibility, LineBelowVisibility), so it starts and ends at the real dots
        // whatever height a rung's words give it; from the dot above the start's to the start's it turns orange (the view's LadderTurnHead and
        // LadderTurnFoot, by StartRung.AboveStart and Start).
        public List<StartRung> Rungs { get; } = new List<StartRung>();
        public Visibility LadderVisibility => Rungs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // (Five rungs of 58 in 290: five ranks, the four-star rank on top.)
        internal const float LadderHeight = 290, RungHeight = 58;

        // Theatre Commander: his flag and "Admiral · 5 fleets · 64 bases · 4 fronts"; the commanders who report to him.
        public string TheatreLine { get; internal set; }
        public StartRung TopFlag { get; internal set; }
        public List<StartAdmiral> Admirals { get; } = new List<StartAdmiral>();
        public Visibility AdmiralsVisibility => Admirals.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // (A rung of Career's ladder: the rank in his navy's words, what it commands, the command flag the map flies over its holder
    // (Core/Sim/CommandFlags' outline and stars, drawn in gold), the start's rung larger and orange (Start; the colours in the view).
    public sealed class StartRung
    {
        public string Rank { get; internal set; }
        public string What { get; internal set; }
        public Geometry Outline { get; internal set; }
        public Geometry Stars { get; internal set; }
        public bool Start { get; internal set; }
        // The top rung; the one just above the start's (its lower half and the start's upper half turn orange).
        public bool Top { get; internal set; }
        public bool AboveStart { get; internal set; }
        // The line's halves this rung draws: above its dot unless it is the top rung, below unless it is the start's (the foot).
        public Visibility LineAboveVisibility => Top ? Visibility.Collapsed : Visibility.Visible;
        public Visibility LineBelowVisibility => Start ? Visibility.Collapsed : Visibility.Visible;
        public string FlagTip { get; internal set; }
        // Its height on the ladder: 58 (a rung whose words run to two lines grows by the few pixels it needs).
        public float Height => StartMode.RungHeight;
    }

    // (A commander who reports to the Theatre Commander: his portrait, "V-Adm. J. Halvorsen", the fleet he runs.
    public sealed class StartAdmiral
    {
        public ImageSource Portrait { get; internal set; }
        public string Title { get; internal set; }
        public string Post { get; internal set; }
    }
}
