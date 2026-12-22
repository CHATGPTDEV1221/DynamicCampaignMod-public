using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;

// Opt-in stress test. Two independent readers verify the same single seat on
// separate sockets. Neither reader gets simulation data through a shared object.
internal static class MultiplayerSoak
{
    private const string Version = "campaign-soak-1";
    private const int Done = -1;
    private const int Timeout = 30000;

    public static int Read(int port)
    {
        using var socket = MapConnection.Join("127.0.0.1", port, Console.ReadLine(), Version);
        var view = new MapClient();
        var quiet = Stopwatch.StartNew();
        while (socket.Error == null && quiet.ElapsedMilliseconds < Timeout)
        {
            if (!socket.TryRead(out var update)) { Thread.Sleep(2); continue; }
            quiet.Restart();
            if (update.Reply?.Number == Done) return view.Frozen ? 3 : 0;
            if (update.Frame == null) return 4;
            if (!view.Apply(update))
            {
                if (!view.Frozen || view.Request("pause") != null || view.Waiting) return 5;
                socket.Send(view.RequestRefresh());
                continue;
            }
            var frame = view.Frame;
            // Only the host sends replies. The test reader reports its independent
            // reconstruction to the harness using the guest request envelope.
            socket.Send(new MapMessage { Request = new MapRequest
            {
                Session = frame.Session, PhaseId = frame.PhaseId, Number = frame.Revision, Observed = frame.Revision,
                Action = "verify-picture", Type = GuestProjection.Pack(new[] { MapUpdates.Digest(frame), frame.LayerHash })
            } });
        }
        return 6;
    }

    private sealed class Reader : IDisposable
    {
        private readonly MapConnection _socket;
        private readonly Process _child;
        private readonly MapUpdates _updates = new MapUpdates();
        private readonly Queue<(long Revision, string Digest, string Layer, long At, bool Gap)> _sent =
            new Queue<(long, string, string, long, bool)>();
        private bool _recovering;
        public int Repairs, Peak;
        public long WorkingSet { get { _child.Refresh(); return _child.WorkingSet64; } }
        public readonly List<long> Delays = new List<long>();

        public Reader()
        {
            _socket = MapConnection.Host("127.0.0.1", 0, Version);
            try
            {
                if (!SpinWait.SpinUntil(() => _socket.Code != null || _socket.Error != null, Timeout) || _socket.Code == null)
                    throw new IOException("No test invitation.");
                var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true };
                start.ArgumentList.Add(typeof(MultiplayerSoak).Assembly.Location);
                start.ArgumentList.Add("--map-reader");
                start.ArgumentList.Add(_socket.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _child = Process.Start(start);
                _child.StandardInput.WriteLine(_socket.Code);
                _child.StandardInput.Close();
                if (!SpinWait.SpinUntil(() => _socket.Connected || _child.HasExited, Timeout) || !_socket.Connected)
                    throw new IOException("Reader failed to join.");
            }
            catch { Dispose(); throw; }
        }

        public void Publish(MapFrame frame, bool drop, bool injectGap)
        {
            var local = frame.CopyHeader();
            local.Units = new List<MapUnit>(frame.Units);
            // Keep intentional gaps on deltas even when this machine stalls or the quick run skips waits.
            var packet = _updates.Publish(local, local.Revision * 200L);
            if (drop) return;
            if (injectGap && packet.Previous == 0) throw new InvalidDataException("Expected an incremental frame.");
            _sent.Enqueue((frame.Revision, packet.Digest, frame.LayerHash, MapClient.Milliseconds(), injectGap));
            Peak = Math.Max(Peak, _sent.Count);
            if (Peak > 32) throw new IOException("Backpressure limit exceeded.");
            _socket.Send(packet);
        }

        public void Drain(bool barrier)
        {
            while (_sent.Count != 0)
            {
                var expected = _sent.Peek();
                long age = MapClient.Milliseconds() - expected.At;
                if (_child.HasExited || _socket.Error != null || age >= Timeout)
                    throw new IOException("Lost reader at revision " + expected.Revision);
                if (!_socket.TryRead(out var packet))
                {
                    if (!barrier) return;
                    Thread.Sleep(2);
                    continue;
                }
                _sent.Dequeue();
                if (expected.Gap && packet.Resync && packet.SyncId > 0)
                {
                    _updates.Reset(packet.SyncId);
                    _recovering = true;
                    continue;
                }
                if (expected.Gap || packet.Request?.Action != "verify-picture" ||
                    packet.Request.Number != expected.Revision || packet.Request.Observed != expected.Revision ||
                    packet.Request.Type != GuestProjection.Pack(new[] { expected.Digest, expected.Layer }))
                    throw new InvalidDataException("First divergence at revision " + expected.Revision);
                if (_recovering) { Repairs++; _recovering = false; }
                Delays.Add(age);
            }
        }

