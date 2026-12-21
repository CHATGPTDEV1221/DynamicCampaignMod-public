using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // BattleLog.Units retains real names even under fog. Ship only what the
    // existing report renderer has already filtered for the player.
    internal sealed class SharedReport
    {
        public string Reason;
        public List<int> Bands;
        public List<BattleLogs.DamageCard> Damage;
        public List<BattleLogs.BandColumn> Columns;
        public List<BattleLogs.TimelineCell> OurCells, EnemyCells;
        public List<BattleLogs.FeedCard> Moments;
        public BattleLogs.View Exchange;
        public BattleLogs.EwView Electronic;

        public static string Capture(BattleReport report)
        {
            var (columns, ours, theirs) = BattleLogs.Timeline(report);
            var result = new SharedReport
            {
                Reason = BattleLogs.Reason(report), Bands = report.Log.Bands,
                Damage = BattleLogs.Damaged(report), Columns = columns, OurCells = ours, EnemyCells = theirs,
                Exchange = BattleLogs.Render(report), Electronic = BattleLogs.Ew(report),
                Moments = BattleLogs.KeyMoments(report).Select(m =>
                {
                    var card = new BattleLogs.FeedCard { Band = m.Band, Kind = m.Kind, Edge = m.Edge,
                        Title = m.Title, Stopped = m.Stopped, Result = m.Result };
                    card.OnTheWay.AddRange(m.OnTheWay);
                    return card;
                }).ToList()
            };
            return MapBriefing.Compress(GuestProjection.Pack(result));
        }
    }
}
