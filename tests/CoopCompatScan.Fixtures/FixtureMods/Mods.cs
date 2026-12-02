// One fake mod per namespace. CoopCompatScanAnalyzerTests scans each namespace on its own and checks the verdict.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;
using TaleWorlds.SaveSystem;

namespace Fixtures.UiOnly
{
    // Reads the player's own hero on their own PC: fine.
    public class GoldVM : ViewModel
    {
        public int Gold => Hero.MainHero.Gold;
    }
}

namespace Fixtures.UiHelpers
{
    // A private random number, a notice and a text variable from a button: none of these change game state.
    public class LuckVM : ViewModel
    {
        public void ExecuteRoll()
        {
            GameTexts.SetVariable("ROLL", (int)(MBRandom.NondeterministicRandomFloat * 6));
            MBInformationManager.AddQuickInformation(null);
        }
    }
}

namespace Fixtures.CampaignRandom
{
    // MBRandom (RandomInt, the RandomFloat getters) and Extensions' random helpers (Shuffle, GetRandomElement) advance
    // the campaign's saved random generator, so a button using them changes game state. IsEmpty is the stateless control.
    public class DiceVM : ViewModel
    {
        public int ExecuteRoll() => MBRandom.RandomInt(6);

        public float ExecuteFloat() => MBRandom.RandomFloat;

        public float ExecuteNormal() => MBRandom.RandomFloatNormal;

        public void ExecuteShuffle(List<Hero> heroes) => heroes.Shuffle();

        public Hero ExecutePick(List<Hero> heroes) => heroes.GetRandomElement();

        public bool HasNone(List<Hero> heroes) => heroes.IsEmpty();
    }
}

namespace Fixtures.Settings
{
    public class Settings : MCM.Abstractions.Base.Global.AttributeGlobalSettings<Settings>
    {
        public int Bonus { get; set; }
    }
}

namespace Fixtures.Saved
{
    public class SavedBehavior : CampaignBehaviorBase
    {
        private int _days;

        public override void RegisterEvents() { }

        public override void SyncData(IDataStore dataStore) => dataStore.SyncData("days", ref _days);
    }
}

namespace Fixtures.UiHelperWrite
{
    // A button that reaches a gold transfer through a helper: the write runs on the player's PC.
    public class ShopVM : ViewModel
    {
        public void ExecuteBuy() => Payments.Pay(10);
    }

    public static class Payments
    {
        public static void Pay(int amount) => GiveGoldAction.ApplyBetweenCharacters(Hero.MainHero, null, amount);
    }
}

namespace Fixtures.DialogLambda
{
    public class DialogBehavior
    {
        public void AddDialogs(CampaignGameStarter starter) =>
            starter.AddPlayerLine("id", "start", "close", "Take this", () => Hero.MainHero.ChangeHeroGold(5));
    }
}

namespace Fixtures.InquiryCallback
{
    public class Popup
    {
        public void Ask() => InformationManager.ShowInquiry(new InquiryData("Pay?", "Pay 10 gold", OnYes));

        private void OnYes() => Reward.Give();
    }

    public static class Reward
    {
        public static void Give() => GiveGoldAction.ApplyBetweenCharacters(null, Hero.MainHero, 10);
    }
}

namespace Fixtures.Hotkey
{
    public class HotkeyTick
    {
        public void OnTick()
        {
            if (Input.IsKeyPressed(42)) Hero.MainHero.ChangeHeroGold(100);
        }
    }
}

namespace Fixtures.InterfaceCall
{
    public interface IPayer
    {
        void Pay();
    }

    public class Payer : IPayer
    {
        public void Pay() => GiveGoldAction.ApplyBetweenCharacters(null, null, 1);
    }

    public class PayVM : ViewModel
    {
        private readonly IPayer _payer = new Payer();

        public void ExecutePay() => _payer.Pay();
    }
}

namespace Fixtures.ServerMainHero
{
    // On a dedicated server Hero.MainHero is the idle host, so this behaviour pays the wrong hero.
    public class DailyBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents() { }

        public override void SyncData(IDataStore dataStore) { }

        public void OnDailyTick()
        {
            var hero = Hero.MainHero;
        }
    }
}

