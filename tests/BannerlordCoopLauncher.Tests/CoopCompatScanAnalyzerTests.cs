using CoopCompatScan;
using Mono.Cecil;
using Xunit;
using static BannerlordCoopLauncher.Tests.ScanFixtures;

namespace BannerlordCoopLauncher.Tests;

/// <summary>
/// The analyzer on small fake mods (tests/CoopCompatScan.Fixtures), one pattern per namespace. The most important
/// direction is that a mod which writes game state from the player's PC is never called safe.
/// </summary>
public sealed class CoopCompatScanAnalyzerTests : IDisposable
{
    private readonly DefaultAssemblyResolver _resolver = new();
    private readonly AssemblyDefinition _fixtures;

    public CoopCompatScanAnalyzerTests()
    {
        _resolver.AddSearchDirectory(AppContext.BaseDirectory);
        _fixtures = AssemblyDefinition.ReadAssembly(Path.Combine(AppContext.BaseDirectory, "FixtureMods.dll"),
            new ReaderParameters { AssemblyResolver = _resolver });
    }

    public void Dispose()
    {
        _fixtures.Dispose();
        _resolver.Dispose();
    }

    private IReadOnlyList<Signal> Scan(string fixture, CoopCatalogue? coop = null) => ScanNamespace("Fixtures." + fixture, coop);

    private IReadOnlyList<Signal> ScanNamespace(string ns, CoopCatalogue? coop = null) =>
        Analyzer.Run(_fixtures.MainModule.GetTypes().Where(t => t.Namespace == ns || t.DeclaringType?.Namespace == ns), coop ?? CoopCatalogue.None);

    private (Category Category, bool Review) Verdict(string fixture, CoopCatalogue? coop = null) =>
        ModScanner.Decide(Scan(fixture, coop));

    private static CoopCatalogue CoopPatchingGold() => CoopCatalogue.FromPatches(CoopGold);

    private ScanReport ReportOf(string fixture)
    {
        var signals = Scan(fixture);
        var (category, review) = ModScanner.Decide(signals);
        return ReportFor(category, review, signals);
    }

    [Fact]
    public void A_view_model_that_only_reads_the_players_hero_works_as_is()
    {
        var signals = Scan("UiOnly");

        Assert.Equal((Category.WorksAsIs, false), ModScanner.Decide(signals));
        Assert.Single(signals, s => s.Kind == SignalKind.UiType);
        Assert.DoesNotContain(signals, s => s.Kind == SignalKind.MainHeroUse);
    }

    [Fact]
    public void Rolling_the_campaign_random_generator_from_a_button_is_a_client_write_even_through_getters()
    {
        // The class scan has no game DLLs to read bodies from, so this checks the MBRandom rule itself.
        var writes = Scan("CampaignRandom").Where(s => s.Kind == SignalKind.ClientInitiatedWrite).Select(s => s.Detail).ToHashSet();

        var expected = new HashSet<string>
        {
            "TaleWorlds.Core.MBRandom::RandomInt",
            "TaleWorlds.Core.MBRandom::get_RandomFloat",
            "TaleWorlds.Core.MBRandom::get_RandomFloatNormal",
            "TaleWorlds.Core.Extensions::Shuffle",
            "TaleWorlds.Core.Extensions::GetRandomElement",
        };
        Assert.Equal(expected, writes);
        Assert.Equal(Category.ThinAdapter, Verdict("CampaignRandom").Category);
    }

    [Fact]
    public void Private_random_numbers_notices_and_text_variables_from_a_button_work_as_is()
    {
        var signals = Scan("UiHelpers");

        Assert.Equal((Category.WorksAsIs, false), ModScanner.Decide(signals));
        Assert.DoesNotContain(signals, s => s.Kind is SignalKind.StateCall or SignalKind.ClientInitiatedWrite);
    }

    [Fact]
    public void Mcm_settings_need_settings_sync()
    {
        Assert.Equal((Category.SettingsSyncOnly, false), Verdict("Settings"));
    }

