using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Environment = System.Environment;

namespace DynamicCampaignMod.UI.Report
{
    // The battle report, shown on the campaign map after a battle (fought or auto-resolved), an air strike on a base, or reopened from the
    // battle history; and inside the battle viewer's ACTION REPORT tab. Bound by BattleReport.xaml.
    // ((Rework Q3.2) A full window, the strip windows' size (StripWindowViewModel.Sizes, at
    // most 1824 x 900, centred), or filling the viewer's report host: the shared header with the result as a banner word in its tone (VICTORY,
    // DEFEAT, DRAW, or "AIR STRIKE ON KADENA"), both sides' flags and names, one context line (where, when, how long, auto-resolved or played,
    // the settled line) and the KPIs POINTS, RENOWN (Career: PROMOTION) and WAR WILL (this battle's change each side as WarWill.OfReport tells it, left out where it
    // can't be told honestly); the tabs Losses / Timeline / Exchange / Electronic warfare / After the battle, those with nothing to show left out,
    // each its own one scroll. Losses: our losses beside theirs, each side's section line ("1 sunk · 1 damaged · value 48"), a row a loss as the
    // game's profile rows (the profile 96 x 38, the kind's symbol where the unit file isn't known: an older save, the fog; the flag, the name,
    // the class and a short line, its tag SUNK / SHOT DOWN / DESTROYED / DAMAGED in the game's Damage colours, its value), our kills credited
    // under ours (the campaign log's lines of this battle: who of ours, what), the key moments under theirs, the value balance under both;
    // the notices (landing, strike, in flight, airliners) a line each above. The footer: one line of the war-will or points effects, the rule in
    // its (i), CONTINUE in sand ("CONTINUE (n more)" while more wait, CLOSE when reopened).
    // Built once a report; Refresh only follows the window's size and the reports waiting, on change, and allocates nothing.
    public sealed class BattleReportViewModel : ViewModel
    {
        public const string LossesName = "Losses", TimelineName = "Timeline", ExchangeName = "Exchange", EwName = "Electronic warfare", AfterName = "After the battle";
        // The minus sign the window writes ("−3", not "-3").
        public const char Minus = '−';

        private readonly CampaignState _state;
        private readonly Func<int> _waiting;
        private readonly Func<(double Width, double Height)> _size;
        private int _waitingShown = -1;
        private string _continueText = "CONTINUE", _continueTip = "Close the report";
        private double _viewWidth = double.NaN, _viewHeight = double.NaN;
        private bool _detailOpen, _ewRadarsOpen;

