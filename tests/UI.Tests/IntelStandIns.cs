using Noesis;

// ((Rework P8, package U) The INTELLIGENCE window's view model compiled here (UI.Tests.csproj) for the screens' tests: what it reads of
// the game's window host, pictures and the theatre's chart texture, stood in. The window sized as at 1080p and 100 %; no unit profile, no flag (the game's pictures need its
// resource loader); a drawn path parsed as CommanderCardViewModel.Parsed does (that view model itself needs the game's command screens).
namespace DynamicCampaignMod.UI.Kit
{
    internal static class WindowService
    {
        // (A test sets the room it lays the window out in: the host's width, the content's height.)
        public static float Width = 1920f, ContentHeight = 900f;
        public static (float Width, float Height) HostSize() => (Width, 1080f);
        public static float ContentMaxHeight() => ContentHeight;
    }

    internal static class UiScale
    {
        public static double Factor => 1;
    }

    internal static class UnitImages
    {
        public static TextureSource Profile(string unitIni) => null;
        public static TextureSource Portrait(string file) => null;
        public static TextureSource Flag(string nation) => null;
    }

    // (The game's unit reference window and its message paper: not here.)
    internal static class UnitReference
    {
        public static bool Open(string iniRef) => false;
        public static bool Available(string iniRef) => false;
    }

    internal static class PaperArt
    {
        public static TextureSource Picture() => null;
    }
}

namespace DynamicCampaignMod.Game.Session
{
    internal static class GameAlerts
    {
        public static readonly System.Collections.Generic.List<string> Raised = new System.Collections.Generic.List<string>();
        public static void Raise(string text) => Raised.Add(text);
    }
}

namespace DynamicCampaignMod.UI.Intel
{
    // (The theatre's chart is a texture painted by the game's engine: none here, so the tracks and rings are not drawn.)
    internal static class IntelChart
    {
        public const int Width = 960;
        public static int Height => 0;
        public static TextureSource Of(Core.Sim.CampaignSim sim) => null;
        public static (double X, double Y) Place(Core.Data.GeoBounds bounds, Core.Geo.GeoPoint p) => (0, 0);
        public static Geometry Line(Core.Data.GeoBounds bounds, System.Collections.Generic.IList<Core.Geo.GeoPoint> points, double dx = 0, double dy = 0, double scale = 1) => null;
        public static Geometry Band(Core.Data.GeoBounds bounds, System.Collections.Generic.IList<Core.Geo.GeoPoint> left, System.Collections.Generic.IList<Core.Geo.GeoPoint> right) => null;
    }

    // ((1.0.1 sat-globe) The satellites' globe texture: the game's (a Unity texture), not here; the projection and the paths over it are Core's.)
    internal static class IntelGlobe
    {
        public static TextureSource Of(Core.Sim.CampaignSim sim) => null;
        public static bool Waiting => false;
    }
}