    [Fact]
    public void A_behaviour_that_saves_data_needs_an_adapter()
    {
        var signals = Scan("Saved");

        Assert.Equal(Category.ThinAdapter, ModScanner.Decide(signals).Category);
        Assert.Single(signals, s => s.Kind == SignalKind.SavedState);
    }

    [Fact]
    public void A_button_that_writes_through_a_helper_is_traced_to_the_write()
    {
        var write = Assert.Single(Scan("UiHelperWrite"), s => s.Kind == SignalKind.ClientInitiatedWrite);

        Assert.Equal(new[] { "Fixtures.UiHelperWrite.ShopVM::ExecuteBuy", "Fixtures.UiHelperWrite.Payments::Pay" }, write.Path);
        Assert.Equal("TaleWorlds.CampaignSystem.Actions.GiveGoldAction::ApplyBetweenCharacters", write.Detail);
        Assert.Equal(Category.ThinAdapter, Verdict("UiHelperWrite").Category);
    }

    [Fact]
    public void A_dialog_consequence_lambda_is_a_client_write_and_its_main_hero_read_is_kept_to_be_safe()
    {
        var signals = Scan("DialogLambda");

        var write = Assert.Single(signals, s => s.Kind == SignalKind.ClientInitiatedWrite);
        Assert.Equal(CoopGold, write.Detail);
        // The method that builds the dialog line reaches the callback through its delegate, so the read counts.
        Assert.Single(signals, s => s.Kind == SignalKind.MainHeroUse);
    }

    [Fact]
    public void A_tick_handler_registered_next_to_a_dialog_line_keeps_its_main_hero_read()
    {
        Assert.Single(Scan("MixedDelegates"),
            s => s.Kind == SignalKind.MainHeroUse && s.Location == "Fixtures.MixedDelegates.MixedBehavior::OnDailyTick");
    }

    [Fact]
    public void A_popup_callback_is_followed_to_the_write_it_reaches()
    {
        var write = Assert.Single(Scan("InquiryCallback"), s => s.Kind == SignalKind.ClientInitiatedWrite);

        Assert.Equal("Fixtures.InquiryCallback.Reward::Give", write.Path![^1]);
    }

    [Fact]
    public void A_hotkey_that_changes_gold_is_a_client_write()
    {
        var write = Assert.Single(Scan("Hotkey"), s => s.Kind == SignalKind.ClientInitiatedWrite);

        Assert.Equal("Fixtures.Hotkey.HotkeyTick::OnTick", write.Location);
    }

    [Fact]
    public void A_call_through_an_interface_reaches_the_mods_own_implementation()
    {
        var write = Assert.Single(Scan("InterfaceCall"), s => s.Kind == SignalKind.ClientInitiatedWrite);

        Assert.Equal("Fixtures.InterfaceCall.Payer::Pay", write.Path![^1]);
    }

    [Fact]
    public void Main_hero_in_server_side_logic_needs_an_adapter()
    {
        var signals = Scan("ServerMainHero");

        Assert.Single(signals, s => s.Kind == SignalKind.MainHeroUse && s.Location == "Fixtures.ServerMainHero.DailyBehavior::OnDailyTick");
        Assert.Equal(Category.ThinAdapter, ModScanner.Decide(signals).Category);
    }

    [Fact]
    public void A_main_hero_helper_shared_by_a_button_and_a_server_tick_is_flagged()
    {
        Assert.Single(Scan("SharedMainHero"),
            s => s.Kind == SignalKind.MainHeroUse && s.Location == "Fixtures.SharedMainHero.Shared::Current");
    }