        // `waiting`: how many more unseen reports wait after this one (read again each tick; null: reopened from the history, CLOSE). `size`: the
        // window's size as the strip windows' (null: inside the battle viewer, filling its report host).
        internal BattleReportViewModel(CampaignSim sim, IFleetPictures pictures, IPaperPictures kinds, BattleReport report, Func<int> waiting, Action close,
                                       Func<(double Width, double Height)> size = null,
                                       Core.Multiplayer.SharedReport detail = null, string summary = null)
        {
            _state = sim.State;
            _waiting = waiting;
            _size = size;
            Report = report;
            SideResult ours = report.Player, theirs = report.Enemy;
            Tone = report.IsStrike ? "Sand" : report.Outcome == "Victory" ? "Good" : report.Outcome == "Defeat" ? "Bad" : "";
            Outcome = report.Outcome.ToUpperInvariant();
            Context = $"{report.Where} · {TimeText.At(report.At)} · {report.Hours:0.0} h · {(report.AutoResolved ? "auto-resolved" : "played")}"
                      + (report.Settled != null ? $" · {BattleExit.ReportLine(report.Settled)}" : "");
            if (report.IsStrike)
            {
                string on = report.StrikeOn ?? report.Where.Replace(" (air strike)", "");
                Outcome = $"{(report.MissileStrike ? "MISSILE" : "AIR")} STRIKE ON {on.ToUpperInvariant()}";
                string by = report.Striker == null ? "" : report.Striker == ours.SideId ? "Our strike · " : "The enemy's strike · ";
                // ((Rework G7)A land site is no base.)
                Context = $"{by}{TimeText.At(report.At)} · settled over the {(report.SiteStrike ? "target" : "base")}, no battle (only fighters met on the way make one)";
            }
            // ("Ticonderoga lost for one enemy aircraft": the line on why, at the head of the losses.)
            var shared = detail ?? (sim.ReportPages.TryGetValue(report, out var pages)
                ? Core.Multiplayer.MapBriefing.Read<Core.Multiplayer.SharedReport>(pages) : null);
            string reason = shared?.Reason ?? BattleLogs.Reason(report) ?? "";
            Reason = reason.StartsWith(report.Outcome + ": ", StringComparison.Ordinal) ? Capital(reason.Substring(report.Outcome.Length + 2)) : Capital(reason);
            SideOf(ours, out string ourName, out string ourNation);
            SideOf(theirs, out string theirName, out string theirNation);
            OurName = ourName;
            EnemyName = theirName;
            OurFlag = ourNation == null ? null : pictures.Flag(ourNation);
            EnemyFlag = theirNation == null ? null : pictures.Flag(theirNation);

            // ---- Losses: the rows, the sections, the balance ----
            List<BattleLogs.DamageCard> damaged = shared?.Damage ?? BattleLogs.Damaged(report);
            // (A strike's defender: its aircraft were destroyed on the ground, not shot down. An older save's strike doesn't say who struck.)
            bool OnTheGround(SideResult side) => report.IsStrike && report.Striker != null && side.SideId != report.Striker;
            OurLosses = Rows(pictures, kinds, BattleLogs.Losses(ours), damaged.Where(d => d.Ours), true, OnTheGround(ours));
            EnemyLosses = Rows(pictures, kinds, BattleLogs.Losses(theirs), damaged.Where(d => !d.Ours), false, OnTheGround(theirs));
            bool damageKnown = report.Log != null || shared != null;
            // ((Rework G7)A strike on a land site has two sentences and nothing more: no "none lost · value 0" at the heads, and no "In it:" line, where
            // a far base's SAM sites would read as though they stood at the site after the PREVIEW said "never seen".)
            OurSection = report.SiteStrike ? "" : Section(OurLosses, ours.ValueLost, damageKnown, ours.LossCount);
            EnemySection = report.SiteStrike ? "" : Section(EnemyLosses, theirs.ValueLost, damageKnown, theirs.LossCount);
            // ((Rework G7)A site is no unit: "no units lost" must not read as though the strike did nothing.)
            SiteNote = report.SiteStrike && EnemyLosses.Count == 0 ? LandSites.TheirsLine : "";
            OurHead = report.SiteStrike ? "Ours" : "Our losses";
            EnemyHead = report.SiteStrike ? "Theirs" : "Their losses";
            OurNoLoss = report.SiteStrike ? "Nothing lost." : "No losses";
            OurPresent = !report.SiteStrike && ours.Present.Count > 0 ? "In it: " + string.Join(" · ", ours.Present) : "";
            EnemyPresent = !report.SiteStrike && theirs.Present.Count > 0 ? "In it: " + string.Join(" · ", theirs.Present) : "";
            EnemyFog = report.Fog ? Scoring.FogLine : "";
            double total = ours.ValueLost + theirs.ValueLost;
            OurShare = new GridLength(total < 0.5 ? 1 : (float)Math.Max(ours.ValueLost, 0), GridUnitType.Star);
            EnemyShare = new GridLength(total < 0.5 ? 1 : (float)Math.Max(theirs.ValueLost, 0), GridUnitType.Star);
            BalanceVisibility = total < 0.5 ? Visibility.Collapsed : Visibility.Visible;
            // ((Rework G7)A clean strike on a land site has the notice, its two sentences and the foot: "no value lost" under them would read as though it did nothing.)
            Balance = total >= 0.5 ? $"Value lost: ours {ours.ValueLost:0} · theirs {theirs.ValueLost:0}" : report.SiteStrike ? "" : "No value lost on either side";
            // (The notices, a line each: a landing's result, a strike's, the weapons settled as it was left, airliners and spy ships.)
            Notices = new List<NoticeItem>();
            if (summary != null)
            {
                Notices.Add(new NoticeItem { Text = summary, Tone = "Warn" });
                OurNoLoss = "Summary only";
                if (EnemyLosses.Count == 0) SiteNote = "Summary only";
            }
            if (!string.IsNullOrEmpty(report.Landing))
                Notices.Add(new NoticeItem { Text = report.Landing, Tone = "Warn" });
            if (!string.IsNullOrEmpty(report.Strike))
                Notices.Add(new NoticeItem { Text = report.Strike, Tone = "Warn", Site = report.SiteStrike });
            if (!string.IsNullOrEmpty(report.InFlight))
                Notices.Add(new NoticeItem { Text = $"As we left: {report.InFlight}.", Tone = "Warn" });
            foreach (string airliner in report.Airliners)
                Notices.Add(new NoticeItem { Text = airliner, Tone = "Bad" });
            // (Our kills credited: the campaign log's lines of this battle or strike, who of ours got them; the weapons are not kept a kill.)
            // (Credit is by kind, so the types of one kind share a row: "Knox × 2, VF-84 | 3 × MiG-23, Tu-16".)
            Kills = new List<KillItem>();
            var victims = new Dictionary<KillItem, List<(string Name, int Count)>>();
            foreach (LogEntry kill in _state.Log.Kills)
                if (kill.Engagement != 0 && kill.Engagement == report.EngagementId && !string.IsNullOrEmpty(kill.Credit))
                {
                    // (As the report saw it: a ship sunk unidentified is named in the campaign's statistics, not here,
                    // where the losses beside these rows say "Unidentified ship" (LogEntry.SeenAs). Two of them, of two classes and so two
                    // lines of the log, are one "2 × Unidentified ship" here, as before.)
                    string name = kill.SeenAs ?? kill.Name;
                    KillItem same = Kills.Find(k => k.Credit == kill.Credit);
                    if (same == null)
                    {
                        Kills.Add(same = new KillItem { Credit = kill.Credit });
                        victims[same] = new List<(string Name, int Count)>();
                    }
                    List<(string Name, int Count)> list = victims[same];
                    int at = list.FindIndex(v => v.Name == name);
                    if (at >= 0)
                        list[at] = (name, list[at].Count + kill.Count);
                    else
                        list.Add((name, kill.Count));
                    same.Victim = string.Join(", ", list.Select(v => v.Count > 1 ? $"{v.Count} × {v.Name}" : v.Name));
                }
            var (columns, ourCells, theirCells) = shared == null ? BattleLogs.Timeline(report)
                : (shared.Columns, shared.OurCells, shared.EnemyCells);
            KeyMoments = (shared?.Moments ?? BattleLogs.KeyMoments(report)).Select(c => new MomentItem
            {
                Title = c.Title, Tag = HalfHour(report, c.Band, shared?.Bands),
                Tip = string.Join(Environment.NewLine, new[] { BandWhen(report, columns, c.Band, shared?.Bands) }.Concat(c.Details).Where(s => !string.IsNullOrEmpty(s))),
                Tone = c.Edge == BattleLogs.FeedEdge.Loss ? "Bad" : c.Edge == BattleLogs.FeedEdge.Damage ? "Warn" : c.Edge == BattleLogs.FeedEdge.Ours ? "Ours" : "",
            }).ToList();

            // ---- Timeline: the bands as the viewer's columns, a row a side, sharing the width ----
            TimelineColumns = columns.Select(c => new TimelineColumnItem { Title = c.Head, Note = c.Note, Tip = c.Tip, Fought = c.Fought }).ToList();
            OurTimeline = ourCells.Select(Cell).ToList();
            EnemyTimeline = theirCells.Select(Cell).ToList();

            // ---- Exchange: its summary and the salvos a table a band, behind Salvo detail ----
            BattleLogs.View exchange = shared?.Exchange ?? BattleLogs.Render(report);
            ExchangeSummary = string.Join(Environment.NewLine, exchange.Summary);
            ExchangeMissing = exchange.Missing ?? "";
            Tables = exchange.Tables.Select(t => new ReportTableItem(t)).ToList();
            DetailCommand = Command("Show or hide the salvo detail", () =>
            {
                _detailOpen = !_detailOpen;
                OnChanged(nameof(DetailVisibility));
                OnChanged(nameof(DetailButtonText));
            });
            // ---- Electronic warfare: each side's jammers, decoys and SEAD; the radars jammed behind Radars jammed ----
            BattleLogs.EwView ew = shared?.Electronic ?? BattleLogs.Ew(report);
            EwMissing = ew.Missing ?? "";
            EwSides = ew.Sides.Select(s => new EwSideItem(s)).ToList();
            EwRadars = string.Join(Environment.NewLine + Environment.NewLine, EwSides.Where(s => s.Radars.Length > 0).Select(s => $"{s.RadarsTitle}:{Environment.NewLine}{s.Radars}"));
            EwRadarsCommand = Command("Show or hide the radars jammed", () =>
            {
                _ewRadarsOpen = !_ewRadarsOpen;
                OnChanged(nameof(EwRadarsButtonText));
                OnChanged(nameof(EwRadarsVisibility));
            });
            // ---- After the battle: our flights, the search and rescue, the enemy commander's intentions ----
            AfterBattle = string.Join(Environment.NewLine, report.AfterBattle);
            Rescue = report.Rescue ?? "";
            Intentions = string.Join(Environment.NewLine, report.Intentions);

            // ---- The tabs: only those with something to show; a tab not shown is never chosen (its content stays collapsed) ----
            var shown = new List<(string Name, string Tip)> { (LossesName, "Both sides' losses, our kills credited, the key moments") };
            if (TimelineColumns.Count > 0)
                shown.Add((TimelineName, "The battle half hour by half hour, a row a side"));
            if (ExchangeSummary.Length > 0 || ExchangeMissing.Length > 0)
                shown.Add((ExchangeName, "The exchange in a few lines, and every salvo band by band"));
            if (EwSides.Count > 0 || EwMissing.Length > 0)
                shown.Add((EwName, "Each side's jamming, decoys and anti-radiation missiles"));
            if (AfterBattle.Length > 0 || Rescue.Length > 0 || Intentions.Length > 0)
                shown.Add((AfterName, "What became of our flights, the search and rescue, what the enemy commander tried"));
            Tabs = new TabStrip(shown.ToArray());
            TabNames = shown.Select(t => t.Name).ToList();
            PanelTab TabOf(string name)
            {
                int i = TabNames.IndexOf(name);
                return i >= 0 ? Tabs[i] : new PanelTab { Name = name };
            }
            LossesTab = TabOf(LossesName);
            TimelineTab = TabOf(TimelineName);
            ExchangeTab = TabOf(ExchangeName);
            EwTab = TabOf(EwName);
            AfterTab = TabOf(AfterName);
            int lost = ours.LossCount + theirs.LossCount;
            LossesTab.Count = lost > 0 ? $"{lost}" : "";
            int afterLines = report.AfterBattle.Count + report.Intentions.Count + (Rescue.Length > 0 ? 1 : 0);
            AfterTab.Count = afterLines > 0 ? $"{afterLines}" : "";

            // ---- The KPIs, the footer ----
            Header = new PanelHeader(Outcome, null, Context, Tabs);
            // ((Rework G)Renown does nothing for a Career player: it stays off this window, the second tile what this battle's awards brought.)
            bool career = Career.On(_state);
            Header[0].Fill("Points", $"+{ours.Points}", "to spend", tip: "The points this battle earned us, to spend at the yards");
            if (career)
                FillPromotion(report);
            else
                Header[1].Fill("Renown", $"+{ours.Renown}", "towards the next rank", tip: "The renown this battle earned us, towards the next rank");
            var will = WarWill.OfReport(_state, report);
            WarWillShown = will.HasValue;
            if (will.HasValue)
            {
                var (ourWill, theirWill, ourCause, theirCause) = will.Value;
                Header[2].Fill("War will", $"them {Signed(theirWill)}", $"us {Signed(ourWill)}", tip: "What this battle's losses did to each side's war will");
                var parts = new List<string>();
                if (Math.Abs(theirWill) > 1e-9)
                    parts.Add($"The enemy's war will {Signed(theirWill)}{(theirCause.Length > 0 ? $" ({theirCause})" : "")}");
                if (Math.Abs(ourWill) > 1e-9)
                    parts.Add($"{(parts.Count > 0 ? "ours" : "Our war will")} {Signed(ourWill)}{(ourCause.Length > 0 ? $" ({ourCause})" : "")}");
                Effects = parts.Count > 0 ? string.Join("; ", parts) : "Neither side's war will moved";
            }
            else
                Effects = career ? $"+{ours.Points} points" : $"+{ours.Points} points · +{ours.Renown} renown";
            // ((Rework G7)A strike on a land site: the strike's own figures, war will only for a ministry, its foot line.)
            if (report.SiteStrike)
            {
                Header[0].Fill("Points", $"+{ours.Points}", "the strike", tip: "The points this strike earned us, to spend at the yards");
                // (A strike on a site earns no medal: in Career no second tile at all, the order's promotion points come with its outcome paper.)
                if (career)
                    Header[1].Clear();
                else
                    Header[1].Fill("Renown", $"+{ours.Renown}", "the strike", tip: "The renown this strike earned us, towards the next rank");
                if (will.HasValue)
                    Header[2].Fill("War will", report.StrikeWarWill != 0 ? $"−{Math.Abs(report.StrikeWarWill):0}" : "0", report.StrikeWarWill != 0 ? "theirs" : "unchanged",
                                   tip: "A strike on a land site moves war will only when it hits a ministry or broadcaster");
                Effects = report.StrikeFoot ?? Effects;
            }
            // (The rule in the (i), in words: the game's "UnitCostValue ÷ 20" meant nothing to a player, 0.22.)
            EarnedTip = $"Value: what the units were worth (a carrier far more than a frigate). Points to spend: {Scoring.PointShare * Scoring.PlayerBattleShare:P0} of the enemy value destroyed, "
                        + $"+{Scoring.BattlePoints(0, victory: true, player: true)} for a victory."
                        + (career ? "" : $" Renown (towards your next rank): {Scoring.RenownShare:P0} of the enemy value destroyed "
                                         + $"(our own losses take none away), +{Scoring.VictoryRenown} for a victory.")
                        + $" Merchants (and an enemy convoy's escort) count {Scoring.MerchantShare:P0}, halved again "
                        + $"for each other convoy hit in the {Scoring.ConvoyRewardHours:0} h before"
                        + (career ? "." : $"; an enemy patrol shot down again at the same station within {Scoring.CapRewardHours:0} h earns {Scoring.CapRewardShare:P0} of the renown.")
                        + (WarWillShown ? " War will: each side's losses in it (carriers and capital ships, other warships, aircraft by the ten, a convoy that lost half its ships) take from its meter." : "");
            CloseCommand = Command("Close report", close);
            Refresh();
        }

