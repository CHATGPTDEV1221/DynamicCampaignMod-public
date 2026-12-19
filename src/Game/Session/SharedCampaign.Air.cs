using System;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;
using UnityEngine;

namespace DynamicCampaignMod.Game.Session
{
    internal sealed partial class SharedCampaign
    {
        private Vector2 _stationsScroll;

        // Port administration stays on the host. Let the guest put any available
        // group to sea without editing the local projection or opening the shipyard.
        private void SharedStations(MapFrame frame)
        {
            var sim = CampaignSession.Sim;
            if (sim == null || frame.Air == null) return;
            _stationsScroll = GUILayout.BeginScrollView(_stationsScroll, GUILayout.Height(160));
            GUILayout.Label("Groups in port");
            foreach (var unit in frame.Units)
            {
                if (unit.Port == null || !unit.Controllable) continue;
                TaskForce group = sim.State.TaskForces.Find(g => g.Id == unit.Id);
                if (group == null || group.AtSea) continue;
                string action = group.SailWhenCalm ? "Cancel sortie" : "Sortie";
                if (Button($"{action}   /   {group.Name} #{unit.Id}   ·   {sim.State.Base(unit.Port)?.name}"))
                    _notice = sim.Forward(group.SailWhenCalm ? "cancel-sortie" : "sortie", unit.Id) ?? "Sent to host.";
            }
            GUILayout.Label("Airfield reserves");
            foreach (var field in frame.Air.Fields)
            {
                int percent = (int)Math.Round(field.Value * 100);
                string name = $"{sim.State.Base(field.Key)?.name} ({field.Key})";
                GUILayout.BeginHorizontal();
                if (Button($"−5%   {name}")) sim.Forward("air-reserve", type: field.Key, count: Math.Max(0, percent - 5));
                GUILayout.Label($"{percent}%");
                if (Button($"+5%   {name}")) sim.Forward("air-reserve", type: field.Key, count: Math.Min(100, percent + 5));
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();
        }
    }
}