namespace Fixtures.Runtime
{
    public static class Builder
    {
        public static Settlement Build() => new Settlement();
    }
}

namespace Fixtures.RegisterItem
{
    public static class Smith
    {
        public static ItemObject Make() => MBObjectManager.Instance.RegisterObject(new ItemObject());
    }
}

namespace Fixtures.RegisterDefinition
{
    // Skill effects are definitions every PC registers the same way while the module loads.
    public class DefinitionsModule : TaleWorlds.MountAndBlade.MBSubModuleBase
    {
        protected override void OnSubModuleLoad() => Definitions.Register(null);
    }

    public static class Definitions
    {
        public static void Register(SkillEffect effect) => MBObjectManager.Instance.RegisterObject(effect);
    }
}

namespace Fixtures.DefinitionOnTick
{
    // The same registration from a daily tick can differ between host and players, so it is a runtime object.
    public class TickBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents() { }

        public override void SyncData(IDataStore dataStore) { }

        public void OnDailyTick(SkillEffect effect) => MBObjectManager.Instance.RegisterObject(effect);
    }
}

namespace Fixtures.ReadNamedBodyWrite
{
    public class PositionVM : ViewModel
    {
        public float Position(TaleWorlds.CampaignSystem.Party.MobileParty party) => party.GetPosition();
    }
}

namespace Fixtures.MixedDelegates
{
    // One method hands a dialog callback to the game and a daily tick handler to an event: the tick's MainHero read
    // runs on the server, so it must be flagged.
    public static class Events
    {
        public static void OnDaily(Action handler) { }
    }

    public class MixedBehavior
    {
        public void Register(CampaignGameStarter starter)
        {
            starter.AddPlayerLine("id", "start", "close", "Hi", () => { });
            Events.OnDaily(OnDailyTick);
        }

        private static void OnDailyTick()
        {
            var hero = Hero.MainHero;
        }
    }
}

namespace Fixtures.ProviderList
{
    // Harmony tries the list provider first, so the marked single provider (a UI method) is never used.
    [HarmonyPatch]
    public static class ListWins
    {
        public static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Hero), nameof(Hero.ChangeHeroGold));
        }

        [HarmonyTargetMethod]
        public static MethodBase TargetMethod() =>
            AccessTools.Method(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.PartyVM), "RefreshValues");

        public static void Postfix() { }
    }
}

namespace Fixtures.RegisterExisting
{
    // Registers an item it was handed (no "new" here), so only the registration shows it.
    public static class Smith
    {
        public static void Register(ItemObject item) => MBObjectManager.Instance.RegisterObject(item);
    }
}

namespace Fixtures.CreateModifier
{
    // CreateObject builds and registers the object; ItemModifier is not a start up definition.
    public static class Modifiers
    {
        public static ItemModifier Make() => MBObjectManager.Instance.CreateObject<ItemModifier>("legendary");
    }
}

namespace Fixtures.UnnamedWrite
{
    // Hero.Heal changes hit points but doesn't start with Set, Add or Change.
    public class HealVM : ViewModel
    {
        public void ExecuteHeal() => Hero.MainHero.Heal(10);

        public int Skill => Hero.MainHero.GetSkillValue(null);
    }
}

namespace Fixtures.SharedMainHero
{
    // The same helper runs from a button and from a daily tick on the server.
    public class StatusVM : ViewModel
    {
        public void ExecuteRefresh() => Shared.Current();
    }

    public class DailyBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents() { }

        public override void SyncData(IDataStore dataStore) { }

        public void OnDailyTick() => Shared.Current();
    }

    public static class Shared
    {
        public static Hero Current() => Hero.MainHero;
    }
}

namespace Fixtures.CrossDll
{
    public class BankVM : ViewModel
    {
        public void ExecuteDeposit() => FixtureHelpers.Bank.Pay(5);
    }
}

namespace Fixtures.ManualFromField
{
    // A constant lookup elsewhere in the method must not be mistaken for the patch target, which comes from a field.
    public static class Patcher
    {
        public static MethodBase Target;

