using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Only the head has a request number. Reversible changes are drafts until
    // the guest displays exactly the unit revision the host acknowledged.
    internal sealed class RouteQueue
    {
        internal const int Limit = 32;
        internal static bool Supports(string action) =>
            action is "course" or "append" or "rules" or "emcon" or "ring" or "speed" or "station";

        private struct Edit
        {
            internal string Action;
            internal GeoPoint Point;
            internal int Index, Count;
            internal State.Station Station;
            internal State.EmconMode? ReviewedDefault;
            internal string FlightDestination;
            internal bool Waypoint => Action is "course" or "append";
        }

        private sealed class Route
        {
            internal readonly Queue<Edit> More = new();
            internal Edit Head;
            internal int Accepted;
            internal long RequiredFrame;
        }

        private readonly Dictionary<int, Route> _routes = new();
        private readonly List<int> _ready = new();
        private string _notice;
        internal int Version { get; private set; }
        internal int Unsent
        {
            get
            {
                int n = 0;
                foreach (var route in _routes.Values) n += route.More.Count;
                return n;
            }
        }

        internal void CancelUnsent()
        {
            _ready.Clear();
            foreach (var pair in _routes)
            {
                pair.Value.More.Clear();
                if (pair.Value.Accepted > 0) _ready.Add(pair.Key);
            }
            foreach (var key in _ready) _routes.Remove(key);
            Version++;
        }

        internal void Preview(State.Mover mover, List<GeoPoint> path)
        {
            path.Clear();
            if (!_routes.TryGetValue(mover.Id, out var route)) return;
            void Add(Edit edit)
            {
                if (!edit.Waypoint) return;
                if (path.Count == 0)
                    path.Add(edit.Action == "append" && mover.Mission == null &&
                        mover is not State.Flight { HoldsOverCarrier: true } && mover.Route.Count > 0
                        ? mover.Route[mover.Route.Count - 1].Point : mover.Position);
                path.Add(edit.Point);
            }
            if (route.Accepted == 0) Add(route.Head);
            foreach (var edit in route.More) Add(edit);
        }

        internal int Count
        {
            get
            {
                int count = 0;
                foreach (var route in _routes.Values)
                    count += route.More.Count + (route.Accepted == 0 ? 1 : 0);
                return count;
            }
        }

        internal string Plot(MapClient seat, Action<MapRequest> send, string action, int id, GeoPoint point,
            int index = 0, int count = 0, State.Station station = default, string flightDestination = null)
        {
            if (!Supports(action)) return "This order cannot be queued.";
            if (seat.CheckLag() || !seat.InputReady || seat.Frame.Joining || seat.Frame.Phase != "Map" ||
                seat.Frame.Find(id)?.Controllable != true && !MapOrders.FormationOnly(seat.Frame.Find(id), action))
                return "Wait for the current map before giving orders.";
            var edit = new Edit { Action = action, Point = point, Index = index, Count = count, Station = station,
                ReviewedDefault = action == "emcon" && count == (int)State.EmconSetting.Default ? seat.Frame.Emcon : null,
                FlightDestination = flightDestination };
            if (_routes.TryGetValue(id, out var route))
            {
                if (action == "course") return "Wait for this group's orders before replacing its course.";
                if (route.More.Count >= Limit - 1) return "The order queue is full. The last edit was not added.";
                route.More.Enqueue(edit);
                Version++;
                return null;
            }
            if (_routes.Count >= 128) return "Wait for outstanding routes.";
            _routes.Add(id, route = new Route());
            return Send(seat, send, route, id, edit);
        }

        private string Send(MapClient seat, Action<MapRequest> send, Route route, int id, Edit edit)
        {
            Version++;
            var request = seat.Request(edit.Action, edit.Point.Lat, edit.Point.Lon, edit.Index, id);
            if (request == null)
            {
                _routes.Remove(id);
                return "Route unavailable. Review the map.";
            }
            if (edit.ReviewedDefault != null && edit.ReviewedDefault != seat.Frame.Emcon)
            {
                Cancel(id);
                return MapOrders.SettingChanged;
            }
            request.ReviewedDefault = edit.ReviewedDefault;
            request.FlightDestination = edit.FlightDestination;
            request.Count = edit.Count;
            request.Right = edit.Station.Right;
            request.Ahead = edit.Station.Ahead;
            route.Head = edit;
            route.Accepted = 0;
            request.Completed = error =>
            {
                if (!_routes.TryGetValue(id, out var current) || current != route) return;
                if (error != null || route.More.Count == 0 || request.Result?.OrderRevision == null)
                {
                    Cancel(id);
                    return;
                }
                Version++;
                route.Accepted = request.Result.OrderRevision.Value;
                route.RequiredFrame = request.Result.Revision;
            };
            send(request);
            if (request.LocalError != null || !seat.Pending.Tracked(request.Number)) _routes.Remove(id);
            return request.LocalError;
        }

        internal void Flush(MapClient seat, Action<MapRequest> send, Action<string> report)
        {
            if (_notice != null)
            {
                report(_notice);
                _notice = null;
            }
            if (_routes.Count == 0 || !seat.InputReady || seat.Frame.Revision != seat.PresentedRevision) return;
            _ready.Clear();
            foreach (var pair in _routes)
                if (pair.Value.Accepted > 0 && seat.PresentedRevision >= pair.Value.RequiredFrame) _ready.Add(pair.Key);
            foreach (int id in _ready)
            {
                if (!_routes.TryGetValue(id, out var route)) continue;
                if (seat.Frame.Find(id)?.Revision != route.Accepted)
                {
                    _routes.Remove(id);
                    Version++;
                    report($"Orders changed for unit {id}. Unsent edits cancelled.");
                    continue;
                }
                var error = Send(seat, send, route, id, route.More.Dequeue());
                if (error != null) report(error);
            }
        }

        internal void CheckUnits(MapFrame frame)
        {
            if (_routes.Count == 0) return;
            _ready.Clear();
            foreach (var pair in _routes)
            {
                var unit = frame.Find(pair.Key);
                if (unit?.Controllable != true && !MapOrders.FormationOnly(unit, pair.Value.Head.Action)) _ready.Add(pair.Key);
            }
            foreach (int id in _ready) Cancel(id);
        }

        private void Cancel(int id)
        {
            if (_routes.TryGetValue(id, out var route) && route.More.Count > 0)
                _notice = $"Unsent orders cancelled for unit {id}. Review its orders.";
            Version++;
            _routes.Remove(id);
        }

        internal void Clear(bool disconnect = false)
        {
            if (disconnect) _notice = null;
            else foreach (var route in _routes.Values)
                if (route.More.Count > 0) _notice = "Map changed. Unsent orders cancelled.";
            Version++;
            _routes.Clear();
        }
    }
}