        internal BattleReport Report { get; }

        // ((Rework G)Career's PROMOTION tile: the points of the awards given for this battle (Awards.AfterBattle, by the battle's
        // engagement, in the same Battles.Apply that keeps the report, so always there by the time a report opens), the highest named. 0, a battle of none, matches nothing.)
        private void FillPromotion(BattleReport report)
        {
            List<Award> awards = report.EngagementId == 0 || _state.Service == null ? new List<Award>()
                : _state.Service.Awards.Where(a => a.Battle == report.EngagementId).OrderByDescending(a => a.Points).ToList();
            string sub = awards.Count == 0 ? "no award"
                : awards.Count == 1 ? awards[0].Name
                // ("Bronze Star, unit citation": the book's "Bronze Star Medal" would lose its second half to the box's ellipsis.)
                : awards.Count == 2 && awards[1].Kind == Core.Data.AwardBook.Unit ? $"{(awards[0].Name.EndsWith(" Medal") ? awards[0].Name.Substring(0, awards[0].Name.Length - 6) : awards[0].Name)}, unit citation"
                : $"{awards[0].Name}, +{awards.Count - 1} more";
            // (No promise of "no promotion points": a battle's rescues can bring up to 2 without an award, Rescues.Credit.)
            string tip = awards.Count == 0 ? "This battle brought no award."
                : $"What this battle's awards brought towards your next rank: {string.Join("; ", awards.Select(a => $"{a.Name} +{a.Points}"))}.";
            Header[1].Fill("Promotion", $"+{awards.Sum(a => a.Points)}", sub, tip: tip);
        }