        public static void Apply(Harmony harmony)
        {
            var unrelated = AccessTools.Method(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.PartyVM), "RefreshValues");
            harmony.Patch(Target, postfix: new HarmonyMethod(typeof(Patcher), nameof(After)));
        }

        public static void After() { }
    }
}

namespace Fixtures.ProviderMixed
{
    // One constant return must not hide a second, data driven one.
    [HarmonyPatch]
    public static class Either
    {
        public static bool UseOther;
        public static MethodBase Other;

        public static MethodBase TargetMethod() =>
            UseOther ? Other : AccessTools.Method(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.PartyVM), "RefreshValues");

        public static void Postfix() { }
    }
}

namespace Fixtures.ClassAndSibling
{
    // Harmony merges the class target into each method on its own: the prefix still patches Hero.ChangeHeroGold.
    [HarmonyPatch(typeof(Hero), nameof(Hero.ChangeHeroGold))]
    public static class Mixed
    {
        public static bool Prefix() => true;

        [HarmonyPatch(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.PartyVM), "RefreshValues")]
        [HarmonyPostfix]
        public static void AfterRefresh() { }
    }
}

namespace Fixtures.ManualRoles
{
    public static class Patcher
    {
        public static void Apply(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(Hero), nameof(Hero.ChangeHeroGold)),
                prefix: new HarmonyMethod(typeof(Patcher), nameof(Block)));
            harmony.Patch(AccessTools.Method(typeof(SaveManager), nameof(SaveManager.Save)),
                postfix: new HarmonyMethod(typeof(Patcher), nameof(Log)));
        }

        public static bool Block() => false;

        public static void Log() { }
    }
}

namespace Fixtures.NestedByName
{
    [HarmonyPatch("TaleWorlds.CampaignSystem.Campaign+Nested", "Tick")]
    public static class NestedTick
    {
        public static void Postfix() { }
    }
}

namespace Fixtures.EnumeratorTarget
{
    [HarmonyPatch(typeof(Hero), nameof(Hero.ChangeHeroGold), MethodType.Enumerator)]
    public static class Generated
    {
        public static void Postfix() { }
    }
}

namespace Fixtures.Decision
{
    public class TaxDecision : KingdomDecision { }
}

namespace Fixtures.Reflection
{
    public class HiddenVM : ViewModel
    {
        public void Execute(FieldInfo field, object target) => field.SetValue(target, 1);
    }
}

namespace Fixtures.CoopConflict
{
    [HarmonyPatch(typeof(Hero), nameof(Hero.ChangeHeroGold))]
    public static class GoldPrefix
    {
        public static bool Prefix() => false;
    }
}

namespace Fixtures.CoopOrder
{
    [HarmonyPatch(typeof(Hero), nameof(Hero.ChangeHeroGold))]
    public static class GoldPostfix
    {
        public static void Postfix() { }
    }
}

namespace Fixtures.SaveReplace
{
    [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.Save))]
    public static class SavePrefix
    {
        public static bool Prefix() => false;
    }
}

namespace Fixtures.SaveWatch
{
    [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.Save))]
    public static class SavePostfix
    {
        public static void Postfix() { }
    }
}

namespace Fixtures.SaveVoidPrefix
{
    // A void prefix runs first but can't stop the save.
    [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.Save))]
    public static class SaveLog
    {
        public static void Prefix() { }
    }
}

namespace Fixtures.ModelCache
{
    public class CachedSpeedModel : DefaultPartySpeedCalculatingModel
    {
        private readonly Dictionary<object, float> _cache = new();

        public override float CalculateSpeed(object party)
        {
            _cache[party] = 2f;
            return 2f;
        }
    }
}

namespace Fixtures.Native
{
    public static class Injector
    {
        [DllImport("limitless_native.dll")]
        public static extern int RaiseAgentLimit(int count);
    }
}

namespace Fixtures.WinApi
{
    public static class Window
    {
        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();
    }
}

namespace Fixtures.Dynamic
{
    [HarmonyPatch]
    public static class FromConfig
    {
        public static string Name = "ChangeHeroGold";

        public static MethodBase TargetMethod() => AccessTools.Method(typeof(Hero), Name);

        public static void Postfix() { }
    }
}

