using System;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // The simulation and the connection writer can serialize concurrently. Keep
    // the two contracts separate and lend each workspace to just one call.
    internal sealed class MapJson
    {
        [ThreadStatic] private static MapJson _normal;
        [ThreadStatic] private static MapJson _unit;
        private const int MaxCapacity = 128 * 1024;
        private readonly StringBuilder _buffer = new StringBuilder(4096);
        private readonly JsonSerializer _serializer = MapTransport.Serializer();

        private MapJson(IContractResolver contract)
        {
            if (contract != null) _serializer.ContractResolver = contract;
        }

        internal static string Pack(object value, string previous = null, IContractResolver contract = null)
        {
            ref MapJson slot = ref (contract == null ? ref _normal : ref _unit);
            var work = slot;
            if (work == null || contract != null && work._serializer.ContractResolver != contract)
                work = new MapJson(contract);
            slot = null; // Reentrant serialization gets an independent writer.
            var buffer = work._buffer;
            using var writer = new StringWriter(buffer, CultureInfo.InvariantCulture);
            work._serializer.Serialize(writer, value);
            string result = previous != null && buffer.Equals(previous.AsSpan()) ? previous : buffer.ToString();
            // A failed write never returns its serializer to the pool.
            if (buffer.Capacity <= MaxCapacity)
            {
                buffer.Clear();
                slot = work;
            }
            return result;
        }
    }
}