        // ((Rework G7)A strike on a land site: the sides in plain ink, one line under the banner; the columns' heads in plain ink.)
        public bool SiteStrike => Report.SiteStrike;
        public Visibility SiteSidesVisibility => Report.SiteStrike ? Visibility.Visible : Visibility.Collapsed;
        public Visibility OtherSidesVisibility => Report.SiteStrike ? Visibility.Collapsed : Visibility.Visible;

        // ((Rework G7)The window's caption: a strike on a land site is no battle.)
        internal static string WindowTitle(BattleReport report) => !report.SiteStrike ? "Battle · report" : report.MissileStrike ? "Missile strike" : "Air strike";

        private void SideOf(SideResult side, out string name, out string nation)
        {
            Core.Data.SideDefinition definition = side == null ? null : _state.Definition.Side(side.SideId);
            name = definition?.name ?? "";
            nation = definition?.nations?.FirstOrDefault();
        }

        // "−3", "+1", "0" (one decimal when it has one).
        internal static string Signed(double value)
        {
            double rounded = Math.Round(value, 1);
            if (Math.Abs(rounded) < 0.05)
                return "0";
            double size = Math.Abs(rounded);
            string text = size.ToString(Math.Abs(size - Math.Round(size)) < 0.05 ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture);
            return (rounded < 0 ? Minus.ToString() : "+") + text;
        }

