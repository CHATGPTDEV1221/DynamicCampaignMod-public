using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace DynamicCampaignMod.Core.State
{
    // A campaign saved and loaded (0.17): the whole CampaignState as JSON. The state is the campaign's truth (the game's
    // map is only a view of it), so saving it is saving the campaign. Every field of the mod's own types is written, public
    // or not, readonly or not (FieldsResolver: as a snapshot of memory, so a new field is saved without anyone
    // remembering to add it); objects shared between collections stay shared (an airframe is in its squadron and in its
    // flight; a contact's group is the task force itself: PreserveReferencesHandling); tasks and movers keep their
    // types (TypeNameHandling). Not saved: the campaign's definition, read again from its campaign.json by id (the
    // campaign's file may be updated between versions), delegates, anything [NonSerialized]. A save names the campaign
    // it belongs to and the mod version that wrote it (Header, also in its own small file for the list of saves).
    //
    // Versions (0.22, for Workshop updates, which players can't hold back): FormatVersion goes up with every change of what
    // a save holds that an older save can't be read into as it is (a field renamed or moved, a value that means something
    // else). Reading a save takes its header first (ReadHeaderOf: cheap, and a newer format is refused before anything
    // else is read, an older one than OldestReadable too), then reads it.
    // ((Rework P1: campaigns saved before P are refused; an old save looks like any other in the list and is refused on LOAD
    // and on CONTINUE with a message) The migrations of formats 1 to 4 went with the golden saves of 0.21.1 and 0.22.1 that tested them: a
    // save from before the enemy rework can't be loaded, whatever its format. A future format may bring a migration back (from 6 on).
    internal static class CampaignSave
    {
        // 1: 0.17 to 0.21 (enums written as numbers). 2: 0.22 (enums written by name, StringEnumConverter; a number in an
        // older save is read as before). 3: rework A (build times of 1 to 5 days). 4: rework N2 (the routine convoys retired for
        // the supply lanes). 5: each place's defenders stored. 6: rework P1 (the enemy plans on the truth: a campaign
        // from before it is refused, OldestReadable).
        public const int FormatVersion = 6;

        // ((Rework P1) The oldest format read: anything older was saved before the enemy rework.)
        public const int OldestReadable = 6;

        // ((Rework P1) Why such a save can't be loaded, in the player's words: Saves shows "'name' can't be loaded: {this}.", in the save list
        // and on CONTINUE, which then loads the newest save that can be.)
        // (Named by the mod's version the player knows, not by the rework.)
        public const string BeforeEnemyRework = "it was saved by version 0.25 or older of the mod, which this version can't read: start a new campaign";

        // ((1.0.1 oldSavesGrey) A save from before OldestReadable, known by its header alone: greyed in the save list (Delete only), passed
        // over by CONTINUE without its file read.)
        public static bool Old(Header header) => header != null && header.Format < OldestReadable;

        // Deep enough for any campaign (Json.NET 13 reads 64 levels by default, and writes without limit).
        public const int MaxDepth = 256;

        // What a list of saves shows without reading the state.
        public sealed class Header
        {
            public int Format = FormatVersion;
            public string ModVersion;
            public string CampaignId, CampaignName;
            public string Name;
            // Real time it was saved (local), and the campaign's date then.
            public DateTime SavedAt, CampaignTime;
            // Optional monotonic ordering for equal or regressing local clocks.
            // SavedAt stays the real local time for the UI and older saves.
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
            public long Publication;

            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public string SharedRun;
            public string PlayerSideId, Rank;
            public int Points, Renown;
            public bool Autosave;
            public string Note;
            // ((Rework Q4.3) What the save list adds. An older save has none of them: its day comes from the campaign's
            // start, its command from its rank, and it shows no war will and no marks.)
            public string Commander, Post;
            public bool Career;
            public double? WillOurs, WillTheirs;
            public SaveMarks Marks;
            // ((1.0.1 save-profiles) Which run it is of, for the list's headers (Sim/SaveList.Runs): this game's seed, and a Career commander's name
            // as he wrote it. Null in a 1.0 save and older: grouped by the commander's title with the rank cut off.)
            public string Run, CommanderName;
        }

        private sealed class File
        {
            public Header Header;
            public CampaignState State;
        }

        // One set of settings for every save (0.22: a new FieldsResolver each time made Json.NET work out every type's
        // contract by reflection again for each save; it keeps them per resolver). The resolver and the binder hold no state
        // of a save.
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new FieldsResolver(),
            PreserveReferencesHandling = PreserveReferencesHandling.Objects,
            ReferenceLoopHandling = ReferenceLoopHandling.Serialize,
            TypeNameHandling = TypeNameHandling.Auto,
            SerializationBinder = new CampaignTypes(),
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            // (UTC stays UTC: the campaign's clock.)
            DateTimeZoneHandling = DateTimeZoneHandling.RoundtripKind,
            Formatting = Formatting.None,
            MaxDepth = MaxDepth,
            // (0.22: by name, so that a value added to an enum doesn't change what an older save's numbers mean.)
            // ((1.0.1) A task force's step before the general one: OlderSpeedSteps.)
            // ((1.0.4) A group's rules of engagement likewise: OlderRules.)
            Converters = { new OlderSpeedSteps(), new OlderRules(), new StringEnumConverter() },
        };

        // ((1.0.4: the old who-to-engage options of the mission panel are gone, two rules kept) A group's rules of
        // engagement, by name as any enum; one saved under a rule that is gone (State.Rules) read as what that rule did against everything
        // but a convoy: Warships only (1) as Engage all, Convoys only (3) as Avoid contact; anything else that is no rule as Engage all.
        private sealed class OlderRules : StringEnumConverter
        {
            public override bool CanConvert(Type objectType) => objectType == typeof(Rules);

            public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
            {
                if (reader.TokenType == JsonToken.String)
                {
                    string name = ((string)reader.Value)?.Trim();
                    if (string.Equals(name, "WarshipsOnly", StringComparison.OrdinalIgnoreCase) || name == "1")
                        return Rules.EngageAll;
                    if (string.Equals(name, "ConvoysOnly", StringComparison.OrdinalIgnoreCase) || name == "3")
                        return Rules.AvoidContact;
                }
                if (reader.TokenType == JsonToken.Integer)
                    return Convert.ToInt64(reader.Value, System.Globalization.CultureInfo.InvariantCulture) switch { 2 => Rules.AvoidContact, 3 => Rules.AvoidContact, _ => Rules.EngageAll };
                object read = base.ReadJson(reader, objectType, existingValue, serializer);
                return read is Rules rules && !Enum.IsDefined(typeof(Rules), rules) ? Rules.EngageAll : read;
            }
        }

        // ((1.0.1: no flank speed on the campaign map) A task force's telegraph step, by name as any enum; one saved at
        // Flank, a step no longer on the map (State.SpeedStep), read as Full; as a number (a hand edit), one that is no step read as Full too.
        private sealed class OlderSpeedSteps : StringEnumConverter
        {
            public override bool CanConvert(Type objectType) => objectType == typeof(SpeedStep);

            public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
            {
                if (reader.TokenType == JsonToken.String && string.Equals(((string)reader.Value)?.Trim(), "Flank", StringComparison.OrdinalIgnoreCase))
                    return SpeedStep.Full;
                object read = base.ReadJson(reader, objectType, existingValue, serializer);
                return read is SpeedStep step && !Enum.IsDefined(typeof(SpeedStep), step) ? SpeedStep.Full : read;
            }
        }

        private static JsonSerializer Serializer() => JsonSerializer.Create(Settings);

        // Whether a save may name this type (CampaignTypes below); for the tests, which check the names the mod's own
        // assembly writes in the game.
        internal static bool TypeNameAllowed(string typeName, string assemblyName, string modAssembly = null) =>
            CampaignTypes.NameAllowed(typeName, assemblyName, modAssembly);

        // The only types a save may name ($type): the campaign state's own (the mod's, in DynamicCampaignMod.Core), and
        // collections, tuples and plain values of them. A save is a file players pass around; it can't make the game build
        // anything else. Every name in it is checked as written, generic arguments too, before any type is looked up (0.22:
        // the arguments' assemblies were looked up first). (A task or mover type renamed or moved makes older saves
        // unreadable: keep their names, or map the old one here.)
        private sealed class CampaignTypes : ISerializationBinder
        {
            private static readonly Assembly Mod = typeof(CampaignState).Assembly;
            private const string CoreNamespace = "DynamicCampaignMod.Core.";
            private static readonly HashSet<string> SystemAssemblies = new HashSet<string>
                { "mscorlib", "System.Private.CoreLib", "netstandard", "System", "System.Runtime", "System.Collections", "System.Core" };
            private static readonly string[] Containers =
                { "System.Collections.Generic.", "System.Tuple`", "System.ValueTuple`", "System.Nullable`" };
            private static readonly HashSet<string> Plain = new HashSet<string>
            {
                "System.Boolean", "System.Byte", "System.SByte", "System.Int16", "System.UInt16", "System.Int32", "System.UInt32", "System.Int64",
                "System.UInt64", "System.Single", "System.Double", "System.Decimal", "System.Char", "System.String", "System.DateTime", "System.TimeSpan", "System.Guid",
            };
            private readonly DefaultSerializationBinder _default = new DefaultSerializationBinder();

            public Type BindToType(string assemblyName, string typeName)
            {
                // By name first (nothing else is even loaded), then the type found.
                Type type = NameAllowed(typeName, assemblyName) ? _default.BindToType(assemblyName, typeName) : null;
                if (type == null || !Allowed(type))
                    throw new JsonSerializationException($"the save names a type it may not ({typeName})");
                return type;
            }

            public void BindToName(Type serializedType, out string assemblyName, out string typeName) =>
                _default.BindToName(serializedType, out assemblyName, out typeName);

            // A type's name as a save writes it ("System.Collections.Generic.List`1[[DynamicCampaignMod.Core.AI.AiTask,
            // DynamicCampaignMod]]"), its arguments' names in the brackets, each checked. `modAssembly`: the assembly the
            // campaign's types are in (this one's by default; the tests', which compile Core into theirs, name the mod's).
            public static bool NameAllowed(string typeName, string assemblyName, string modAssembly = null)
            {
                if (typeName == null)
                    return false;
                modAssembly = modAssembly ?? Mod.GetName().Name;
                string assembly = (assemblyName ?? "").Split(',')[0].Trim();
                int open = typeName.IndexOf('[');
                string outer = open < 0 ? typeName : typeName.Substring(0, open);
                bool mod = assembly == modAssembly && outer.StartsWith(CoreNamespace);
                bool system = (assembly.Length == 0 || SystemAssemblies.Contains(assembly)) && (Plain.Contains(outer) || Containers.Any(outer.StartsWith));
                if (!mod && !system)
                    return false;
                if (open < 0)
                    return true;
                int close = typeName.LastIndexOf(']');
                if (close <= open)
                    return false;
                foreach (string argument in TopLevel(typeName.Substring(open + 1, close - open - 1)))
                {
                    // "[Name, Assembly]", the assembly perhaps with its version after more commas.
                    string inner = argument.Trim();
                    if (inner.StartsWith("[") && inner.EndsWith("]"))
                        inner = inner.Substring(1, inner.Length - 2);
                    List<string> parts = TopLevel(inner);
                    if (parts.Count == 0 || !NameAllowed(parts[0].Trim(), parts.Count > 1 ? parts[1].Trim() : "", modAssembly))
                        return false;
                }
                return true;
            }

            // The parts of a list split at its commas outside brackets.
            private static List<string> TopLevel(string list)
            {
                var parts = new List<string>();
                int depth = 0, start = 0;
                for (int i = 0; i < list.Length; i++)
                {
                    if (list[i] == '[')
                        depth++;
                    else if (list[i] == ']')
                        depth--;
                    else if (list[i] == ',' && depth == 0)
                    {
                        parts.Add(list.Substring(start, i - start));
                        start = i + 1;
                    }
                }
                parts.Add(list.Substring(start));
                return parts.Where(p => p.Trim().Length > 0).ToList();
            }

            private static bool Allowed(Type type)
            {
                if (typeof(Delegate).IsAssignableFrom(type))
                    return false;
                if (type.IsArray)
                    return Allowed(type.GetElementType());
                if (type.Assembly == Mod)
                    return type.FullName != null && type.FullName.StartsWith(CoreNamespace);
                if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(DateTime) || type == typeof(TimeSpan) || type == typeof(Guid))
                    return true;
                if (!type.IsGenericType)
                    return false;
                // Collections, tuples and nullables of allowed types; nothing else of System (no Lazy, no Func).
                Type definition = type.GetGenericTypeDefinition();
                bool container = definition.Namespace == "System.Collections.Generic" || definition.FullName.StartsWith("System.Tuple`")
                                 || definition.FullName.StartsWith("System.ValueTuple`") || definition == typeof(Nullable<>);
                return container && type.GetGenericArguments().All(Allowed);
            }
        }

        public static string Write(CampaignState state, Header header)
        {
            var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            header.SharedRun = state.SharedRun;
            Serializer().Serialize(text, new File { Header = header, State = state });
            return text.ToString();
        }

        public static string WriteHeader(Header header) => JsonConvert.SerializeObject(header, Formatting.Indented, new StringEnumConverter());

        public static Header ReadHeader(string json) => JsonConvert.DeserializeObject<Header>(json);

        // The header of a whole save (its state file), read without the state (0.22: the list's own small file is only a
        // cache of it; a save's version is known before the rest is read). Null when there is none.
        public static Header ReadHeaderOf(string json) => ReadHeaderOf(new StringReader(json));

        public static Header ReadHeaderOf(TextReader text)
        {
            using (var reader = new JsonTextReader(text) { MaxDepth = MaxDepth })
            {
                if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
                    return null;
                while (reader.Read() && reader.TokenType == JsonToken.PropertyName)
                {
                    string name = (string)reader.Value;
                    if (!reader.Read())
                        return null;
                    if (name == nameof(File.Header))
                    {
                        // ((Rework P1) A header with no Format (hand-edited, cut short) reads as format 0, not as today's: refused
                        // as from before the enemy rework, not read on to fail later as broken.)
                        if (reader.TokenType != JsonToken.StartObject)
                            return null;
                        Newtonsoft.Json.Linq.JObject read = Newtonsoft.Json.Linq.JObject.Load(reader);
                        Header header = read.ToObject<Header>(Serializer());
                        if (header != null && read[nameof(Header.Format)] == null)
                            header.Format = 0;
                        return header;
                    }
                    reader.Skip();
                }
                return null;
            }
        }

        // The state of a save, its definition put back; null with why when it can't be read (another campaign, a format
        // this version doesn't know, a save from before the enemy rework, a broken file).
        public static CampaignState Read(string json, CampaignDefinition definition, out Header header, out string refused)
        {
            header = null;
            refused = null;
            try
            {
                header = ReadHeaderOf(json);
                if (header == null)
                {
                    refused = "the save is empty or broken";
                    return null;
                }
                if (header.Format > FormatVersion)
                {
                    refused = $"the save was written by a newer version of the mod ({header.ModVersion})";
                    return null;
                }
                // (Its id, or its folder's name for a save from before campaign.json had an id: 0.22.)
                if (!definition.IsCampaign(header.CampaignId))
                {
                    refused = $"the save is of another campaign ({header.CampaignName})";
                    return null;
                }
                // ((Rework P1) Before the enemy rework: refused, nothing more read. After the campaign's check, so a save of another campaign
                // still says so.)
                if (header.Format < OldestReadable)
                {
                    refused = BeforeEnemyRework;
                    return null;
                }
                File file;
                using (var reader = new JsonTextReader(new StringReader(json)))
                    file = Serializer().Deserialize<File>(reader);
                if (file?.State == null || file.Header == null)
                {
                    refused = "the save is empty or broken";
                    return null;
                }
                header = file.Header;
                if (header.SharedRun != file.State.SharedRun ||
                    header.SharedRun != null && !CampaignSlots.ValidRun(header.SharedRun))
                {
                    refused = "the shared playthrough identity is inconsistent";
                    return null;
                }
                // (A save from before bases were taken off the campaign's map, 0.21: Otaru and Chitose. Its groups, squadrons and
                // convoys could be at or bound for a base that no longer exists. Bases added since are given to their side when
                // the campaign is made: StateFactory.AddMissingBases.)
                // ((1.0.1 package 7) Bases the campaign names as removed ("removedBases") are migrated below, not refused.)
                List<string> gone = file.State.BaseOwner.Keys.Where(id => definition.Base(id) == null && !(definition.removedBases?.ContainsKey(id) ?? false)).OrderBy(id => id).ToList();
                if (gone.Count > 0)
                {
                    refused = $"the save is of an older map of this campaign ({string.Join(", ", gone)} no longer there): start a new campaign";
                    return null;
                }
                file.State.Definition = definition;
                // ((1.0.1 package 7) An older map of the campaign brought up to this one, told once: State/SaveMigration.)
                if (SaveMigration.Migrate(file.State, definition) is string migrated && file.State.PlayerSideId != null)
                    file.State.Tell(file.State.PlayerSideId, migrated, MessageKind.Other, MessageLevel.Notice);
                // ((1.0.5, C1) Operations handed down before their commanders' answers were saved: nothing told again on loading.)
                Sim.Admiralty.HandedFromOlderSave(file.State);
                return file.State;
            }
            catch (Exception e)
            {
                refused = $"the save can't be read ({e.GetBaseException().Message})";
                return null;
            }
        }

        // The mod's own types: every instance field, whatever its access, readonly ones too (set through reflection);
        // not delegates, the definition, or [NonSerialized] fields. Other types (collections, DateTime, tuples) as
        // Json.NET writes them.
        private sealed class FieldsResolver : DefaultContractResolver
        {
            private static readonly Assembly Mod = typeof(CampaignState).Assembly;

            protected override List<MemberInfo> GetSerializableMembers(Type objectType)
            {
                if (objectType.Assembly != Mod)
                    return base.GetSerializableMembers(objectType);
                var fields = new List<MemberInfo>();
                for (Type type = objectType; type != null && type.Assembly == Mod; type = type.BaseType)
                    fields.AddRange(type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                        .Where(f => !f.IsNotSerialized && !typeof(Delegate).IsAssignableFrom(f.FieldType) && f.FieldType != typeof(CampaignDefinition)));
                return fields;
            }

            protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization memberSerialization)
            {
                JsonProperty property = base.CreateProperty(member, memberSerialization);
                if (member is FieldInfo field && field.DeclaringType?.Assembly == Mod)
                {
                    // (Backing fields of auto-properties by their field name, unique per type.)
                    property.PropertyName = field.Name;
                    property.ValueProvider = KeepsComparer(field.FieldType) ? new ComparerKeeper(field) : (IValueProvider)new ReflectionValueProvider(field);
                    property.Readable = true;
                    property.Writable = true;
                    property.Ignored = false;
                }
                return property;
            }

            protected override JsonObjectContract CreateObjectContract(Type objectType)
            {
                JsonObjectContract contract = base.CreateObjectContract(objectType);
                // Made by its constructor without arguments when it has one (its field initialisers run: a field added
                // since the save was written starts as a new object would), else empty (a readonly struct such as
                // GeoPoint), then filled field by field.
                if (objectType.Assembly == Mod)
                {
                    ConstructorInfo constructor = objectType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                    contract.OverrideCreator = null;
                    contract.CreatorParameters.Clear();
                    contract.DefaultCreator = constructor != null
                        ? () => constructor.Invoke(null)
                        : (Func<object>)(() => System.Runtime.Serialization.FormatterServices.GetUninitializedObject(objectType));
                    contract.DefaultCreatorNonPublic = false;
                }
                return contract;
            }

            // (A save is read into collections made by their default constructor (ObjectCreationHandling.Replace): a field
            // whose initialiser gave its sorted or hashed collection a comparer (StringComparer.Ordinal, OrdinalIgnoreCase) lost it on
            // every load. Those fields' collections are made again with the comparer the new object's own field has.)
            private static readonly Type[] ComparerCollections = { typeof(SortedDictionary<,>), typeof(SortedSet<>), typeof(SortedList<,>), typeof(HashSet<>), typeof(Dictionary<,>) };

            private static bool KeepsComparer(Type type) => type.IsGenericType && Array.IndexOf(ComparerCollections, type.GetGenericTypeDefinition()) >= 0;

            private sealed class ComparerKeeper : IValueProvider
            {
                private readonly FieldInfo _field;
                private readonly ReflectionValueProvider _inner;
                private readonly PropertyInfo _comparer;
                private readonly ConstructorInfo _make;

                public ComparerKeeper(FieldInfo field)
                {
                    _field = field;
                    _inner = new ReflectionValueProvider(field);
                    Type type = field.FieldType;
                    _comparer = type.GetProperty("Comparer");
                    // (The constructor taking the read collection and a comparer: (IDictionary<K, V>, comparer) for the dictionaries,
                    // (IEnumerable<T>, comparer) for the sets.)
                    Type[] arguments = type.GetGenericArguments();
                    Type source = arguments.Length == 2 ? typeof(IDictionary<,>).MakeGenericType(arguments) : typeof(IEnumerable<>).MakeGenericType(arguments);
                    if (_comparer != null)
                        _make = type.GetConstructor(new[] { source, _comparer.PropertyType });
                }

                public object GetValue(object target) => _inner.GetValue(target);

                public void SetValue(object target, object value)
                {
                    if (value != null && _make != null && value.GetType() == _field.FieldType
                        && _field.GetValue(target) is object made && _comparer.GetValue(made, null) is object comparer
                        && !Equals(comparer, _comparer.GetValue(value, null)))
                    {
                        // (Keys that only the comparer makes the same, from a save written while it was lost: a dictionary kept as read
                        // (its constructor throws); a set merges them silently, harmless for HullNamesGiven, whose keys are lower case.)
                        try
                        {
                            value = _make.Invoke(new[] { value, comparer });
                        }
                        catch (TargetInvocationException)
                        {
                        }
                    }
                    _inner.SetValue(target, value);
                }
            }
        }
    }
}