    [Theory]
    [InlineData("Runtime", SignalKind.RuntimeObject, 1)]
    [InlineData("RegisterItem", SignalKind.RuntimeObject, 2)] // new ItemObject, then RegisterObject
    [InlineData("RegisterExisting", SignalKind.RuntimeObject, 1)]
    [InlineData("CreateModifier", SignalKind.RuntimeObject, 1)]
    [InlineData("Decision", SignalKind.CustomDecision, 1)]
    [InlineData("Native", SignalKind.Native, 1)]
    [InlineData("Thread", SignalKind.OwnThread, 1)]
    public void Runtime_objects_decisions_native_code_and_threads_are_real_work(string fixture, SignalKind expected, int count)
    {
        Assert.Equal(count, Scan(fixture).Count(s => s.Kind == expected));
        Assert.Equal(Category.RealWork, Verdict(fixture).Category);
    }

    [Fact]
    public void Registering_a_definition_type_at_module_load_is_not_a_runtime_object()
    {
        Assert.DoesNotContain(Scan("RegisterDefinition"), s => s.Kind == SignalKind.RuntimeObject);
        Assert.Equal(Category.WorksAsIs, Verdict("RegisterDefinition").Category);
    }

    [Fact]
    public void Registering_a_definition_type_from_a_tick_is_a_runtime_object()
    {
        Assert.Single(Scan("DefinitionOnTick"), s => s.Kind == SignalKind.RuntimeObject);
        Assert.Equal(Category.RealWork, Verdict("DefinitionOnTick").Category);
    }

    [Fact]
    public void A_game_write_without_a_setter_style_name_is_still_a_write()
    {
        var signals = Scan("UnnamedWrite");

        Assert.Single(signals, s => s.Kind == SignalKind.ClientInitiatedWrite && s.Detail == "TaleWorlds.CampaignSystem.Hero::Heal");
        Assert.DoesNotContain(signals, s => s.Detail == "TaleWorlds.CampaignSystem.Hero::GetSkillValue");
        Assert.Equal(Category.ThinAdapter, ModScanner.Decide(signals).Category);
    }

    [Fact]
    public void A_windows_api_call_is_not_native_game_code()
    {
        var signals = Scan("WinApi");

        Assert.Single(signals, s => s.Kind == SignalKind.SystemInterop);
        Assert.Equal((Category.WorksAsIs, false), ModScanner.Decide(signals));
    }

    [Fact]
    public void A_config_file_read_needs_an_adapter()
    {
        Assert.Single(Scan("Config"), s => s.Kind == SignalKind.ConfigFile && s.Detail == "System.IO.File::ReadAllText");
        Assert.Equal(Category.ThinAdapter, Verdict("Config").Category);
    }

    [Theory]
    [InlineData("Reflection")]
    [InlineData("RuntimeCode")]
    public void Reflection_writes_and_code_built_at_runtime_are_never_called_safe(string fixture)
    {
        var report = ReportOf(fixture);

        Assert.Single(report.Signals, s => s.Kind == SignalKind.UnfollowableCode);
        Assert.Equal("Unresolved", report.Verdict);
    }

    [Fact]
    public void Bundled_butr_helper_code_is_not_blamed_on_the_mod()
    {
        Assert.Empty(ScanNamespace("HarmonyLib.BUTR.Extensions"));
    }

    [Fact]
    public void A_patch_target_hidden_in_a_variable_is_unresolved()
    {
        Assert.Single(Scan("Dynamic"), s => s.Kind == SignalKind.DynamicPatch);
        Assert.Equal("Unresolved", ReportOf("Dynamic").Verdict);
    }

    [Fact]
    public void A_constant_target_method_is_read_and_matched_against_coop()
    {
        var signals = Scan("TargetMethodConstant", CoopPatchingGold());

        Assert.DoesNotContain(signals, s => s.Kind == SignalKind.DynamicPatch);
        Assert.Single(signals, s => s.Kind == SignalKind.CoopPatchOrder && s.Detail.EndsWith(CoopGold, StringComparison.Ordinal));
    }

