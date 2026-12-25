using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Only the head has a request number. Later Shift-clicks are drafts until
    // the guest displays exactly the unit revision the host acknowledged.
    internal sealed class RouteQueue
    {
        internal const int Limit = 32;
        private sealed class Route
        {
            internal readonly Queue<GeoPoint> More = new();
            internal int Accepted;
            internal long RequiredFrame;
        }

        private readonly Dictionary<int, Route> _routes = new();
        private readonly List<int> _ready = new();
        private string _notice;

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

        internal string Plot(MapClient seat, Action<MapRequest> send, string action, int id, GeoPoint point)
        {
            if (seat.CheckLag() || seat.Frozen || seat.Frame?.Phase != "Map" || seat.Frame.Find(id)?.Controllable != true)
                return "Wait for the current map before plotting.";
            if (_routes.TryGetValue(id, out var route))
            {
                if (action != "append") return "Wait for this route to finish before replacing it.";
                if (route.More.Count >= Limit - 1) return "Too many pending waypoints. Wait for the host.";
                route.More.Enqueue(point);
                return null;
            }
            if (_routes.Count >= 128) return "Wait for outstanding routes.";
            _routes.Add(id, route = new Route());
            return Send(seat, send, route, action, id, point);
        }

        private string Send(MapClient seat, Action<MapRequest> send, Route route, string action, int id, GeoPoint point)
        {
            var request = seat.Request(action, point.Lat, point.Lon, unitId: id);
            if (request == null)
            {
                _routes.Remove(id);
                return "Route unavailable. Review the map.";
            }
            route.Accepted = 0;
            request.Completed = error =>
            {
                if (!_routes.TryGetValue(id, out var current) || current != route) return;
                if (error != null || route.More.Count == 0 || request.Result?.OrderRevision == null)
                {
                    Cancel(id);
                    return;
                }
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
                    report("The route changed. Review it before adding waypoints.");
                    continue;
                }
                var error = Send(seat, send, route, "append", id, route.More.Dequeue());
                if (error != null) report(error);
            }
        }

        internal void CheckUnits(MapFrame frame)
        {
            if (_routes.Count == 0) return;
            _ready.Clear();
            foreach (var pair in _routes)
                if (frame.Find(pair.Key)?.Controllable != true) _ready.Add(pair.Key);
            foreach (int id in _ready) Cancel(id);
        }

        private void Cancel(int id)
        {
            if (_routes.TryGetValue(id, out var route) && route.More.Count > 0)
                _notice = "Unsent waypoints cancelled. Review the route.";
            _routes.Remove(id);
        }

        internal void Clear(bool disconnect = false)
        {
            if (disconnect) _notice = null;
            else foreach (var route in _routes.Values)
                if (route.More.Count > 0) _notice = "Map changed. Unsent waypoints cancelled.";
            _routes.Clear();
        }
    }
}