        private static string Capital(string s) => string.IsNullOrEmpty(s) ? "" : char.ToUpperInvariant(s[0]) + s.Substring(1);

        // A side's rows: its losses in the report's order, then its units damaged and afloat (the log's; none for a battle played to its end).
        private static List<LossRow> Rows(IFleetPictures pictures, IPaperPictures kinds, List<BattleLogs.LossCard> losses, IEnumerable<BattleLogs.DamageCard> damaged, bool ours, bool onTheGround)
        {
            var rows = new List<LossRow>();
            foreach (BattleLogs.LossCard card in losses)
            {
                var row = new LossRow { Name = card.Name, Lost = true };
                string line = card.Class;
                string tag = card.Kind == 'A' ? onTheGround ? "DESTROYED" : "SHOT DOWN" : card.Kind == 'L' ? "DESTROYED" : "SUNK";
                // (A loss of no shot: an aircraft that ran dry, named or unidentified ("Unidentified aircraft: out of fuel, ditched"); a field's
                // parked aircraft.)
                string dryName = $": {BattleFuel.FuelOutText}";
                if (card.Name.EndsWith(dryName, StringComparison.Ordinal))
                {
                    row.Name = card.Name.Substring(0, card.Name.Length - dryName.Length);
                    line = BattleFuel.FuelOutText;
                }
                if (line.EndsWith(BattleFuel.FuelOutText, StringComparison.Ordinal))
                    tag = "LOST";
                if (line.StartsWith("parked at", StringComparison.Ordinal))
                    tag = "DESTROYED";
                row.Tag = tag;
                Picture(row, pictures, kinds, card.UnitIni, card.Nation, card.Kind, ours, line);
                // (A value a row where it is kept: an unidentified enemy's isn't, it would tell what it was.)
                row.Value = double.IsNaN(card.Value) ? "" : $"{card.Value:0}";
                rows.Add(row);
            }
            foreach (BattleLogs.DamageCard card in damaged)
            {
                var row = new LossRow { Name = card.Name, Tag = "DAMAGED", Value = "" };
                Picture(row, pictures, kinds, card.UnitIni, card.Nation, card.Kind, ours, ours ? $"{card.Percent} % damage" : "damaged");
                rows.Add(row);
            }
            return rows;
        }

