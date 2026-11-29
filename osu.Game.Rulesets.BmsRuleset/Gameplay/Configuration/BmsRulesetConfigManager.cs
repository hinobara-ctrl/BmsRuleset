using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using osu.Game.Configuration;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.Configuration;

namespace osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;

public class BmsRulesetConfigManager(SettingsStore? settings, RulesetInfo ruleset, int? variant = null)
    : RulesetConfigManager<BmsRulesetSetting>(settings, ruleset, variant)
{

    public const double MAX_SCROLL_SPEED = 50.0;
    public const double DEFAULT_SCROLL_SPEED = 8.0;
    public const double MIN_VISUAL_OFFSET = -500;
    public const double MAX_VISUAL_OFFSET = 500;
    public const double MIN_LONG_NOTE_TAIL_VISUAL_OFFSET = 0;
    public const double MAX_LONG_NOTE_TAIL_VISUAL_OFFSET = 1000;


    private readonly Lock controllerProfileGate = new();

    internal BmsControllerProfile? GetControllerProfile(BmsLayoutVariant variant)
    {
        lock (controllerProfileGate)
        {
            var profile = readControllerProfiles()?.GetValueOrDefault(variant);
            return profile?.IsValidFor(variant) == true ? profile : null;
        }
    }

    internal bool TrySaveControllerProfile(BmsLayoutVariant variant, BmsControllerProfile? profile)
    {
        if (!BmsKeyBindingConfiguration.AvailableVariants.Contains((int)variant) || profile?.IsValidFor(variant) == false)
            return false;

        lock (controllerProfileGate)
        {
            var profiles = readControllerProfiles();
            if (profiles == null)
                return false;

            if (profile == null)
                profiles.Remove(variant);
            else
                profiles[variant] = profile;

            SetValue(BmsRulesetSetting.ControllerProfilesV1, JsonSerializer.Serialize(profiles));
            return true;
        }
    }

    private Dictionary<BmsLayoutVariant, BmsControllerProfile>? readControllerProfiles()
    {
        var saved = Get<string>(BmsRulesetSetting.ControllerProfilesV1);
        try
        {
            return string.IsNullOrEmpty(saved) ? [] : JsonSerializer.Deserialize<Dictionary<BmsLayoutVariant, BmsControllerProfile>>(saved);
        }
        catch (JsonException exception)
        {
            BmsLogger.Log("Could not read the BMS controller profiles.", exception: exception);
            return null;
        }
    }

    protected override void InitialiseDefaults()
    {
        base.InitialiseDefaults();

        SetDefault(BmsRulesetSetting.LastImportPath, "C:\\");
        SetDefault(BmsRulesetSetting.ScrollSpeed, DEFAULT_SCROLL_SPEED, 1.0, MAX_SCROLL_SPEED, 0.1);
        SetDefault(BmsRulesetSetting.ReferenceBpmMode, BmsReferenceBpmMode.MainBpm);
        SetDefault(BmsRulesetSetting.ScoreGraphTargetMode, BmsScoreGraphTargetMode.NextRank);
        SetDefault(BmsRulesetSetting.ScoreGraphCustomTargetPercentage, 0.9, 0, 1, 0.01);
        SetDefault(BmsRulesetSetting.SoftConstant, false);
        SetDefault(BmsRulesetSetting.SoftConstantFadeIn, 0.0, -1000.0, 1000.0, 1.0);
        SetDefault(BmsRulesetSetting.JudgementAlgorithm, BmsJudgementAlgorithm.Combo);
        SetDefault(BmsRulesetSetting.DefaultScratchPosition, BmsScratchPosition.FirstPlayer);
        SetDefault(BmsRulesetSetting.BgaDim, 0.7, 0, 1, 0.01);
        SetDefault(BmsRulesetSetting.VisualOffset, 0.0, MIN_VISUAL_OFFSET, MAX_VISUAL_OFFSET, 1.0);
        SetDefault(BmsRulesetSetting.LongNoteTailVisualOffset, 0.0, MIN_LONG_NOTE_TAIL_VISUAL_OFFSET, MAX_LONG_NOTE_TAIL_VISUAL_OFFSET, 1.0);
        SetDefault(BmsRulesetSetting.AutomaticallyAdjustVisualOffset, false);
        SetDefault(BmsRulesetSetting.UseDedicatedPreviewAudio, true);
        SetDefault(BmsRulesetSetting.UnlockFrameRateLimit, false);
        SetDefault(BmsRulesetSetting.ShowInvisibleNotes, false);

        SetDefault(BmsRulesetSetting.ShowBms5K, true);
        SetDefault(BmsRulesetSetting.ShowBme7K, true);
        SetDefault(BmsRulesetSetting.ShowPms9K, true);
        SetDefault(BmsRulesetSetting.ShowBms5KDouble, true);
        SetDefault(BmsRulesetSetting.ShowBme7KDouble, true);
        SetDefault(BmsRulesetSetting.ShowPms9KDouble, true);
        SetDefault(BmsRulesetSetting.DifficultyTableSources, string.Empty);
        SetDefault(BmsRulesetSetting.DifficultyTableHistory, string.Empty);
        SetDefault(BmsRulesetSetting.DifficultyTableSubdividedTables, string.Empty);
        SetDefault(BmsRulesetSetting.ControllerProfilesV1, string.Empty);
    }
}

public enum BmsRulesetSetting
{
    LastImportPath,
    ScrollSpeed,
    ReferenceBpmMode,
    BgaDim,
    VisualOffset,
    LongNoteTailVisualOffset,
    AutomaticallyAdjustVisualOffset,
    ShowBms5K,
    ShowBme7K,
    ShowPms9K,
    ShowBms5KDouble,
    ShowBme7KDouble,
    ShowPms9KDouble,
    DifficultyTableSources,
    DifficultyTableHistory,
    DifficultyTableSubdividedTables,
    UseDedicatedPreviewAudio,
    UnlockFrameRateLimit,
    JudgementAlgorithm,
    ShowInvisibleNotes,
    SoftConstant,
    SoftConstantFadeIn,
    DefaultScratchPosition,
    ScoreGraphTargetMode,
    ScoreGraphCustomTargetPercentage,
    ControllerProfilesV1,
}
