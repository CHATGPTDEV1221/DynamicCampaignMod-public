using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework F5; reworked, the first design being
    // neither pretty nor easy to use) Where the organigram's cards, lines and links go, worked out here from the command tree (pure, tested) so the
    // Admiralty's view model only binds them and the mouse only asks what is under it (BoxAt, LineAt, Drop). In pixels, no zoom and no pan: the
    // whole chart is read at 100 %, a tall one scrolls down.
    // - the Theatre's card on top, centred over the fleets; its own lines the task forces given to no sector (all of them in a campaign without
    //   sectors);
    // - one column per fleet (campaign.json's order), as wide as the view allows (between MinColumn and MaxColumn), the columns centred in
    //   the view, linked to the Theatre by a bus; the fleet's card on top of its column, its sectors stacked under it, a little in, linked by a
    //   spine down its left;
    // - each card: a header (a portrait, its name, commander, control in words) then a line per task force (LineHeight: the lead ship's
    //   profile, its name, what it does); a card's bases are a count in its header, not lines (only task forces move).
    internal static class Organigram
    {
        // (MinColumn: five fleets' columns at 100 % in the window at its widest, 1250 of view.)
        public const double MaxColumn = 307, MinColumn = 232, ColumnGap = 16, SectorIndent = 14, RowGap = 6, Margin = 12, LinkThickness = 2,
            TheatreWidth = 520, TheatreHeader = 78, FleetHeader = 108, HeaderHeight = 52, LineHeight = 22, BottomPad = 4,
            BusGap = 12, FleetGap = 8, TickDown = 21;

        // One card: a theatre, fleet or sector's node, where it is, its task forces' node ids in order, its bases' count.
        internal sealed class Box
        {
            public int NodeId;
            public CommandLevel Level;
            public double X, Y, Width, Height, Header;
            public readonly List<int> Units = new List<int>();
            public int Bases;

            public bool Contains(double x, double y) => x >= X && x < X + Width && y >= Y && y < Y + Height;

            // The top of its `i`th task force's line.
            public double LineTop(int i) => Y + Header + i * LineHeight;
        }

        // One link, an axis-aligned bar (a Border in the view).
        internal readonly struct Link
        {
            public readonly double X, Y, Width, Height;

            public Link(double x, double y, double width, double height)
            {
                X = x;
                Y = y;
                Width = Math.Max(LinkThickness, width);
                Height = Math.Max(LinkThickness, height);
            }
        }

        internal sealed class Layout
        {
            public readonly List<Box> Boxes = new List<Box>();
            public readonly List<Link> Links = new List<Link>();
            public double Width, Height, Column;

            public Box BoxOf(int nodeId) => Boxes.FirstOrDefault(b => b.NodeId == nodeId);

            // The card under a point, or null.
            public Box BoxAt(double x, double y) => Boxes.LastOrDefault(b => b.Contains(x, y));

            // The task force whose line is under a point: its node id, else 0 (a header, empty space).
            public int LineAt(double x, double y)
            {
                Box box = BoxAt(x, y);
                if (box == null || y < box.Y + box.Header)
                    return 0;
                int i = (int)Math.Floor((y - box.Y - box.Header) / LineHeight);
                return i >= 0 && i < box.Units.Count ? box.Units[i] : 0;
            }
        }

        // A column's width in a view `width` wide holding `fleets` columns.
        public static double ColumnFor(double width, int fleets) =>
            fleets <= 0 ? MaxColumn : Math.Max(MinColumn, Math.Min(MaxColumn, (width - 2 * Margin - (fleets - 1) * ColumnGap) / fleets));

        // The layout of the player's tree now, in a view `width` wide.
        public static Layout Build(CampaignState state, CommandTree tree, double width)
        {
            var layout = new Layout();
            CommandNode root = tree?.Root;
            if (root == null)
                return layout;
            var groups = new HashSet<int>(state.TaskForces.Select(t => t.Id));
            ILookup<int, CommandNode> below = tree.Nodes.ToLookup(n => n.ParentId);

            Box Make(CommandNode node, double x, double y, double w, double header)
            {
                var box = new Box { NodeId = node.Id, Level = node.Level, X = x, Y = y, Width = w, Header = header };
                foreach (CommandNode n in CommandTree.UnitsUnder(below, groups, node))
                    if (n.Level == CommandLevel.TaskForce)
                        box.Units.Add(n.Id);
                    else
                        box.Bases++;
                box.Height = header + box.Units.Count * LineHeight + (box.Units.Count > 0 ? BottomPad : 0);
                layout.Boxes.Add(box);
                return box;
            }

            List<CommandNode> fleets = tree.Fleets.OrderBy(f => f.Id).ToList();
            double column = layout.Column = ColumnFor(width, fleets.Count);
            double columns = fleets.Count == 0 ? TheatreWidth : fleets.Count * column + (fleets.Count - 1) * ColumnGap;
            double left = Margin + Math.Max(0, (width - 2 * Margin - columns) / 2), middle = left + columns / 2;
            double theatreWidth = Math.Min(TheatreWidth, Math.Max(column, columns));
            Box theatre = Make(root, middle - theatreWidth / 2, Margin, theatreWidth, TheatreHeader);
            if (fleets.Count > 0)
            {
                double busY = theatre.Y + theatre.Height + BusGap, fleetsY = busY + BusGap;
                double X(int i) => left + i * (column + ColumnGap);
                double Centre(int i) => X(i) + column / 2;
                layout.Links.Add(new Link(middle - LinkThickness / 2, theatre.Y + theatre.Height, LinkThickness, busY - theatre.Y - theatre.Height));
                layout.Links.Add(new Link(Centre(0) - LinkThickness / 2, busY, Centre(fleets.Count - 1) - Centre(0) + LinkThickness, LinkThickness));
                for (int i = 0; i < fleets.Count; i++)
                {
                    double x = X(i);
                    layout.Links.Add(new Link(Centre(i) - LinkThickness / 2, busY, LinkThickness, fleetsY - busY));
                    Box fleet = Make(fleets[i], x, fleetsY, column, FleetHeader);
                    double y = fleet.Y + fleet.Height + FleetGap, spine = x + SectorIndent / 2 - LinkThickness, lastTick = -1;
                    foreach (CommandNode sector in below[fleets[i].Id].Where(n => n.Level == CommandLevel.Sector).OrderBy(s => s.Id))
                    {
                        Box box = Make(sector, x + SectorIndent, y, column - SectorIndent, HeaderHeight);
                        lastTick = y + TickDown;
                        layout.Links.Add(new Link(spine, lastTick, box.X - spine, LinkThickness));
                        y += box.Height + RowGap;
                    }
                    if (lastTick >= 0)
                        layout.Links.Add(new Link(spine, fleet.Y + fleet.Height, LinkThickness, lastTick - fleet.Y - fleet.Height + LinkThickness));
                }
            }
            layout.Width = Math.Max(width, layout.Boxes.Max(b => b.X + b.Width) + Margin);
            layout.Height = layout.Boxes.Max(b => b.Y + b.Height) + Margin;
            return layout;
        }

        // Whether a unit's line can be dragged: a task force's only (only task forces are reassignable; bases stay), and only with
        // sectors to go to.
        // ((Rework M1a) In Career, only one inside the player's post, and only at a post that assigns: Career.AssignRefused, as the right column's
        // Assign to sector.)
        public static bool Draggable(CampaignState state, int nodeId) =>
            state?.Command is CommandTree tree && tree.SectorsBuilt && tree.Node(nodeId) is CommandNode node && node.Level == CommandLevel.TaskForce && tree.Inside(node)
            && Career.AssignRefused(state, node.MoverId, tree.SectorOf(node)?.SectorId) == null;

        // (The marks say what the drop will) A card that can take this task force: a sector's or the Theatre's, not the
        // one it is in, and in Career inside the player's post (Career.AssignRefused, as Drop).
        private static bool Takes(CampaignState state, Box box, CommandNode node) =>
            box.NodeId != node.ParentId && box.Level is CommandLevel.Sector or CommandLevel.Theatre
            && Career.AssignRefused(state, node.MoverId, box.Level == CommandLevel.Theatre ? null : state.Command.Node(box.NodeId)?.SectorId) == null;

        // (No text invites a drag that won't start) Whether a card takes task forces at all, for its tip: the campaign has
        // sectors, the player's post assigns them and the card is inside it.
        public static bool TakesDrops(CampaignState state, CommandNode node) =>
            state?.Command is CommandTree tree && tree.SectorsBuilt && Career.PostAssigns(state) && tree.Inside(node);

        // ((A task force's line dragged onto another sector assigns it) The card a dragged line would go to at a point (Takes); null
        // over anything else (a fleet's card included: Drop says why).
        public static Box DropTarget(CampaignState state, Layout layout, int nodeId, double x, double y)
        {
            CommandNode node = state?.Command?.Node(nodeId);
            Box box = layout?.BoxAt(x, y);
            return node != null && box != null && Draggable(state, nodeId) && Takes(state, box, node) ? box : null;
        }

        // ((Every sector that can take it is outlined) Whether a dragged task force could go to a card (Takes).
        public static bool CanTake(CampaignState state, Box box, int nodeId) =>
            box != null && state?.Command?.Node(nodeId) is CommandNode node && Draggable(state, nodeId) && Takes(state, box, node);

        internal const string FleetDropAdvice = "Drop it on a sector's card: task forces are assigned to a sector (its fleet's commander may lend them to its other sectors).";

        // (A unit's line dropped at a point: a task force onto a sector's card (or the Theatre's) is assigned there
        // (CommandTree.AssignToSector: who commands it changes, not what it does; told); `assigned` whether it moved. Null when done or nothing
        // to do (dropped on its own card, or on empty space), else why not, for the player.)
        public static string Drop(CampaignState state, Layout layout, int nodeId, double x, double y, out bool assigned)
        {
            assigned = false;
            CommandTree tree = state?.Command;
            CommandNode node = tree?.Node(nodeId);
            Box box = layout?.BoxAt(x, y);
            if (node == null || box == null || box.NodeId == node.ParentId)
                return null;
            if (node.Level != CommandLevel.TaskForce)
                return "Only task forces move between sectors: bases stay in theirs.";
            if (!tree.SectorsBuilt)
                return "This campaign has no sectors to assign task forces to.";
            if (box.Level == CommandLevel.Fleet)
                return FleetDropAdvice;
            if (box.Level is not (CommandLevel.Sector or CommandLevel.Theatre))
                return null;
            string sectorId = box.Level == CommandLevel.Theatre ? null : tree.Node(box.NodeId)?.SectorId;
            // ((Rework M1a) In Career, only inside the player's post, and only from a fleet's or the theatre's: Sim/Career.AssignRefused.)
            string refused = Career.AssignRefused(state, node.MoverId, sectorId) ?? tree.AssignToSector(state, node.MoverId, sectorId);
            assigned = refused == null;
            return refused;
        }
    }
}
