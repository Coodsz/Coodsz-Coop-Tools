using TaleWorlds.CampaignSystem;
using TaleWorlds.ObjectSystem;

namespace Fixtures.SplitHooks
{
    /// <summary>
    /// The client build's hook does nothing. The test makes the server build by copying <see cref="Register"/>'s body
    /// into <see cref="Hook"/>, so the server copy registers a definition on every tick.
    /// </summary>
    public static class Hooks
    {
        public static void Hook() { }

        public static void Register() => MBObjectManager.Instance.RegisterObject((SkillEffect)null);
    }
}
