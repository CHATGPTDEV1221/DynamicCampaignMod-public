using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // A single, already filtered report, outside the map delta chain. A null payload
    // requests a page. An empty reply means the indexed version has expired.
    internal sealed class ReportPacket
    {
        internal const int PageLimit = 512 * 1024;
        public string Session, Side, Version, Page;
        public long Sync, Number;
        public int Encounter;

        internal bool Valid(bool host) => !string.IsNullOrEmpty(Session) && Session.Length <= 64 &&
            !string.IsNullOrEmpty(Side) && Side.Length <= 128 && Version?.Length == 44 &&
            Number > 0 && Sync > 0 && (host ? Page == null : Page != null && Page.Length <= PageLimit);

        internal ReportPacket Reply(string page) => new ReportPacket
        {
            Session = Session, Side = Side, Version = Version, Number = Number,
            Sync = Sync, Encounter = Encounter, Page = page ?? ""
        };
    }

    // The guest retains only the index, one outstanding request and its answer.
    internal sealed class ReportArchive
    {
        internal sealed class Detail
        {
            public BattleReport Report;
            public SharedReport Tabs;
        }

        private readonly Dictionary<BattleReport, string> _versions = new();
        private ReportPacket _pending, _answer;
        internal const int TimeoutMs = 10000;
        private long _number, _sent, _deadline;
        private Action<Detail> _show;
        private Action _interrupted;

        internal void Index(List<BattleReport> reports, List<string> versions)
        {
            _versions.Clear();
            for (int i = 0; i < reports.Count; i++) _versions[reports[i]] = versions[i];
        }

        internal void Cancel(bool interrupted = false)
        {
            var notify = _interrupted;
            _pending = _answer = null;
            _show = null;
            _interrupted = null;
            _sent = _deadline = 0;
            if (interrupted) notify?.Invoke();
        }

        internal string Open(MapClient seat, BattleReport report, Action<Detail> show, Action interrupted = null)
        {
            Cancel();
            if (!_versions.TryGetValue(report, out var version))
                return "Report changed. Reopen it from the latest history.";
            if (version.Length == 0) return null;
            if (version == "!") return "Summary only. This report is too large to share.";
            if (!seat.InputReady || seat.PresentedSync == 0 || seat.Frame.Joining)
                return "Summary only. Reopen after synchronization.";
            _pending = new ReportPacket
            {
                Session = seat.Frame.Session, Side = seat.Frame.Side, Sync = seat.PresentedSync,
                Encounter = report.EngagementId, Version = version, Number = ++_number
            };
            _show = show;
            _interrupted = interrupted;
            _deadline = seat.Now + TimeoutMs;
            return "Loading report details from the host. Reopen if interrupted.";
        }

        internal void Receive(ReportPacket packet, long arrived = 0)
        {
            if (_pending == null || _answer != null || _sent == 0 || arrived >= _deadline || !packet.Valid(false) ||
                packet.Session != _pending.Session || packet.Side != _pending.Side ||
                packet.Number != _pending.Number || packet.Sync != _pending.Sync ||
                packet.Encounter != _pending.Encounter || packet.Version != _pending.Version) return;
            // Only a matching reply already received within the original
            // deadline gets a short, nonrenewable display grace.
            _answer = packet;
            _deadline += MapClient.StaleMilliseconds;
        }

        // The campaign display may be blocked by a burst of maps. Keep the
        // summary accessible even if we never get a chance to send the query.
        internal void Expire(long now)
        {
            if (_pending == null || now < _deadline) return;
            var show = _show;
            Cancel();
            show?.Invoke(null);
        }

        internal ReportPacket Tick(MapClient seat, long now)
        {
            Expire(now);
            if (_pending == null || !seat.InputReady || seat.PresentedRevision != seat.Frame.Revision) return null;
            if (_pending.Session != seat.Frame.Session || _pending.Side != seat.Frame.Side ||
                _pending.Sync != seat.PresentedSync || !_versions.Any(p =>
                    p.Key.EngagementId == _pending.Encounter && p.Value == _pending.Version))
            {
                Cancel(interrupted: true);
                return null;
            }
            if (_sent == 0)
            {
                _sent = Math.Max(1, now);
                return _pending;
            }
            if (_answer == null) return null;
            var show = _show;
            var packet = _answer;
            Cancel();
            Detail detail = null;
            if (packet?.Page.Length > 0 && MapLayers.Hash(packet.Page) == packet.Version)
            {
                try
                {
                    var candidate = MapBriefing.Read<Detail>(packet.Page);
                    var r = candidate?.Report;
                    if (r != null && r.PlayerSideId == packet.Side && r.EngagementId == packet.Encounter &&
                        r.Player != null && r.Enemy != null && r.Log == null)
                    {
                        // Only a validated page inherits membership of the exact
                        // current index. A different or expired entry is not kept.
                        var index = _versions.FirstOrDefault(p => p.Value == packet.Version &&
                            p.Key.EngagementId == r.EngagementId && p.Key.At == r.At && p.Key.PlayerSideId == r.PlayerSideId).Key;
                        if (index != null) { r.SharedIndex = index; detail = candidate; }
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException) { /* Keep the summary. */ }
            }
            show?.Invoke(detail);
            return null;
        }
    }
}