        // A row's picture: the game's profile and type once the unit file is known, else the map's symbol of its kind; its flag; its Ref.
        private static void Picture(LossRow row, IFleetPictures pictures, IPaperPictures kinds, string unitIni, string nation, char kind, bool ours, string line)
        {
            string type = "";
            if (!string.IsNullOrEmpty(unitIni))
            {
                row.Profile = pictures.Profile(unitIni);
                var (abbreviation, typeName, _) = pictures.TypeOf(unitIni);
                type = (kind == 'S' || kind == 'U') && !string.IsNullOrEmpty(abbreviation) ? abbreviation : typeName ?? "";
                string ini = unitIni;
                row.ReferenceCommand = pictures.HasReference(unitIni) ? Command("Unit reference", () => pictures.OpenReference(ini)) : null;
            }
            row.Placeholder = kind == 'U' ? "SUB" : kind == 'A' ? "AIR" : kind == 'L' ? "LAND" : "SHIP";
            row.Icon = row.Profile == null ? kinds?.KindIcon(kind, ours) : null;
            row.Flag = nation == null ? null : pictures.Flag(nation);
            row.Line = string.Join(" · ", new[] { type, line }.Where(s => !string.IsNullOrEmpty(s)));
        }

        // "1 sunk · 2 shot down · 1 damaged · value 48"; "none lost · value 0".
        private static string Section(List<LossRow> rows, double value, bool damageKnown, int lost)
        {
            if (lost > 0 && rows.Count == 0) return $"{lost} lost · value {value:0}";
            int sunk = rows.Count(r => r.Tag == "SUNK"), down = rows.Count(r => r.Tag == "SHOT DOWN"), destroyed = rows.Count(r => r.Tag == "DESTROYED"),
                dry = rows.Count(r => r.Tag == "LOST"), damaged = rows.Count(r => r.Tag == "DAMAGED");
            var parts = new List<string>();
            if (sunk > 0)
                parts.Add($"{sunk} sunk");
            if (down > 0)
                parts.Add($"{down} shot down");
            if (destroyed > 0)
                parts.Add($"{destroyed} destroyed");
            if (dry > 0)
                parts.Add($"{dry} lost to fuel");
            if (parts.Count == 0)
                parts.Add("none lost");
            if (damaged > 0)
                parts.Add($"{damaged} damaged");
            else if (damageKnown)
                parts.Add("none damaged");
            parts.Add($"value {value:0}");
            return string.Join(" · ", parts);
        }

        // "HH 2": a key moment's half hour.
        private static string HalfHour(BattleReport report, int band, List<int> shared = null)
        {
            int half = (shared ?? report.Log?.Bands)?.IndexOf(band) ?? -1;
            return half < 0 ? "" : $"HH {half + 1}";
        }

        // "Half hour 1 · 100 nm, from 80 · long range": a key moment's band in the timeline's words.
        private static string BandWhen(BattleReport report, List<BattleLogs.BandColumn> columns, int band, List<int> shared = null)
        {
            int half = (shared ?? report.Log?.Bands)?.IndexOf(band) ?? -1;
            double nm = ExchangeLog.NmOf(band);
            BattleLogs.BandColumn column = columns.FirstOrDefault(c => c.Fought && c.Key == band);
            return half < 0 || double.IsNaN(nm) ? "" : $"Half hour {half + 1} · {column?.Title ?? $"{nm:0} nm"} · {BattleLogs.RangeName(nm)}";
        }

        private static TimelineCellItem Cell(BattleLogs.TimelineCell c) => new TimelineCellItem
        {
            Text = c.Text, Tip = c.Tip, State = c.State == 3 ? "Lost" : c.State == 2 ? "Damaged" : c.State == 1 ? "Untouched" : "None",
        };

        // The reports waiting for the player now, besides the one shown (the "n more"): counted, no list made.
        internal static int Unseen(CampaignState state)
        {
            int n = 0;
            List<BattleReport> reports = state.Reports;
            for (int i = 0; i < reports.Count; i++)
                if (!reports[i].Seen && reports[i].PlayerSideId == state.PlayerSideId)
                    n++;
            return n;
        }

