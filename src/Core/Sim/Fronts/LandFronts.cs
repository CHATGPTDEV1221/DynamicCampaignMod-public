using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework H1: a HoI4-like land front, simpler and less historically exact; H1b-2:
    // the land war covers the whole map, like HoI4; a front is wherever the two sides' cells touch) The land war on
    // the whole map's baked cells (LandMap): who holds each cell, where the two sides touch, the fronts that contact makes, each side's
    // supply over land, the hourly fighting (LandBattle) and its events; the state is State/FrontState.
    //
    // OWNERS. Each cell starts with its country's side (LandCell.StartSide), except inside a region with H1's start line
    // and pockets (the Central Front's Ems-Weser line, the Lyngen line, Korea's DMZ, the Chinhae pocket: FrontMap.StartSideAt), and round each
    // base taken at the start (BaseDefinition.captured on the other side's land: Okinawa, Taiwan, Chinhae and Luzon in Pacific 1985;
    // Norway, Jutland, Copenhagen, Bornholm and Istanbul in Hold the Gap), where the cells within LandWarDefinition.pocketKm of the base's
    // cell, by land, start with the base's side (StartOwnerOf); and (H1b-2) a country fallen before the start ("startOwner":
    // Malaysia, Singapore and Indonesia in Pacific 1985, Norway in Hold the Gap) is all its conqueror's, but for the land war's "startAreas"
    // (Hold the Gap's Oslo fjord blue, Thrace and Macedonia red). Precedence: a region's pockets and line, a start area, the country's
    // start owner, its side; then the captured bases' pockets. A save keeps only the cells that changed hands since (FrontState.Owners).
    //
    // FRONTS. A front is wherever enemy cells touch (Contact). Each cell belongs to one front key: the region its centre lies in (Korea,
    // Hokkaido, Kyushu, Taiwan, North Norway, the Central Front, Okinawa), else its country (Japan, France, Turkey ...): static, so a front
    // keeps its name however the line moves, and a landing anywhere on an enemy coast opens one there (it always opens a front if
    // the territory behind is enemy). A front is open while both sides hold cells of it (FrontOutcomes); the cells near its contact are its
    // theatre for the hour (LandBattle), the rest of the map costs nothing.
    //
    // SUPPLY. A side's cells joined by its own cells make a group (Relabel: worked again only when a cell changes hands);
    // a group gets min(1, its land supply + its best port): its land supply the best LandWarDefinition.LandSupplyOf among the countries
    // whose sources it holds (a country's capital, or its "supplyFrom" places, on its own side's ground: a cut-off pocket has none; on the
    // mainland only: any island gets port supply only). Red's untouchable land supply (1) is its own countries' only:
    // a country it occupies (Pacific 1985's Malaysia and Indonesia) is no source of it, its ground there fed by its
    // ports alone. And a
    // port the lane into one of the ports serving its coastal cells (LandCell.Ports, baked: within 150 nm along its coast) or its region's
    // feeding ports across the sea ("ports": Sasebo for Korea), held by the side (LaneSupply), plus a named convoy's boost there.
    internal sealed class LandFronts
    {
        private readonly CampaignState _state;
        // The land map (null: no land war, an older save, a campaign without one: everything here does nothing).
        public readonly LandMap Map;
        public readonly LandWarDefinition War;
        // How long opening the land war took (ms; logged by the game).
        public readonly long BuildMs;
        // What was put right as the land war opened (a cell's owner or a garrison on an id that is no cell now, a division off
        // its own side's ground); the game logs each (Game/Session/CampaignSession).
        public readonly List<string> Warnings = new List<string>();

        // (Rework H2: supply comes from lane quality only) A side's supply through one of its ports, 0-1 (LaneSupply, set by
        // CampaignSim with its lanes); null (a test's land war alone): every port held counts as fully supplied.
        public Func<string, BaseDefinition, double> PortSupply;

        // (Rework H2, for H3/H4) A cell that changed hands in the fighting (its front, the cell, its new holder); a division destroyed (its
        // front, the division, why); a reinforcement come (its front, the division); (H3) a cell handed over from outside the fighting (a
        // naval capture, a beachhead); and an hour of fighting over (its events raised): what FrontOutcomes looks at the line after.
        public event Action<string, LandCell, string> CellTaken;
        public event Action<string, DivisionState, string> DivisionDestroyed;
        public event Action<string, DivisionState> DivisionArrived;
        public event Action<string, LandCell, string> CellHandedOver;
        public event Action Stepped;

        // The hourly fighting.
        public readonly LandBattle Battle;
        // (Rework I2/I3) The rail network, its supply and its cuts (null with no land war).
        public readonly LandRail Rail;
        // ((Rework G10) What weakens a side on a front from outside the land war.)
        public readonly FrontEffects Effects;

        // --- Per cell ---------------------------------------------------------------------------------------
        // The sides (CampaignDefinition.sides' order) by index; None for no side.
        public readonly string[] Sides;
        public const byte None = 255;
        internal byte[] Owner, StartOwner;
        // Its front key (Keys' index), its region (-1 none), its country's side by index.
        internal int[] KeyOf, RegionOf;
        internal byte[] CountrySide;
        // In a pocket at the start (H1's or round a captured base): not the line a region's depth is measured from (LandBattle).
        internal bool[] InPocket;
        // A source of its country's land supply (its capital, or a "supplyFrom" place): the share, else -1.
        internal double[] SourceValue;
        // Its garrison's defence at full (0 none: a "startFront" region's, or a country without), and the size of its piece of land.
        internal double[] GarrisonDefence;
        internal int[] PieceSize, PieceOf;
        // On a continent's piece of land (LandWarDefinition.mainland), not an island.
        internal bool[] Mainland;
        // Its neighbours' indices, and the distance to each (km between their centres: 22-29 km, two hexes apart 45-50, LandMap).
        internal int[][] Next;
        internal float[][] NextKm;
        // Next to an enemy cell now.
        internal bool[] Contact;
        private readonly HashSet<int> _contact = new HashSet<int>();
        private readonly Dictionary<string, int> _sideIndex = new Dictionary<string, int>();

        // --- Fronts -----------------------------------------------------------------------------------------
        // A front key: a region, or a country (its cells outside every region).
        internal sealed class FrontKey
        {
            public int Index;
            public string Id, Name;
            public LandRegionDefinition Region;
            public string Country;
            // The side holding all of it at the start (null: both held some: Korea, the Central Front).
            public string Owner;
            // Its cells (by index).
            public readonly List<int> Cells = new List<int>();
            // The cells each side holds now, and of those the ones on the other side's country (it is the invader there: LandBattle).
            public int[] Held, Abroad;
            // (LandBattle) its depth and the hours a cell is worth, worked out when first fought over.
            public double CellHours = double.NaN, GroundDepth, Tempo;
            public int Depth;
        }

        internal readonly List<FrontKey> Keys = new List<FrontKey>();
        private readonly Dictionary<string, FrontKey> _keyById = new Dictionary<string, FrontKey>();
        // Front keys whose cells changed hands since FrontOutcomes last looked.
        internal readonly SortedSet<int> ChangedKeys = new SortedSet<int>();

        // --- Watches (FrontOutcomes' war-end rules) ---------------------------------------------------------
        private readonly List<bool[]> _watches = new List<bool[]>();
        private readonly List<int[]> _watchHeld = new List<int[]>();

        public LandFronts(CampaignState state, LandMap map)
        {
            _state = state;
            Sides = state.Definition.sides.Select(s => s.id).ToArray();
            for (int i = 0; i < Sides.Length; i++)
                _sideIndex[Sides[i]] = i;
            War = state.Definition.landWar;
            if (map == null || War == null || !state.Fronts.Started)
                return;
            var timer = Stopwatch.StartNew();
            Map = map;
            Build();
            Tidy();
            // ((Rework I2) The rail its supply flows along: none without "rail", every cell on the H rule.)
            Rail = new LandRail(this, state, War.rail);
            Battle = new LandBattle(this, state);
            Effects = new FrontEffects(state, this);
            BuildMs = timer.ElapsedMilliseconds;
        }

        // The land war runs.
        public bool On => Map != null;

        public int SideIndex(string side) => side != null && _sideIndex.TryGetValue(side, out int i) ? i : None;

        public string SideOf(byte index) => index == None ? null : Sides[index];

        // --- Building --------------------------------------------------------------------------------------

        private void Build()
        {
            int n = Map.Cells.Count;
            Owner = new byte[n];
            StartOwner = new byte[n];
            KeyOf = new int[n];
            RegionOf = new int[n];
            CountrySide = new byte[n];
            InPocket = new bool[n];
            SourceValue = new double[n];
            GarrisonDefence = new double[n];
            PieceSize = new int[n];
            PieceOf = new int[n];
            Mainland = new bool[n];
            Contact = new bool[n];
            Next = new int[n][];
            NextKm = new float[n][];
            List<LandRegionDefinition> regions = War.regions ?? new List<LandRegionDefinition>();
            foreach (LandRegionDefinition r in regions)
                AddKey(new FrontKey { Id = r.id, Name = r.name, Region = r, Tempo = r.tempo });
            var countryKey = new Dictionary<string, FrontKey>();
            foreach (LandCountry c in Map.Countries)
                countryKey[c.Name] = AddKey(new FrontKey { Id = c.Name, Name = c.Name, Country = c.Name, Tempo = War.Country(c.Name)?.tempo ?? LandRegionDefinition.DefaultTempoDays });
            for (int i = 0; i < n; i++)
            {
                LandCell cell = Map.Cells[i];
                Next[i] = cell.Neighbours.Select(x => x.Index).ToArray();
                NextKm[i] = cell.Neighbours.Select(x => (float)(GeoPoint.DistanceNm(cell.Centre, x.Centre) * 1.852)).ToArray();
                CountrySide[i] = (byte)SideIndex(cell.StartSide);
                int region = regions.FindIndex(r => r.Contains(cell.Centre.Lat, cell.Centre.Lon));
                RegionOf[i] = region;
                FrontKey key = region >= 0 ? Keys[region] : countryKey[cell.Country];
                KeyOf[i] = key.Index;
                key.Cells.Add(i);
                // (H1's lines and pockets inside their region, else the country's side.)
                // ((H1b-2) A country fallen before the start, "startOwner": all of it that side's.)
                string side = region >= 0 ? FrontMap.StartSideAt(regions[region], cell.Centre.Lat, cell.Centre.Lon) : null;
                side ??= (War.startAreas ?? new List<FrontPocketDefinition>()).FirstOrDefault(a => a.Contains(cell.Centre.Lat, cell.Centre.Lon))?.side;
                side ??= War.Country(cell.Country)?.startOwner;
                StartOwner[i] = side != null && SideIndex(side) != None ? (byte)SideIndex(side) : CountrySide[i];
                InPocket[i] = region >= 0 && (regions[region].pockets ?? new List<FrontPocketDefinition>()).Any(p => p.Contains(cell.Centre.Lat, cell.Centre.Lon));
                SourceValue[i] = -1;
                bool startFront = region >= 0 && regions[region].startFront;
                GarrisonDefence[i] = startFront ? 0 : War.GarrisonOf(cell.Country);
            }
            // (A pocket round each base conquered at the start.) Each base taken at the start standing on the other side's
            // ground: the cells within pocketKm of its cell, by land, its side's.
            foreach (BaseDefinition b in _state.Definition.bases.Where(b => b.captured))
            {
                LandCell at = Map.Cells.FirstOrDefault(c => c.BaseIds.Contains(b.id));
                int side = SideIndex(b.side);
                if (at == null || side == None || StartOwner[at.Index] == side)
                    continue;
                foreach (int i in Within(at.Index, War.pocketKm))
                {
                    StartOwner[i] = (byte)side;
                    InPocket[i] = true;
                }
            }
            // (Campaign editor) The cells painted by hand, over everything above; no pocket, whatever they were.
            if (War.startCells?.Count > 0)
                foreach (LandCell cell in Map.Cells)
                    if (War.startCells.TryGetValue(cell.Id, out string painted))
                    {
                        StartOwner[cell.Index] = (byte)SideIndex(painted);
                        InPocket[cell.Index] = false;
                    }
            // (The sources of land supply: each country's capital on its own ground, and its "supplyFrom" places.)
            foreach (KeyCityDefinition city in _state.Definition.AllKeyCities().Where(c => c.Tier == KeyCityDefinition.Capital))
                if (Map.Cells.FirstOrDefault(c => c.Cities.Contains(city.name)) is LandCell capital)
                    SourceValue[capital.Index] = War.LandSupplyOf(capital.Country, capital.StartSide);
            foreach (var country in War.countries ?? new Dictionary<string, LandCountryDefinition>())
                foreach (double[] p in country.Value?.supplyFrom ?? new List<double[]>())
                    if (Map.NearestCell(p[0], p[1], 15) is LandCell from && from.Country == country.Key)
                        SourceValue[from.Index] = War.LandSupplyOf(from.Country, from.StartSide);
            // (The pieces of land, whoever holds them: a war-end rule leaves the islands aside.)
            var seen = new bool[n];
            var piece = new List<int>();
            for (int start = 0; start < n; start++)
            {
                if (seen[start])
                    continue;
                piece.Clear();
                piece.Add(start);
                seen[start] = true;
                for (int k = 0; k < piece.Count; k++)
                    foreach (int x in Next[piece[k]])
                        if (!seen[x])
                        {
                            seen[x] = true;
                            piece.Add(x);
                        }
                foreach (int i in piece)
                {
                    PieceSize[i] = piece.Count;
                    PieceOf[i] = start;
                }
            }
            // ((Any island gets port supply only.) The mainland: the pieces holding a "mainland" place (Eurasia,
            // Australia, Africa, North America, and the bits of them the neutrals cut off: Portugal, the Malay peninsula, Alaska); every other
            // piece is an island, whose sources give nothing: Japan, Britain, Taiwan, Sakhalin, Sicily live on their ports' lanes alone.)
            var mainland = new HashSet<int>((War.mainland ?? new List<double[]>()).Select(p => Map.NearestCell(p[0], p[1], 30)).Where(c => c != null).Select(c => PieceOf[c.Index]));
            // (A country's "islandSupply" overrides it: each of its island cells a source of that share on its own ground, the home
            // islands' production: Japan's and Britain's 0.3.)
            for (int i = 0; i < n; i++)
            {
                Mainland[i] = mainland.Contains(PieceOf[i]);
                if (!Mainland[i])
                    SourceValue[i] = War.Country(Map.Cells[i].Country)?.islandSupply ?? -1;
            }
            foreach (FrontKey key in Keys)
            {
                key.Held = new int[Sides.Length];
                key.Abroad = new int[Sides.Length];
                byte first = key.Cells.Count > 0 ? StartOwner[key.Cells[0]] : None;
                key.Owner = key.Cells.Count > 0 && key.Cells.All(i => StartOwner[i] == first) ? SideOf(first) : null;
            }
            // (The owners now: the start's, and what the save says changed.)
            for (int i = 0; i < n; i++)
                Owner[i] = StartOwner[i];
            foreach (var held in _state.Fronts.Owners.ToList())
            {
                LandCell cell = Map.Cell(held.Key);
                int side = SideIndex(held.Value);
                if (cell == null || side == None || side == StartOwner[cell.Index])
                {
                    _state.Fronts.Owners.Remove(held.Key);
                    if (cell == null || side == None)
                        Warnings.Add($"cell {held.Key}, held by {held.Value}, is no cell of the land map now: forgotten.");
                    continue;
                }
                Owner[cell.Index] = (byte)side;
            }
            for (int i = 0; i < n; i++)
            {
                if (Owner[i] != None)
                {
                    Keys[KeyOf[i]].Held[Owner[i]]++;
                    if (Owner[i] != CountrySide[i])
                        Keys[KeyOf[i]].Abroad[Owner[i]]++;
                }
                UpdateContact(i);
            }
            foreach (var g in _state.Fronts.Garrisons.ToList())
                if (Map.Cell(g.Key) == null)
                {
                    _state.Fronts.Garrisons.Remove(g.Key);
                    Warnings.Add($"the garrison of {g.Key} is on no cell of the land map now: forgotten.");
                }
            _ports = _state.Definition.bases.Select((b, i) => (b.id, i)).ToDictionary(x => x.id, x => x.i);
            foreach (LandCell cell in Map.Cells)
                foreach (string id in cell.BaseIds)
                    _portCell[id] = cell.Index;
            _portStamp = new int[_state.Definition.bases.Count];
            Comp = new int[n];
            _compsDirty = true;
        }

        private FrontKey AddKey(FrontKey key)
        {
            key.Index = Keys.Count;
            Keys.Add(key);
            _keyById[key.Id] = key;
            return key;
        }

        // The cells within `km` of a cell's centre, by land through cells all within it (the cell first).
        internal List<int> Within(int from, double km)
        {
            GeoPoint centre = Map.Cells[from].Centre;
            var list = new List<int> { from };
            var seen = new HashSet<int> { from };
            for (int k = 0; k < list.Count; k++)
                foreach (int x in Next[list[k]])
                    if (seen.Add(x) && GeoPoint.DistanceNm(centre, Map.Cells[x].Centre) * 1.852 <= km)
                        list.Add(x);
            return list;
        }

        // (Ids are stable per hex, not per piece of land.) A save put right against the cells as they are: an owner on an
        // id that is no cell now forgotten (Build), and each division on a cell its side doesn't hold, or on no cell, moved to the nearest
        // cell its side holds (by land from where it stood, else from its hex's place); its orders on cells that are gone dropped. Each a
        // warning.
        private void Tidy()
        {
            foreach (DivisionState d in _state.Fronts.Divisions.ToList())
            {
                if (d.MovingTo != null && Map.Cell(d.MovingTo) == null)
                    d.MovingTo = null;
                if (d.Attacking != null && Map.Cell(d.Attacking) == null)
                    d.Attacking = null;
                if (d.MarchTo != null && Map.Cell(d.MarchTo) == null)
                    LandBattle.EndMarch(d);
                LandCell cell = Map.Cell(d.CellId);
                int side = SideIndex(d.SideId);
                if (side == None)
                {
                    _state.Fronts.Divisions.Remove(d);
                    Warnings.Add($"{d.Name} of an unknown side ({d.SideId}): removed.");
                    continue;
                }
                if (cell != null && Owner[cell.Index] == side)
                    continue;
                LandCell to = cell != null ? NearestHeld(cell.Index, side) : null;
                if (to == null && CentreOfId(d.CellId) is GeoPoint place && Map.NearestCell(place.Lat, place.Lon, 120) is LandCell near)
                    to = NearestHeld(near.Index, side);
                if (to == null)
                {
                    GeoPoint at = cell?.Centre ?? CentreOfId(d.CellId) ?? default;
                    to = Map.Cells.Where(c => Owner[c.Index] == side).OrderBy(c => GeoPoint.DistanceNm(c.Centre, at)).ThenBy(c => c.Index).FirstOrDefault();
                }
                Warnings.Add($"{d.Name} ({d.SideId}) at {d.CellId}, " + (cell == null ? "no cell" : $"held by {SideOf(Owner[cell.Index])}")
                             + $": moved to {(to == null ? "nowhere (its side holds no cell)" : $"{to.Id} [{to.Centre.Lat:0.00}, {to.Centre.Lon:0.00}]")}.");
                if (to == null)
                {
                    _state.Fronts.Divisions.Remove(d);
                    continue;
                }
                d.CellId = to.Id;
                d.MovingTo = null;
                d.Attacking = null;
            }
            foreach (LandFrontState front in _state.Fronts.Fronts)
            {
                foreach (var entry in front.Entries.ToList())
                    if (Map.Cell(entry.Value) == null)
                        front.Entries.Remove(entry.Key);
                foreach (FrontSideState s in front.Sides.Values)
                    if (s.ReserveCell != null && Map.Cell(s.ReserveCell) == null)
                        s.ReserveCell = null;
            }
        }

        // The cell `side` holds nearest a cell by land (breadth first through any cells), or null if none is reached within 400 cells' rings.
        internal LandCell NearestHeld(int from, int side)
        {
            var seen = new HashSet<int> { from };
            var ring = new List<int> { from };
            for (int depth = 0; depth < 400 && ring.Count > 0; depth++)
            {
                LandCell best = null;
                double bestKm = double.MaxValue;
                foreach (int i in ring)
                    if (Owner[i] == side)
                    {
                        double km = GeoPoint.DistanceNm(Map.Cells[from].Centre, Map.Cells[i].Centre);
                        if (km < bestKm - 1e-9 || Math.Abs(km - bestKm) <= 1e-9 && i < best.Index)
                        {
                            bestKm = km;
                            best = Map.Cells[i];
                        }
                    }
                if (best != null)
                    return best;
                var next = new List<int>();
                foreach (int i in ring)
                    foreach (int x in Next[i])
                        if (seen.Add(x))
                            next.Add(x);
                ring = next;
            }
            return null;
        }

        // The place of a hex an id names ("q,r" or "q,r.p"), cell or not; null if it isn't one.
        public GeoPoint? CentreOfId(string id)
        {
            if (id == null)
                return null;
            string[] qr = id.Split('.')[0].Split(',');
            return qr.Length == 2 && int.TryParse(qr[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int q)
                                  && int.TryParse(qr[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int r)
                ? Map.Grid.Centre(q, r) : (GeoPoint?)null;
        }

        // --- Owners and contact ----------------------------------------------------------------------------

        public string OwnerOf(LandCell cell) => cell == null || Owner == null ? null : SideOf(Owner[cell.Index]);

        // (Rework H4) Counts every cell changing hands: the map's front line is drawn again when it moves (UI/Map/FrontLayer, FrontLines).
        public int OwnerVersion { get; private set; }

        public string StartOwnerOf(LandCell cell) => cell == null || StartOwner == null ? null : SideOf(StartOwner[cell.Index]);

        // A cell changing hands: kept in FrontState.Owners while its holder isn't its start owner, forgotten when it goes back to
        // him (a save holds only what changed); its front's counts, the contact about it, the watches and the supply groups follow. A
        // garrison taken is gone (worn to nothing for its home side, should it come back).
        public void SetOwner(LandCell cell, string sideId)
        {
            int side = SideIndex(sideId);
            if (cell == null || !On || side == None)
                return;
            int i = cell.Index;
            byte was = Owner[i];
            if (was == side)
                return;
            Owner[i] = (byte)side;
            OwnerVersion++;
            // ((Rework I2) A cell the rail stands on: its pieces worked out again.)
            if (Rail != null && Rail.Watches(i))
                Rail.Touched();
            if (side == StartOwner[i])
                _state.Fronts.Owners.Remove(cell.Id);
            else
                _state.Fronts.Owners[cell.Id] = sideId;
            FrontKey key = Keys[KeyOf[i]];
            if (was != None)
            {
                key.Held[was]--;
                if (was != CountrySide[i])
                    key.Abroad[was]--;
            }
            key.Held[side]++;
            if (side != CountrySide[i])
                key.Abroad[side]++;
            ChangedKeys.Add(key.Index);
            for (int w = 0; w < _watches.Count; w++)
                if (_watches[w][i])
                {
                    if (was != None)
                        _watchHeld[w][was]--;
                    _watchHeld[w][side]++;
                }
            if (GarrisonDefence[i] > 0 && was == StartOwner[i])
                Battle?.SetGarrison(i, 0);
            UpdateContact(i);
            foreach (int x in Next[i])
                UpdateContact(x);
            _pending.Add(i);
        }

        private void UpdateContact(int i)
        {
            bool contact = false;
            foreach (int x in Next[i])
                if (Owner[x] != Owner[i])
                {
                    contact = true;
                    break;
                }
            Contact[i] = contact;
            if (contact)
                _contact.Add(i);
            else
                _contact.Remove(i);
        }

        // The cells next to an enemy cell now, in order.
        internal List<int> ContactCells()
        {
            var list = _contact.ToList();
            list.Sort();
            return list;
        }

        public int ContactCount => _contact.Count;

        // --- Fronts ----------------------------------------------------------------------------------------

        // A cell's front (its region's id, or its country's name).
        public string FrontOf(LandCell cell) => cell == null || !On ? null : Keys[KeyOf[cell.Index]].Id;

        internal FrontKey Key(string id) => id != null && _keyById.TryGetValue(id, out FrontKey key) ? key : null;

        public string FrontName(string id) => Key(id)?.Name ?? id;

        // The cells of a front.
        public IEnumerable<LandCell> CellsOf(string frontId) => Key(frontId) is FrontKey key ? key.Cells.Select(i => Map.Cells[i]) : Enumerable.Empty<LandCell>();

        // The cells a side holds of a front now.
        public int HeldIn(string frontId, string side) => Key(frontId) is FrontKey key && SideIndex(side) is int s && s != None ? key.Held[s] : 0;

        // A front's standing (made for a country's front as it is first needed).
        public LandFrontState Standing(string id)
        {
            if (Key(id) == null)
                return null;
            LandFrontState front = _state.Fronts.Front(id);
            if (front == null)
                _state.Fronts.Fronts.Add(front = new LandFrontState { Id = id });
            return front;
        }

        // --- Stretches (a country with several separate stretches gets them named apart) -----------------------
        // A country's front's contact cells make stretches: those within two cells of each other through the country's cells. With two or
        // more, each is named apart, once, and keeps its name while it lasts: it is followed hour by hour by its anchor (a contact cell of it;
        // each stretch now takes, nearest first, the name whose anchor is nearest it, within StretchKeepKm, and its anchor moves to its cell
        // nearest the old one). A new stretch is named: of two new ones at once, at least NorthSouthDeg of latitude apart between their
        // middles, "(north)" and "(south)"; else "(<the place nearest its middle>)", one not taken by another stretch of the country: the
    // country's own key cities and bases first, then any key city.
        // With one stretch left, the front is the country's name again (its stretches forgotten).
        public const double StretchKeepKm = 150, NorthSouthDeg = 1;
        // The contact cells' stretch names this hour (countries with two or more stretches only).
        private readonly Dictionary<int, string> _stretchAt = new Dictionary<int, string>();
        private List<(string Name, GeoPoint At)> _cityPlaces;
        // Each country front's last contact (a signature of its cells), its stretches and their names.
        private readonly Dictionary<int, (long Signature, List<List<int>> Cells, List<string> Names)> _stretchCache = new Dictionary<int, (long, List<List<int>>, List<string>)>();

        // (LandBattle, each hour) All countries' stretches looked at afresh: `contact`, the contact cells by front key.
        internal void NameStretches(SortedDictionary<int, List<int>> contact)
        {
            _stretchAt.Clear();
            _cityPlaces ??= _state.Definition.AllKeyCities().Select(c => (c.name, new GeoPoint(c.lat, c.lon))).ToList();
            foreach (LandFrontState front in _state.Fronts.Fronts.Where(f => f.Stretches.Count > 0 && (Key(f.Id) is not FrontKey k || !contact.ContainsKey(k.Index))))
                front.Stretches.Clear();
            foreach (var entry in contact)
            {
                FrontKey key = Keys[entry.Key];
                if (key.Region != null)
                    continue;
                // ((Timings) Its contact unchanged since the last hour: its stretches and names as they were.)
                long signature = entry.Value.Count;
                foreach (int i in entry.Value)
                    signature = signature * 1000003 + i;
                if (_stretchCache.TryGetValue(key.Index, out var cached) && cached.Signature == signature && (_state.Fronts.Front(key.Id)?.Stretches.Count ?? 0) == cached.Names.Count)
                {
                    for (int s = 0; s < cached.Names.Count; s++)
                        foreach (int i in cached.Cells[s])
                            _stretchAt[i] = cached.Names[s];
                    continue;
                }
                List<List<int>> stretches = Stretches(key, entry.Value);
                _stretchCache[key.Index] = (signature, stretches, new List<string>());
                LandFrontState front = _state.Fronts.Front(key.Id);
                if (stretches.Count < 2)
                {
                    front?.Stretches.Clear();
                    continue;
                }
                front ??= Standing(key.Id);
                var middles = stretches.Select(s => new GeoPoint(s.Average(i => Map.Cells[i].Centre.Lat), s.Average(i => Map.Cells[i].Centre.Lon))).ToList();
                // (The names kept: each stretch the nearest stored anchor, nearest pairs first.)
                var names = new string[stretches.Count];
                var anchors = new int[stretches.Count];
                var pairs = new List<(double Km, int Stretch, int Stored)>();
                for (int t = 0; t < front.Stretches.Count; t++)
                    if (Map.Cell(front.Stretches[t].Anchor) is LandCell anchor)
                        for (int s = 0; s < stretches.Count; s++)
                            pairs.Add((stretches[s].Min(i => GeoPoint.DistanceNm(Map.Cells[i].Centre, anchor.Centre)) * 1.852, s, t));
                var usedStored = new HashSet<int>();
                foreach (var (km, s, t) in pairs.Where(p => p.Km <= StretchKeepKm).OrderBy(p => p.Km).ThenBy(p => p.Stretch).ThenBy(p => p.Stored))
                {
                    if (names[s] != null || !usedStored.Add(t))
                        continue;
                    names[s] = front.Stretches[t].Name;
                    LandCell old = Map.Cell(front.Stretches[t].Anchor);
                    anchors[s] = stretches[s].OrderBy(i => GeoPoint.DistanceNm(Map.Cells[i].Centre, old.Centre)).ThenBy(i => i).First();
                }
                // (The new ones named.)
                var fresh = Enumerable.Range(0, stretches.Count).Where(s => names[s] == null).ToList();
                if (fresh.Count == 2 && stretches.Count == 2 && Math.Abs(middles[0].Lat - middles[1].Lat) >= NorthSouthDeg)
                {
                    int north = middles[0].Lat > middles[1].Lat ? 0 : 1;
                    names[north] = $"{key.Name} (north)";
                    names[1 - north] = $"{key.Name} (south)";
                }
                // (The places: the country's own key cities and bases first, then any key city.)
                var own = _cityPlaces.Where(c => Map.CellAt(c.At.Lat, c.At.Lon)?.Country == key.Country)
                    .Concat(_state.Definition.bases.Where(b => _portCell.TryGetValue(b.id, out int at) && Map.Cells[at].Country == key.Country)
                        .Select(b => (Name: b.name, At: new GeoPoint(b.lat, b.lon)))).ToList();
                foreach (int s in fresh.Where(s => names[s] == null))
                {
                    GeoPoint middle = middles[s];
                    string Pick(IEnumerable<(string Name, GeoPoint At)> places) => places.OrderBy(c => GeoPoint.DistanceNm(c.At, middle)).ThenBy(c => c.Name, StringComparer.Ordinal)
                        .Select(c => $"{key.Name} ({c.Name})").FirstOrDefault(n => !names.Contains(n));
                    names[s] = Pick(own) ?? Pick(_cityPlaces) ?? $"{key.Name} ({s + 1})";
                }
                foreach (int s in fresh)
                    anchors[s] = stretches[s].OrderBy(i => GeoPoint.DistanceNm(Map.Cells[i].Centre, middles[s])).ThenBy(i => i).First();
                front.Stretches.Clear();
                _stretchCache[key.Index].Names.AddRange(names);
                for (int s = 0; s < stretches.Count; s++)
                {
                    front.Stretches.Add(new FrontStretch { Name = names[s], Anchor = Map.Cells[anchors[s]].Id });
                    foreach (int i in stretches[s])
                        _stretchAt[i] = names[s];
                }
            }
        }

        // A front's contact cells in stretches: within two cells of each other through its own cells; in the order of their lowest cell.
        private List<List<int>> Stretches(FrontKey key, List<int> contact)
        {
            var set = new HashSet<int>(contact);
            var stretchOf = new Dictionary<int, int>();
            var stretches = new List<List<int>>();
            foreach (int start in contact.OrderBy(i => i))
            {
                if (stretchOf.ContainsKey(start))
                    continue;
                var stretch = new List<int> { start };
                stretchOf[start] = stretches.Count;
                for (int k = 0; k < stretch.Count; k++)
                    foreach (int x in Next[stretch[k]])
                    {
                        if (KeyOf[x] != key.Index)
                            continue;
                        if (set.Contains(x) && !stretchOf.ContainsKey(x))
                        {
                            stretchOf[x] = stretches.Count;
                            stretch.Add(x);
                        }
                        foreach (int y in Next[x])
                            if (KeyOf[y] == key.Index && set.Contains(y) && !stretchOf.ContainsKey(y))
                            {
                                stretchOf[y] = stretches.Count;
                                stretch.Add(y);
                            }
                    }
                stretches.Add(stretch);
            }
            return stretches;
        }

        // The name of a front where a cell is: a country's stretch's when it has several (the cell's own, else the one whose anchor is
        // nearest it), else the front's.
        public string FrontName(string id, LandCell cell)
        {
            if (cell != null && _stretchAt.TryGetValue(cell.Index, out string name))
                return name;
            if (cell != null && _state.Fronts.Front(id) is LandFrontState front && front.Stretches.Count >= 2)
                return front.Stretches.Where(s => Map.Cell(s.Anchor) != null)
                    .OrderBy(s => GeoPoint.DistanceNm(Map.Cell(s.Anchor).Centre, cell.Centre)).Select(s => s.Name).FirstOrDefault() ?? FrontName(id);
            return FrontName(id);
        }

        // A country's front's stretch names now (none with one stretch).
        public List<string> StretchNames(string id) => _state.Fronts.Front(id)?.Stretches.Select(s => s.Name).ToList() ?? new List<string>();

        // (FrontOutcomes) A set of cells whose holders are counted as they change hands (a war-end rule's): its index.
        internal int Watch(Func<LandCell, bool> counted)
        {
            var cells = new bool[Map.Cells.Count];
            var held = new int[Sides.Length];
            foreach (LandCell cell in Map.Cells)
                if (counted(cell))
                {
                    cells[cell.Index] = true;
                    if (Owner[cell.Index] != None)
                        held[Owner[cell.Index]]++;
                }
            _watches.Add(cells);
            _watchHeld.Add(held);
            return _watches.Count - 1;
        }

        internal int WatchHeld(int watch, string side) => SideIndex(side) is int s && s != None ? _watchHeld[watch][s] : 0;

        internal int WatchCount(int watch) => _watchHeld[watch].Sum();

        // --- Supply ----------------------------------------------------------------------------------------

        // A group of a side's cells joined by its own: its side, its size, its piece of land, its land supply, the ports serving it (base
        // ids; those across the sea apart), its cells (some of them stale: a cell is the group's while Comp says so).
        internal sealed class Group
        {
            public byte Side;
            public int Size, Piece;
            public double Land;
            public readonly HashSet<string> Ports = new HashSet<string>(), Across = new HashSet<string>();
            public readonly List<int> Members = new List<int>();
            public int Hour = -1;
            public double Supply;
            // (Rework I0) Cut off (GroupSupply): no land supply and no port of its side's serving it.
            public bool CutOff;
            // ((Rework I6) Served by its land supply or a port of its side's (as CutOff counts it), the beach aside: a beachhead in it is
            // linked by land; else, its beachhead's line over the beach (BeachLine) feeding it: the port's id, null with none.)
            public bool Linked;
            public string OverTheBeach;
        }

        internal int[] Comp;
        internal readonly List<Group> Groups = new List<Group>();
        private bool _compsDirty;
        // The cells that changed hands since the groups were last brought up to date.
        private readonly List<int> _pending = new List<int>();
        private Dictionary<string, int> _ports;
        // Each base's cell (bases on no cell: none).
        private readonly Dictionary<string, int> _portCell = new Dictionary<string, int>();
        private int[] _portStamp;
        private int _portMark;
        // The hour the port values are cached for, and the cache.
        private int _hourKey = int.MinValue;
        private readonly Dictionary<(int, string), double> _portValue = new Dictionary<(int, string), double>();
        // How many times the groups were worked out over the whole map, and brought up to date by the cells that changed (the tests: quiet
        // land costs nothing).
        public int Relabels, Updates;
        // ((Rework I2, performance first) Bumped as a group is made, split or merged, or all worked out again: a cell's group number (Comp)
        // can change only then; LandRail keeps its cells' worth until it does.)
        internal int GroupsVersion
        {
            get => _groupsVersion;
            private set
            {
                _groupsVersion = value;
                Rail?.GroupsChanged();
            }
        }

        private int _groupsVersion;
        // (Relabel is incremental.) A batch of changes past this is worked out whole; a group losing a cell is
        // looked at for a split this far round it before it is worked out again.
        public const int MostPending = 64, SplitSearch = 4000;

        // The groups, up to date: worked out whole the first time (or after a large batch), else from the cells that changed hands since
        // (Update: a cell leaving a group, the group split only if its cells about it no longer join up nearby; a cell joining merging the
        // groups about it, the smaller ones into the largest).
        internal void Relabel()
        {
            if (!_compsDirty && _pending.Count == 0)
                return;
            if (_compsDirty || _pending.Count > MostPending)
            {
                // (Cells changed hands before a load's first working out: a game kept would have counted its rail again for them.)
                if (_pending.Count > 0)
                    Rail?.CountStale();
                _pending.Clear();
                RelabelAll();
                return;
            }
            Updates++;
            UpdateGroups();
        }

        private void RelabelAll()
        {
            _compsDirty = false;
            Relabels++;
            GroupsVersion++;
            int n = Map.Cells.Count;
            for (int i = 0; i < n; i++)
                Comp[i] = -1;
            Groups.Clear();
            for (int start = 0; start < n; start++)
            {
                if (Comp[start] >= 0 || Owner[start] == None)
                    continue;
                var group = new Group { Side = Owner[start], Piece = PieceOf[start] };
                int g = Groups.Count;
                Groups.Add(group);
                Comp[start] = g;
                group.Members.Add(start);
                for (int k = 0; k < group.Members.Count; k++)
                    foreach (int x in Next[group.Members[k]])
                        if (Comp[x] < 0 && Owner[x] == group.Side)
                        {
                            Comp[x] = g;
                            group.Members.Add(x);
                        }
                Fill(group);
            }
        }

        // A group's size, land supply and ports from its cells.
        private void Fill(Group group)
        {
            group.Ports.Clear();
            group.Across.Clear();
            group.Land = 0;
            group.Size = group.Members.Count;
            group.Hour = -1;
            foreach (int i in group.Members)
                Join(group, i);
        }

        // What a cell brings its group: its land supply (a source on its own country's ground), the ports on its coast and its region's
        // across the sea.
        private void Join(Group group, int i)
        {
            if (SourceValue[i] >= 0 && CountrySide[i] == group.Side)
                group.Land = Math.Max(group.Land, SourceValue[i]);
            LandCell cell = Map.Cells[i];
            if (!cell.Coast)
                return;
            foreach (LandPort port in cell.Ports)
                group.Ports.Add(port.BaseId);
            if (RegionOf[i] >= 0)
                foreach (string id in War.regions[RegionOf[i]].PortsOf(Sides[group.Side]))
                {
                    group.Ports.Add(id);
                    group.Across.Add(id);
                }
        }

        private void UpdateGroups()
        {
            var cells = _pending.Distinct().OrderBy(i => i).ToList();
            _pending.Clear();
            // (1) The cells leaving their group; the groups that lost one, and the cells of theirs about it.
            var lost = new SortedDictionary<int, List<int>>();
            var recount = new HashSet<int>();
            foreach (int i in cells)
            {
                int g = Comp[i];
                if (g >= 0 && Groups[g].Side == Owner[i])
                    continue;
                if (g >= 0)
                {
                    Comp[i] = -1;
                    Groups[g].Size--;
                    Groups[g].Hour = -1;
                    // ((Audit L25) Its region's ports across the sea are its own only while it holds coast there: a coastal cell of such a
                    // region lost, the group counted again (Fill), so a landlocked remnant no longer keeps them for good.)
                    if (SourceValue[i] >= 0 || Groups[g].Across.Count > 0 && Map.Cells[i].Coast && RegionOf[i] >= 0)
                        recount.Add(g);
                    if (!lost.TryGetValue(g, out List<int> about))
                        lost[g] = about = new List<int>();
                    about.AddRange(Next[i].Where(x => Comp[x] == g));
                }
                Comp[i] = -2;
            }
            foreach (var entry in lost)
            {
                List<int> about = entry.Value.Where(x => Comp[x] == entry.Key).Distinct().ToList();
                if (about.Count > 1 && !Joined(entry.Key, about))
                    Split(entry.Key);
                else if (recount.Contains(entry.Key))
                    Recount(Groups[entry.Key]);
            }
            // (2) The cells joining a group of their new holder's: the groups about them merged into the largest.
            foreach (int i in cells)
            {
                if (Comp[i] != -2)
                    continue;
                byte side = Owner[i];
                var about = Next[i].Where(x => Owner[x] == side && Comp[x] >= 0).Select(x => Comp[x]).Distinct().OrderByDescending(g => Groups[g].Size).ThenBy(g => g).ToList();
                int target;
                if (about.Count == 0)
                {
                    target = Groups.Count;
                    Groups.Add(new Group { Side = side, Piece = PieceOf[i] });
                    GroupsVersion++;
                }
                else
                {
                    target = about[0];
                    foreach (int g in about.Skip(1))
                        Merge(g, target);
                }
                Group group = Groups[target];
                Comp[i] = target;
                group.Members.Add(i);
                group.Size++;
                group.Hour = -1;
                Join(group, i);
                if (group.Members.Count > 2 * group.Size + 16)
                    group.Members.RemoveAll(x => Comp[x] != target);
            }
        }

        // The cells of a group about a cell it lost still join up within SplitSearch of the first of them.
        private bool Joined(int g, List<int> about)
        {
            var want = new HashSet<int>(about.Skip(1));
            var seen = new HashSet<int> { about[0] };
            var queue = new Queue<int>();
            queue.Enqueue(about[0]);
            while (queue.Count > 0 && seen.Count < SplitSearch)
            {
                int i = queue.Dequeue();
                want.Remove(i);
                if (want.Count == 0)
                    return true;
                foreach (int x in Next[i])
                    if (Comp[x] == g && seen.Add(x))
                        queue.Enqueue(x);
            }
            return want.Count == 0;
        }

        // A group worked out again from its own cells (it may have come apart): its largest part keeps its index.
        private void Split(int g)
        {
            GroupsVersion++;
            Group old = Groups[g];
            var live = old.Members.Where(x => Comp[x] == g).Distinct().ToList();
            foreach (int i in live)
                Comp[i] = -3;
            var parts = new List<List<int>>();
            foreach (int start in live)
            {
                if (Comp[start] != -3)
                    continue;
                var part = new List<int> { start };
                Comp[start] = -4;
                for (int k = 0; k < part.Count; k++)
                    foreach (int x in Next[part[k]])
                        if (Comp[x] == -3)
                        {
                            Comp[x] = -4;
                            part.Add(x);
                        }
                parts.Add(part);
            }
            parts.Sort((a, b) => b.Count != a.Count ? b.Count.CompareTo(a.Count) : a.Min().CompareTo(b.Min()));
            for (int p = 0; p < parts.Count; p++)
            {
                int index = p == 0 ? g : Groups.Count;
                Group group = p == 0 ? old : new Group { Side = old.Side, Piece = old.Piece };
                if (p > 0)
                    Groups.Add(group);
                group.Members.Clear();
                group.Members.AddRange(parts[p]);
                foreach (int i in parts[p])
                    Comp[i] = index;
                Fill(group);
            }
            if (parts.Count == 0)
            {
                old.Members.Clear();
                Fill(old);
            }
        }

        // A group's land supply counted again from its cells (a source lost).
        private void Recount(Group group)
        {
            int g = Groups.IndexOf(group);
            group.Members.RemoveAll(x => Comp[x] != g);
            Fill(group);
        }

        // The cells of group `from` given to group `to`.
        private void Merge(int from, int to)
        {
            GroupsVersion++;
            Group source = Groups[from], target = Groups[to];
            foreach (int i in source.Members)
                if (Comp[i] == from)
                {
                    Comp[i] = to;
                    target.Members.Add(i);
                    target.Size++;
                }
            target.Land = Math.Max(target.Land, source.Land);
            target.Ports.UnionWith(source.Ports);
            target.Across.UnionWith(source.Across);
            target.Hour = -1;
            source.Members.Clear();
            source.Size = 0;
        }

        // (Floor: the campaigns' dates come before 2000, and a cast would round towards zero, each key then ending on the hour, not starting on it.)
        private int HourKey => (int)Math.Floor((_state.Now - new DateTime(2000, 1, 1)).TotalHours);

        // A map read can be the first supply query of a campaign hour. Do
        // not let the number or timing of clients choose the hour's values.
        private List<(int, string)> _previewPorts;
        private List<Group> _previewGroups;
        internal bool Previewing { get; private set; }

        internal readonly struct SupplyPreview : IDisposable
        {
            private readonly LandFronts _land;
            private readonly LaneFlow _flow;
            internal SupplyPreview(CampaignSim sim)
            {
                var land = sim.Fronts;
                var flow = sim.Flow;
                if (land.Previewing) throw new InvalidOperationException("Nested map publication.");
                _land = land;
                _flow = flow;
                land.Previewing = true;
                land.Rail?.BeginPreview(sim);
                flow.Preview(true);
            }
            public void Dispose()
            {
                _flow.Preview(false);
                _land.Previewing = false;
                _land.Rail?.EndPreview();
                if (_land._previewPorts != null)
                {
                    foreach (var key in _land._previewPorts) _land._portValue.Remove(key);
                    _land._previewPorts.Clear();
                }
                if (_land._previewGroups != null)
                {
                    foreach (var group in _land._previewGroups) group.Hour = -1;
                    _land._previewGroups.Clear();
                }
            }
        }

        // A port's worth to a side (see the class): its lane's (PortSupply), plus the named convoys' boosts there; 0 unless held.
        public double PortValue(string sideId, string baseId)
        {
            if (_hourKey != HourKey)
            {
                _hourKey = HourKey;
                _portValue.Clear();
                foreach (Group g in Groups)
                    g.Hour = -1;
            }
            int side = SideIndex(sideId);
            if (_portValue.TryGetValue((side, baseId), out double cached))
                return cached;
            BaseDefinition port = _state.Base(baseId);
            double value = 0;
            if (port != null && _state.OwnerOf(baseId) == sideId)
            {
                value = PortSupply?.Invoke(sideId, port) ?? 1;
                foreach (FrontSupplyBoost boost in _state.Fronts.Boosts)
                    if (boost.SideId == sideId && boost.BaseId == baseId && boost.Until > _state.Now)
                        value += LandBattle.ConvoyBoost * boost.Share;
                value = Math.Max(0, Math.Min(1, value));
            }
            if (Previewing) (_previewPorts ??= new List<(int, string)>()).Add((side, baseId));
            return _portValue[(side, baseId)] = value;
        }

        // (The tests, after changing a port's supply within an hour) The ports' values worked out again.
        internal int SupplyRevision { get; private set; }
        public void ForgetPortValues()
        {
            _hourKey = int.MinValue;
            SupplyRevision++;
        }

        // (The tests, after changing a source of land supply) The groups worked out again.
        internal void ForgetGroups()
        {
            _compsDirty = true;
            // A shared map may relabel before the next simulation step.
            // Record the invalidation at the actual change, not on viewing.
            if (_state.Command?.HumanOnly == true) Rail?.CountStale();
        }

        internal double GroupSupply(int g)
        {
            Group group = Groups[g];
            if (group.Hour == HourKey && _hourKey == HourKey)
                return group.Supply;
            // (A port on the group's own land feeds it only if its cell is in the group, not a group it is cut off from (Chinhae ringed
            // doesn't feed Busan); a region's port across the sea (on another piece of land: Sasebo for Korea), any of the side's groups on
            // that region's coast.)
            double port = 0;
            bool served = group.Land > 0;
            // ((Rework I6: Hokkaido's, Taiwan's and Korea's beachheads were fed at once across the sea, "not as good as a
            // port" and "no starting stock" broken) A group of a beachhead's alone (BeachOnly): only ports in it count, never across the sea.)
            bool beachOnly = BeachOnly(g);
            foreach (string id in group.Ports)
                if (beachOnly ? _portCell.TryGetValue(id, out int at) && Comp[at] == g
                    : !_portCell.TryGetValue(id, out at) || Comp[at] == g || group.Across.Contains(id) && PieceOf[at] != group.Piece)
                {
                    port = Math.Max(port, PortValue(Sides[group.Side], id));
                    served |= _state.OwnerOf(id) == Sides[group.Side];
                }
            group.Linked = served;
            group.OverTheBeach = null;
            // ((Rework I6: a beachhead's supply comes from the nearest allied port, abstractly: that port's stocks don't
            // count, only the quality of the line; the line disappears once a land connection to a port exists; 75 %) A group with no
            // land supply nor port of its own holding an established beachhead of its side: its line over the beach (BeachLine), BeachShare of
            // that port's lane; a line worth nothing (its lane cut, no lane, no port) is a cut line: the group cut off, so a beachhead once
            // supplied that way starves as any pocket (LandBattle.Recover). Few beachheads: a look at each, once a group an hour.)
            if (!served && _state.Fronts.Beachheads.Count > 0)
                foreach (Beachhead head in _state.Fronts.Beachheads)
                {
                    if (!head.Established || head.SideId != Sides[group.Side] || Map.Cell(head.CellId) is not LandCell at || Owner[at.Index] != group.Side || Comp[at.Index] != g)
                        continue;
                    var (from, value) = BeachLine(head);
                    if (from == null || value <= port)
                        continue;
                    port = value;
                    served = value > 0;
                    group.OverTheBeach = from.id;
                }
            group.Supply = Math.Min(1, group.Land + port);
            group.CutOff = !served;
            if (Previewing && group.Hour != HourKey) (_previewGroups ??= new List<Group>()).Add(group);
            group.Hour = HourKey;
            return group.Supply;
        }

        // (Rework I6) Whether group `g` is a beachhead's ground alone: it holds a beachhead of its side (FrontState.
        // Beachheads) and none of its side's own start ground (StartOwner), so it hasn't joined the rest of its side's land yet. (Few
        // beachheads, none most of the war: its cells looked at only when it holds one, once an hour.)
        private bool BeachOnly(int g)
        {
            if (_state.Fronts.Beachheads.Count == 0)
                return false;
            Group group = Groups[g];
            bool holds = false;
            // ((1.0.3, C4) A supply harbour stands on ground of ours that was cut off, not on a landing's: the land war's own rule for its ports.)
            foreach (Beachhead head in _state.Fronts.Beachheads)
                if (!head.Harbour && head.SideId == Sides[group.Side] && Map.Cell(head.CellId) is LandCell at && Owner[at.Index] == group.Side && Comp[at.Index] == g)
                    holds = true;
            if (!holds)
                return false;
            foreach (int i in group.Members)
                if (Comp[i] == g && StartOwner[i] == group.Side)
                    return false;
            return true;
        }

        // ((Rework I6) A beachhead's line over the beach as BeachShare of its port's lane (a beachhead gets 75 % of a
        // port's supply).)
        public const double BeachShare = 0.75;

        // (Rework I6) Whether a side's port has a supply lane into it (CampaignSim: its lane's row, or a depot of its own); null (a test's land
        // war alone): every port held has one.
        public Func<string, BaseDefinition, bool> HasLane;

        // (Rework I6: from the nearest allied port) A beachhead's line over the beach: the nearest port or naval base its side holds
        // with a supply lane (HasLane), by the beachhead cell's centre, and the line's worth, BeachShare x that port's lane (PortSupply: its
        // quality and its delivery; neither its stocks nor a convoy's boost counted); (null, 0) with none. What cuts it is its lane: the enemy's
        // submarines, aircraft and mines on it lower its quality (Lanes), a lane carrying nothing gives nothing; and the beachhead's cell lost,
        // which ends the beachhead (FrontOutcomes.Beachheads).
        public (BaseDefinition Port, double Value) BeachLine(Beachhead head)
        {
            if (head == null || Map?.Cell(head.CellId) is not LandCell cell)
                return (null, 0);
            BaseDefinition best = null;
            double bestNm = double.MaxValue;
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                if (b.kind == BaseKind.AirBase || _state.OwnerOf(b.id) != head.SideId || HasLane != null && !HasLane(head.SideId, b))
                    continue;
                double nm = GeoPoint.DistanceNm(cell.Centre, _state.Position(b));
                if (nm < bestNm - 1e-9 || Math.Abs(nm - bestNm) <= 1e-9 && string.CompareOrdinal(b.id, best.id) < 0)
                {
                    best = b;
                    bestNm = nm;
                }
            }
            if (best == null)
                return (null, 0);
            return (best, BeachShare * Math.Max(0, Math.Min(1, PortSupply?.Invoke(head.SideId, best) ?? 1)));
        }

        // (Rework I6) A beachhead's cell's group now: linked by land to its side's supply (Linked: its line gone), and the port its line over the
        // beach runs from (null: none feeds it, or it is linked).
        public (bool Linked, string OverTheBeach) BeachheadSupply(Beachhead head)
        {
            if (!On || head == null || Map.Cell(head.CellId) is not LandCell cell || Owner[cell.Index] != SideIndex(head.SideId))
                return (false, null);
            Relabel();
            GroupSupply(Comp[cell.Index]);
            Group group = Groups[Comp[cell.Index]];
            return (group.Linked, group.OverTheBeach);
        }

        // (Rework I0: encirclements: cut off, fast loss of organisation, surrender in about a day) A side's cell whose group
        // is cut off: no land source and no port of its side's serving it (GroupSupply), whatever its lanes give (a port starved by the lanes
        // is no pocket); false off its ground.
        internal bool CutOff(int i, int side)
        {
            if (side == None || Owner[i] != side)
                return false;
            Relabel();
            GroupSupply(Comp[i]);
            return Groups[Comp[i]].CutOff;
        }

        // A cell's supply for a side (0 off its ground).
        public double SupplyAt(LandCell cell, string sideId) => cell == null || !On ? 0 : SupplyAt(cell.Index, SideIndex(sideId));

        // ((Rework G3) For the staff, offers only: nothing per step) The ports of a side's that feed its ground on a contact line (as GroupSupply
        // takes them) and where a convoy's boost would raise that ground's supply (the best port counts, not the sum), with the front and that
        // ground's lowest supply; the hungriest first.
        public List<(BaseDefinition Port, string Front, double Supply)> FrontPorts(string sideId)
        {
            var hungriest = new Dictionary<string, (string Front, double Supply)>();
            int side = SideIndex(sideId);
            if (!On || side == None)
                return new List<(BaseDefinition, string, double)>();
            foreach (LandCell cell in Map.Cells)
            {
                int i = cell.Index;
                if (!Contact[i] || Owner[i] != side)
                    continue;
                double supply = SupplyAt(i, side), groupSupply = GroupSupply(Comp[i]);
                Group group = Groups[Comp[i]];
                bool beachOnly = BeachOnly(Comp[i]);
                foreach (string id in group.Ports)
                    if (_state.OwnerOf(id) == sideId && PortReaches(id, i, !beachOnly && group.Across.Contains(id))
                        && (!beachOnly || _portCell.ContainsKey(id))
                        && Math.Min(1, group.Land + PortValue(sideId, id) + LandBattle.ConvoyBoost) > groupSupply + 1e-9
                        && (!hungriest.TryGetValue(id, out var best) || supply < best.Supply))
                        hungriest[id] = (FrontOf(cell), supply);
            }
            return hungriest.OrderBy(p => p.Value.Supply).ThenBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => (_state.Base(p.Key), FrontName(p.Value.Front), p.Value.Supply)).Where(p => p.Item1 != null).ToList();
        }

        // ((Rework I2: supply flows along it) Where the rail decides it (LandRail.Railed), the group's supply at most what
        // the rail brings the cell: a cut line starves the cells beyond it; elsewhere the group's, as before.)
        internal double SupplyAt(int i, int side)
        {
            if (side == None || Owner[i] != side)
                return 0;
            Relabel();
            double group = GroupSupply(Comp[i]);
            return Rail == null || !Rail.On ? group : Rail.Supply(i, side, group);
        }

        // (LandRail) A cell's group's supply (the H rule), the rail aside.
        internal double GroupSupplyOf(int i)
        {
            Relabel();
            return Comp[i] >= 0 ? GroupSupply(Comp[i]) : 0;
        }

        // (LandRail) Whether a port feeds the land at cell `i` as GroupSupply counts it for i's group: a base on no cell, or on a cell of
        // i's group, or (a region's port across the sea) on another piece of land.
        internal bool PortReaches(string baseId, int i, bool across) =>
            !_portCell.TryGetValue(baseId, out int at) || Comp[at] == Comp[i] || across && PieceOf[at] != PieceOf[i];

        // (LandRail) A base's land cell (-1: on none).
        internal int PortCellOf(string baseId) => baseId != null && _portCell.TryGetValue(baseId, out int at) ? at : -1;

        // (LandRail) The hour the supply's values are worked out for.
        internal int HourNow => HourKey;

        // (Rework H4, the FRONTS panel: "each side's supply ... and the lanes and ports feeding it") What feeds a side's army on a front: its
        // group holding the most of the front's `cells` (as LandBattle.SupplyOf picks it), its land supply and the ports serving that group
        // with each one's worth now (PortValue; a port cut off from it, as GroupSupply leaves out, not listed), the best first. Land -1: the
        // side holds none of those cells.
        public (double Land, double Supply, List<(string BaseId, double Value)> Ports) SupplySources(IEnumerable<int> cells, string sideId)
        {
            int side = SideIndex(sideId);
            var ports = new List<(string, double)>();
            if (!On || side == None)
                return (-1, 0, ports);
            Relabel();
            var counts = new Dictionary<int, (int Cells, int Lowest)>();
            foreach (int i in cells)
                if (Owner[i] == side && Comp[i] >= 0)
                    counts[Comp[i]] = counts.TryGetValue(Comp[i], out var has) ? (has.Cells + 1, Math.Min(has.Lowest, i)) : (1, i);
            if (counts.Count == 0)
                return (-1, 0, ports);
            // (On a tie the one with the lowest cell, as LandBattle.SupplyOf: the pieces are numbered anew after a load.)
            int g = counts.OrderByDescending(x => x.Value.Cells).ThenBy(x => x.Value.Lowest).First().Key;
            Group group = Groups[g];
            // ((Rework I6) A beachhead's ground alone: its own ports only, as GroupSupply.)
            bool beachOnly = BeachOnly(g);
            foreach (string id in group.Ports)
                if (beachOnly ? _portCell.TryGetValue(id, out int at) && Comp[at] == g
                    : !_portCell.TryGetValue(id, out at) || Comp[at] == g || group.Across.Contains(id) && PieceOf[at] != group.Piece)
                    if (_state.OwnerOf(id) == sideId)
                        ports.Add((id, PortValue(sideId, id)));
            ports.Sort((a, b) => b.Item2 != a.Item2 ? b.Item2.CompareTo(a.Item2) : string.CompareOrdinal(a.Item1, b.Item1));
            return (group.Land, GroupSupply(g), ports);
        }

        // The size of a cell's group (its side's cells joined to it).
        internal int GroupSize(int i)
        {
            Relabel();
            return Comp[i] >= 0 ? Groups[Comp[i]].Size : 0;
        }

        // (The tests) Each owned cell's group as a canonical partition (each cell numbered by its group's lowest cell) with the group's land
        // supply: as kept (`whole` false, the incremental updates) or worked out whole apart from them (true): the two must agree.
        internal (int[] Groups, double[] Land) Partition(bool whole)
        {
            Relabel();
            int n = Map.Cells.Count;
            var comp = new int[n];
            var land = new double[n];
            if (!whole)
                for (int i = 0; i < n; i++)
                {
                    comp[i] = Comp[i];
                    land[i] = Comp[i] >= 0 ? Groups[Comp[i]].Land : 0;
                }
            else
            {
                for (int i = 0; i < n; i++)
                    comp[i] = -1;
                var members = new List<int>();
                for (int start = 0, g = 0; start < n; start++, g++)
                {
                    if (comp[start] >= 0 || Owner[start] == None)
                        continue;
                    members.Clear();
                    members.Add(start);
                    comp[start] = g;
                    double value = 0;
                    for (int k = 0; k < members.Count; k++)
                    {
                        int i = members[k];
                        if (SourceValue[i] >= 0 && CountrySide[i] == Owner[start])
                            value = Math.Max(value, SourceValue[i]);
                        foreach (int x in Next[i])
                            if (comp[x] < 0 && Owner[x] == Owner[start])
                            {
                                comp[x] = g;
                                members.Add(x);
                            }
                    }
                    foreach (int i in members)
                        land[i] = value;
                }
            }
            var lowest = new Dictionary<int, int>();
            for (int i = 0; i < n; i++)
                if (comp[i] >= 0 && !lowest.ContainsKey(comp[i]))
                    lowest[comp[i]] = i;
            return (comp.Select(g => g >= 0 ? lowest[g] : -1).ToArray(), land);
        }

        // ((The tests, audit L25) A cell's group's ports across the sea, sorted: as kept (`whole` false) or worked out from the group's cells
        // now (true, its coast in a region with such ports): the two must agree.
        internal string AcrossPorts(int cell, bool whole)
        {
            Relabel();
            if (Owner[cell] == None)
                return "";
            var ports = new SortedSet<string>(StringComparer.Ordinal);
            if (!whole)
            {
                if (Comp[cell] >= 0)
                    ports.UnionWith(Groups[Comp[cell]].Across);
                return string.Join(",", ports);
            }
            var seen = new HashSet<int> { cell };
            var queue = new Queue<int>();
            queue.Enqueue(cell);
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                if (Map.Cells[i].Coast && RegionOf[i] >= 0)
                    ports.UnionWith(War.regions[RegionOf[i]].PortsOf(Sides[Owner[cell]]));
                foreach (int x in Next[i])
                    if (Owner[x] == Owner[cell] && seen.Add(x))
                        queue.Enqueue(x);
            }
            return string.Join(",", ports);
        }

        // (Rework H2: the quality of the supply lanes into the front's ports that side holds, the lanes' quality, and whether the
        // lanes are delivering at all) A side's supply through a port, 0-1: none unless it holds it; a depot of its own, at the source, 1;
        // else its lane's quality (Lanes.QualityOf, its weakest segment) times its delivery: nothing if the lane carries nothing at all (no
        // tonnage given it while its port asks: no merchants left), else what its depot's strikes leave of its output (LaneFlowRow.OutputCut);
        // no lane into it, 0. (Not its strain: every lane starts a campaign at 4-12x, the stocks' lack spread over AskDays, which says how
        // fast the port's stocks fill, not whether the army is fed.) The port's stocks are never touched.
        public static double LaneSupply(CampaignState state, LaneFlow flow, BaseDefinition port, string sideId)
        {
            if (port == null || state.OwnerOf(port.id) != sideId)
                return 0;
            if (state.IsDepot(port))
                return 1;
            LaneFlowRow row = flow?.RowOf(port);
            if (row == null)
                return 0;
            double delivering = row.AskT > 0 && !(row.CapacityT > 0) ? 0 : 1 - row.OutputCut;
            return Math.Max(0, Math.Min(1, row.Quality / 100 * delivering));
        }

        // (Rework H2: named convoys arriving at a front port give a temporary boost) A convoy arrived (Supply.Arrived: every convoy at
        // sea is a named one since package N) at a port of its side's: that side's supply through the port raised by LandBattle.ConvoyBoost x
        // the share of its merchants still afloat, for LandBattle.ConvoyBoostHours (it feeds the groups whose coast the port serves).
        public void ConvoyArrived(TaskForce convoy, double share)
        {
            // ((Rework P8, package R2) A troop convoy brings its division, no stores: a credit at the share of its merchants afloat (no floor;
            // none when none is), brought in by the land war where its entry's pool would have come (LandBattle.Arrive). No supply boost.)
            // ((1.0.1 package 5, "divisions travel: by land if they can, else by sea") A division at sea's convoy: its division ashore at the port it
            // put in at, at the share of its merchants afloat (LandBattle.Disembark, at the hour); none afloat, the division lost, told.)
            if (convoy?.Convoy?.PoolName is string aboard && aboard.StartsWith(AI.TroopConvoys.VoyagePrefix, StringComparison.Ordinal))
            {
                if (_state.Fronts.Voyages.FirstOrDefault(v => v.GroupId == convoy.Id && v.Share < 0) is DivisionVoyage voyage)
                {
                    voyage.ToBaseId = convoy.PortId ?? voyage.ToBaseId;
                    voyage.LastAt = convoy.Position;
                    if (share > 0)
                        voyage.Share = Math.Min(1, share);
                    else
                    {
                        _state.Fronts.Voyages.Remove(voyage);
                        TroopsSunk?.Invoke(convoy.SideId, new TroopConvoyRecord { GroupId = convoy.Id, Unit = voyage.Division.Name, Type = voyage.Division.Type,
                                                                                  ToBaseId = voyage.ToBaseId, LastAt = convoy.Position });
                    }
                }
                return;
            }
            if (convoy?.Convoy?.PoolName is string pool)
            {
                if (_state.Fronts.Reinforcements.TryGetValue(pool, out FrontReinforcementState record)
                    && record.Underway.FirstOrDefault(u => u.GroupId == convoy.Id) is TroopConvoyRecord underway)
                {
                    record.Underway.Remove(underway);
                    // ((1.0.1 package 5) A sea lift's division comes ashore at the port it put in at: LandBattle.LandLifted.)
                    if (share > 0)
                        record.Credits.Add(new TroopCredit { Unit = underway.Unit, Type = underway.Type, Share = Math.Min(1, share),
                                                             BaseId = underway.Lift ? convoy.PortId ?? underway.ToBaseId : null });
                    else
                    {
                        underway.LastAt = convoy.Position;
                        TroopsSunk?.Invoke(convoy.SideId, underway);
                    }
                }
                return;
            }
            string port = convoy?.PortId ?? convoy?.Convoy?.ToBaseId;
            if (!On || port == null || !(share > 0) || _state.OwnerOf(port) != convoy.SideId)
                return;
            _state.Fronts.Boosts.Add(new FrontSupplyBoost { SideId = convoy.SideId, BaseId = port, Share = Math.Min(1, share), Until = _state.Now.AddHours(LandBattle.ConvoyBoostHours) });
            ForgetPortValues();
        }

        // ((Rework P8, package R2) A troop convoy that came in with no merchant left (its escort alone): told as sunk (AI/TroopConvoys.Sunk).)
        public Action<string, TroopConvoyRecord> TroopsSunk;

        // ((1.0.1 package 5) Whether divisions may go by sea (LandBattle.Travel.cs): only where troop convoys sail them (CampaignSim wires AI/
        // TroopConvoys); a land war alone (the land tests) moves them over land only, as before.)
        public bool SeaMoves;

        // --- The hours ------------------------------------------------------------------------------------

        // (Rework H2: every 1 h there can be some change) The land war stepped for every game hour gone by (CampaignSim's step; the
        // fast-forward runs the same steps). Its first hour starts its clock, nothing caught up before it.
        public void Update()
        {
            if (!On)
                return;
            DateTime hour = Hour(_state.Now);
            FrontState fronts = _state.Fronts;
            if (fronts.SteppedThrough == default || fronts.SteppedThrough > hour)
            {
                // ((Front AI FA5) A new game's posts filled before its first hour.)
                if (fronts.SteppedThrough == default)
                    Battle.PlaceGuards();
                fronts.SteppedThrough = hour;
                return;
            }
            while (fronts.SteppedThrough < hour)
            {
                fronts.SteppedThrough = fronts.SteppedThrough.AddHours(1);
                // ((Rework I3) The rail's cuts run out: repaired on their own.)
                Rail?.Prune();
                _stepping = true;
                try
                {
                    Battle.Step(fronts.SteppedThrough);
                }
                finally
                {
                    _stepping = false;
                }
                RaiseQueued();
                Stepped?.Invoke();
            }
        }

        internal static DateTime Hour(DateTime t) => new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind);

        // (The events of a step, raised once it is over: a handler (H3) may change holders and bases without pulling the step's
        // ground from under it.)
        private readonly List<Action> _queued = new List<Action>();
        // ((Rework H3) A step under way: a HandOver asked meanwhile waits in the queue.)
        private bool _stepping;

        private void RaiseQueued()
        {
            if (_queued.Count == 0)
                return;
            var raised = _queued.ToList();
            _queued.Clear();
            foreach (Action raise in raised)
                raise();
        }

        // (LandBattle's) A cell taken in the fighting: its holder set now, CellTaken raised once the step is over.
        internal void Taken(LandCell cell, string sideId)
        {
            SetOwner(cell, sideId);
            string front = FrontOf(cell);
            _queued.Add(() => CellTaken?.Invoke(front, cell, sideId));
        }

        internal void Destroyed(DivisionState division, string why)
        {
            string front = FrontOf(Map.Cell(division.CellId));
            if (_stepping)
                _queued.Add(() => DivisionDestroyed?.Invoke(front, division, why));
            else
                DivisionDestroyed?.Invoke(front, division, why);
        }

        internal void Arrived(DivisionState division)
        {
            string front = FrontOf(Map.Cell(division.CellId));
            _queued.Add(() => DivisionArrived?.Invoke(front, division));
        }

        // (Rework H2, for H3) A cell handed to `sideId` from outside the fighting (a landing's beachhead, a base taken): its holder
        // set, and every division of another side in it (or on its way into it) moved out (LandBattle.Refuge: to the best of its own side's
        // cells next to it, else the nearest cell of its side's main supplied group; never across the line), or destroyed if its side holds
        // no cell to go to (DivisionDestroyed raised); the attacks on it called off; CellHandedOver raised if its holder changed. Bases are not
        // touched here (Sim/Fronts/FrontOutcomes). One asked during a step is queued and done once the step is over. False if no land war or
        // no cell.
        public bool HandOver(LandCell cell, string sideId)
        {
            if (cell == null || !On || SideIndex(sideId) == None)
                return false;
            if (_stepping)
            {
                _queued.Add(() => HandOverNow(cell, sideId));
                return true;
            }
            HandOverNow(cell, sideId);
            return true;
        }

        private void HandOverNow(LandCell cell, string sideId)
        {
            string was = OwnerOf(cell);
            SetOwner(cell, sideId);
            Battle.Prepare();
            foreach (DivisionState d in _state.Fronts.Divisions.ToList())
            {
                if (d.MovingTo == cell.Id && d.SideId != sideId)
                    d.MovingTo = null;
                if (d.Attacking == cell.Id)
                    d.Attacking = null;
                if (d.CellId != cell.Id || d.SideId == sideId)
                    continue;
                LandCell to = Battle.Refuge(d.SideId, cell);
                d.MovingTo = null;
                d.Attacking = null;
                LandBattle.EndMarch(d);
                if (to != null)
                {
                    d.CellId = to.Id;
                    continue;
                }
                _state.Fronts.Divisions.Remove(d);
                DivisionDestroyed?.Invoke(FrontOf(cell), d, "cut off as its ground was handed over");
            }
            Battle.Prepare();
            if (was != sideId)
                CellHandedOver?.Invoke(FrontOf(cell), cell, sideId);
        }

        // (Rework H3) A division put on the map from outside the order of battle (a landing's battalions ashore: FrontOutcomes), between
        // steps; its organisation its template's full, its id the next. ((Rework I4) `brigade`: a brigade, a landing's survivors
        // under one division.)
        public DivisionState AddDivision(string sideId, string nation, string type, string name, LandCell cell, double strength, bool brigade = false)
        {
            if (cell == null || !On)
                return null;
            var d = new DivisionState
            {
                Id = _state.Fronts.NewDivisionId(), Name = name, SideId = sideId, Nation = nation, Type = type, CellId = cell.Id, Brigade = brigade,
                Strength = Math.Max(1, Math.Min(100, strength)),
                Organisation = _state.Definition.DivisionTemplate(nation, type)?.organisation ?? 60,
            };
            _state.Fronts.Divisions.Add(d);
            Battle.Prepare();
            return d;
        }

        // (Rework I5: the land war's division in that cell defends too) A division whose battalions fought a battle for a beach
        // (Invasions.Beach.cs), between steps: `share` (0-1) of its strength lost and as much of its organisation; destroyed under
        // LandBattle.DestroyedBelow (DivisionDestroyed raised). Whether it is still there.
        public bool Beaten(DivisionState d, double share, string why)
        {
            if (d == null || !On || !_state.Fronts.Divisions.Contains(d) || !(share > 0))
                return d != null && _state.Fronts.Divisions.Contains(d);
            share = Math.Min(1, share);
            d.Strength *= 1 - share;
            d.Organisation *= 1 - share;
            if (d.Strength >= LandBattle.DestroyedBelow)
                return true;
            LandCell cell = Map.Cell(d.CellId);
            _state.Fronts.Divisions.Remove(d);
            Battle.Prepare();
            DivisionDestroyed?.Invoke(FrontOf(cell), d, why);
            return false;
        }

        // (New campaigns only; H1b-2) A new campaign's land war, from StateFactory: only under the new rules (the rework's
        // "(new rules)" parts hang on them: docs/ARCHITECTURE.md, War will) and with a land map (a campaign without one, the tests' fixture,
        // has none); a front's standing for each region; the regions' orders of battle on the cells at their places (one not on a cell of
        // its side is moved as the land war opens: Tidy), at their strength and their template's full organisation.
        public static void Start(CampaignState state)
        {
            if (!state.NewRules || state.Definition.landWar == null)
                return;
            LandMap map;
            try
            {
                map = LandMap.For(state.Definition);
            }
            catch (Exception e) when (e is System.IO.IOException || e is System.IO.InvalidDataException || e is UnauthorizedAccessException)
            {
                map = null;
            }
            if (map == null)
                return;
            FrontState fronts = state.Fronts;
            fronts.Started = true;
            // ((Rework I0: opening offensive) A region where the war starts ("startFront") with an attacker opens with it:
            // its attacker the opener, the other side's divisions standing in it at LandBattle.OpeningOrganisation. A region opened later (a
            // landing) gets its opener as it opens: FrontOutcomes.)
            var opening = new List<LandRegionDefinition>();
            foreach (LandRegionDefinition region in state.Definition.Regions)
            {
                var front = new LandFrontState { Id = region.id };
                if (region.startFront && region.attacker != null)
                {
                    front.Opener = region.attacker;
                    front.OpenedAt = state.Now;
                    opening.Add(region);
                }
                fronts.Fronts.Add(front);
            }
            // ((Rework P8, package H) Not where the attacker is held (the tutorial, AI/Hold): nothing attacks there until the
            // lift, which gives the surprise then (Hold.Lift), once.)
            bool Surprised(DivisionDefinition d) => opening.Any(r => r.attacker != d.side && !AI.Hold.Holds(state, r.attacker) && r.Contains(d.at[0], d.at[1]));
            foreach (DivisionDefinition d in state.Definition.OrderOfBattle())
            {
                LandCell cell = map.CellAt(d.at[0], d.at[1]) ?? map.NearestCell(d.at[0], d.at[1], 30);
                var (q, r) = map.Grid.HexAt(d.at[0], d.at[1]);
                double organisation = state.Definition.DivisionTemplate(d.nation, d.type).organisation;
                fronts.Divisions.Add(new DivisionState
                {
                    Id = fronts.NewDivisionId(), Name = d.name, SideId = d.side, Nation = d.nation, Type = d.type, Brigade = d.brigade,
                    CellId = cell?.Id ?? LandGrid.IdOf(q, r), Strength = d.strength,
                    Organisation = Surprised(d) ? LandBattle.OpeningOrganisation * organisation : organisation,
                });
            }
        }

        // A short line for the log: the cells per side, the fronts in contact, the divisions, the time it took ("" with no land war).
        public string Summary()
        {
            if (!On)
                return "";
            var contactFronts = ContactCells().Select(i => Keys[KeyOf[i]].Name).Distinct().ToList();
            return $"land war: {string.Join(", ", Sides.Select((s, k) => $"{s} {Owner.Count(o => o == k)} cells"))}; "
                   + $"{_contact.Count} cells in contact ({string.Join(", ", contactFronts)}); {_state.Fronts.Divisions.Count} divisions ({BuildMs} ms)";
        }
    }
}
