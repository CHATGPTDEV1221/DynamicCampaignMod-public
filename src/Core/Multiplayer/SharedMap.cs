using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Only the player's visible picture crosses the connection. No references to live campaign objects.
    internal sealed class MapPoint
    {
        public double Lat, Lon;
        public bool Waypoint;
    }

    internal sealed class MapUnit
    {
        public bool Airborne, Controllable;
        public int Id, Revision;
        public string Name, Mission, Detail;
        public int Ships;
        public bool Convoy;
        public double Fuel, Damage;
        public double Lat, Lon, Speed;
        public List<MapPoint> Route = new List<MapPoint>();
    }

    internal sealed class MapTrack
    {
        public string Key, Label, Side, Nation;
        public State.ContactKind Kind;
        public string Source, ReportBase;
        public double? Course;
        public double Speed, Bearing, HalfAngle, Inner, Outer;
        public State.DatumKind DatumKind;
        public bool Stopped, Convoy;
        public int Count;
        public bool Identified;
        public List<string> Types = new List<string>();
        public double Lat, Lon;
        public long Seen;
    }

    internal sealed class MapBase
    {
        public string Id, Name, Owner;
        public double Lat, Lon;
        public bool Friendly;
    }

    internal sealed class MapFrame
    {
        public MapAir Air;
        public State.EmconMode Emcon;
        public string LayerHash;
        [Newtonsoft.Json.JsonIgnore] public string Layers;
        public string Session, Side, Phase, Campaign;
        public long Revision, Ticks;
        public int Assigned, Lease, Points, PhaseId, Renown;
        public string Commander;
        public Dictionary<string, double> Will = new Dictionary<string, double>();
        public bool Paused, FogOfWar;
        public double Speed, South, North, West, East;
        public List<MapUnit> Units = new List<MapUnit>();
        public List<MapTrack> Tracks = new List<MapTrack>();
        public List<MapBase> Bases = new List<MapBase>();
        public MapUnit Find(int id) => Units.Find(u => u.Id == id);
        public MapFrame CopyHeader() => (MapFrame)MemberwiseClone();
    }

    internal sealed class MapRequest
    {
        public string Type, Loadout, Callsign;
        public int Squadron, Count;
        public string Session, Action;
        public long Number, Observed;
        public int Id, Lease, Revision, Index, PhaseId;
        public double Right, Ahead;
        public double Lat, Lon;
    }

    internal sealed class MapReply
    {
        public long Number;
        public string Error;
    }

    internal sealed class MapAir
    {
        public string Name, Field, Station;
        public List<string> Callsigns;
        public int Deck, Squadron;
        public double Reserve;
        public List<AirChoice> Choices = new List<AirChoice>();
        public List<AirQueueItem> Pending = new List<AirQueueItem>();
    }

    internal sealed class AirChoice
    {
        public int Squadron, Ready;
        public string Type, Label;
        public List<string> Loads;
    }

    internal sealed class AirQueueItem
    {
        public int Id;
        public long ReadyAt;
        public string Name;
        public bool Launching;
    }
}