namespace Fixtures.TargetMethodConstant
{
    [HarmonyPatch]
    public static class FixedTarget
    {
        public static MethodBase TargetMethod() => AccessTools.Method(typeof(Hero), "ChangeHeroGold");

        public static void Postfix() { }
    }
}

namespace Fixtures.ManualPatch
{
    public static class Patcher
    {
        public static void Apply(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(Campaign), "set_SpeedUpMultiplier"), postfix: new HarmonyMethod(typeof(Patcher), nameof(After)));

        public static void After() { }
    }
}

namespace Fixtures.MemberKinds
{
    // Getter, setter and constructor targets, by attribute and by AccessTools.PropertyGetter.
    [HarmonyPatch(typeof(Hero), nameof(Hero.Gold), MethodType.Getter)]
    public static class GoldGetter
    {
        public static void Postfix() { }
    }

    [HarmonyPatch(typeof(Hero), nameof(Hero.Gold), MethodType.Setter)]
    public static class GoldSetter
    {
        public static void Postfix() { }
    }

    [HarmonyPatch(typeof(Hero), MethodType.Constructor)]
    public static class HeroCtor
    {
        public static void Postfix() { }
    }

    [HarmonyPatch]
    public static class SpeedGetter
    {
        public static MethodBase TargetMethod() => AccessTools.PropertyGetter(typeof(Campaign), nameof(Campaign.SpeedUpMultiplier));

        public static void Postfix() { }
    }
}

namespace Fixtures.Config
{
    public static class Settings
    {
        public static string Read() => System.IO.File.ReadAllText("config.json");
    }
}

namespace Fixtures.RuntimeCode
{
    public static class Emitter
    {
        public static object Build() => new System.Reflection.Emit.DynamicMethod("x", typeof(void), Type.EmptyTypes);
    }
}

namespace Fixtures.PatchesCoop
{
    // Patches Coop's own code (by name, so no Coop reference is needed).
    [HarmonyPatch("GameInterface.Services.Heroes.HeroInterface", "ResolveHero")]
    public static class CoopHook
    {
        public static void Postfix() { }
    }
}

namespace Fixtures.RefLocal
{
    // A ref call may change the local, so the constant first stored in it can't be trusted as the target.
    public static class Patcher
    {
        public static void Apply(Harmony harmony)
        {
            MethodBase target = AccessTools.Method(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.PartyVM), "RefreshValues");
            PickCampaignTarget(ref target);
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(Patcher), nameof(After)));
        }

        private static void PickCampaignTarget(ref MethodBase target) { }

        public static void After() { }
    }
}

namespace Fixtures.InheritedLookup
{
    // AccessTools.Method walks base types: this patches the game model's private method, not the mod class.
    public class FastSpeedModel : DefaultPartySpeedCalculatingModel { }

    [HarmonyPatch]
    public static class BaseSpeed
    {
        public static MethodBase TargetMethod() => AccessTools.Method(typeof(FastSpeedModel), "CalculateBaseSpeedForParty");

        public static void Postfix() { }
    }

    [HarmonyPatch]
    public static class StaticCtor
    {
        public static MethodBase TargetMethod() => AccessTools.Constructor(typeof(Hero), null, true);

        public static void Postfix() { }
    }
}

namespace Fixtures.ProviderAttribute
{
    // Harmony uses the [HarmonyTargetMethod] method, not the one merely named TargetMethod.
    [HarmonyPatch]
    public static class Chosen
    {
        [HarmonyTargetMethod]
        public static MethodBase Pick() => AccessTools.Method(typeof(Hero), nameof(Hero.ChangeHeroGold));

        public static MethodBase TargetMethod() =>
            AccessTools.Method(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.PartyVM), "RefreshValues");

        public static void Postfix() { }
    }
}

namespace Fixtures.ExplicitNormal
{
    // The method's own MethodType.Normal replaces the class Getter: the target is ChangeHeroGold, not get_ChangeHeroGold.
    [HarmonyPatch(typeof(Hero), nameof(Hero.Gold), MethodType.Getter)]
    public static class Mixed
    {
        [HarmonyPatch(nameof(Hero.ChangeHeroGold), MethodType.Normal)]
        public static void Postfix() { }
    }
}

