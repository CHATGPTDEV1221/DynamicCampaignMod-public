using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Value snapshot of the exact public fields in MapBriefing's command section.
    // A game tick is insufficient: the players can change any of these while paused.
    // Lengths distinguish null, empty and adjacent sequences. No live lists are cached.
    internal sealed class CommandPanelSnapshot
    {
        private readonly List<long> _values = new();
        private readonly List<string> _text = new();

        private void Add(long value) => _values.Add(value);
        private void Add(double value) => Add(BitConverter.DoubleToInt64Bits(value));
        private void Add(bool value) => Add(value ? 1L : 0L);
        private void Add(DateTime value) => Add(value.ToBinary());
        private void Add(string value) => _text.Add(value);
        private void Add(List<string> values)
        {
            Add(values.Count);
            _text.AddRange(values);
        }
        private void Add(SortedDictionary<string, string> bases)
        {
            Add(bases.Count);
            foreach (var pair in bases) { Add(pair.Key); Add(pair.Value); }
        }

        public bool Matches(CommandPanelSnapshot previous) =>
            _values.SequenceEqual(previous._values) && _text.SequenceEqual(previous._text);

        public void Capture(CampaignState state)
        {
            _values.Clear();
            _text.Clear();
            Add(state.PlayerSideId);
            Add(state.Definition.fogOfWar);
            var tree = state.Command;
            Add(tree.NextNodeId); Add(tree.PlayerNodeId); Add(tree.SectorsBuilt); Add(tree.EscortsSetByPlayer);
            Add(state.FleetBaseChoices); Add(state.FleetBasesKnown); Add(state.FleetBasesVersion);
            Add(tree.Nodes.Count);
            foreach (var n in tree.Nodes)
            {
                Add(n.Id); Add(n.ParentId); Add((int)n.Level); Add(n.MoverId); Add(n.BaseId);
                Add(n.Commander); Add((int)n.Setting); Add(n.Detached);
                Add(n.Steering != null);
                if (n.Steering is Steering steering)
                {
                    Add((int)steering.Stance); Add((int)steering.CallMe);
                    Add(steering.CarrierEscorts); Add(steering.KeepCarrierBack);
                    Add(steering.Priorities?.Count ?? -1);
                    if (steering.Priorities != null) foreach (var rank in steering.Priorities) Add((int)rank);
                    Add(steering.Limit?.Count ?? -1);
                    if (steering.Limit != null) foreach (var at in steering.Limit) { Add(at.Lat); Add(at.Lon); }
                }
                Add(n.Lost); Add(n.HomePortId); Add(n.NeedsOrders); Add(n.Refitting); Add(n.Doing);
                Add(n.Reserve); Add(n.Locked); Add(n.Given); Add(n.FleetId); Add(n.SectorId); Add(n.Reinforce);
                Add(n.SetByCommander); Add(n.EscortCap); Add(n.PersonId); Add(n.FlagshipHullId);
            }
            Add(tree.Staff.People.Count);
            foreach (var p in tree.Staff.People)
            {
                Add(p.Id); Add(p.Navy); Add(p.First); Add(p.Last); Add((int)p.Status);
                Add(p.NodeId); Add(p.Post); Add(p.RankKey); Add(p.Since); Add(p.Xp);
                Add(p.Personality); Add(p.Flaws); Add(p.Earned); Add(p.Assigned); Add(p.AssignPending);
                Add(p.Battles); Add(p.Won); Add(p.Lost); Add(p.ShipsLost); Add(p.CapitalsLost); Add(p.TonnageSunk);
                var d = p.Deeds;
                Add(d.SubTonnage); Add(d.SubsSunk); Add(d.FirstDetections); Add(d.Strikes); Add(d.Screened);
                Add(d.BreakOffs); Add(d.ShotDown); Add(d.ToughWins); Add(d.ColdBattles); Add(d.InshoreBattles); Add(d.BlueWaterBattles);
                Add(p.Career.Count);
                foreach (var post in p.Career)
                {
                    Add(post.Post); Add(post.RankKey); Add(post.Ended); Add(post.From); Add(post.To);
                    Add(post.SunkBy); Add(post.SunkWhere);
                }
                Add(p.FamilyFirst); Add(p.CommandKind); Add(p.AshoreSince);
            }
            Add(tree.Staff.Events.Count);
            foreach (var e in tree.Staff.Events) { Add(e.When); Add(e.Text); Add(e.MoverId); }
            Add(tree.Staff.Replacements.Count);
            foreach (var r in tree.Staff.Replacements)
            {
                Add(r.NodeId); Add(r.Opened); Add(r.Why); Add(r.Candidates.Count);
                foreach (int id in r.Candidates) Add(id);
            }
            Add(tree.Help != null);
            if (tree.Help is GroupHelp help) { Add(help.HelperId); Add(help.ForId); Add(help.Until); Add(help.Unasked); }
        }
    }
}