        public void Finish()
        {
            Drain(true);
            _socket.Send(new MapMessage { Reply = new MapReply { Number = Done } });
            if (!_child.WaitForExit(Timeout) || _child.ExitCode != 0 || _recovering)
                throw new IOException("Reader did not finish cleanly.");
        }

        public void Dispose()
        {
            _socket.Dispose();
            if (_child == null) return;
            if (!_child.HasExited) { _child.Kill(true); _child.WaitForExit(5000); }
            _child.Dispose();
        }
    }

    public static int Run(bool quick)
    {
        try
        {
            var (sim, group) = MultiplayerSyncTests.AtSea();
            GuestProjection.UseDirectCommand(sim);
            var start = sim.State.Now;
            int steps = quick ? 24 : 6000;
            int hours = quick ? 1 : 72;
            int completed = 0;
            var watch = Stopwatch.StartNew();
            for (int round = 0; round < 3; round++)
            {
                var link = new CampaignLink(sim);
                using var first = new Reader();
                using var second = new Reader();
                int seed = new[] { 302, 336, 345 }[round];
                var jitter = new Random(seed);
                long epoch = watch.ElapsedMilliseconds;
                for (int i = 1; i <= steps; i++)
                {
                    // A paused host can deliver a burst after a long render frame.
                    // TCP keeps packets ordered. Inject gaps above that layer.
                    long due = epoch + (quick ? 0 : i * 200L + (i % 73 == 0 ? 350 : jitter.Next(0, 30)));
                    while (watch.ElapsedMilliseconds < due)
                    {
                        first.Drain(false);
                        second.Drain(false);
                        Thread.Sleep(5);
                    }
                    long index = round * steps + i;
                    int minutes = (int)(index * hours * 60 / (steps * 3));
                    // The soak isolates the map. Encounter settlement has its own tests.
                    if (minutes > completed) TestWorld.Run(sim, TimeSpan.FromMinutes(minutes - completed));
                    completed = minutes;
                    var frame = link.Capture("Map", false, 30);
                    if (frame.Ticks != start.AddMinutes(minutes).Ticks)
                        throw new InvalidOperationException("Campaign clock stopped at minute " + completed);
                    int phase = i % (quick ? 20 : 1000);
                    first.Publish(frame, phase == 10, phase == 11);
                    second.Publish(frame, phase == 15, phase == 16);
                    bool barrier = phase == 11 || phase == 16 || quick;
                    if (!quick && i % 30 == 0) Thread.Sleep(new[] { 0, 50, 150, 300 }[(i / 30) % 4]);
                    first.Drain(barrier);
                    second.Drain(barrier);
                    if (i % 1000 == 0)
                        Console.WriteLine($"  seed {seed} tick {i} | minute {minutes} | host {Environment.WorkingSet / 1048576} MiB | peers {first.WorkingSet / 1048576}/{second.WorkingSet / 1048576} MiB");
                }
                first.Finish();
                second.Finish();
                var samples = first.Delays.Concat(second.Delays).OrderBy(t => t).ToArray();
                int faults = quick ? 1 : steps / 1000;
                if (first.Repairs != faults || second.Repairs != faults ||
                    samples.Length != 2 * (steps - 2 * faults)) throw new InvalidDataException("Missing receipt or repair.");
                Console.WriteLine($"  seed {seed} | receipts {samples.Length} | resyncs {first.Repairs + second.Repairs} | queued {Math.Max(first.Peak, second.Peak)} | p95 {samples[(samples.Length * 95 - 1) / 100]} ms | max {samples.Last()} ms");
            }
            Console.WriteLine($"Multiplayer soak passed | {hours} campaign hour{(hours == 1 ? "" : "s")} | {watch.Elapsed.TotalSeconds:F1} seconds");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