    [Fact]
    public void Getter_setter_and_constructor_targets_get_the_member_names_coop_uses()
    {
        var details = Scan("MemberKinds").Where(s => s.Kind == SignalKind.StateHarmonyTarget || s.Kind == SignalKind.TimeControl)
            .Select(s => s.Detail).ToHashSet();

        var expected = new HashSet<string>
        {
            "TaleWorlds.CampaignSystem.Hero::get_Gold",
            "TaleWorlds.CampaignSystem.Hero::set_Gold",
            "TaleWorlds.CampaignSystem.Hero::.ctor",
            "TaleWorlds.CampaignSystem.Campaign::get_SpeedUpMultiplier",
        };
        Assert.Equal(expected, details);
    }

    [Fact]
    public void A_bool_prefix_on_a_method_coop_patches_is_a_conflict_and_real_work()
    {
        Assert.Single(Scan("CoopConflict", CoopPatchingGold()), s => s.Kind == SignalKind.CoopPatchConflict);
        Assert.Equal(Category.RealWork, Verdict("CoopConflict", CoopPatchingGold()).Category);
    }

    [Fact]
    public void A_postfix_on_a_method_coop_patches_is_an_order_question()
    {
        Assert.Single(Scan("CoopOrder", CoopPatchingGold()), s => s.Kind == SignalKind.CoopPatchOrder);
        Assert.Equal(Category.ThinAdapter, Verdict("CoopOrder", CoopPatchingGold()).Category);
    }

    [Fact]
    public void Without_coop_the_same_patch_is_still_a_state_patch()
    {
        var signals = Scan("CoopConflict");

        Assert.Single(signals, s => s.Kind == SignalKind.StateHarmonyTarget);
        Assert.DoesNotContain(signals, s => s.Kind == SignalKind.CoopPatchConflict);
    }

    [Fact]
    public void A_patch_on_coops_own_code_is_flagged_without_a_catalogue_and_checked_against_coops_types_with_one()
    {
        Assert.Single(Scan("PatchesCoop"), s => s.Kind == SignalKind.CoopPatchOrder);

        var coopTypes = new CoopCatalogue(Array.Empty<string>(), new[] { "GameInterface.Services.Heroes.HeroInterface" }, "", 0, 0);
        var otherTypes = new CoopCatalogue(Array.Empty<string>(), new[] { "GameInterface.Something.Else" }, "", 0, 0);
        Assert.Single(Scan("PatchesCoop", coopTypes), s => s.Kind == SignalKind.CoopPatchOrder);
        Assert.DoesNotContain(Scan("PatchesCoop", otherTypes), s => s.Kind == SignalKind.CoopPatchOrder);
    }

    [Theory]
    [InlineData("SaveReplace", Category.Blocked)]
    [InlineData("SaveWatch", Category.ThinAdapter)]
    [InlineData("SaveVoidPrefix", Category.ThinAdapter)]
    public void A_bool_prefix_on_the_save_system_is_blocked_but_a_postfix_or_void_prefix_only_watches(string fixture, Category expected)
    {
        Assert.Equal(expected, Verdict(fixture).Category);
    }

    [Fact]
    public void A_model_that_caches_outside_its_constructor_needs_an_adapter()
    {
        var signals = Scan("ModelCache");

        Assert.Single(signals, s => s.Kind == SignalKind.ModelCache);
        Assert.Equal(Category.ThinAdapter, ModScanner.Decide(signals).Category);
    }

    [Fact]
    public void A_manual_harmony_patch_on_time_speed_is_read_from_its_arguments()
    {
        var signals = Scan("ManualPatch");

        Assert.Single(signals, s => s.Kind == SignalKind.TimeControl && s.Detail == "TaleWorlds.CampaignSystem.Campaign::set_SpeedUpMultiplier");
        Assert.DoesNotContain(signals, s => s.Kind == SignalKind.DynamicPatch);
    }