namespace Fixtures.OverloadedPatch
{
    // Two methods named Pre: the scan can't tell which one Harmony takes, so it must not assume the harmless one.
    public static class Patcher
    {
        public static void Apply(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(SaveManager), nameof(SaveManager.Save)),
                prefix: new HarmonyMethod(typeof(Patcher), nameof(Pre)));

        public static bool Pre() => false;

        public static void Pre(int unused) { }
    }
}

namespace Fixtures.CheckNamedWrite
{
    public class MoveVM : ViewModel
    {
        public void ExecuteMove(TaleWorlds.CampaignSystem.Party.MobileParty party) => party.CheckPositionsForMapChangeAndUpdateIfNeeded();
    }
}

namespace Fixtures.DefinitionFromButton
{
    public class EffectVM : ViewModel
    {
        public void ExecuteAdd(SkillEffect effect) => MBObjectManager.Instance.RegisterObject(effect);
    }
}

namespace Fixtures.ViewModelCalledByServer
{
    // A view model helper the behaviour also calls from RegisterEvents, which runs on the server.
    public class TitleVM : ViewModel
    {
        public static Hero Owner() => Hero.MainHero;
    }

    public class TitleBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents() => TitleVM.Owner();

        public override void SyncData(IDataStore dataStore) { }
    }
}

namespace Fixtures.TickPrimedAtStart
{
    // OnGameStart calls the tick once, but the game still calls the tick every frame: its registration isn't start up only.
    public class PrimedModule : TaleWorlds.MountAndBlade.MBSubModuleBase
    {
        protected override void OnGameStart(object game, object gameStarter) => OnApplicationTick(0f);

        protected override void OnApplicationTick(float dt) => MBObjectManager.Instance.RegisterObject((SkillEffect)null);
    }
}

namespace Fixtures.ProcessorPatch
{
    // PatchProcessor applies a patch the scan can't read from arguments, so it must stay unresolved.
    public static class Patcher
    {
        public static void Apply(Harmony harmony) =>
            harmony.CreateProcessor(AccessTools.Method(typeof(Hero), nameof(Hero.ChangeHeroGold)))
                .AddPrefix(AccessTools.Method(typeof(Patcher), nameof(Block)))
                .Patch();

        public static bool Block() => false;
    }
}

namespace Fixtures.UnknownHook
{
    // The target is a known UI method, but the hook comes from a field: what it does is unknown.
    public static class Patcher
    {
        public static HarmonyMethod Hook;

        public static void Apply(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.PartyVM), "RefreshValues"),
                postfix: Hook);
    }
}

namespace Fixtures.Unregister
{
    public class CleanupBehavior : CampaignBehaviorBase
    {
        public override void RegisterEvents() { }

        public override void SyncData(IDataStore dataStore) { }

        public void OnDailyTick(ItemObject item) => MBObjectManager.Instance.UnregisterObject(item);
    }
}

namespace Fixtures.AgentSpeed
{
    public static class Slow
    {
        public static void Apply(TaleWorlds.MountAndBlade.Agent agent) => agent.SetMaximumSpeedLimit(0.5f, true);

        public static float Read(TaleWorlds.MountAndBlade.Agent agent) => agent.GetMaximumSpeedLimit();
    }
}

namespace Fixtures.LoopLocal
{
    // A local set inside a loop is set after a branch target, so its value isn't trusted.
    public static class Patcher
    {
        public static bool Again;

        public static void Apply(Harmony harmony)
        {
            Prepare();
            MethodBase target;
            do
            {
                target = AccessTools.Method(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.PartyVM), "RefreshValues");
            }
            while (Again);
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(Patcher), nameof(After)));
        }

        private static void Prepare() { }

        public static void After() { }
    }
}

namespace Fixtures.DeclaredOnSubclass
{
    // DeclaredMethod looks only on the named type, which doesn't declare it: Harmony finds nothing, so neither do we.
    public class QuickModel : DefaultPartySpeedCalculatingModel { }

    [HarmonyPatch]
    public static class Missing
    {
        public static MethodBase TargetMethod() => AccessTools.DeclaredMethod(typeof(QuickModel), "CalculateBaseSpeedForParty");

