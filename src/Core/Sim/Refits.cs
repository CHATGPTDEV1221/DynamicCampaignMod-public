using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // A refit a hull can be given (Refits.Quote, Refits.OffersFor): a named loadout and a fit (CS-rules R6).
    internal sealed class RefitOffer
    {
        public ShipLoadout Loadout;
        // ((Custom weapons, CS-rules R6) The fit going in: null, the standard one of Loadout.)
        public ShipFit Fit;
        // "Land Attack", and as a card titles it, "Late (1986)".
        public string Name, Title;
        // The way back to the class's standard loadout from another.
        public bool Back;
        // Its rank reached; else the rank's name ("Admiral") and its place among the ranks.
        public bool Open;
        public string AtRank;
        public int Tier;
        // ((CS-rules R6) Points: the value of the fit going in less the value of hers now; below zero she is paid.)
        public int Points;
        // ((CS-rules R6) The work's hours (Days the same in days, for the cards), whether the loadout has other launchers (half her build time then), the
        // rounds to take out of the port's stock and hold for her, by weapon, and the rounds taken off; whether anything changes at all, and why the
        // fit can't be carried (Fits.Invalid, null: it can).)
        public double Hours, Days;
        public bool OtherLaunchers, Changes;
        public Dictionary<string, int> Need = new Dictionary<string, int>();
        public int In, Off;
        public string Invalid;
        // ((Custom weapons, the Refits tab's card) What the points are made of, whole numbers with PointsIn − PointsOff + PointsHull == Points exactly:
        // the weapons put on and those taken off, each priced at the target loadout's prices (Fits.WeaponValue: a premium on the rounds beyond her standard total),
        // PointsIn the rises rounded once, PointsOff taking up the rounding (Split); Points always the worth difference; PointsHull 0 on her own named fit, on another the
        // rest of the worth (Shipyards.WorthOf) difference: the hull's price and her other weapons at its prices. A class without pools: all of it PointsHull. Prices: the
        // weapons that change.)
        public int PointsIn, PointsOff, PointsHull;
        public List<RefitPrice> Prices = new List<RefitPrice>();
    }

    // ((Custom weapons) A weapon a refit puts on (Rounds above 0) or takes off (below 0), its price a round in the target loadout, and of those rounds the
    // ones charged (or credited) at its premium, beyond her standard total of it (Premium the multiplier, 1 for none).)
    internal sealed class RefitPrice
    {
        public string Key;
        public int Rounds, Beyond;
        public double Price, Premium = 1;
    }

    // A weapon that differs on a card: "RGM-109B Tomahawk × 8 +4".
    internal sealed class RefitWeapon
    {
        public string Key, Name;
        public int Count, Delta;
    }

    // What a refit would change, as a card says it.
    internal sealed class RefitPreview
    {
        public List<RefitWeapon> Changes = new List<RefitWeapon>();
        // The rounds taken out of the port's stock and held for her.
        public int ToLoad;
        // "8 rounds in, 8 out at 6 an hour: 3 h. Yokosuka holds 42 anti-ship missiles."
        public string Line = "";
        // The port short of them, "" none: "Yokosuka holds 2 of 4 anti-ship missiles." (it refuses the order).
        public string Short = "";
    }

    // (Ship refits) A ship in port at a fleet base refitted, for the player
    // only (AI refits would be new balance). ((Custom weapons, CS-rules R6: it replaces the old refit,
    // being a custom refit) What a refit IS now: a named loadout and a fit (Data/ShipFit, Sim/Fits).)
    // - Which: a named loadout of the class (hers, or another she may have by the Shipyard's rank rule, Shipyards.LoadoutTier; a locked one listed with its
    //   rank) and a fit of its pools. The offers (the cards) are each loadout's standard fit, never one whose full load is hers now. A class without
    //   pools (no round prices) refits between its named loadouts at today's price and time (PointsOf, DaysOf), as R3 keeps its ship price. None for
    //   a class of one loadout without pools, of loadouts with the same weapons, an auxiliary (RAS role, a replenishment ship, unarmed), a convoy's ship, a ship lent for an
    //   order, or a class with no catalogue entry for the side.
    // - Points (R6; prices as the game's, P7): the worth of what goes in less the worth of what she has (Shipyards.WorthOf: the loadout's empty price
    //   plus the fit's value, Fits.Value): above zero she pays at the order; below zero she is paid
    //   when the work is done, never before. The 10 % of her price is gone (but for a class without pools). Always the worth
    //   difference, so no chain of refits nets a point; Split only says what it is made of, for the card.
    // - Port stock (R6): the rounds added (the target's full load less hers now, per weapon, above zero; guns and countermeasures aside: their standard
    //   load is free) must be in the port's stock of their supply class at the order; they are taken out then and held for her (Hull.RefitHeld).
    // - Time (R6): an hour per HeavyRoundsPerHour (6) rounds added and taken off, at least 1 hour; a loadout with other launchers (Fits.SameLaunchers false)
    //   half her build time, in half days, as before.
    // - To start: a fleet base of ours (SupplyChain.IsHub; one that stops being one lets the work go on, only a new order needs it), the ship whole, berthed
    //   2 h, the dry dock not struck. In Career a fleet post at its own fleet's base, the theatre post at any.
    // - While in refit: Hull.Loadout, Fit and Ammo stand, and it fights with them. It can't sail (Orders.Sortie, but for the forced sortie as a port falls and
    //   a landing at its base, Invasions.Assault: the whole group goes out to fight, the ship in refit with it); its group waits or leaves it behind (moving a
    //   ship between groups in port is untouched). An AI task on a delegated group of ours waits with it (AiTask.ReadyToSail).
    // - The work: an hour off RefitHoursLeft each whole hour (Logistics.Update, Hour), standing still while the dry dock is struck and whenever it is at sea,
    //   whatever it is doing there. It puts in at another port than the one it was ordered at (RefitPort): the refit is lost, points as they are, the held
    //   rounds back to that port, told. No pause can strand anything: BaseFell ends it by RefitPort wherever the ship is, and docking settles it either way.
    // - Done: Hull.Loadout the new name as a literal (null reads "latest in service by the start year") and Fit the new fit. Rounds aboard above her new
    //   full load go back to the port's stock, the held rounds go aboard, new weapons are real zeros (an absent key reads full in a played mission:
    //   Game/Units/ShipStores.Deplete) and anything else missing loads by the port's usual 6 rounds an hour.
    // - Cancelled within 24 h of the order: what she paid comes back and the held rounds return to the stock; after that abandoned: what she paid is gone,
    //   held rounds back. A refit that would have paid her pays nothing, cancelled, abandoned or lost. Either frees the ship with her old loadout and
    //   fit. The base falling (Invasions.Capture): as abandoned, the held rounds lost with it. Sunk or removed during the work: the held rounds back to
    //   her port's stock (Afloat).
    // Nothing here runs on a frame: Hour hourly, the panel's reads on a change of its signature (UI/Base/BaseRefitsPanel).
    internal sealed class Refits
    {
        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Shipyards _yards;

        public Refits(CampaignState state, IUnitCatalog catalog, Shipyards yards)
        {
            _state = state;
            _catalog = catalog;
            _yards = yards;
        }

        // --- Names ------------------------------------------------------------------------------------------------

        // (The game's own English names, which for ship loadouts are its ini names split at their capitals: AntiShip "Anti Ship", LandAttack "Land Attack".)
        public static string LoadoutName(string ini)
        {
            if (string.IsNullOrEmpty(ini))
                return "";
            var name = new StringBuilder(ini.Length + 2);
            for (int i = 0; i < ini.Length; i++)
            {
                if (i > 0 && char.IsUpper(ini[i]) && char.IsLower(ini[i - 1]))
                    name.Append(' ');
                name.Append(ini[i]);
            }
            return name.ToString();
        }

        // With its year where the game gives one: "Late (1986)".
        public static string TitleOf(ShipLoadout loadout) => LoadoutName(loadout.Name) + (loadout.Year > 0 ? $" ({loadout.Year})" : "");

        // A hull's loadout now, as its name reads: its own, else its class's in service at the campaign's date.
        public static string CurrentName(ShipSpec spec, Hull ship) => LoadoutName(ship.Loadout ?? spec.DefaultLoadout);

        // "1 d 2 h", "5 h", "1 d".
        public static string Left(double hours)
        {
            int h = Math.Max(1, (int)Math.Ceiling(hours - 1e-6)), days = h / 24;
            h %= 24;
            return days == 0 ? $"{h} h" : h == 0 ? $"{days} d" : $"{days} d {h} h";
        }

        // --- Which loadouts, for how much -------------------------------------------------------------------------

        // The side's catalogue entry for a ship class (the Shipyard's rank and price go by it), null with none.
        // ((1.0.1 package 7: only some ships could be refitted in Red Tide; patrol craft could be refitted in 1972 but not 1985) A class
        // the side starts with but cannot order (a start-only class: in Red Tide and Island by Island the Osa I, Tarantul RE, Shershen, Stenka, Turya, Petya
        // II, Kashin and Sverdlov; the Adams Mk 11 and the Leander batch 1; in 1972 the Kanin, Petya II, Romeo...) had no entry, so no refit at all,
        // while the same boat on the list could be refitted. Now it stands in: an entry of its own (cached), at the tier of the class whose pool counts
        // it (poolAlso: the Kashin under the Kashin mod), else the side's first, priced as the game prices the class (Shipyards.CostOf), under its own
        // flag when that is one of the side's nations. Only for refits (the Shipyard still offers only the list).)
        public CatalogueEntry EntryOf(string sideId, string unit)
        {
            foreach (CatalogueEntry e in _state.Definition.catalogue)
                if (e.side == sideId && e.unit == unit && !e.aircraft && !e.ground)
                    return e;
            if (string.IsNullOrEmpty(sideId) || string.IsNullOrEmpty(unit) || !(_state.Definition.Side(sideId) is SideDefinition side))
                return null;
            string key = sideId + "|" + unit;
            if (_standIns.TryGetValue(key, out CatalogueEntry standIn))
                return standIn;
            ShipSpec spec = _catalog.Ship(unit);
            if (spec == null)
                return null;
            CatalogueEntry pool = _state.Definition.catalogue.FirstOrDefault(e => e.side == sideId && !e.aircraft && !e.ground && e.poolAlso != null && e.poolAlso.Contains(unit));
            string flag = spec.Flags.Where(f => f.Variant == "Default").Select(f => f.Nation).FirstOrDefault();
            string nation = flag != null && side.nations.Contains(flag) ? flag : pool?.nation ?? side.nations.FirstOrDefault();
            return _standIns[key] = new CatalogueEntry { unit = unit, side = sideId, nation = nation, tier = pool?.tier ?? 0 };
        }

        private readonly Dictionary<string, CatalogueEntry> _standIns = new Dictionary<string, CatalogueEntry>();

        private static int Count(Dictionary<string, int> load, string key) => load.TryGetValue(key, out int n) ? n : 0;

        private static bool SameWeapons(Dictionary<string, int> a, Dictionary<string, int> b)
        {
            foreach (KeyValuePair<string, int> e in a)
                if (e.Value != Count(b, e.Key))
                    return false;
            foreach (KeyValuePair<string, int> e in b)
                if (e.Value != Count(a, e.Key))
                    return false;
            return true;
        }

        // Whether a class has any refit at all: pools to fit, or (a class without pools, as before) several loadouts not all the same weapons (a Charlie
        // II's); and not an auxiliary (the T2 oiler's loadouts are cargoes).
        public bool ClassRefits(string unit, ShipSpec spec)
        {
            if (spec == null || spec.Unarmed || spec.HasRole("RAS") || Replenishment.Carrier(_state.Definition, unit))
                return false;
            if (Fits.HasAnyPools(spec))
                return true;
            for (int i = 1; i < spec.Loadouts.Count; i++)
                if (!SameWeapons(spec.Loadouts[0].Ammo, spec.Loadouts[i].Ammo))
                    return true;
            return false;
        }

        // ((Custom weapons, as CS-rules R3 keeps a class without pools at today's price) A class without pools keeps today's refit price, UpgradeShare of her
        // price, and time, half her build time: it has no round prices to go by. ((P1 as ruled) Only where the game lists no cost for her fits: else the
        // difference in worth, Quote.))
        public int PointsOf(CatalogueEntry entry) => (int)Math.Round(_yards.CostOf(entry) * Shipyards.UpgradeShare);

        // The class's named loadouts: its list, or for a class of one fit that one under its default's name.
        public static List<ShipLoadout> LoadoutsOf(ShipSpec spec) =>
            spec.Loadouts.Count > 0 ? spec.Loadouts : new List<ShipLoadout> { new ShipLoadout { Name = spec.DefaultLoadout, Ammo = spec.Ammo } };

        // Half a new ship's build time, to the nearest half day, at least half a day: a refit to a loadout with other launchers.
        public double DaysOf(CatalogueEntry entry) =>
            Math.Max(Shipyards.DayStep, Math.Round(_yards.DaysOf(entry) / 2 / Shipyards.DayStep, MidpointRounding.AwayFromZero) * Shipyards.DayStep);

        // ((CS-rules R6: guns, CIWS, chaff and decoys keep their standard load, free) Rounds that count for the stock and the time.)
        private bool Counted(string key)
        {
            AmmoCategory category = _catalog.AmmoCategory(key);
            return category != AmmoCategory.Gun && category != AmmoCategory.Countermeasure;
        }

        // Whether this hull may be refitted at all here (by whom aside): not a convoy's ship, not one lent for an order (it isn't ours to change,
        // Admiralty.LoansBack), a class with refits and a catalogue entry for the side.
        private bool Refittable(TaskForce group, Hull ship, out ShipSpec spec, out CatalogueEntry entry)
        {
            spec = _catalog.Ship(ship.UnitIni);
            entry = EntryOf(group.SideId, ship.UnitIni);
            return group.Convoy == null && ship.LoanedFor == 0 && entry != null && ClassRefits(ship.UnitIni, spec);
        }

        // ((Custom weapons, the Refits tab's list) Whether this hull has any refit at all (by whom and when aside).)
        public bool Refittable(TaskForce group, Hull ship) => group != null && ship != null && Refittable(group, ship, out _, out _);

        // (CS-rules R6) What refitting this hull to `loadout` with `fit` (null: that loadout's standard one) would be: points, hours, rounds held and taken off,
        // rank; null for a loadout not of her class, or a hull that can't be refitted.
        public RefitOffer Quote(TaskForce group, Hull ship, string loadout, ShipFit fit = null)
        {
            if (!Refittable(group, ship, out ShipSpec spec, out CatalogueEntry entry))
                return null;
            ShipLoadout target = LoadoutsOf(spec).FirstOrDefault(l => l.Name == loadout);
            if (target == null)
                return null;
            string current = ship.Loadout ?? spec.DefaultLoadout;
            Dictionary<string, int> now = Logistics.FullLoad(spec, ship), next = Fits.FullLoad(spec, target.Name, fit);
            var offer = new RefitOffer
            {
                Loadout = target, Fit = fit, Name = LoadoutName(target.Name), Title = TitleOf(target), Back = target.Name == spec.DefaultLoadout && current != spec.DefaultLoadout,
                Open = _yards.LoadoutUnlocked(entry, target.Name), Tier = _yards.LoadoutTier(entry, target.Name),
                AtRank = Career.On(_state) ? _yards.LoadoutUnlockedAt(entry, target.Name).name : $"{_yards.LoadoutUnlockedAt(entry, target.Name).renown:N0} renown",
                // ((Custom weapons, prices as the game's, P7) The worth of what goes in less the worth of what she has: a refit there and back
                // nets nothing, across named loadouts too.)
                Points = _yards.WorthOf(entry, target.Name, fit) - _yards.WorthOf(entry, current, ship.Fit),
                OtherLaunchers = !Fits.SameLaunchers(spec, current, target.Name),
                Invalid = Fits.Invalid(spec, target.Name, fit, _catalog),
            };
            foreach (string key in now.Keys.Union(next.Keys))
            {
                if (!Counted(key))
                    continue;
                int change = Count(next, key) - Count(now, key);
                if (change > 0)
                {
                    // (A weapon of no supply class is never stocked: not held, it loads by the usual rearm.)
                    if (SupplyClasses.Of(_catalog.Weapon(key)) != SupplyClass.None)
                        offer.Need[key] = change;
                    offer.In += change;
                }
                else
                    offer.Off -= change;
            }
            offer.Changes = offer.OtherLaunchers || !SameWeapons(now, next);
            offer.Hours = offer.OtherLaunchers ? DaysOf(entry) * 24 : Math.Max(1, Math.Ceiling((offer.In + offer.Off) / (double)Logistics.HeavyRoundsPerHour));
            if (!Fits.HasAnyPools(spec))
            {
                // ((Prices as the game's, P1) Where the game prices this class's fits, the difference in worth (paid as R6
                // says: below zero she is paid when the work is done); the 10 % only where it lists nothing.)
                if (spec.LoadoutCost.Count == 0)
                    offer.Points = PointsOf(entry);
                offer.Hours = DaysOf(entry) * 24;
                offer.PointsHull = offer.Points;
            }
            else
                Split(spec, current, ship.Fit, target.Name, fit, offer);
            offer.Days = offer.Hours / 24;
            return offer;
        }

        // ((Custom weapons) The points (the worth difference, untouched) split into what goes in, what comes off and the named fit's own difference
        // (RefitOffer.PointsIn): each weapon whose rounds in her pools change, its value before and after at the target loadout's prices (Fits.WeaponValue), the rises
        // summed and the falls summed — the one place the split is rounded.
        private static void Split(ShipSpec spec, string current, ShipFit now, string target, ShipFit fit, RefitOffer offer)
        {
            Dictionary<string, int> before = Fits.PoolRounds(spec, current, now), after = Fits.PoolRounds(spec, target, fit);
            double up = 0, down = 0;
            foreach (string key in before.Keys.Union(after.Keys).OrderBy(k => k, StringComparer.Ordinal))
            {
                int was = Count(before, key), will = Count(after, key);
                if (was == will)
                    continue;
                double change = Fits.WeaponValue(spec, target, key, will) - Fits.WeaponValue(spec, target, key, was);
                if (change > 0)
                    up += change;
                else
                    down -= change;
                double premium = Fits.PremiumOf(spec, key);
                int standard = Fits.StandardTotal(spec, target, key);
                int beyond = premium > 1 ? Math.Abs(Math.Max(0, will - standard) - Math.Max(0, was - standard)) : 0;
                offer.Prices.Add(new RefitPrice { Key = key, Rounds = will - was, Beyond = beyond, Price = Fits.Price(spec, target, key), Premium = premium });
            }
            // (Points stays the worth difference on every refit, her own fit too: a function of where she starts and ends, so no chain of refits nets a point. PointsHull: 0 on
            // her own fit, else the worth difference less the two sums rounded alone. PointsIn: the rises rounded once. PointsOff takes up the rounding (PointsIn + PointsHull −
            // Points: within 1 of the falls rounded alone); never below 0: PointsIn lowered instead.)
            // (The rounding goes to a side that has rounds: with nothing taken off, what goes in is the points; with nothing put in,
            // what comes off is. Before, one round added to a fit worth 100.6 read "1 point" in, 1 point off with nothing taken off, and a free refit.)
            if (target != current)
            {
                offer.PointsIn = Fits.Points(up);
                offer.PointsOff = Fits.Points(down);
                offer.PointsHull = offer.Points - offer.PointsIn + offer.PointsOff;
                return;
            }
            offer.PointsHull = 0;
            if (down <= 0)
            {
                offer.PointsIn = offer.Points;
                offer.PointsOff = 0;
                return;
            }
            if (up <= 0)
            {
                offer.PointsIn = 0;
                offer.PointsOff = -offer.Points;
                return;
            }
            offer.PointsIn = Fits.Points(up);
            offer.PointsOff = offer.PointsIn - offer.Points;
            if (offer.PointsOff < 0)
            {
                offer.PointsIn -= offer.PointsOff;
                offer.PointsOff = 0;
            }
        }

        // The cards: each named loadout's standard fit she may be refitted to (locked ones too), never one whose full load is hers now (her own
        // loadout's comes back only while she carries a fit of her own). ClassRefits sees the class only, and a Udaloy's Late is its Default's weapons
        // under another name.
        public List<RefitOffer> OffersFor(TaskForce group, Hull ship)
        {
            var offers = new List<RefitOffer>();
            if (!Refittable(group, ship, out ShipSpec spec, out _))
                return offers;
            Dictionary<string, int> carried = Logistics.FullLoad(spec, ship);
            foreach (ShipLoadout loadout in LoadoutsOf(spec))
            {
                if (SameWeapons(carried, loadout.Ammo))
                    continue;
                if (Quote(group, ship, loadout.Name) is RefitOffer offer)
                    offers.Add(offer);
            }
            return offers;
        }

        // The weapons a refit changes: the full loads compared, each weapon named with its count afterwards and the difference.
        private List<RefitWeapon> Changes(Dictionary<string, int> now, Dictionary<string, int> next)
        {
            var changes = new List<RefitWeapon>();
            foreach (string key in now.Keys.Union(next.Keys).Where(k => Count(now, k) != Count(next, k)))
                changes.Add(new RefitWeapon { Key = key, Name = _catalog.AmmoName(key), Count = Count(next, key), Delta = Count(next, key) - Count(now, key) });
            changes.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return changes;
        }

        private static string ClassName(string key) => SupplyClasses.Lower(SupplyClasses.OfKey(key)).Replace(" cruise", "");

        // (CS-rules R6) The port short of the rounds to hold, as its refusal says it: "Yokosuka holds 2 of 4 anti-ship missiles"; null when it holds them.
        public string PortShort(BaseDefinition b, RefitOffer offer)
        {
            BaseStock stock = _state.StockOf(b.id);
            var shortOf = new List<string>();
            foreach (KeyValuePair<string, int> e in SupplyClasses.ByClass(_catalog, offer.Need).OrderBy(e => e.Key, StringComparer.Ordinal))
                if (stock.AmmoOf(e.Key) < e.Value)
                    shortOf.Add($"{stock.AmmoOf(e.Key)} of {e.Value} {ClassName(e.Key)}");
            return shortOf.Count == 0 ? null : $"{b.name} holds {Story.Join(shortOf)}";
        }

        // What the card says of a refit: what changes, the rounds in and out and the time, what the port holds of those to hold.
        public RefitPreview Preview(BaseDefinition b, TaskForce group, Hull ship, RefitOffer offer)
        {
            ShipSpec spec = _catalog.Ship(ship.UnitIni);
            Dictionary<string, int> next = Fits.FullLoad(spec, offer.Loadout.Name, offer.Fit);
            string line = !Fits.HasAnyPools(spec) ? $"Half her build time, {Left(offer.Hours)}."
                : offer.OtherLaunchers ? $"Other launchers: half her build time, {Left(offer.Hours)}."
                : $"{offer.In} round{(offer.In == 1 ? "" : "s")} in, {offer.Off} out at {Logistics.HeavyRoundsPerHour} an hour: {Left(offer.Hours)}.";
            var preview = new RefitPreview { Changes = Changes(Logistics.FullLoad(spec, ship), next), ToLoad = offer.In };
            if (!offer.Open || offer.Need.Count == 0)
            {
                preview.Line = line;
                return preview;
            }
            BaseStock stock = _state.StockOf(b.id);
            var holds = new List<string>();
            foreach (KeyValuePair<string, int> e in SupplyClasses.ByClass(_catalog, offer.Need).OrderBy(e => e.Key, StringComparer.Ordinal))
                if (stock.AmmoOf(e.Key) >= e.Value)
                    holds.Add($"{stock.AmmoOf(e.Key)} {ClassName(e.Key)}");
            preview.Line = holds.Count > 0 ? $"{line} {b.name} holds {Story.Join(holds)}." : line;
            if (PortShort(b, offer) is string shortOf)
                preview.Short = shortOf + ".";
            return preview;
        }

        // The weapons a ship's offers would change, as it carries them in full now: the card of the loadout fitted, "RGM-109B Tomahawk × 4".
        public List<RefitWeapon> FittedNow(Hull ship, List<RefitOffer> offers)
        {
            ShipSpec spec = _catalog.Ship(ship.UnitIni);
            Dictionary<string, int> now = Logistics.FullLoad(spec, ship);
            var keys = new HashSet<string>();
            foreach (RefitOffer offer in offers)
            {
                Dictionary<string, int> next = Fits.FullLoad(spec, offer.Loadout.Name, offer.Fit);
                foreach (string key in now.Keys)
                    if (now[key] != Count(next, key))
                        keys.Add(key);
            }
            var list = new List<RefitWeapon>();
            foreach (string key in keys)
                if (now[key] > 0)
                    list.Add(new RefitWeapon { Key = key, Name = _catalog.AmmoName(key), Count = now[key] });
            list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return list;
        }

        // A ship in refit's magazines that the work will change, with what is aboard now: "RGM-109B Tomahawk × 4".
        public List<RefitWeapon> Keeps(Hull ship)
        {
            ShipSpec spec = _catalog.Ship(ship.UnitIni);
            Dictionary<string, int> now = Logistics.FullLoad(spec, ship), next = Fits.FullLoad(spec, ship.RefitTo, ship.RefitFit);
            var list = new List<RefitWeapon>();
            foreach (string key in now.Keys.Where(k => Count(now, k) != Count(next, k)))
                list.Add(new RefitWeapon { Key = key, Name = _catalog.AmmoName(key), Count = Logistics.Aboard(ship, key) });
            list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return list;
        }

        // --- Who may order, and what stops it ---------------------------------------------------------------------

        // Whether refit orders (a new one or a cancel) are closed to the player at this base: the line why (null: open) and its second sentence.
        public (string Line, string Sub) Closed(BaseDefinition b)
        {
            string side = b == null ? null : _state.OwnerOf(b.id);
            if (!_state.IsPlayerSide(side))
                return ($"{b?.name ?? "That base"} is no longer ours.", "");
            if (!Career.On(_state) || _state.Command == null || !_state.Command.HasPost)
                return (null, "");
            CommandNode post = _state.Command.PlayerNode;
            FleetDefinition fleet = SupplyChain.FleetOf(_state, side, b);
            // ((1.0.3, C2, d23-adminrefit: the refit rank lowered to Commodore, nothing else) A sector's or a task
            // group's post (Rear Admiral, Commodore: CommandLevel.TaskGroup) orders refits too, at his fleet's base: the ports of his fleet
            // open here (Refused then keeps the order to its fleet base, SupplyChain.IsHub, and to the groups he commands), another fleet's
            // closed as for a fleet post. A task force's or a base's post stays read-only.)
            if (post != null && post.Level is CommandLevel.Sector or CommandLevel.TaskGroup)
            {
                FleetDefinition own = _state.Definition.Fleet(_state.Command.FleetOf(post)?.FleetId);
                if (own != null && fleet?.id == own.id)
                    return (null, "");
                BaseDefinition hub = SupplyChain.HubOf(_state, side, own);
                return ($"This is {fleet?.name ?? "another fleet"}'s base. You order refits{(hub != null ? $" at {hub.name}, the base of your fleet" : " at the base of your fleet")}.", "");
            }
            if (post == null || post.Level is not (CommandLevel.Theatre or CommandLevel.Fleet))
            {
                const string Rest = "You see which ships could be refitted and what is in hand.";
                string who = fleet != null && Commanders.PersonOf(_state, _state.Command.FleetNode(fleet.id)) is CommanderPerson person ? Commanders.Title(_state, person) : null;
                return ("Refits are ordered by the fleet commander.", who != null ? $"{who} commands {fleet.name}. {Rest}" : Rest);
            }
            if (Career.CommandsBase(_state, b.id))
                return (null, "");
            BaseDefinition home = SupplyChain.HubOf(_state, side, _state.Definition.Fleet(post.FleetId));
            return ($"This is {fleet?.name ?? "another fleet"}'s base. You order refits{(home != null ? $" at {home.name}, the base of your fleet" : " at the base of your fleet")}.", "");
        }

        // Why this ship can't start a refit now, whatever the loadout; null: it can.
        public string ShipRefused(TaskForce group, Hull ship)
        {
            if (ship.RefitTo != null)
                return "Already in refit";
            if (ship.Damage > 0)
                return $"Repair first: {Math.Max(1, (int)Math.Ceiling(ship.Damage * 100 - 1e-6))} % damaged";
            double berthed = (_state.Now - group.InPortSince).TotalHours;
            if (berthed < Logistics.BerthHours)
            {
                int minutes = Math.Max(0, (int)Math.Floor(berthed * 60));
                string been = minutes >= 60 ? (minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} m") : $"{minutes} m";
                return $"In port {been}: {TimeText.Span(Logistics.BerthHours - berthed)} more";
            }
            return LandSites.RepairsStoppedUntil(_state, group.PortId) is DateTime until ? $"Fleet base has no dry dock now: struck, back in {Left((until - _state.Now).TotalHours)}" : null;
        }

        // A card's reason for a group outside the Career post: the sentence naming whose it is goes once in the tab's banner (Career.OutsideText).
        public const string OutsideShort = "Outside your command";

        // ((CS-rules R6) A refit that changes nothing: the same weapons and launchers.)
        public const string NothingText = "That changes nothing";

        // Why this refit can't be ordered now (null: it can): today's reasons, then (CS-rules R6) a weapon not allowed or no room, the rank, nothing to
        // change, points short, the port short.
        public string Refused(BaseDefinition b, TaskForce group, Hull ship, RefitOffer offer)
        {
            if (Closed(b).Line is string closed)
                return closed;
            // (In Career the base being his doesn't make every group at it his.)
            if (!Career.Commands(_state, group))
                return OutsideShort;
            if (!SupplyChain.IsHub(_state, b))
                return $"{b.name} is not a fleet base now";
            if (offer.Invalid != null)
                return offer.Invalid;
            if (!offer.Open)
                return $"At {offer.AtRank}";
            if (ShipRefused(group, ship) is string why)
                return why;
            if (!offer.Changes)
                return NothingText;
            int points = _state.PointsOf(_state.OwnerOf(b.id));
            if (offer.Points > points)
                return $"{offer.Points - points} points short";
            return PortShort(b, offer);
        }

        // --- The orders -------------------------------------------------------------------------------------------

        // Refit this ship to `loadout` with `fit` (null: that loadout's standard one), paid (or paid for) now, the rounds to hold taken from the port's
        // stock: null when ordered, or why not.
        // ((Custom weapons) The Refits tab orders the named fit picked in its Fit row with the editor's fit: UI/Base/BaseRefitsPanel.)
        public string Order(BaseDefinition b, TaskForce group, Hull ship, string loadout, ShipFit fit = null)
        {
            if (!InPort(b, group, ship))
                return $"{ship?.Name ?? "That ship"} is not in port here.";
            RefitOffer offer = Quote(group, ship, loadout, fit);
            if (offer == null)
                return "That loadout can't be fitted to her.";
            if (Refused(b, group, ship, offer) is string refused)
                return refused;
            if (ship.RefitGeneration == long.MaxValue) return "No further refits are available for this hull.";
            // ((CS-rules R6) Above zero she pays now; below zero she is paid only when the work is done (Finish), never before.)
            string side = _state.OwnerOf(b.id);
            if (offer.Points > 0)
                _state.Points[side] = _state.PointsOf(side) - offer.Points;
            BaseStock stock = _state.StockOf(b.id);
            foreach (KeyValuePair<string, int> e in SupplyClasses.ByClass(_catalog, offer.Need))
                stock.Add(e.Key, -e.Value);
            ship.RefitGeneration++;
            ship.RefitTo = offer.Loadout.Name;
            ship.RefitFit = Fits.Normalise(_catalog.Ship(ship.UnitIni), offer.Loadout.Name, fit);
            ship.RefitHeld = offer.Need.Count > 0 ? new Dictionary<string, int>(offer.Need) : null;
            ship.RefitPort = b.id;
            ship.RefitHoursLeft = offer.Hours;
            ship.RefitHoursTotal = offer.Hours;
            ship.RefitOrdered = _state.Now;
            ship.RefitPaid = offer.Points;
            ship.RefitDockTold = false;
            // (Watched hourly until done: a ship sunk or removed meanwhile gives her held rounds back, Hour.)
            if (!_state.Refitting.Contains(ship))
                _state.Refitting.Add(ship);
            return null;
        }

        // ((CS-rules R6) What a refit's points mean as said: "16 points", "98 points paid when done", "no points".)
        public static string PointsText(int points) => points > 0 ? $"{points} points" : points < 0 ? $"{-points} points paid when done" : "no points";

        private bool InPort(BaseDefinition b, TaskForce group, Hull ship) =>
            b != null && group != null && ship != null && _state.TaskForces.Contains(group) && !group.AtSea && group.PortId == b.id && group.Ships.Contains(ship);

        // Within 24 h of the order, the points go back.
        public bool Refundable(Hull ship) => (_state.Now - ship.RefitOrdered).TotalHours < Shipyards.CancelHours;

        // The hours left to cancel for the whole price, 0 once they are up.
        public double RefundHoursLeft(Hull ship) => Math.Max(0, Shipyards.CancelHours - (_state.Now - ship.RefitOrdered).TotalHours);

        // Cancelled, or abandoned after 24 h: the ship free with her old loadout and fit, the held rounds back in the stock. Null when done, or why not.
        public string Cancel(BaseDefinition b, TaskForce group, Hull ship)
        {
            // (Not one put in at another port, until the next hour settles it: Lost.)
            if (!InPort(b, group, ship) || ship.RefitTo == null || ship.RefitPort != b.id)
                return $"{ship?.Name ?? "That ship"} is not in refit here.";
            if (Closed(b).Line is string closed)
                return closed;
            if (Career.OutsideText(_state, group) is string outside)
                return outside;
            // ((CS-rules R6) What she paid back in the first 24 h; a refit that would have paid her pays nothing.)
            string side = _state.OwnerOf(b.id);
            if (Refundable(ship) && ship.RefitPaid > 0)
                _state.Points[side] = _state.PointsOf(side) + ship.RefitPaid;
            ReturnHeld(_state, _catalog, ship);
            Clear(ship);
            return null;
        }

        // (CS-rules R6) The held rounds back in the stock of the port she was ordered at.
        private static void ReturnHeld(CampaignState state, IUnitCatalog catalog, Hull ship)
        {
            if (ship.RefitHeld != null && ship.RefitPort != null)
                Logistics.Return(state.StockOf(ship.RefitPort), catalog, ship.RefitHeld);
            ship.RefitHeld = null;
        }

        private static void Clear(Hull ship)
        {
            ship.RefitTo = null;
            ship.RefitFit = null;
            ship.RefitHeld = null;
            ship.RefitPort = null;
            ship.RefitHoursLeft = 0;
            ship.RefitHoursTotal = 0;
            ship.RefitOrdered = default;
            ship.RefitPaid = 0;
            ship.RefitDockTold = false;
        }

        // When the work should be done: the hours left from this hour, after the dock is back if it is struck.
        public DateTime DueOf(TaskForce group, Hull ship)
        {
            DateTime from = _state.Now;
            if (LandSites.RepairsStoppedUntil(_state, group.PortId) is DateTime until && until > from)
                from = until;
            return new DateTime(from.Year, from.Month, from.Day, from.Hour, 0, 0, from.Kind).AddHours(ship.RefitHoursLeft);
        }

        // "Work stopped: dry dock struck, back in 18 h."; null while it goes on.
        public string StoppedLine(TaskForce group) =>
            LandSites.RepairsStoppedUntil(_state, group.PortId) is DateTime until ? $"Work stopped: dry dock struck, back in {Left((until - _state.Now).TotalHours)}." : null;

        // --- What other screens ask -------------------------------------------------------------------------------

        // ((AiTask.ReadyToSail, step by step: a plain loop) A ship of the group is in refit.)
        public static bool Busy(TaskForce group)
        {
            foreach (Hull ship in group.Ships)
                if (ship.RefitTo != null)
                    return true;
            return false;
        }

        // (Orders.Sortie, every sortie but the forced one) Why the group can't sail, null: it can.
        public static string SortieRefused(TaskForce group)
        {
            Hull longest = null;
            int ships = 0;
            foreach (Hull ship in group.Ships)
                if (ship.RefitTo != null)
                {
                    ships++;
                    if (longest == null || ship.RefitHoursLeft > longest.RefitHoursLeft)
                        longest = ship;
                }
            if (ships == 0)
                return null;
            return ships == 1
                ? $"{longest.Name} is in refit for {Left(longest.RefitHoursLeft)}: {group.Name} can't sail. Split it off on this tab, or cancel the refit on the Refits tab."
                : $"{longest.Name} and {ships - 1} more are in refit, up to {Left(longest.RefitHoursLeft)}: {group.Name} can't sail. Split them off on this tab, or cancel the refits on the Refits tab.";
        }

        // The Fleet tab's amber line on the ship's row. ((Custom weapons, CS-rules R6) `current`, her named fit now: a round swap on it reads as new weapons, not "to Default".)
        public static string ShipNote(Hull ship, string current = null) =>
            ship.RefitTo == current ? $"In refit: new weapons · {Left(ship.RefitHoursLeft)} left" : $"In refit to {LoadoutName(ship.RefitTo)} · {Left(ship.RefitHoursLeft)} left";

        // The ship's card in the Task Force details; out for its base's defence the work waits. ((Custom weapons) A round swap on her own named fit: "in refit, 1 h left".)
        public static string CardNote(Hull ship, bool atSea = false, string current = null)
        {
            string to = ship.RefitTo == current ? "" : $" to {LoadoutName(ship.RefitTo)}";
            return atSea ? $" · refit{to} waiting, {Left(ship.RefitHoursLeft)} left" : $" · in refit{to}, {Left(ship.RefitHoursLeft)} left";
        }

        // The amber sentence after a group's line; null with none in refit.
        public static string GroupNote(TaskForce group)
        {
            Hull first = null;
            int ships = 0;
            foreach (Hull ship in group.Ships)
                if (ship.RefitTo != null)
                {
                    ships++;
                    first ??= ship;
                }
            return ships == 0 ? null : ships == 1 ? $"{first.Name} is in refit: the group waits, or split it off." : $"{ships} of its ships are in refit: the group waits, or split them off.";
        }

        // --- The hours -----------------------------------------------------------------------------------------------

        // ((Logistics.Update, each whole hour) Every refit an hour nearer done, unless its dry dock is struck. Not gated by the berth: a ship moved to a group that came in lately works on. At sea it
        // waits, whatever its group does there: re-ordered, split, merged, a delegated group's own course (before, every such way lost it by the group's id or destination).)
        public static void Hour(CampaignState state, IUnitCatalog catalog)
        {
            Afloat(state, catalog);
            foreach (TaskForce group in state.TaskForces)
                foreach (Hull ship in group.Ships)
                {
                    if (ship.RefitTo == null || group.AtSea)
                        continue;
                    if (group.PortId != ship.RefitPort)
                        Lost(state, catalog, group, ship);
                    else
                        Work(state, catalog, group, ship);
                }
        }

        // ((CS-rules R6: held rounds never vanish) The ships in refit (CampaignState.Refitting) still afloat: one sunk or removed any way gives the
        // rounds held for her back to her port's stock, if the port is still her side's; nothing said, no points move. A ship in refit not in the list (an
        // older save, one set by hand) is added; those done or ended are dropped.)
        private static void Afloat(CampaignState state, IUnitCatalog catalog)
        {
            // (Nothing made in an hour without a refit anywhere.)
            HashSet<Hull> afloat = null;
            foreach (TaskForce group in state.TaskForces)
                foreach (Hull ship in group.Ships)
                    if (ship.RefitTo != null)
                    {
                        if (afloat == null)
                            afloat = new HashSet<Hull>();
                        afloat.Add(ship);
                        if (!state.Refitting.Contains(ship))
                            state.Refitting.Add(ship);
                    }
            for (int i = state.Refitting.Count - 1; i >= 0; i--)
            {
                Hull ship = state.Refitting[i];
                if (ship.RefitTo != null && (afloat == null || !afloat.Contains(ship)))
                {
                    if (ship.RefitPort != null && state.IsPlayerSide(state.OwnerOf(ship.RefitPort)))
                        ReturnHeld(state, catalog, ship);
                    Clear(ship);
                }
                if (ship.RefitTo == null)
                    state.Refitting.RemoveAt(i);
            }
        }

        // ((CS-rules R6) What the points come to when a refit ends unfinished: what she paid is gone, what she would have been paid isn't paid.)
        private static string Unpaid(Hull ship) =>
            ship.RefitPaid > 0 ? $" {ship.RefitPaid} points gone." : ship.RefitPaid < 0 ? $" The {-ship.RefitPaid} points it would have paid are not paid." : "";

        // Put in at another port than the one it was ordered at: it can't be done, what she paid gone, the held rounds back at that port. Her old loadout stands.
        private static void Lost(CampaignState state, IUnitCatalog catalog, TaskForce group, Hull ship)
        {
            string gone = $"{Unpaid(ship)} Its old weapons are still aboard.";
            state.Tell(group.SideId, $"{ship.Name}'s refit is lost: it put in at {state.Base(group.PortId)?.name ?? "another port"}, not {state.Base(ship.RefitPort)?.name ?? "its port"}.{gone}",
                MessageKind.Fleet, MessageLevel.Notice, group.Position, group.Id);
            ReturnHeld(state, catalog, ship);
            Clear(ship);
        }

        private static void Work(CampaignState state, IUnitCatalog catalog, TaskForce group, Hull ship)
        {
            BaseDefinition port = state.Base(group.PortId);
            if (LandSites.RepairsStoppedUntil(state, group.PortId) != null)
            {
                if (!ship.RefitDockTold)
                {
                    ship.RefitDockTold = true;
                    state.Tell(group.SideId, $"{ship.Name}'s refit stopped: {port.name}'s dry dock was struck. It goes on when the dock is back.", MessageKind.Fleet, MessageLevel.Notice, group.Position, group.Id);
                }
                return;
            }
            ship.RefitDockTold = false;
            ship.RefitHoursLeft -= 1;
            if (ship.RefitHoursLeft <= 1e-6)
                Finish(state, catalog, group, ship, port);
        }

        private static void Finish(CampaignState state, IUnitCatalog catalog, TaskForce group, Hull ship, BaseDefinition port)
        {
            ShipSpec spec = catalog.Ship(ship.UnitIni);
            string to = ship.RefitTo;
            // (A bad name is silent in a played mission: a save carried to a game whose unit file lost that loadout gets its points back, and the held rounds.)
            if (LoadoutsOf(spec).All(l => l.Name != to))
            {
                if (ship.RefitPaid > 0)
                    state.Points[group.SideId] = state.PointsOf(group.SideId) + ship.RefitPaid;
                state.Tell(group.SideId, $"{ship.Name}'s refit is off: the {LoadoutName(to)} loadout no longer exists.{(ship.RefitPaid > 0 ? $" {ship.RefitPaid} points back." : "")}", MessageKind.Fleet, MessageLevel.Notice, group.Position, group.Id);
                ReturnHeld(state, catalog, ship);
                Clear(ship);
                return;
            }
            ShipFit fit = Fits.Normalise(spec, to, ship.RefitFit);
            string wasLoadout = ship.Loadout ?? spec.DefaultLoadout;
            Dictionary<string, int> old = Logistics.FullLoad(spec, ship), next = Fits.FullLoad(spec, to, fit);
            // ((CS-rules R6) Rounds aboard above her new full load go back to the stock.)
            var back = new Dictionary<string, int>();
            foreach (KeyValuePair<string, int> e in ship.Ammo)
                if (e.Value > Count(next, e.Key))
                    back[e.Key] = e.Value - Count(next, e.Key);
            Logistics.Return(state.StockOf(port.id), catalog, back);
            foreach (string key in ship.Ammo.Keys.ToList())
            {
                // (A stale key fights: auto-resolve loads every key aboard, land strikes use any land-attack key.)
                if (next.ContainsKey(key))
                    ship.Ammo[key] = Math.Min(ship.Ammo[key], next[key]);
                else
                    ship.Ammo.Remove(key);
            }
            // ((CS-rules R6) The held rounds go aboard, up to her new full load; any over it (never, by how they were counted) back to the stock.)
            if (ship.RefitHeld != null)
            {
                var spare = new Dictionary<string, int>();
                foreach (KeyValuePair<string, int> e in ship.RefitHeld)
                {
                    int have = Logistics.Aboard(ship, e.Key), room = Math.Max(0, Count(next, e.Key) - have), take = Math.Min(room, e.Value);
                    if (take > 0)
                        ship.Ammo[e.Key] = have + take;
                    if (e.Value > take)
                        spare[e.Key] = e.Value - take;
                }
                Logistics.Return(state.StockOf(port.id), catalog, spare);
                ship.RefitHeld = null;
            }
            int toLoad = 0;
            foreach (KeyValuePair<string, int> e in next)
            {
                // (Real zeros: an absent key reads as full in a played mission.)
                if (!ship.Ammo.ContainsKey(e.Key))
                    ship.Ammo[e.Key] = 0;
                toLoad += Math.Max(0, e.Value - ship.Ammo[e.Key]);
            }
            ship.Loadout = to;
            ship.Fit = fit;
            MoveStores(state, catalog, group, ship, old, next);
            // ((CS-rules R6) A refit that pays her pays now, once.)
            string paid = "";
            if (ship.RefitPaid < 0)
            {
                state.Points[group.SideId] = state.PointsOf(group.SideId) - ship.RefitPaid;
                paid = $" {-ship.RefitPaid} points paid for what came off.";
            }
            string load = toLoad > 0 ? $": {toLoad} round{(toLoad == 1 ? "" : "s")} to load" : "";
            // ((Custom weapons) A round swap on her own named fit is no refit "to" it.)
            string named = to == wasLoadout ? "" : $" to {LoadoutName(to)}";
            state.Tell(group.SideId, $"{ship.Name}'s refit{named} is finished at {port.name}{load}.{paid}", MessageKind.Fleet, MessageLevel.Notice, group.Position, group.Id);
            Clear(ship);
        }

        // ((Targets only grow at delivery, Logistics.AddShipStores: without this no convoy or lane would bring a new fit's weapons.) What the ship's home holds for it follows the new load
        // (HomeLoads at a naval base, never below nothing), and the port that refitted it wants at least one load of it.
        private static void MoveStores(CampaignState state, IUnitCatalog catalog, TaskForce group, Hull ship, Dictionary<string, int> old, Dictionary<string, int> next)
        {
            Dictionary<string, int> was = SupplyClasses.ByClass(catalog, old), now = SupplyClasses.ByClass(catalog, next);
            if (state.Base(ship.HomeId ?? group.PortId) is BaseDefinition home && home.kind == BaseKind.NavalBase)
            {
                BaseStock target = Logistics.TargetFor(state, home.id);
                foreach (string key in was.Keys.Union(now.Keys))
                {
                    int change = (Count(now, key) - Count(was, key)) * Logistics.HomeLoads;
                    target.Add(key, Math.Max(change, -target.AmmoOf(key)));
                }
            }
            BaseStock here = Logistics.TargetFor(state, group.PortId);
            foreach (KeyValuePair<string, int> e in now)
                if (here.AmmoOf(e.Key) < e.Value)
                    here.Add(e.Key, e.Value - here.AmmoOf(e.Key));
        }

        // ((Invasions.Capture, any way a base changes hands) Every refit ordered there ends as abandoned, the points as they are and (CS-rules R6) the held rounds
        // lost with the base, its ship in port or out for the defence; `sails` false: a front took it and those in port are lost with it.)
        public static void BaseFell(CampaignState state, HashSet<string> ids, bool sails)
        {
            foreach (TaskForce group in state.TaskForces)
                foreach (Hull ship in group.Ships)
                {
                    if (ship.RefitTo == null || !ids.Contains(ship.RefitPort))
                        continue;
                    string gone = ship.RefitPaid > 0 ? $", {ship.RefitPaid} points gone" : ship.RefitPaid < 0 ? $", the {-ship.RefitPaid} points it would have paid not paid" : "";
                    string held = ship.RefitHeld != null ? " The rounds held for her are lost with it." : "";
                    state.Tell(group.SideId, $"{state.Base(ship.RefitPort).name} fell: {ship.Name}'s refit is lost{gone}.{held}{(sails || group.AtSea ? " It sailed with its old weapons." : "")}",
                        MessageKind.Fleet, MessageLevel.Notice, group.Position, group.Id);
                    Clear(ship);
                }
        }
    }
}