    [Fact]
    public void A_manual_patch_on_a_target_from_a_field_is_unresolved_even_with_a_constant_lookup_nearby()
    {
        var signals = Scan("ManualFromField");

        Assert.Single(signals, s => s.Kind == SignalKind.DynamicPatch);
        Assert.DoesNotContain(signals, s => s.Kind == SignalKind.UiHarmonyTarget);
    }

    [Fact]
    public void A_target_method_with_one_data_driven_return_is_unresolved()
    {
        Assert.Single(Scan("ProviderMixed"), s => s.Kind == SignalKind.DynamicPatch);
    }

    [Fact]
    public void A_class_target_still_applies_to_a_prefix_when_a_sibling_has_its_own_target()
    {
        var signals = Scan("ClassAndSibling", CoopPatchingGold());

        Assert.Single(signals, s => s.Kind == SignalKind.CoopPatchConflict && s.Location.EndsWith("::Prefix", StringComparison.Ordinal));
        Assert.Single(signals, s => s.Kind == SignalKind.UiHarmonyTarget && s.Location.EndsWith("::AfterRefresh", StringComparison.Ordinal));
    }

    [Fact]
    public void Manual_patches_keep_their_slot_so_a_bool_prefix_conflicts_and_a_save_postfix_only_watches()
    {
        var signals = Scan("ManualRoles", CoopPatchingGold());

        Assert.Single(signals, s => s.Kind == SignalKind.CoopPatchConflict);
        Assert.Single(signals, s => s.Kind == SignalKind.SaveSystemObserver);
        Assert.DoesNotContain(signals, s => s.Kind == SignalKind.SaveSystemPatch);
    }

    [Fact]
    public void A_nested_type_written_with_a_plus_matches_coops_cecil_name()
    {
        var coop = CoopCatalogue.FromPatches("TaleWorlds.CampaignSystem.Campaign/Nested::Tick");

        Assert.Single(Scan("NestedByName", coop), s => s.Kind == SignalKind.CoopPatchOrder);
    }

    [Fact]
    public void An_enumerator_target_is_unresolved_because_it_patches_generated_code()
    {
        var signals = Scan("EnumeratorTarget", CoopPatchingGold());

        Assert.Single(signals, s => s.Kind == SignalKind.DynamicPatch);
        Assert.DoesNotContain(signals, s => s.Kind == SignalKind.CoopPatchOrder);
    }

    [Fact]
    public void A_local_passed_by_ref_is_not_trusted_as_the_patch_target()
    {
        var signals = Scan("RefLocal");

        Assert.Single(signals, s => s.Kind == SignalKind.DynamicPatch);
        Assert.DoesNotContain(signals, s => s.Kind == SignalKind.UiHarmonyTarget);
    }

    [Fact]
    public void A_lookup_through_a_subclass_patches_the_base_type_that_declares_the_method()
    {
        var targets = Scan("InheritedLookup").Where(s => s.Kind == SignalKind.StateHarmonyTarget).Select(s => s.Detail).ToHashSet();

        var expected = new HashSet<string>
        {
            "TaleWorlds.CampaignSystem.GameComponents.DefaultPartySpeedCalculatingModel::CalculateBaseSpeedForParty",
            "TaleWorlds.CampaignSystem.Hero::.cctor",
        };
        Assert.Equal(expected, targets);
    }

    [Fact]
    public void A_marked_target_method_provider_wins_over_one_only_named_target_method()
    {
        var signals = Scan("ProviderAttribute");

        Assert.Single(signals, s => s.Kind == SignalKind.StateHarmonyTarget && s.Detail == CoopGold);
        Assert.DoesNotContain(signals, s => s.Kind == SignalKind.UiHarmonyTarget);
    }

    [Fact]
    public void An_explicit_normal_method_type_replaces_the_class_getter()
    {
        var signals = Scan("ExplicitNormal");

        Assert.Single(signals, s => s.Kind == SignalKind.StateHarmonyTarget && s.Detail == CoopGold);
        Assert.DoesNotContain(signals, s => s.Detail.Contains("get_ChangeHeroGold", StringComparison.Ordinal));
    }

