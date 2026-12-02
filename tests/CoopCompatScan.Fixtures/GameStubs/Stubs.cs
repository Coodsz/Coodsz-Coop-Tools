// Stand ins for game, MCM and save system types, named like the real ones in Bannerlord 1.5.7. Bodies are empty: only
// the names and signatures matter to the scanner.
#pragma warning disable CS1591

namespace TaleWorlds.Library
{
    public abstract class ViewModel { }

    public class InquiryData
    {
        public InquiryData(string title, string text, System.Action affirmative) { }
    }

    public static class InformationManager
    {
        public static void ShowInquiry(InquiryData data) { }
    }
}

namespace TaleWorlds.InputSystem
{
    public static class Input
    {
        public static bool IsKeyPressed(int key) => false;
    }
}

namespace TaleWorlds.MountAndBlade
{
    public abstract class MBSubModuleBase
    {
        protected virtual void OnSubModuleLoad() { }

        protected virtual void OnGameStart(object game, object gameStarter) { }

        protected virtual void OnApplicationTick(float dt) { }
    }

    public class Module
    {
        public void OnApplicationTick(float dt) { }
    }

    public abstract class MissionBehavior
    {
        public virtual void OnMissionTick(float dt) { }
    }

    public class Mission
    {
        public static Mission Current;

        public bool ForceNoFriendlyFire;
    }

    public class MissionScoreboardComponent
    {
        public void ChangeTeamScore(int side, int score) { }
    }

    public class MissionMultiplayerSiege
    {
        private readonly MissionScoreboardComponent _scoreboard = new MissionScoreboardComponent();

        // Named like a read, but it changes the score.
        public int GetWinnerTeam()
        {
            _scoreboard.ChangeTeamScore(0, 1);
            return 0;
        }
    }

    public class Agent
    {
        public void SetMaximumSpeedLimit(float limit, bool isMultiplier) { }

        public float GetMaximumSpeedLimit() => 0f;
    }
}

namespace MonoMod.RuntimeDetour
{
    // Stands in for MonoMod's Hook: only the name matters to the scanner.
    public class Hook
    {
        public Hook(System.Reflection.MethodBase from, System.Reflection.MethodInfo to) { }
    }
}

namespace TaleWorlds.Core
{
    public static class MBRandom
    {
        // These advance Game.Current.RandomGenerator, which the save holds (getters too, like the real ones).
        public static int RandomInt(int max) => 0;

        public static float RandomFloat => 0f;

        public static float RandomFloatNormal => RandomFloat;

        // Uses its own generator; no game state.
        public static float NondeterministicRandomFloat => 0f;
    }

    public static class Extensions
    {
        // Reorders the list it is given with the campaign's random generator.
        public static void Shuffle<T>(this System.Collections.Generic.IList<T> list) { }

        // Picks with the campaign's random generator, despite the read style name.
        public static T GetRandomElement<T>(this System.Collections.Generic.IReadOnlyList<T> list) => default;

        // Stateless.
        public static bool IsEmpty<T>(this System.Collections.Generic.IEnumerable<T> items) => true;
    }

    public static class MBInformationManager
    {
        public static void AddQuickInformation(object message) { }
    }

    public class GameTexts
    {
        public static void SetVariable(string tag, int value) { }
    }

    public class Game
    {
        public static Game Current => null;

        public object PlayerTroop { get; set; }
    }

    public abstract class GameModel { }

    public class ItemObject { }

    public class ItemModifier { }
}

namespace TaleWorlds.ObjectSystem
{
    public class MBObjectManager
    {
        public static MBObjectManager Instance => null;

        public T RegisterObject<T>(T obj) => obj;

        public T CreateObject<T>(string id) => default;

        public void UnregisterObject(object obj) { }
    }
}

namespace TaleWorlds.SaveSystem
{
    public abstract class SaveableTypeDefiner { }

    public static class SaveManager
    {
        public static bool Save(object game) => true;
    }
}

namespace TaleWorlds.CampaignSystem
{
    public interface IDataStore
    {
        bool SyncData<T>(string key, ref T data);
    }

    public abstract class CampaignBehaviorBase
    {
        public abstract void RegisterEvents();

        public abstract void SyncData(IDataStore dataStore);
    }

    public class Hero
    {
        static Hero() { }

        public static Hero MainHero => null;

        public int Gold { get; set; }

        public void ChangeHeroGold(int amount) { }

        public void Heal(int healAmount, bool addXp = false) { }

        public int GetSkillValue(object skill) => 0;
    }

    public class SkillEffect { }

    public class Clan
    {
        public static Clan PlayerClan => null;
    }

    public class Campaign
    {
        public static Campaign Current => null;

        public float SpeedUpMultiplier { get; set; }

        public class Nested
        {
            public void Tick() { }
        }
    }

    public delegate void ConsequenceDelegate();

    public class CampaignGameStarter
    {
        public void AddPlayerLine(string id, string input, string output, string text, ConsequenceDelegate consequence) { }
    }
}

namespace TaleWorlds.CampaignSystem.Party
{
    public class MobileParty
    {
        private float _position;

        // Like the real one in 1.5.7: named like a check, but it moves the party.
        public void CheckPositionsForMapChangeAndUpdateIfNeeded() => _position = 1f;

        // Named like a read, but its body writes: only the body check catches it.
        public float GetPosition()
        {
            _position += 0.1f;
            return _position;
        }
    }
}

namespace TaleWorlds.CampaignSystem.Actions
{
    public static class GiveGoldAction
    {
        public static void ApplyBetweenCharacters(Hero giver, Hero receiver, int amount) { }
    }
}

namespace TaleWorlds.CampaignSystem.Settlements
{
    public class Settlement { }
}

namespace TaleWorlds.CampaignSystem.Election
{
    public abstract class KingdomDecision { }
}

namespace TaleWorlds.CampaignSystem.GameComponents
{
    public class DefaultPartySpeedCalculatingModel : TaleWorlds.Core.GameModel
    {
        public virtual float CalculateSpeed(object party) => 1f;

        private float CalculateBaseSpeedForParty(object party) => 1f;
    }
}

namespace TaleWorlds.CampaignSystem.ViewModelCollection
{
    public class PartyVM : TaleWorlds.Library.ViewModel
    {
        public void RefreshValues() { }
    }
}

namespace MCM.Abstractions.Base.Global
{
    public abstract class AttributeGlobalSettings<T> { }
}
