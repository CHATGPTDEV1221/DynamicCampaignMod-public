using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework P7, package U) The state of an enemy beachhead as the player's map marks it.
    internal enum EnemyBeachState
    {
        // "ENEMY LANDING" / "Battle for the beach": his battle for the beach waits (the contact is up); gone if he wins it.
        Battle,
        // "ENEMY BEACHHEAD" / "Unloading until 06:00Z (4 h 40 min)": ashore, its landing ships unloading over the beach.
        Unloading,
        // "Pushes for <port>" (a dashed line to it), or a distraction's "Holds the beach".
        Established,
        // "No supply: starving" (amber): established, its line over the beach cut.
        Starving,
    }

    // (View 5) One enemy beachhead's marker: where, its name, its state, its status box, the port it pushes for (the dashed line), the cell it
    // holds (tinted), the game's tooltip; a click opens Fronts on its row (Key, FrontsList's "e:<cell>").
    internal sealed class EnemyBeachMark
    {
        public string Key, CellId, Label, Box, Name, Tip;
        // Public parts of the matching Fronts row. No landing forces,
        // vessel identifiers or supply route are needed on the remote map.
        public string Place, Aim, SupplyFrom, Ashore;
        public DateTime LandedAt;
        public int SupplyPercent;
        public EnemyBeachState State;
        public GeoPoint At;
        public GeoPoint? AimAt;
        public bool Amber;
        // When the box's countdown next changes (unloading: each minute); MaxValue: never.
        [Newtonsoft.Json.JsonIgnore] public DateTime Until = DateTime.MaxValue;
        // (Unloading) when its landing ships will have unloaded: the box's "until" time.
        public DateTime? Unloads;
    }

    // ((Rework P7, package U) The enemy's beachheads as the player's side has seen or been told of them,
    // pure (tests/Core.Tests EnemyBeachheadScreenTests), for the map's marker (UI/Map/EnemyBeachLayer) and the Fronts window (FrontsList):
    // - an enemy FrontState.Beachheads entry (its SideId not his) whose cell its side still holds, not yet linked by land: shown only where his
    //   side sees the cell (FrontFog.Sight: clear by the band behind the line or his recce; the fog of war off: always). Under the fog an unseen
    //   beachhead shows nothing;
    // - its state: not established, Unloading until its landing ships have unloaded (their LandBeach mission's HoldSince plus
    //   Invasions.BeachUnloadHours; none found, its landing time's); established with its line over the beach cut (LandFronts.BeachLine gives
    //   nothing), Starving; else Established, "Pushes for <Aim>" or, a distraction's (Beachhead.HoldOnly) or one with no aim, "Holds the beach";
    // - the battle for a beach of his against an enemy landing, while its contact waits (CampaignState.PendingEngagement): Battle, at the beach.
    // Read only; made on change by its callers (their signatures), nothing per frame.
    internal static class EnemyBeachheads
    {
        public static List<EnemyBeachMark> Marks(CampaignSim sim, string viewer, IReadOnlyList<(GeoPoint At, double Nm)> recce)
        {
            var marks = new List<EnemyBeachMark>();
            CampaignState state = sim.State;
            LandFronts fronts = sim.Fronts;
            if (fronts == null || !fronts.On || viewer == null)
                return marks;
            Engagement pending = state.PendingEngagement;
            if (pending?.Landing is Landing landing && landing.BeachCellId != null && !state.IsPlayerSide(landing.AttackerSideId) && pending.PlayerSideId == viewer
                && fronts.Map.Cell(landing.BeachCellId) is LandCell beach)
                marks.Add(new EnemyBeachMark
                {
                    Key = "e:" + beach.Id, CellId = beach.Id, State = EnemyBeachState.Battle, At = landing.BeachPoint, Label = "ENEMY LANDING", Box = "Battle for the beach",
                    Name = $"Enemy landing {Invasions.At(sim.Invasions.BeachName(beach))}",
                    Tip = "the battle for the beach: win it and the landing is thrown back",
                });
            byte[] sight = null;
            foreach (Beachhead head in state.Fronts.Beachheads)
            {
                if (head.SideId == viewer || !(fronts.Map.Cell(head.CellId) is LandCell cell) || fronts.OwnerOf(cell) != head.SideId || marks.Any(m => m.CellId == head.CellId))
                    continue;
                if (state.Definition.fogOfWar)
                {
                    sight ??= FrontFog.Sight(fronts, viewer, recce);
                    if (!FrontFog.Clear(sight[cell.Index]))
                        continue;
                }
                marks.Add(MarkOf(sim, head, cell));
            }
            return marks;
        }

        public static EnemyBeachMark MarkOf(CampaignSim sim, Beachhead head, LandCell cell)
        {
            CampaignState state = sim.State;
            var mark = new EnemyBeachMark
            {
                Key = "e:" + head.CellId, CellId = head.CellId, At = cell.Centre, Label = "ENEMY BEACHHEAD", Name = $"Enemy beachhead {Invasions.At(head.Name)}",
            };
            BaseDefinition aim = head.HoldOnly ? null : state.Base(head.Aim);
            var (port, value) = sim.Fronts.BeachLine(head);
            mark.LandedAt = head.LandedAt;
            mark.Place = head.Name;
            mark.Aim = aim?.id;
            mark.Ashore = Ashore(sim, head);
            mark.SupplyFrom = port?.id;
            mark.SupplyPercent = head.Established ? (int)Math.Round(100 * Math.Max(0, Math.Min(1, value / LandFronts.BeachShare))) : 0;
            if (!head.Established)
            {
                DateTime until = UnloadedAt(state, head);
                double hours = Math.Max(0, (until - state.Now).TotalHours);
                mark.State = EnemyBeachState.Unloading;
                mark.Box = $"Unloading until {TimeText.Countdown(state.Now, hours)}";
                mark.Until = state.Now.AddMinutes(1);
                mark.Unloads = until;
            }
            else if (value <= 0)
            {
                mark.State = EnemyBeachState.Starving;
                mark.Box = "No supply: starving";
                mark.Amber = true;
            }
            else
            {
                mark.State = EnemyBeachState.Established;
                mark.Box = aim != null ? $"Pushes for {aim.name}" : "Holds the beach";
            }
            if (aim != null && mark.State != EnemyBeachState.Unloading)
                mark.AimAt = state.Position(aim);
            mark.Tip = $"landed {TimeText.At(head.LandedAt, state.Now)} · {mark.Ashore} · "
                       + (aim != null ? $"will push for {aim.name}" : "holds its beach") + " · supplied over the beach: cut its sea lane and it starves";
            return mark;
        }

        // ((P7 package U: bake what never moves) What the drawn marks show that lasts, signed for the map layer: each mark's
        // key, state, name, tooltip, box (an unloading one's by its "until" minute, not its countdown: the countdown alone is told again each
        // clock minute), the port it pushes for and its amber. The layer recomputes the marks every few game minutes (its recce sample) and
        // rebuilds only when this signature changes: a beachhead that stands still is never redrawn.
        public static void Sign(ViewSignature s, List<EnemyBeachMark> marks)
        {
            s.Add(marks.Count);
            foreach (EnemyBeachMark m in marks)
            {
                s.Add(m.Key?.GetHashCode() ?? 0).Add((int)m.State).Add(m.Name?.GetHashCode() ?? 0).Add(m.Tip?.GetHashCode() ?? 0).Add(m.Amber);
                if (m.State == EnemyBeachState.Unloading)
                    s.Add((m.Unloads ?? DateTime.MinValue).Ticks / TimeSpan.TicksPerMinute);
                else
                    s.Add(m.Box?.GetHashCode() ?? 0);
                s.Add(m.AimAt.HasValue).Add(m.AimAt?.Lat ?? 0, 1000).Add(m.AimAt?.Lon ?? 0, 1000).Add(m.At.Lat, 1000).Add(m.At.Lon, 1000);
            }
        }

        // When its landing ships will have unloaded over the beach: a group of its side's unloading there (its LandBeach mission's HoldSince
        // plus Invasions.BeachUnloadHours), the soonest; none, its landing's time plus those hours.
        // ((1.0.3, C4) A supply harbour: its own group's unloading alone sets it up, Invasions.HarbourUnloader.)
        public static DateTime UnloadedAt(CampaignState state, Beachhead head)
        {
            if (head.Harbour)
                return (Invasions.HarbourUnloader(state, head)?.Mission.HoldSince ?? head.LandedAt).AddHours(Invasions.HarbourUnloadHours);
            DateTime best = DateTime.MaxValue;
            foreach (TaskForce t in state.TaskForces)
                if (t.SideId == head.SideId && t.Mission?.Kind == MissionKind.LandBeach && t.Mission.CellId == head.CellId && t.Mission.HoldSince is DateTime since)
                {
                    DateTime at = since.AddHours(Invasions.BeachUnloadHours);
                    if (at < best)
                        best = at;
                }
            return best != DateTime.MaxValue ? best : head.LandedAt.AddHours(Invasions.BeachUnloadHours);
        }

        // What is ashore as his side can judge it: under the fog a size ("a division-sized force"), the fog off its divisions counted.
        public static string Ashore(CampaignSim sim, Beachhead head)
        {
            CampaignState state = sim.State;
            var ids = new HashSet<string>(head.Divisions);
            List<DivisionState> divisions = state.Fronts.Divisions.Where(d => ids.Contains(d.Id) && d.CellId == head.CellId).ToList();
            if (divisions.Count == 0)
                return "nothing ashore seen";
            if (!state.Definition.fogOfWar)
                return divisions.Count == 1 ? (divisions[0].Brigade ? "a brigade ashore" : "1 division ashore") : $"{divisions.Count} divisions ashore";
            double size = divisions.Sum(d => LandBattle.Size(d));
            return size > 1.5 ? "several divisions ashore" : $"a {FrontReadout.Band(size)} force ashore";
        }
    }
}