        public override void Refresh()
        {
            if (_size != null)
            {
                var (width, height) = _size();
                ViewWidth = width;
                ViewHeight = height;
            }
            if (_waiting == null)
            {
                if (_waitingShown != -2)
                {
                    _waitingShown = -2;
                    ContinueText = "CLOSE";
                    ContinueTip = "Close the report";
                }
                return;
            }
            int waiting = _waiting();
            if (waiting == _waitingShown)
                return;
            _waitingShown = waiting;
            ContinueText = waiting > 0 ? $"CONTINUE ({waiting} more)" : "CONTINUE";
            ContinueTip = waiting > 0 ? $"Close this report; {(waiting == 1 ? "1 more report waits" : $"{waiting} more reports wait")}, oldest first" : "Close the report";
        }

        // ---- The frame ----
        // The window's size (NaN: inside the viewer, filling its host).
        public double ViewWidth { get => _viewWidth; private set => Set(ref _viewWidth, value); }
        public double ViewHeight { get => _viewHeight; private set => Set(ref _viewHeight, value); }
        public PanelHeader Header { get; }
        public TabStrip Tabs { get; }
        internal List<string> TabNames { get; }
        public PanelTab LossesTab { get; }
        public PanelTab TimelineTab { get; }
        public PanelTab ExchangeTab { get; }
        public PanelTab EwTab { get; }
        public PanelTab AfterTab { get; }
        // The result as a banner word and its tone (Good, Bad, "" a draw in the game's white, Sand a strike: PaperStyles' ToneHeading).
        public string Outcome { get; }
        public string Tone { get; }
        public string Context { get; }
        public string OurName { get; }
        public string EnemyName { get; }
        public ImageSource OurFlag { get; }
        public ImageSource EnemyFlag { get; }
        public Visibility OurFlagVisibility => OurFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EnemyFlagVisibility => EnemyFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public string ContinueText { get => _continueText; private set => Set(ref _continueText, value); }
        public string ContinueTip { get => _continueTip; private set => Set(ref _continueTip, value); }
        public ICommand CloseCommand { get; }
        public string Effects { get; }
        public string EarnedTip { get; }
        internal bool WarWillShown { get; }

        // ---- Losses ----
        public string Reason { get; }
        public Visibility ReasonVisibility => Reason.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<NoticeItem> Notices { get; }
        public Visibility NoticesVisibility => Notices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<LossRow> OurLosses { get; }
        public List<LossRow> EnemyLosses { get; }
        public string OurSection { get; }
        public string EnemySection { get; }
        public string OurHead { get; }
        public string EnemyHead { get; }
        public string OurNoLoss { get; }
        public string SiteNote { get; }
        public Visibility SiteNoteVisibility => SiteNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoSiteNoteVisibility => SiteNote.Length > 0 ? Visibility.Collapsed : EnemyNoLossVisibility;
        public Visibility OurNoLossVisibility => OurLosses.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EnemyNoLossVisibility => EnemyLosses.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        public string OurPresent { get; }
        public string EnemyPresent { get; }
        public Visibility OurPresentVisibility => OurPresent.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EnemyPresentVisibility => EnemyPresent.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string EnemyFog { get; }
        public Visibility EnemyFogVisibility => EnemyFog.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<KillItem> Kills { get; }
        public Visibility KillsVisibility => Kills.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<MomentItem> KeyMoments { get; }
        public Visibility KeyMomentsVisibility => KeyMoments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public GridLength OurShare { get; }
        public GridLength EnemyShare { get; }
        public Visibility BalanceVisibility { get; }
        public string Balance { get; }
        public Visibility BalanceLineVisibility => Balance.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ---- Timeline ----
        public List<TimelineColumnItem> TimelineColumns { get; }
        public List<TimelineCellItem> OurTimeline { get; }
        public List<TimelineCellItem> EnemyTimeline { get; }
        public int TimelineCount => Math.Max(1, TimelineColumns.Count);

        // ---- Exchange ----
        public string ExchangeSummary { get; }
        public string ExchangeMissing { get; }
        public Visibility ExchangeSummaryVisibility => ExchangeSummary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ExchangeMissingVisibility => ExchangeMissing.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<ReportTableItem> Tables { get; }
        public Visibility DetailButtonVisibility => Tables.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DetailVisibility => _detailOpen && Tables.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string DetailButtonText => _detailOpen ? "Hide salvo detail" : "Salvo detail";
        public ICommand DetailCommand { get; }

        // ---- Electronic warfare ----
        public string EwMissing { get; }
        public List<EwSideItem> EwSides { get; }
        public string EwRadars { get; }
        public Visibility EwMissingVisibility => EwMissing.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EwRadarsButtonVisibility => EwRadars.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EwRadarsVisibility => _ewRadarsOpen && EwRadars.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string EwRadarsButtonText => _ewRadarsOpen ? "Hide radars jammed" : "Radars jammed";
        public ICommand EwRadarsCommand { get; }

