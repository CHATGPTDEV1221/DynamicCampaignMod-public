// ((0.26, auto-resolve test menu) The benchmark definitions and their shared scoring moved into the mod (src/Core/Sim/Benchmarks): every
// test file sees them as before.)
global using DynamicCampaignMod.Core.Sim.Benchmarking;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

// A minimal test runner: every public static void method of a class ending in "Tests" is a test.
// Exits non-zero if any test fails.
// The tests run in the invariant culture, as the game does (it sets it for its own threads): the mod runs nowhere else.
// CULTURE=de-DE (any culture) runs them in that one instead, to find what depends on it (0.22: a data path that does is a
// bug whatever the game sets).
internal static class TestRunner
{
    private static int Main(string[] args)
    {
        string culture = Environment.GetEnvironmentVariable("CULTURE");
        var running = string.IsNullOrEmpty(culture) ? System.Globalization.CultureInfo.InvariantCulture : new System.Globalization.CultureInfo(culture);
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.CurrentCulture = running;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.CurrentUICulture = running;
        // ((The Career rules) Off here: the Career tests from before them put their orders where their worlds put the enemy
        // and promote at the threshold. The rules' own tests (CareerRulesTests) turn each on for themselves.
        DynamicCampaignMod.Core.Sim.Admiralty.AreaRule = false;
        // ((1.0.1 package 7, "a third of the missions") Off here too: the older tests' scenes fly on every day; AirPaceTests turn it on.)
        DynamicCampaignMod.Core.AI.AirPace.Enabled = false;
        DynamicCampaignMod.Core.Sim.Promotions.TimeInGrade = false;
        // (0.26, auto-resolve step 2) "--benchmarks [id ...]": the auto-resolve benchmark scoreboard (Benchmarks/BenchmarkRunner), not
        // the tests. A plain run never scores them: no class of theirs ends in "Tests".
        if (args.FirstOrDefault() == "--benchmarks")
            return BenchmarkRunner.Run(args.Skip(1));
        if (args.FirstOrDefault() == "--multiplayer-soak")
            return args.Length == 1 || args.Length == 2 && args[1] == "--quick" ? MultiplayerSoak.Run(args.Length == 2) : 2;
        if (args.FirstOrDefault() == "--map-reader")
            return args.Length == 2 && int.TryParse(args[1], out int readerPort) && readerPort > 0 && readerPort <= 65535
                ? MultiplayerSoak.Read(readerPort) : 2;
        if (args.FirstOrDefault() == "--multiplayer-peer")
            return args.Length == 2 && int.TryParse(args[1], out int port) && port > 0 && port <= 65535
                ? MultiplayerPeer.Run(port) : 2;
        string filter = args.FirstOrDefault();
        var tests = typeof(TestRunner).Assembly.GetTypes()
            .Where(t => t.Name.EndsWith("Tests"))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.ReturnType == typeof(void) && m.GetParameters().Length == 0)
                .Select(m => (Name: $"{t.Name}.{m.Name}", Method: m)))
            .Where(t => filter == null || t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Name)
            .ToList();

        int failed = 0;
        foreach (var (name, method) in tests)
        {
            try
            {
                // ((Rework F4) Every test starts with commanders drawn without traits (TestWorld.NewSim's commanderTraits turns them on).)
                DynamicCampaignMod.Core.Sim.Commanders.DrawTraits = false;
                method.Invoke(null, null);
                Console.WriteLine($"  pass  {name}");
            }
            catch (TargetInvocationException e)
            {
                failed++;
                // (TRACE set: with where it failed.)
                Console.WriteLine($"  FAIL  {name}: {e.InnerException?.Message}"
                                  + (Environment.GetEnvironmentVariable("TRACE") != null ? Environment.NewLine + e.InnerException?.StackTrace : ""));
            }
        }
        Console.WriteLine($"{tests.Count - failed}/{tests.Count} passed");
        return failed == 0 ? 0 : 1;
    }
}
