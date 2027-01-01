using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Only the player's visible picture crosses the connection. No references to live campaign objects.
    internal sealed class MapPoint
    {
        public double Lat, Lon;
        public bool Waypoint;
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public bool Stop;
    }

    internal enum DetailPatch { Full, Reuse, Fuel }

    internal struct HullFuel
    {
        public int Id;
        public double Fuel;
    }

    internal sealed class MapUnit
    {
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public DetailPatch Patch;
        public HullFuel[] Hulls;
        public MapUnit Copy() => (MapUnit)MemberwiseClone();

        public bool SameHulls(MapUnit previous, bool includeFuel)
        {
            if (Hulls == null || previous.Hulls == null) return Hulls == previous.Hulls;
            if (Hulls.Length != previous.Hulls.Length) return false;
            for (int i = 0; i < Hulls.Length; ++i)
                if (Hulls[i].Id != previous.Hulls[i].Id || includeFuel &&
                    System.BitConverter.DoubleToInt64Bits(Hulls[i].Fuel) != System.BitConverter.DoubleToInt64Bits(previous.Hulls[i].Fuel))
                    return false;
            return true;
        }
        public bool Airborne, Controllable;
        public string Port;
        public int Id, Revision;
        public string Name, Mission, Detail;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string FlightLabel, FlightTip;
        public int Ships;
        public bool Convoy;
        public double Fuel, Damage;
        public double Lat, Lon, Speed;
        public List<MapPoint> Route = new List<MapPoint>();
    }

    // Cargo is the size band a commander saw. Navigation details are
    // available only in a campaign where all ships are visible.
    internal sealed class ConvoySighting
    {
        public Sim.SeaPlates.EnemyCargo Troops;
        public int? Merchants;
        public bool Escorted;
        public long? Arrival;

        internal static bool Same(ConvoySighting a, ConvoySighting b) =>
            a == b || a != null && b != null && a.Merchants == b.Merchants && a.Escorted == b.Escorted &&
            a.Arrival == b.Arrival && a.Troops?.Mark == b.Troops?.Mark && a.Troops?.Type == b.Troops?.Type &&
            a.Troops?.Band == b.Troops?.Band && a.Troops?.Line == b.Troops?.Line;
    }

    // The dashed enemy airlift lane and the public hover text. No cargo,
    // aircraft object, mission, squadron identifier or true flight ID.
    internal sealed class AirliftSighting
    {
        public string From, To, Head, Body;
        internal static bool Same(AirliftSighting a, AirliftSighting b) =>
            a == b || a != null && b != null && a.From == b.From && a.To == b.To && a.Head == b.Head && a.Body == b.Body;
    }

    internal sealed class MapTrack
    {
        public string Key, Label, Side, Nation;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string FlightLabel, FlightTip;
        public State.ContactKind Kind;
        public string Source, ReportBase;
        public double? Course;
        public double Speed, Bearing, HalfAngle, Inner, Outer;
        public State.DatumKind DatumKind;
        public bool Stopped, Convoy;
        public ConvoySighting Cargo;
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public AirliftSighting Airlift;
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
        public string Admiralty;
        public string Prompts;
        public string[] Panels;
        public State.EmconMode Emcon;
        public string LayerHash, FrontHash;
        [Newtonsoft.Json.JsonIgnore] public string Layers, Fronts;
        [Newtonsoft.Json.JsonIgnore] internal MapLayers.Land CachedLand;
        public string Session, Side, Phase, Campaign;
        // Zero is a valid legacy campaign seed. An absent seed is not.
        public int? GroupSeed;
        public State.Difficulty? Difficulty;
        public long Revision, Ticks;
        // Reject actions based on any picture before the last lobby interruption.
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public long ResumeRevision;
        // Local presentation barrier. It must not affect the verified wire digest.
        [Newtonsoft.Json.JsonIgnore] internal long RepairSync;
        public int Points, PhaseId, Renown;
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public int BattlePhase, Encounter, Attempt;
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public long DeploymentRevision;
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public bool MissionLoaded;
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public bool Joining;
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
        [Newtonsoft.Json.JsonIgnore] public System.Action<string> Completed;
        [Newtonsoft.Json.JsonIgnore] public System.Action Stale;
        [Newtonsoft.Json.JsonIgnore] public string Exclusive;
        [Newtonsoft.Json.JsonIgnore] internal bool ChangesDeployment;
        [Newtonsoft.Json.JsonIgnore] public string LocalError, Label;
        [Newtonsoft.Json.JsonIgnore] internal MapReply Result;
        public string Type, Loadout, Callsign;
        public int Squadron, Count;
        public bool? Launching;
        public State.EmconMode? ReviewedDefault;
        public string FlightDestination, OriginField;
        public double? Reserve;
        public string Session, Action;
        public long Number, Observed;
        public long DisplayedSync;
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public bool PlanCoasts;
        public string DisplayedDeployment;
        public int Id, Deck, Revision, Index, PhaseId;
        public int? ReceiverRevision;
        public int FlightRevision;
        public double Right, Ahead;
        public double Lat, Lon;
    }

    internal sealed class MapReply
    {
        public bool Refresh, Stale, Conflict, SavePending;
        public int? OrderRevision;
        public string Session;
        public long Revision;
        public long Number;
        public string Error;
    }

    internal sealed class MapAir
    {
        public string Station;
        public List<string> Callsigns;
        public Dictionary<string, double> Fields;
        public List<int> Decks;
        public Dictionary<int, bool> Pending;
        public Dictionary<int, FlightVersion> Versions = new();
    }
}