    [Fact]
    public void An_overloaded_manual_prefix_on_the_save_system_is_treated_as_able_to_replace_it()
    {
        Assert.Single(Scan("OverloadedPatch"), s => s.Kind == SignalKind.SaveSystemPatch);
        Assert.Equal(Category.Blocked, Verdict("OverloadedPatch").Category);
    }

    [Fact]
    public void A_check_named_game_call_is_not_taken_for_a_read()
    {
        Assert.Single(Scan("CheckNamedWrite"), s => s.Kind == SignalKind.ClientInitiatedWrite &&
            s.Detail == "TaleWorlds.CampaignSystem.Party.MobileParty::CheckPositionsForMapChangeAndUpdateIfNeeded");
    }

    [Fact]
    public void A_get_named_game_call_whose_body_writes_is_a_write()
    {
        Assert.Single(Scan("ReadNamedBodyWrite"), s => s.Kind == SignalKind.ClientInitiatedWrite &&
            s.Detail == "TaleWorlds.CampaignSystem.Party.MobileParty::GetPosition");
    }

    [Fact]
    public void A_list_target_provider_wins_over_a_marked_single_one()
    {
        var signals = Scan("ProviderList");

        Assert.Single(signals, s => s.Kind == SignalKind.DynamicPatch);
        Assert.DoesNotContain(signals, s => s.Kind == SignalKind.UiHarmonyTarget);
    }

    [Fact]
    public void Registering_a_definition_from_a_button_is_a_client_write_of_a_runtime_object()
    {
        var signals = Scan("DefinitionFromButton");

        Assert.Single(signals, s => s.Kind == SignalKind.ClientInitiatedWrite);
        Assert.Single(signals, s => s.Kind == SignalKind.RuntimeObject);
        Assert.Equal(Category.RealWork, ModScanner.Decide(signals).Category);
    }

    [Fact]
    public void A_view_model_read_of_main_hero_that_server_code_also_calls_is_flagged()
    {
        Assert.Single(Scan("ViewModelCalledByServer"),
            s => s.Kind == SignalKind.MainHeroUse && s.Location == "Fixtures.ViewModelCalledByServer.TitleVM::Owner");
    }

    [Fact]
    public void A_tick_override_that_start_up_also_calls_is_still_a_runtime_entry_point()
    {
        Assert.Single(Scan("TickPrimedAtStart"), s => s.Kind == SignalKind.RuntimeObject);
        Assert.Equal(Category.RealWork, Verdict("TickPrimedAtStart").Category);
    }

    [Fact]
    public void A_base_call_from_an_override_is_not_a_write()
    {
        Assert.Equal((Category.WorksAsIs, false), Verdict("BaseCall"));
    }

    [Theory]
    [InlineData("MissionField", SignalKind.FieldWrite, "TaleWorlds.MountAndBlade.Mission::ForceNoFriendlyFire")]
    [InlineData("GameSetter", SignalKind.StateCall, "TaleWorlds.Core.Game::set_PlayerTroop")]
    [InlineData("ReadNamedBattleCall", SignalKind.MissionStateCall, "TaleWorlds.MountAndBlade.MissionMultiplayerSiege::GetWinnerTeam")]
    [InlineData("MethodGroup", SignalKind.MissionStateCall, "TaleWorlds.MountAndBlade.Agent::SetMaximumSpeedLimit")]
    public void Battle_fields_game_setters_read_named_battle_calls_and_method_groups_are_writes(string fixture, SignalKind kind, string detail)
    {
        Assert.Single(Scan(fixture), s => s.Kind == kind && s.Detail == detail);
        Assert.Equal(Category.ThinAdapter, Verdict(fixture).Category);
    }