        // ---- After the battle ----
        public string AfterBattle { get; }
        public Visibility AfterBattleVisibility => AfterBattle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Rescue { get; }
        public Visibility RescueVisibility => Rescue.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Intentions { get; }
        public Visibility IntentionsVisibility => Intentions.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ((Rework Q3.2) A loss or a unit damaged, as the game's profile rows (FleetPictureRow: the profile, else the kind's symbol; the flag; Ref):
    // its name, the type and a short line, its tag (SUNK, SHOT DOWN, DESTROYED, LOST to fuel, DAMAGED: the game's Damage colours by Level), its
    // value.)
    public sealed class LossRow : FleetPictureRow
    {
        internal bool Lost;
        public string Line { get; internal set; } = "";
        public Visibility LineVisibility => Line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Tag { get; internal set; } = "";
        // The tag's Damage brush: Heavy for a loss, Moderate for damage.
        public string Level => Lost ? "Heavy" : "Moderate";
        public string Value { get; internal set; } = "";
        // The map's symbol of its kind where its profile isn't known (an older save's report, the fog), else the letters (no symbol either).
        public object Icon { get; internal set; }
        public Visibility IconVisibility => Profile == null && Icon != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LettersVisibility => Profile == null && Icon == null ? Visibility.Visible : Visibility.Collapsed;
    }

    // A notice above the losses (a landing's or strike's result, weapons settled as we left, an airliner shot down): its line and tone.
    public sealed class NoticeItem
    {
        public string Text { get; internal set; }
        public string Tone { get; internal set; }
        // ((Rework G7)What a strike on a land site did: the window's one statement, on its band at 15.)
        public bool Site { get; internal set; }
    }

    // A kill credited to ours: who of ours, what (the campaign log's line).
    public sealed class KillItem
    {
        public string Credit { get; internal set; }
        public string Victim { get; internal set; }
    }

    // A key moment: its half hour, the feed card's title, the band and its details in the tooltip, its edge's tone (Bad our loss, Warn damage,
    // Ours our action).
    public sealed class MomentItem
    {
        public string Tag { get; internal set; }
        public Visibility TagVisibility => string.IsNullOrEmpty(Tag) ? Visibility.Collapsed : Visibility.Visible;
        public string Title { get; internal set; }
        public string Tip { get; internal set; }
        public string Tone { get; internal set; }
    }

    public sealed class TimelineColumnItem
    {
        public string Title { get; internal set; }
        public string Note { get; internal set; }
        public string Tip { get; internal set; }
        public bool Fought { get; internal set; }
    }

    // A side's cell of a band: its line, its tooltip, its state (Lost, Damaged, Untouched, None: not fought) for its colour.
    public sealed class TimelineCellItem
    {
        public string Text { get; internal set; }
        public string Tip { get; internal set; }
        public string State { get; internal set; }
    }

    // (0.26, auto-resolve step 4) A band's table of the salvo detail (Sim/BattleLogs.Table): its part's heading when a part begins (a battle
    // left early), its title, its rows and the lines under them (gone home, broke off; the part played's losses).
    public sealed class ReportTableItem
    {
        internal ReportTableItem(BattleLogs.Table table)
        {
            Part = table.Part ?? "";
            Title = table.Title ?? "";
            Lines = string.Join(Environment.NewLine, table.Lines);
            Rows = table.Rows.Select(r => new ReportRowItem(r)).ToList();
        }

        public string Part { get; }
        public Visibility PartVisibility => Part.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Title { get; }
        public string Lines { get; }
        public Visibility LinesVisibility => Lines.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<ReportRowItem> Rows { get; }
        public Visibility RowsVisibility => Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ((0.26, auto-resolve 10d D) A side of the EW panel (Sim/BattleLogs.EwSide): its title (ours or theirs: the shared side brushes), its
    // lines; the radars its jammers cut (the panel's collapsed detail).
    public sealed class EwSideItem
    {
        internal EwSideItem(BattleLogs.EwSide side)
        {
            Title = side.Title;
            Ours = side.Ours;
            Lines = string.Join(Environment.NewLine, side.Lines);
            Radars = string.Join(Environment.NewLine, side.Radars);
            RadarsTitle = side.RadarsTitle;
        }

        public string Title { get; }
        public bool Ours { get; }
        public string Lines { get; }
        public string Radars { get; }
        public string RadarsTitle { get; }
    }

    // A salvo row: its six cells, the shooter's side (ours or theirs: the shared side brushes).
    public sealed class ReportRowItem
    {
        internal ReportRowItem(BattleLogs.Row row)
        {
            Shooter = row.Shooter;
            Weapon = row.Weapon;
            Fired = row.Fired;
            Stopped = row.Stopped;
            Hits = row.Hits;
            Effect = row.Effect;
            Ours = row.Ours;
        }

        public string Shooter { get; }
        public string Weapon { get; }
        public string Fired { get; }
        public string Stopped { get; }
        public string Hits { get; }
        public string Effect { get; }
        public bool Ours { get; }
    }
}
