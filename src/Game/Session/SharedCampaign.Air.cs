using System;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using UnityEngine;

namespace DynamicCampaignMod.Game.Session
{
    internal sealed partial class SharedCampaign
    {
        private bool _showAir;
        private string _airLabel = "None";
        private Vector2 _airScroll;
        private void HostAir()
        {
            GUILayout.Label("Air assignment   /   " + _airLabel);
            if (Button("Return air command to host"))
            {
                _host.AssignAir();
                _airLabel = "None";
            }
            _airScroll = GUILayout.BeginScrollView(_airScroll, GUILayout.Height(220));
            foreach (var flight in _world.State.Flights)
                if (_host.CanDelegate(flight) && !_host.Reserved(flight.Id) &&
                    Button("Assign flight   /   " + flight.Name + "   ·   " + flight.Id))
                    _host.GrantFlight(flight);
            var group = _world.State.Mover(_host.Assigned) as Core.State.TaskForce;
            if (group != null)
                foreach (var hull in _world.Deck.Carriers(group))
                    if (Button("Flight deck   /   " + hull.Name) && _host.AssignAir(deck: hull.Id))
                        _airLabel = hull.Name;
            foreach (var field in _world.State.Definition.bases)
            {
                if (!AirCommand.FieldAllowed(_world.State, field.id)) continue;
                bool listed = false;
                foreach (var sq in _world.State.Squadrons)
                {
                    if (sq.BaseId != field.id || sq.AirliftOf != null || sq.SideId != _world.State.PlayerSideId) continue;
                    if (!listed && Button(field.name + "   /   all squadrons") && _host.AssignAir(field.id))
                        _airLabel = field.name;
                    listed = true;
                    if (Button("     " + sq.Name + "   ·   " + sq.Id) && _host.AssignAir(field.id, sq.Id))
                        _airLabel = sq.Name;
                }
            }
            GUILayout.EndScrollView();
            GUILayout.Label("Assign a carrier group under Fleet first to share its deck.");
        }

    }
}
