using Fixtures.SplitHooks;
using HarmonyLib;

namespace Fixtures.Bootstrap
{
    /// <summary>Primes the shared hook once at start up; Harmony then runs it on every tick.</summary>
    public class BootstrapModule : TaleWorlds.MountAndBlade.MBSubModuleBase
    {
        protected override void OnGameStart(object game, object gameStarter) => Hooks.Hook();
    }

    public static class Patcher
    {
        public static void Apply(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(TaleWorlds.MountAndBlade.Module), nameof(TaleWorlds.MountAndBlade.Module.OnApplicationTick)),
                postfix: new HarmonyMethod(typeof(Hooks), nameof(Hooks.Hook)));
    }
}
