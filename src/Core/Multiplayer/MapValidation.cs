using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.Multiplayer
{
    internal sealed class MapValidation
    {
        internal static bool Coordinate(double lat, double lon) =>
            lat >= -90 && lat <= 90 && lon >= -540 && lon <= 540;

        private readonly HashSet<int> _ids = new(), _hulls = new();
        private readonly HashSet<string> _keys = new(), _keysForBases = new();

        private static bool Caption(string label, string tip, bool allowed) =>
            label == null && tip == null || allowed && label?.Length is > 0 and <= 128 && tip?.Length is > 0 and <= 4096;

        internal bool Valid(MapFrame frame)
        {
            if (frame == null || !frame.GroupSeed.HasValue || string.IsNullOrEmpty(frame.Session) || frame.Revision <= 0 ||
                frame.Difficulty is not (State.Difficulty.Easy or State.Difficulty.Normal or State.Difficulty.Hard) ||
                frame.Phase is not ("Map" or "Battle" or "Hold" or "Ready") || frame.PhaseId <= 0 ||
                !MapValidation.Finite(frame.Speed) || frame.Will == null ||
                frame.Ticks < 0 || frame.Ticks > System.DateTime.MaxValue.Ticks ||
                !Coordinate(frame.South, frame.West) || !Coordinate(frame.North, frame.East) ||
                frame.North <= frame.South || frame.East <= frame.West ||
                frame.Units == null || frame.Bases == null || frame.Tracks == null ||
                frame.Units.Count > 16384 || frame.Tracks.Count > 32768 || frame.Bases.Count > 8192) return false;
            foreach (double value in frame.Will.Values) if (!MapValidation.Finite(value)) return false;
            var ids = _ids;
            var hulls = _hulls;
            ids.Clear();
            hulls.Clear();
            foreach (var unit in frame.Units)
            {
                if (unit == null || unit.Id <= 0 || !ids.Add(unit.Id) || unit.Route == null ||
                    !Caption(unit.FlightLabel, unit.FlightTip, unit.Airborne) ||
                    unit.Route.Count > 4096 || unit.Ships < 0 || unit.Ships > 4096 ||
                    unit.Patch != DetailPatch.Full || !MapValidation.Finite(unit.Fuel) ||
                    !MapValidation.Finite(unit.Damage) || !MapValidation.Finite(unit.Speed) ||
                    !Coordinate(unit.Lat, unit.Lon)) return false;
                if (unit.Hulls != null)
                {
                    if (unit.Airborne || unit.Hulls.Length != unit.Ships) return false;
                    foreach (var hull in unit.Hulls)
                        if (!hulls.Add(hull.Id) || !MapValidation.Finite(hull.Fuel)) return false;
                }
                foreach (var p in unit.Route)
                    if (p == null || !Coordinate(p.Lat, p.Lon)) return false;
            }
            var keys = _keys;
            _keysForBases.Clear();
            foreach (var b in frame.Bases)
                if (b?.Id == null || !_keysForBases.Add(b.Id) || !Coordinate(b.Lat, b.Lon)) return false;
            keys.Clear();
            foreach (var track in frame.Tracks)
                if (track == null || track.Key == null || !keys.Add(track.Key) || track.Types == null || track.Seen < 0 ||
                    !Caption(track.FlightLabel, track.FlightTip, track.Kind == State.ContactKind.Air && track.Identified && track.Outer == 0) ||
                    track.Key.Length == 0 || track.Key.Length > 128 || track.Count < 0 ||
                    track.Outer < 0 || track.Inner < 0 || track.Inner > track.Outer ||
                    track.HalfAngle < 0 || track.HalfAngle > 180 ||
                    track.Outer > 0 && (track.Identified || track.Count != 0 || track.Label != null ||
                        track.Course != null || track.Speed != 0 || track.Cargo != null || track.Side != null) ||
                    !track.Identified &&
                        (track.Types.Count != 0 || track.Nation != null || track.Convoy) ||
                    track.Airlift is AirliftSighting lift && (!track.Identified || track.Kind != State.ContactKind.Air ||
                        track.Outer > 0 || track.Convoy || track.Side == frame.Side || !_keysForBases.Contains(lift.From) ||
                        !_keysForBases.Contains(lift.To) || string.IsNullOrEmpty(lift.Head) || lift.Head.Length > 1024 ||
                        string.IsNullOrEmpty(lift.Body) || lift.Body.Length > 8192 ||
                        frame.FogOfWar && frame.Ticks - track.Seen > TimeSpan.TicksPerHour * State.SideIntel.FreshHours) ||
                    track.Cargo is ConvoySighting cargo && (!track.Convoy || !track.Identified ||
                        frame.FogOfWar && (cargo.Merchants.HasValue || cargo.Escorted || cargo.Arrival.HasValue) ||
                        cargo.Merchants is < 0 or > 4096 || cargo.Arrival < 0 || cargo.Arrival > DateTime.MaxValue.Ticks ||
                        cargo.Troops != null && (string.IsNullOrEmpty(cargo.Troops.Band) || cargo.Troops.Line == null)) ||
                    track.Types.Count > 4096 || !Finite(track.Bearing) || !Finite(track.Inner) ||
                    !Finite(track.Outer) || !Finite(track.HalfAngle) || !Finite(track.Speed) || !Finite(track.Course ?? 0) ||
                    track.Seen > System.DateTime.MaxValue.Ticks || !Coordinate(track.Lat, track.Lon)) return false;
            return frame.Air == null || (frame.Air.Station != null && frame.Air.Callsigns != null &&
                frame.Air.Fields != null && frame.Air.Decks != null && frame.Air.Pending != null &&
                frame.Air.Versions != null && frame.Air.Pending.Count <= 16384 && frame.Air.Pending.Count == frame.Air.Versions.Count &&
                System.Linq.Enumerable.All(frame.Air.Versions, v => v.Key > 0 && frame.Air.Pending.ContainsKey(v.Key) &&
                    v.Value.Generation > 0 && v.Value.Revision > 0));
        }

        internal static bool Finite(double value) => !double.IsInfinity(value) && !double.IsNaN(value);

        // Only used on newly decoded panel DTOs. Every collection is supplied by
        // the host, including empty ones. Do not inspect live simulation objects.
        internal static void Collections<T>(T value, int limit = 100000)
        {
            if (value == null) throw new InvalidDataException("Missing section.");
            int count = 0;
            foreach (var property in typeof(T).GetProperties())
            {
                if (!typeof(ICollection).IsAssignableFrom(property.PropertyType)) continue;
                if (!(property.GetValue(value) is ICollection items) || (count += items.Count) > limit)
                    throw new InvalidDataException("Invalid panel collection.");
                if (items is IList list && property.Name != "Pages")
                    foreach (object item in list)
                        if (item == null) throw new InvalidDataException("Missing panel item.");
            }
        }

        internal static void Layers(CampaignSim display, MapLayers layers)
        {
            if (layers == null || layers.Routes == null || layers.Segments == null || layers.Crosses == null)
                throw new InvalidDataException("Invalid map layers.");
            var state = display.State;
            if (layers.Crosses.Count > 32768 || layers.Segments.Count > 65536)
                throw new InvalidDataException("Oversized map layer.");
            var routes = new HashSet<(string, string, string)>();
            foreach (var route in layers.Routes)
                if (route == null || route.From == null || route.To == null || route.From == route.To ||
                    state.Base(route.From) == null || state.Base(route.To) == null || state.Definition.Side(route.Side) == null ||
                    !Enum.IsDefined(typeof(LaneRole), route.Role) || !routes.Add((route.Side, route.From, route.To)))
                    throw new InvalidDataException("Invalid route.");
            foreach (var segment in layers.Segments)
            {
                if (segment == null || segment.Id == null || segment.Causes == null || !Finite(segment.Target) ||
                    !Finite(segment.Quality) || segment.Causes.Count > 4096) throw new InvalidDataException("Invalid lane.");
                foreach (var cause in segment.Causes)
                    if (cause == null || !Finite(cause.Points)) throw new InvalidDataException("Invalid lane cause.");
            }
            foreach (var cross in layers.Crosses)
                if (cross == null || !Coordinate(cross.Lat, cross.Lon) || cross.Ticks < 0 || cross.Ticks > DateTime.MaxValue.Ticks ||
                    cross.FriendlyTonnes is double tonnes && (!Finite(tonnes) || tonnes < 0))
                    throw new InvalidDataException("Invalid sinking.");
        }

        internal static void Land(CampaignSim display, MapLayers.Land layers, long now)
        {
            if (layers == null || layers.Owners == null || layers.Markers == null || layers.Markers.Count > 32768 ||
                layers.Hour < 0 || layers.Hour > DateTime.MaxValue.Ticks)
                throw new InvalidDataException("Invalid land layer.");
            var state = display.State;
            if (!display.Fronts.On) return;
            int cells = display.Fronts.Map.Cells.Count;
            foreach (var change in layers.Owners)
                if (change.Key < 0 || change.Key >= cells ||
                    !string.IsNullOrEmpty(change.Value) && state.Definition.Side(change.Value) == null)
                    throw new InvalidDataException("Invalid land cell.");
            var ids = new HashSet<string>();
            foreach (var marker in layers.Markers)
                if (marker == null || marker.Cell < 0 || marker.Cell >= cells ||
                    !Finite(marker.Strength) || !Finite(marker.Organisation) || state.Definition.Side(marker.Side) == null ||
                    marker.Id != null && !ids.Add(marker.Id) ||
                    marker.Known is not (CounterKnowledge.Exact or CounterKnowledge.Contact or CounterKnowledge.Spotted) ||
                    marker.AttackingLine && marker.Known != CounterKnowledge.Contact ||
                    marker.BlindPart < 0 || marker.BlindPart > layers.Markers.Count ||
                    marker.BlindPart != 0 && marker.IdentifiedName != null ||
                    marker.IdentifiedName?.Length > 512 || marker.Namesake < 0 ||
                    marker.IdentifiedName == null && marker.Namesake != 0 ||
                    (marker.Side == state.PlayerSideId || !state.Definition.fogOfWar) &&
                        (marker.BlindPart != 0 || marker.IdentifiedName != null || marker.AttackingLine || marker.Known != CounterKnowledge.Exact) ||
                    marker.DisplayCorps != null && (display.Corps.Definition(marker.DisplayCorps)?.side != marker.Side ||
                        marker.Side != state.PlayerSideId && state.Definition.fogOfWar) ||
                    marker.Side != state.PlayerSideId && state.Definition.fogOfWar &&
                        (marker.Id != null || marker.Nation != null || marker.Name != null || marker.Strength != 0 ||
                         marker.Organisation != 0 || marker.Known == CounterKnowledge.Exact) ||
                    marker.Side == state.PlayerSideId && (string.IsNullOrEmpty(marker.Id) || marker.Friendly?.Valid(now) != true) ||
                    (marker.Side == state.PlayerSideId || state.Definition.fogOfWar
                        ? marker.Observed.HasValue : string.IsNullOrEmpty(marker.Id) || marker.Observed?.Valid(now) != true) ||
                    marker.Side != state.PlayerSideId && (marker.UnderAttack || marker.Attack != null || marker.Friendly.HasValue) ||
                    !(marker.Lat >= -90 && marker.Lat <= 90 && marker.Lon >= -540 && marker.Lon <= 540))
                    throw new InvalidDataException("Invalid formation.");
        }
    }
}
