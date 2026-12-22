using System;
using System.Collections;
using System.IO;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.Multiplayer
{
    internal static class MapValidation
    {
        internal static bool Finite(double value) => !double.IsInfinity(value) && !double.IsNaN(value);

        // Only used on newly decoded panel DTOs. Every collection is supplied by
        // the host, including empty ones. Do not inspect live simulation objects.
        internal static void Collections<T>(T value)
        {
            if (value == null) throw new InvalidDataException("Missing section.");
            int count = 0;
            foreach (var property in typeof(T).GetProperties())
            {
                if (!typeof(ICollection).IsAssignableFrom(property.PropertyType)) continue;
                if (!(property.GetValue(value) is ICollection items) || (count += items.Count) > 100000)
                    throw new InvalidDataException("Invalid panel collection.");
                if (items is IList list && property.Name != "Pages")
                    foreach (object item in list)
                        if (item == null) throw new InvalidDataException("Missing panel item.");
            }
        }

        internal static void Layers(CampaignSim display, MapLayers layers)
        {
            if (layers == null || layers.Routes == null || layers.Segments == null || layers.Crosses == null ||
                layers.Owners == null || layers.Markers == null || layers.Hour < 0 || layers.Hour > DateTime.MaxValue.Ticks)
                throw new InvalidDataException("Invalid map layers.");
            foreach (var route in layers.Routes)
                if (route == null || route.From == null || route.To == null) throw new InvalidDataException("Invalid route.");
            foreach (var segment in layers.Segments)
                if (segment == null || segment.Id == null || segment.Causes == null || !Finite(segment.Target) ||
                    !Finite(segment.Quality)) throw new InvalidDataException("Invalid lane.");
            if (!display.Fronts.On) return;
            int cells = display.Fronts.Map.Cells.Count;
            foreach (var index in layers.Owners.Keys)
                if (index < 0 || index >= cells) throw new InvalidDataException("Invalid land cell.");
            foreach (var marker in layers.Markers)
                if (marker == null || marker.Cell < 0 || marker.Cell >= cells ||
                    marker.Side == display.State.PlayerSideId && marker.Id == null ||
                    !(marker.Lat >= -90 && marker.Lat <= 90 && marker.Lon >= -540 && marker.Lon <= 540))
                    throw new InvalidDataException("Invalid formation.");
        }
    }
}
