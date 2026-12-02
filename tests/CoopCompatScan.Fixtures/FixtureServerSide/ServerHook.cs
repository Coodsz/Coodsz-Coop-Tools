using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.ObjectSystem;

namespace Fixtures.SideHook
{
    // The server build: start up primes the hook once, but Harmony runs it on every tick, and it registers a definition.
    public class SideModule : TaleWorlds.MountAndBlade.MBSubModuleBase
    {
        protected override void OnGameStart(object game, object gameStarter) => Patcher.Hook();
    }

    public static class Patcher
    {
        public static void Apply(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(TaleWorlds.MountAndBlade.Module), nameof(TaleWorlds.MountAndBlade.Module.OnApplicationTick)),
                postfix: new HarmonyMethod(typeof(Patcher), nameof(Hook)));

        public static void Hook() => MBObjectManager.Instance.RegisterObject((SkillEffect)null);
    }
}
