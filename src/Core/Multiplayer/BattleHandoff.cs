using System;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    internal enum BattleMode { Solo, Cooperative, Opposed }

    // Protect the boundary between scheduling and destructive scene work.
    // A late iterator can never start after the original attempt was retired.
    internal sealed class BattleLaunch
    {
        private readonly object _owner;
        private readonly int _attempt;
        private readonly object _map;
        private readonly int _scene;
        private bool _ended;
        internal bool Leaving { get; private set; }
        internal bool Requested { get; private set; }

        internal BattleLaunch(object owner, int attempt, object map, int scene)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _attempt = attempt;
            _map = map ?? throw new ArgumentNullException(nameof(map));
            _scene = scene;
        }

        internal bool Current(object owner, int attempt) =>
            !_ended && ReferenceEquals(owner, _owner) && _attempt > 0 && attempt == _attempt;

        internal bool OnMap(object map, int scene) => ReferenceEquals(map, _map) && _scene == scene;

        internal bool Leave(object owner, int attempt, object map, int scene)
        {
            if (Leaving || !OnMap(map, scene) || !Current(owner, attempt)) return false;
            Leaving = true;
            return true;
        }

        internal bool Request(object owner, int attempt, bool oldSceneGone)
        {
            if (!Leaving || Requested || !oldSceneGone || !Current(owner, attempt)) return false;
            Requested = true;
            return true;
        }

        internal bool Retire()
        {
            if (_ended) return false;
            _ended = true;
            return !Leaving;
        }
    }

    // A durable result belongs to the simulation. Marking the native mission
    // ended or unloading it also requires the original scene and debrief.
    internal sealed class BattleReturn
    {
        private readonly object _world, _mission, _screen, _model;
        private readonly int _scene;
        internal BattleReturn(object world, int scene, object mission, object screen, object model)
        {
            _world = world;
            _scene = scene;
            _mission = mission;
            _screen = screen;
            _model = model;
        }

        internal bool Owns(object world) => world != null && ReferenceEquals(_world, world);
        internal bool Mission(object world, int scene, object mission) => Owns(world) && scene == _scene &&
            mission != null && ReferenceEquals(mission, _mission);
        internal bool Current(object world, int scene, object mission, object screen, object model) =>
            Mission(world, scene, mission) && screen != null && model != null &&
            ReferenceEquals(_screen, screen) && ReferenceEquals(_model, model);
    }

    // One host attempt owns the debrief. A failed application may already have changed the world.
    internal sealed class BattleHandoff
    {
        private Engagement _engagement;
        public int Attempt { get; private set; }
        public BattleMode Mode { get; private set; }
        public bool Active => _engagement != null;

        public int Begin(Engagement engagement, BattleMode mode, bool checkpointReady)
        {
            if (Active || !checkpointReady || Attempt == int.MaxValue ||
                (mode != BattleMode.Cooperative && mode != BattleMode.Opposed) ||
                string.IsNullOrEmpty(engagement?.PlayerSideId) || string.IsNullOrEmpty(engagement.EnemySideId) ||
                engagement.PlayerSideId == engagement.EnemySideId)
                return 0;
            _engagement = engagement;
            Mode = mode;
            return ++Attempt;
        }

        public bool CanCommand(bool guest, string side) => Active &&
            side == (guest && Mode == BattleMode.Opposed ? _engagement.EnemySideId : _engagement.PlayerSideId);

        public bool Abort(int attempt)
        {
            if (!Active || attempt != Attempt) return false;
            _engagement = null;
            Mode = BattleMode.Solo;
            return true;
        }

        public bool Complete(int attempt, Engagement engagement, Action apply)
        {
            if (apply == null || !ReferenceEquals(_engagement, engagement) || !Abort(attempt)) return false;
            apply();
            return true;
        }
    }
}