    [Fact]
    public void A_harmony_hook_that_start_up_also_calls_is_still_a_runtime_entry_point()
    {
        Assert.Single(Scan("HookPrimedAtStart"), s => s.Kind == SignalKind.RuntimeObject);
        Assert.Equal(Category.RealWork, Verdict("HookPrimedAtStart").Category);
    }

    [Fact]
    public void A_monomod_detour_is_unresolved()
    {
        Assert.Single(Scan("MonoModHook"), s => s.Kind == SignalKind.DynamicPatch);
        Assert.Equal("Unresolved", ReportOf("MonoModHook").Verdict);
    }

    [Fact]
    public void A_hook_whose_method_field_is_rewritten_is_not_trusted()
    {
        Assert.Single(Scan("RewrittenHook"), s => s.Kind == SignalKind.DynamicPatch && s.Detail.StartsWith("patch method not readable", StringComparison.Ordinal));
        Assert.Equal("Unresolved", ReportOf("RewrittenHook").Verdict);
    }

    [Fact]
    public void Setting_only_a_hooks_priority_keeps_the_hook_known()
    {
        var report = ReportOf("PriorityHook");

        Assert.Single(report.Signals, s => s.Kind == SignalKind.UiHarmonyTarget);
        Assert.DoesNotContain(report.Signals, s => s.Kind == SignalKind.DynamicPatch);
        Assert.Equal("WorksAsIs", report.Verdict);
    }


    [Fact]
    public void A_patch_processor_patch_is_unresolved()
    {
        Assert.Single(Scan("ProcessorPatch"), s => s.Kind == SignalKind.DynamicPatch);
        Assert.Equal("Unresolved", ReportOf("ProcessorPatch").Verdict);
    }

    [Fact]
    public void A_known_ui_target_with_a_hook_the_scan_cant_read_is_unresolved()
    {
        var report = ReportOf("UnknownHook");

        Assert.Single(report.Signals, s => s.Kind == SignalKind.UiHarmonyTarget);
        Assert.Single(report.Signals, s => s.Kind == SignalKind.DynamicPatch);
        Assert.Equal("Unresolved", report.Verdict);
    }

    [Fact]
    public void Unregistering_a_game_object_is_a_state_write()
    {
        Assert.Single(Scan("Unregister"), s => s.Kind == SignalKind.StateCall && s.Detail.EndsWith("::UnregisterObject", StringComparison.Ordinal));
        Assert.Equal(Category.ThinAdapter, Verdict("Unregister").Category);
    }

    [Fact]
    public void Changing_an_agent_outside_the_explicit_list_is_a_battle_state_write_and_reading_one_is_not()
    {
        var signals = Scan("AgentSpeed");

        Assert.Single(signals, s => s.Kind == SignalKind.MissionStateCall && s.Detail.EndsWith("::SetMaximumSpeedLimit", StringComparison.Ordinal));
        Assert.DoesNotContain(signals, s => s.Detail.EndsWith("::GetMaximumSpeedLimit", StringComparison.Ordinal));
        Assert.Equal(Category.ThinAdapter, ModScanner.Decide(signals).Category);
    }

    [Fact]
    public void A_local_set_inside_a_loop_is_not_trusted_as_the_patch_target()
    {
        var signals = Scan("LoopLocal");

        Assert.Single(signals, s => s.Kind == SignalKind.DynamicPatch);
        Assert.DoesNotContain(signals, s => s.Kind == SignalKind.UiHarmonyTarget);
    }

    [Fact]
    public void A_declared_only_lookup_on_a_type_that_doesnt_declare_the_method_is_unresolved()
    {
        var signals = Scan("DeclaredOnSubclass");

        Assert.Single(signals, s => s.Kind == SignalKind.DynamicPatch);
        Assert.DoesNotContain(signals, s => s.Detail.Contains("CalculateBaseSpeedForParty", StringComparison.Ordinal));
    }

