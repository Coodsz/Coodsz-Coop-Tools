using TaleWorlds.CampaignSystem.Actions;

namespace FixtureHelpers
{
    /// <summary>A helper in its own DLL that a fixture view model calls, so the write sits one DLL away from the click.</summary>
    public static class Bank
    {
        public static void Pay(int amount) => GiveGoldAction.ApplyBetweenCharacters(null, null, amount);
    }
}
