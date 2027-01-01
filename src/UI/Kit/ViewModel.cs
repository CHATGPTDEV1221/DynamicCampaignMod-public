using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using SeaPower;

namespace DynamicCampaignMod.UI.Kit
{
    // Bindable data. Public, because Noesis binds by reflection on public members.
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            OnChanged(name);
            return true;
        }

        protected void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    // Base for the views' data.
    public abstract class ViewModel : Observable
    {
        // Re-read the campaign state; called a few times a second while the view is open.
        public abstract void Refresh();

        // Shared panels use the same bindings on both seats. A guest may inspect and
        // navigate them, but a local command must never modify its copy of the campaign.
        private protected static ICommand HostCommand(Core.Sim.CampaignSim sim, string what, Action action) =>
            sim.GuestView ? Unavailable.Instance : Command(what, action);

        private protected static ICommand SoloCommand(Core.Sim.CampaignSim sim, string what, Action action) =>
            sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(sim) ? Unavailable.Instance : Command(what, action);

        private sealed class Unavailable : ICommand
        {
            public static readonly Unavailable Instance = new Unavailable();
            public bool CanExecute(object parameter) => false;
            public void Execute(object parameter) { }
            public event EventHandler CanExecuteChanged { add { } remove { } }
        }

        // A command that logs instead of letting an exception escape into Noesis.
        protected static ICommand Command(string what, Action action) => new DelegateCommand(_ =>
        {
            Game.Session.Watchdog.Enter(what);
            try
            {
                action();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{what}: {e}");
            }
            finally
            {
                Game.Session.Watchdog.Leave();
            }
        });
    }

    // A button in a list row.
    public sealed class RowCommand
    {
        public string Label { get; }
        public ICommand Command { get; }
        // What it does (0.22: the bottom bar's MISSION and RTB had none).
        public string ToolTip { get; }
        // (0.24.1, B1) False: the button is greyed, its tooltip says why (a launch from a field whose runway is out).
        public bool Enabled { get; }

        public RowCommand(string label, ICommand command, string toolTip = null, bool enabled = true)
        {
            Label = label;
            Command = command;
            ToolTip = toolTip;
            Enabled = enabled;
        }
    }
}