    [Fact]
    public void A_base_type_loop_ends_the_walk_with_an_unresolved_type()
    {
        var loop = new TypeDefinition("N", "Loop", TypeAttributes.Class);
        loop.BaseType = loop;

        var chain = CecilSafe.SelfAndBases(loop).Take(5).ToList(); // Take keeps a broken guard from hanging the test

        Assert.Equal(new[] { "N.Loop", "N.Loop" }, chain.Select(t => t.Name));
        Assert.Same(loop, chain[0].Definition);
        Assert.Null(chain[1].Definition);
    }

    [Fact]
    public void A_base_type_with_the_same_name_from_another_dll_is_followed_not_taken_for_a_loop()
    {
        var shared = new TypeDefinition("Shared", "Widget", TypeAttributes.Class);
        var derived = new TypeDefinition("Shared", "Widget", TypeAttributes.Class) { BaseType = shared };

        var chain = CecilSafe.SelfAndBases(derived).ToList();

        Assert.Equal(new[] { derived, shared }, chain.Select(t => t.Definition));
    }

    [Fact]
    public void A_decode_failure_counts_as_cecils_only_when_cecil_threw_it()
    {
        var fromCecil = Record.Exception(() => new ArrayType(new TypeReference("System", "Int32", null, null)).IsValueType = true);
        var fromScan = Record.Exception(() => Array.Empty<int>().First());

        Assert.True(CecilSafe.IsThrownByCecil(fromCecil!));
        Assert.False(CecilSafe.IsThrownByCecil(fromScan!));
    }

    [Fact]
    public void Method_lookup_through_a_base_type_loop_ends_with_nothing_found()
    {
        using var assembly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("Looped", new Version(1, 0)), "Looped", ModuleKind.Dll);
        var module = assembly.MainModule;
        var a = new TypeDefinition("L", "A", TypeAttributes.Class);
        var b = new TypeDefinition("L", "B", TypeAttributes.Class) { BaseType = a };
        a.BaseType = b;
        // Both types are in a module and have a method of another name, so the lookup really searches each and moves on.
        foreach (var type in new[] { a, b })
        {
            module.Types.Add(type);
            type.Methods.Add(new MethodDefinition("Other", MethodAttributes.Public, module.TypeSystem.Void));
        }
        var missing = new MethodReference("Missing", module.TypeSystem.Void, new TypeReference("L", "A", module, module));

        // On its own thread with a time limit, so a lookup that spins fails this test instead of hanging the run.
        var lookup = Task.Run(() => CecilSafe.Resolve(missing));

        Assert.True(lookup.Wait(TimeSpan.FromSeconds(30)), "the lookup did not end");
        Assert.Null(lookup.Result);
    }

    [Fact]
    public void A_generic_method_instance_resolves_to_the_method_it_wraps_without_a_lookup()
    {
        // Two methods a name and signature lookup can't tell apart (IL allows it): a lookup would return the first.
        var type = new TypeDefinition("G", "Holder", TypeAttributes.Class);
        var voidType = new TypeReference("System", "Void", null, null);
        var first = GenericMethod("Make", voidType);
        var second = GenericMethod("Make", voidType);
        type.Methods.Add(first);
        type.Methods.Add(second);
        var instance = new GenericInstanceMethod(second);
        instance.GenericArguments.Add(voidType);

        Assert.Same(second, CecilSafe.Resolve(instance));
    }

    private static MethodDefinition GenericMethod(string name, TypeReference returnType)
    {
        var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static, returnType);
        method.GenericParameters.Add(new GenericParameter("T", method));
        return method;
    }

    [Fact]
    public void The_walk_stops_before_the_named_type_without_resolving_it()
    {
        var unresolvable = new TypeReference("System", "Object", module: null, scope: null);
        var type = new TypeDefinition("N", "Child", TypeAttributes.Class) { BaseType = unresolvable };

        var chain = CecilSafe.SelfAndBases(type, stopBefore: "System.Object").ToList();

        Assert.Equal(new[] { "N.Child" }, chain.Select(t => t.Name));
    }
}
