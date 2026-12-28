using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.State
{
    // ((Rework F5: four presets: All direct control · Release bases · Release sectors · Release everything (units held by a
    // direct order stay the player's)) A ladder, each step releasing more to the commanders:
    // - All direct control: nothing runs on its own;
    // - Release bases: the bases' commanders run their air operations and supplies; fleets, sectors and task forces stay the player's;
    // - Release sectors: the bases, and each sector's commander runs its task forces (they inherit it); the fleets stay under direct control
    //   (no task forces lent between sectors), the task forces given to no sector stay the player's own;
    // - Release everything: the fleets too (their sectors and task forces inherit), and the task forces under the theatre.
    internal enum CommandPreset
    {
        AllDirect,
        ReleaseBases,
        ReleaseSectors,
        ReleaseEverything,
    }

    // (Applied by setting each node's own Automation: what it should be under the preset, Inherit wherever its superior's is the one wanted, so
    // switching a fleet or sector afterwards still carries down. A task force taken by a direct order (CommandNode.Detached, CommandTree.Detach)
    // is never touched: it stays the player's until he releases it himself ("Release to commander" undoes a detach). The
    // Theatre keeps its own (the player). The hand-overs follow at the next CommandTree.Sync, as for any switch.)
    internal static class CommandPresets
    {
        public static readonly CommandPreset[] All = { CommandPreset.AllDirect, CommandPreset.ReleaseBases, CommandPreset.ReleaseSectors, CommandPreset.ReleaseEverything };

        public static string Name(CommandPreset preset) => preset switch
        {
            CommandPreset.ReleaseBases => "Release bases",
            CommandPreset.ReleaseSectors => "Release sectors",
            CommandPreset.ReleaseEverything => "Release everything",
            _ => "All direct control",
        };

        public static string Tip(CommandPreset preset) => preset switch
        {
            CommandPreset.ReleaseBases => "The bases' commanders run their aircraft, supplies and repairs; fleets, sectors and task forces stay under your direct control.",
            CommandPreset.ReleaseSectors => "The bases, and each sector's commander runs its task forces; the fleets stay yours (no task forces lent between sectors), "
                                            + "and so do the task forces given to no sector. Groups you hold by a direct order stay yours.",
            CommandPreset.ReleaseEverything => "Every commander runs what is under them, the fleets included, and the task forces given to no sector run on a free hand. "
                                               + "Groups you hold by a direct order stay yours.",
            _ => "Everything under your direct control: no commander gives orders. You can release any one of them afterwards.",
        };

        // What a node's own setting is under `preset`; null for one the preset leaves alone (the Theatre, a task force held by a direct order).
        public static Automation? Wanted(CommandTree tree, CommandNode node, CommandPreset preset)
        {
            if (node == null || node.Level == CommandLevel.Theatre || node.Level == CommandLevel.TaskForce && node.Detached)
                return null;
            switch (node.Level)
            {
                case CommandLevel.Fleet:
                    return preset == CommandPreset.ReleaseEverything ? Automation.Automatic : Automation.Inherit;
                case CommandLevel.Sector:
                    return preset == CommandPreset.ReleaseSectors ? Automation.Automatic : Automation.Inherit;
                case CommandLevel.Base:
                    // (Explicit: a base outside the sectors sits under the Theatre, whose own is the player's.)
                    return preset == CommandPreset.AllDirect ? Automation.Inherit : Automation.Automatic;
                default:
                    // (A task force under the Theatre: released only by Release everything; under a sector it inherits its sector's.)
                    bool own = tree.Superior(node)?.Level is null or CommandLevel.Theatre;
                    return own && preset == CommandPreset.ReleaseEverything ? Automation.Automatic : Automation.Inherit;
            }
        }

        // Applies `preset`; what it did, for the player: "Release sectors: 14 task forces and 9 bases now run by their commanders; 2 task forces
        // you hold by a direct order stay yours."
        public static string Apply(CampaignState state, CommandPreset preset)
        {
            CommandTree tree = state?.Command;
            if (tree?.HumanOnly == true) return "Both players command friendly forces directly.";
            if (tree == null)
                return null;
            // ((Rework M1a) In Career, only inside the player's post (and never the post itself): the rest is its commanders'.)
            foreach (CommandNode node in tree.Nodes.Where(n => tree.Inside(n) && n.Id != tree.PlayerNodeId))
                if (Wanted(tree, node, preset) is Automation wanted)
                    node.Setting = wanted;
            var groups = new HashSet<int>(state.TaskForces.Select(t => t.Id));
            List<CommandNode> units = tree.Nodes.Where(n => (n.Level == CommandLevel.TaskForce && groups.Contains(n.MoverId) || n.Level == CommandLevel.Base && !n.Lost) && tree.Inside(n)).ToList();
            int run = units.Count(n => n.Level == CommandLevel.TaskForce && tree.Automatic(n)), bases = units.Count(n => n.Level == CommandLevel.Base && tree.Automatic(n));
            int held = units.Count(n => n.Level == CommandLevel.TaskForce && n.Detached);
            string text = $"{Name(preset)}: {run} task force{(run == 1 ? "" : "s")} and {bases} base{(bases == 1 ? "" : "s")} run by their commanders, the rest under your direct control.";
            if (held > 0)
                text += $" {held} task force{(held == 1 ? "" : "s")} you hold by a direct order stay{(held == 1 ? "s" : "")} yours.";
            return text;
        }

        // The preset the tree is at now (every node's own setting as that preset would set it), else null (set node by node).
        public static CommandPreset? Current(CommandTree tree)
        {
            if (tree == null)
                return null;
            foreach (CommandPreset preset in All)
                // ((Rework M1a) In Career, as Apply: only inside the player's post, not the post itself.)
                if (tree.Nodes.Where(n => tree.Inside(n) && n.Id != tree.PlayerNodeId).All(n => !(Wanted(tree, n, preset) is Automation wanted) || n.Setting == wanted
                        // ((1.0.3, A4) A base a promotion set Manual (Sim/Career.CarryOn) under a superior that is his anyway reads
                        // as Inherit: the same direct control.)
                        || wanted == Automation.Inherit && n.Level == CommandLevel.Base && n.Setting == Automation.Manual && !tree.Automatic(tree.Superior(n))))
                    return preset;
            return null;
        }
    }
}
