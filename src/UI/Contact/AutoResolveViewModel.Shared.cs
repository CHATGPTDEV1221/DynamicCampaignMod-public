using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Contact
{
    public sealed partial class AutoResolveViewModel
    {
        private readonly Action<bool> _remoteFight;
        // Back and reopening can expose identical odds in the same encounter.
        // A reply belongs to one opening, across all its estimate updates.
        private string _opening;
        internal string OpeningKey => _opening ??= Guid.NewGuid().ToString("N");

        internal string ApplySharedDecision(Decision d, string deployment)
        {
            if (_remoteFight != null || deployment == null || d.Key != deployment || d.Expected != OpeningKey)
                return CampaignDecisions.Changed;
            switch (d.Kind)
            {
                case "odds-fight": FightToEnd = d.On; break;
                case "odds-back" when d.On == FightToEnd: BackCommand.Execute(null); break;
                case "resolve" when d.On == FightToEnd: ResolveCommand.Execute(null); break;
                default: return CampaignDecisions.Changed;
            }
            return null;
        }
        private sealed class Side
        {
            public string Name, Nation, Line, Tip, Note;
            public bool ShowNote;
            public List<Unit> Units;
            public List<Rating> Ratings;
        }
        private sealed class Unit
        {
            public string Name, Sub, Tip, Ini, Nation, Placeholder;
            public bool Unknown;
        }
        private sealed class Rating { public string Name; public int Count, Maximum; }
        private sealed class Range { public string Text; public double Low, Span, Mark; public bool Visible; }
        private sealed class Figure { public string Key, Value, Sub, Tip; public bool Warn, Caution; }
        private sealed class Display
        {
            public string Opening, Context, Verdict, VerdictLine, Tone;
            public bool Fight, Others;
            public List<Figure> Figures;
            public Side Friendly, Enemy;
            public Range[] Bars;
        }
        internal string Share()
        {
            Side Read(OddsSide s) => new Side
            {
                Name = s.Name, Nation = s.Nation, Line = s.Line, Tip = s.LineTip, Note = s.RatingsNote,
                ShowNote = s.RatingsNoteVisibility == Visibility.Visible,
                Units = s.Rows.Select(r => new Unit
                {
                    Name = r.Name, Sub = r.Sub, Tip = r.Tip, Unknown = r.Unknown, Placeholder = r.Placeholder,
                    Ini = r.Unknown ? null : r.Ini, Nation = r.Unknown ? null : r.Nation
                }).ToList(),
                Ratings = s.Ratings.Select(r => new Rating { Name = r.Name, Count = r.Count, Maximum = r.Maximum }).ToList()
            };
            return GuestProjection.Pack(new Display
            {
                Opening = OpeningKey, Context = Context, Verdict = Verdict, VerdictLine = VerdictLine, Tone = Tone, Fight = FightToEnd,
                Others = OthersVisibility == Visibility.Visible, Friendly = Read(OurSide), Enemy = Read(EnemySide),
                Figures = Kpis.Select(k => new Figure
                    { Key = k.Key, Value = k.Value, Sub = k.Sub, Tip = k.Tip, Warn = k.Warn, Caution = k.Caution }).ToList(),
                Bars = new[] { OursRange, TheirsRange, OthersRange }.Select(b => new Range
                {
                    Text = b.Figures, Visible = b.BarVisibility == Visibility.Visible, Low = b.Before.Value,
                    Span = b.Span.Value, Mark = b.Mark.Value
                }).ToArray()
            });
        }

        // Use the public odds already displayed by the host. The guest never runs
        // estimates from a partial campaign or receives the hidden tactical plan.
        internal AutoResolveViewModel(CampaignSim sim, IFleetPictures pictures, string data, int encounter,
            string key, Func<(double Width, double Height)> size)
        {
            var view = GuestProjection.Unpack<Display>(data);
            OddsSide Make(Side side, bool ours)
            {
                var result = new OddsSide(side.Name, side.Nation == null ? null : pictures.Flag(side.Nation), ours)
                {
                    Line = side.Line, LineTip = side.Tip, RatingsNote = side.Note,
                    RatingsNoteVisibility = side.ShowNote ? Visibility.Visible : Visibility.Collapsed
                };
                foreach (var unit in side.Units)
                {
                    var row = new OddsUnitRow
                    {
                        Name = unit.Name, Sub = unit.Sub, Tip = unit.Tip, Unknown = unit.Unknown, Placeholder = unit.Placeholder,
                        Profile = unit.Ini == null ? null : pictures.Profile(unit.Ini),
                        Flag = unit.Nation == null ? null : pictures.Flag(unit.Nation)
                    };
                    if (unit.Ini != null && pictures.HasReference(unit.Ini))
                        row.ReferenceCommand = Command("Unit reference", () => pictures.OpenReference(unit.Ini));
                    result.Rows.Add(row);
                }
                foreach (var r in side.Ratings) result.Ratings.Add(new OddsRating(r.Name, r.Count, r.Maximum, ours));
                return result;
            }
            _size = size;
            OurSide = Make(view.Friendly, true);
            EnemySide = Make(view.Enemy, false);
            OurName = OurSide.Name;
            EnemyName = EnemySide.Name;
            OurFlag = OurSide.Flag;
            EnemyFlag = EnemySide.Flag;
            Context = view.Context;
            OursRange = new OddsRange("Ours", true);
            TheirsRange = new OddsRange("Theirs", false);
            OthersRange = new OddsRange("Ours, with the unseen groups", true);
            OthersVisibility = view.Others ? Visibility.Visible : Visibility.Collapsed;
            int i = 0;
            foreach (var bar in new[] { OursRange, TheirsRange, OthersRange })
            {
                var b = view.Bars[i++];
                bar.Restore(b.Text, b.Visible, b.Low, b.Span, b.Mark);
            }
            foreach (var k in view.Figures)
            {
                var figure = new Kpi();
                figure.Fill(k.Key, k.Value, k.Sub, k.Warn, k.Tip, k.Caution);
                Kpis.Add(figure);
            }
            Verdict = view.Verdict;
            VerdictLine = view.VerdictLine;
            Tone = view.Tone;
            _fightToEnd = view.Fight;
            bool waiting = false;
            void Choose(string kind, bool on)
            {
                if (waiting || sim.RemoteSeat?.Pending.EditingDeployment == true) return;
                waiting = true;
                VerdictLine = "Waiting for the host to confirm the decision.";
                void Complete(string error)
                {
                    waiting = false;
                    VerdictLine = error ?? view.VerdictLine;
                }
                string refusal = sim.Decide(new Decision { Kind = kind, Id = encounter, Key = key, Expected = view.Opening, On = on }, Complete);
                if (refusal != null) Complete(refusal);
            }
            _remoteFight = value => Choose("odds-fight", value);
            ResolveCommand = Command("Resolve", () => Choose("resolve", FightToEnd));
            BackCommand = Command("Back", () => Choose("odds-back", FightToEnd));
            Refresh();
        }
    }
}