        public static void Postfix() { }
    }
}

namespace Fixtures.BaseCall
{
    // base.OnMissionTick() runs the game's own default for the hook, not a write of the mod's own.
    public class QuietLogic : TaleWorlds.MountAndBlade.MissionBehavior
    {
        public override void OnMissionTick(float dt) => base.OnMissionTick(dt);
    }
}

namespace Fixtures.MissionField
{
    public static class NoFriendlyFire
    {
        public static void Apply() => TaleWorlds.MountAndBlade.Mission.Current.ForceNoFriendlyFire = true;
    }
}

namespace Fixtures.GameSetter
{
    public static class Troop
    {
        public static void Apply(object troop) => Game.Current.PlayerTroop = troop;
    }
}

namespace Fixtures.ReadNamedBattleCall
{
    public static class Winner
    {
        public static int Read(TaleWorlds.MountAndBlade.MissionMultiplayerSiege siege) => siege.GetWinnerTeam();
    }
}

namespace Fixtures.HookPrimedAtStart
{
    // OnGameStart calls the postfix once, but Harmony runs it on every tick.
    public class PrimingModule : TaleWorlds.MountAndBlade.MBSubModuleBase
    {
        protected override void OnGameStart(object game, object gameStarter) => TickHook.Postfix();
    }

    [HarmonyPatch(typeof(TaleWorlds.MountAndBlade.Module), nameof(TaleWorlds.MountAndBlade.Module.OnApplicationTick))]
    public static class TickHook
    {
        public static void Postfix() => MBObjectManager.Instance.RegisterObject((SkillEffect)null);
    }
}

namespace Fixtures.MonoModHook
{
    public static class Detour
    {
        public static object Apply(MethodInfo replacement) =>
            new MonoMod.RuntimeDetour.Hook(AccessTools.Method(typeof(Hero), nameof(Hero.ChangeHeroGold)), replacement);
    }
}

namespace Fixtures.RewrittenHook
{
    // The hook is built from a known method, then its public field is pointed at a method the scan can't see.
    public static class Patcher
    {
        public static MethodInfo Other;

        public static void Apply(Harmony harmony)
        {
            var hook = new HarmonyMethod(typeof(Patcher), nameof(Known));
            hook.method = Other;
            harmony.Patch(AccessTools.Method(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.PartyVM), "RefreshValues"), postfix: hook);
        }

        public static void Known() { }
    }
}

namespace Fixtures.PriorityHook
{
    // Setting a hook's priority doesn't change which method runs, so the hook stays known.
    public static class Patcher
    {
        public static void Apply(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(TaleWorlds.CampaignSystem.ViewModelCollection.PartyVM), "RefreshValues"),
                postfix: new HarmonyMethod(typeof(Patcher), nameof(After)) { priority = Priority.First });

        public static void After() { }
    }
}

namespace Fixtures.SideHook
{
    // The client build of a hook that the server build (FixtureServerSide.dll) replaces with a tick registration.
    public class SideModule : TaleWorlds.MountAndBlade.MBSubModuleBase
    {
        protected override void OnGameStart(object game, object gameStarter) => Patcher.Hook();
    }

    public static class Patcher
    {
        public static void Apply(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(TaleWorlds.MountAndBlade.Module), nameof(TaleWorlds.MountAndBlade.Module.OnApplicationTick)),
                postfix: new HarmonyMethod(typeof(Patcher), nameof(Hook)));

        public static void Hook() { }
    }
}

namespace Fixtures.MethodGroup
{
    public static class Slow
    {
        public static void Apply(TaleWorlds.MountAndBlade.Agent agent)
        {
            Action<float, bool> set = agent.SetMaximumSpeedLimit;
            set(0.5f, true);
        }
    }
}

namespace HarmonyLib.BUTR.Extensions
{
    // Stands in for BUTR's shared helper source that many mods compile in: its reflection is not the mod's own.
    public static class AccessTools2
    {
        public static void SetField(FieldInfo field, object target, object value) => field.SetValue(target, value);
    }
}

namespace Fixtures.Thread
{
    public static class Background
    {
        public static void Start() => Task.Run(() => { });
    }
}
