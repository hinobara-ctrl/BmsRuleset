using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Localisation;
using osu.Framework.Platform;
using osu.Framework.Screens;
using osu.Framework.Testing;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Graphics;
using osu.Game.Graphics.Containers;
using osu.Game.Graphics.Sprites;
using osu.Game.Graphics.UserInterface;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Localisation;
using osu.Game.Overlays;
using osu.Game.Overlays.Settings;
using osu.Game.Overlays.Settings.Sections.Maintenance;
using osu.Game.Rulesets.BmsRuleset.Beatmaps;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.IO.Backbeat;
using osu.Game.Rulesets.BmsRuleset.IO.Import;
using osu.Game.Rulesets.BmsRuleset.Localisation;
using osu.Game.Rulesets.BmsRuleset.Media.Audio.Preview;
using osu.Game.Rulesets.BmsRuleset.UI.Gameplay;
using osu.Game.Rulesets.BmsRuleset.UI.Settings.Components;
using osu.Game.Screens;
using osu.Game.Screens.Select;

namespace osu.Game.Rulesets.BmsRuleset.UI.Settings;

public partial class BmsSettingsSubsection(BmsRuleset ruleset) : RulesetSettingsSubsection(ruleset)
{
    [Cached]
    private OverlayColourProvider colourProvider = new(OverlayColourScheme.Purple);

    private BmsFileImporter? bmsImporter;
    private Bindable<BmsScoreGraphTargetMode>? scoreGraphTargetMode;
    private Bindable<bool>? backbeatEnabled;
    private Bindable<string>? backbeatDirectory;
    private Bindable<LocalisableString>? backbeatStatus;
    private SettingsItemV2? customTargetPercentageItem;

    [Resolved(CanBeNull = true)]
    private RealmAccess? realm { get; set; }

    [Resolved(CanBeNull = true)]
    private Storage? storage { get; set; }

    [Resolved(CanBeNull = true)]
    private INotificationOverlay? notifications { get; set; }

    [Resolved(CanBeNull = true)]
    private IDialogOverlay? dialogOverlay { get; set; }

    [Resolved(CanBeNull = true)]
    private OsuGameBase? game { get; set; }

    [Resolved(CanBeNull = true)]
    private GameHost? host { get; set; }

    [Resolved(CanBeNull = true)]
    private IPerformFromScreenRunner? performer { get; set; }

    [Resolved(CanBeNull = true)]
    private BeatmapManager? beatmapManager { get; set; }

    [Resolved(CanBeNull = true)]
    private MusicController? musicController { get; set; }

    [Resolved(CanBeNull = true)]
    private IBindable<WorkingBeatmap>? workingBeatmap { get; set; }

    [Resolved]
    private OsuColour colours { get; set; } = null!;

    #region Disposal

    protected override void Dispose(bool isDisposing)
    {
        if (scoreGraphTargetMode != null)
            scoreGraphTargetMode.ValueChanged -= scoreGraphTargetModeChanged;

        backbeatEnabled?.UnbindAll();
        backbeatDirectory?.UnbindAll();
        backbeatStatus?.UnbindAll();

        if (bmsImporter != null && game != null)
            game.UnregisterImportHandler(bmsImporter);

        base.Dispose(isDisposing);
    }

    #endregion

    private void onLayoutSettingChanged()
    {
        Scheduler.AddOnce(() =>
        {
            if (game == null) return;

            var filterControl = game.ChildrenOfType<FilterControl>().FirstOrDefault();
            var carousel = game.ChildrenOfType<BeatmapCarousel>().FirstOrDefault();

            if (filterControl == null || carousel == null) return;

            var criteria = filterControl.CreateCriteria();
            carousel.Filter(criteria);
        });
    }

    [BackgroundDependencyLoader]
    private void load()
    {
        if (bmsImporter == null && realm != null && storage != null && game != null)
        {
            bmsImporter = new BmsFileImporter(realm, storage, notifications, beatmapManager);
            game.RegisterImportHandler(bmsImporter);
        }

        if (Config is not BmsRulesetConfigManager manager)
            return;

        var backbeatSettings = createBackbeatSettings(manager);

        var bindable5K = manager.GetBindable<bool>(BmsRulesetSetting.ShowBms5K);
        var bindable7K = manager.GetBindable<bool>(BmsRulesetSetting.ShowBme7K);
        var bindable9K = manager.GetBindable<bool>(BmsRulesetSetting.ShowPms9K);
        var bindable5KDp = manager.GetBindable<bool>(BmsRulesetSetting.ShowBms5KDouble);
        var bindable7KDp = manager.GetBindable<bool>(BmsRulesetSetting.ShowBme7KDouble);
        var bindable9KDp = manager.GetBindable<bool>(BmsRulesetSetting.ShowPms9KDouble);
        var useDedicatedPreviewAudio = manager.GetBindable<bool>(BmsRulesetSetting.UseDedicatedPreviewAudio);
        var softConstant = manager.GetBindable<bool>(BmsRulesetSetting.SoftConstant);
        var targetMode = manager.GetBindable<BmsScoreGraphTargetMode>(BmsRulesetSetting.ScoreGraphTargetMode);
        if (targetMode.Value == BmsScoreGraphTargetMode.PersonalBest)
            targetMode.Value = BmsScoreGraphTargetMode.NextRank;

        scoreGraphTargetMode = targetMode;
        customTargetPercentageItem = new SettingsItemV2(new FormSliderBar<double>
        {
            Caption = BmsStrings.ScoreGraphCustomTargetPercentage,
            HintText = BmsStrings.ScoreGraphCustomTargetPercentageDescription,
            Current = manager.GetBindable<double>(BmsRulesetSetting.ScoreGraphCustomTargetPercentage),
            DisplayAsPercentage = true,
        })
        {
            CanBeShown = { Value = targetMode.Value == BmsScoreGraphTargetMode.CustomPercentage },
        };
        targetMode.BindValueChanged(scoreGraphTargetModeChanged);

        bindable5K.BindValueChanged(_ => onLayoutSettingChanged());
        bindable7K.BindValueChanged(_ => onLayoutSettingChanged());
        bindable9K.BindValueChanged(_ => onLayoutSettingChanged());
        bindable5KDp.BindValueChanged(_ => onLayoutSettingChanged());
        bindable7KDp.BindValueChanged(_ => onLayoutSettingChanged());
        bindable9KDp.BindValueChanged(_ => onLayoutSettingChanged());
        useDedicatedPreviewAudio.BindValueChanged(_ => reloadCurrentPreview());

        Children =
        [
            new SettingsItemV2(new FormSliderBar<double>
            {
                Caption = RulesetSettingsStrings.ScrollSpeed,
                Current = manager.GetBindable<double>(BmsRulesetSetting.ScrollSpeed),
                KeyboardStep = 0.1f,
                LabelFormat = v => RulesetSettingsStrings.ScrollSpeedTooltip((int)BmsDrawableRuleset.ComputeScrollTime(v), v),
            }),
            new SettingsItemV2(new FormEnumDropdown<BmsReferenceBpmMode>
            {
                Caption = BmsStrings.ReferenceBpm,
                Current = manager.GetBindable<BmsReferenceBpmMode>(BmsRulesetSetting.ReferenceBpmMode),
            }),
            new SettingsItemV2(new FormEnumDropdown<BmsScoreGraphTargetMode>
            {
                Items = Enum.GetValues<BmsScoreGraphTargetMode>().Where(mode => mode != BmsScoreGraphTargetMode.PersonalBest),
                Caption = BmsStrings.ScoreGraphTargetMode,
                HintText = BmsStrings.ScoreGraphTargetModeDescription,
                Current = targetMode,
            }),
            customTargetPercentageItem!,
            new SettingsItemV2(new FormEnumDropdown<BmsJudgementAlgorithm>
            {
                Caption = BmsStrings.JudgementAlgorithm,
                HintText = BmsStrings.JudgementAlgorithmHint,
                Current = manager.GetBindable<BmsJudgementAlgorithm>(BmsRulesetSetting.JudgementAlgorithm),
            }),
            new SettingsItemV2(new FormEnumDropdown<BmsScratchPosition>
            {
                Caption = BmsStrings.DefaultScratchPosition,
                HintText = BmsStrings.DefaultScratchPositionHint,
                Current = manager.GetBindable<BmsScratchPosition>(BmsRulesetSetting.DefaultScratchPosition),
            }),
            new SettingsItemV2(new FormSliderBar<double>
            {
                Caption = BmsStrings.BgaDim,
                Current = manager.GetBindable<double>(BmsRulesetSetting.BgaDim),
                DisplayAsPercentage = true,
            }),
            new SettingsItemV2(new FormCheckBox
            {
                Caption = BmsStrings.ShowInvisibleNotes,
                HintText = BmsStrings.ShowInvisibleNotesHint,
                Current = manager.GetBindable<bool>(BmsRulesetSetting.ShowInvisibleNotes),
            }),
            new SettingsItemV2(new FormCheckBox
            {
                Caption = BmsStrings.UnlockFrameRateLimit,
                HintText = BmsStrings.UnlockFrameRateLimitHint,
                Current = manager.GetBindable<bool>(BmsRulesetSetting.UnlockFrameRateLimit),
            }),
            new SettingsItemV2(new FormCheckBox
            {
                Caption = BmsStrings.UseDedicatedPreviewAudio,
                HintText = BmsStrings.DedicatedPreviewAudioHint,
                Current = useDedicatedPreviewAudio,
            }),
            new ExpandableSettingsGroup(new SettingsItemV2(new FormCheckBox
            {
                Caption = BmsStrings.SoftConstant,
                HintText = BmsStrings.SoftConstantHint,
                Current = softConstant,
            }), new SettingsItemV2(new FormSliderBar<double>
            {
                Caption = BmsStrings.SoftConstantFadeIn,
                HintText = BmsStrings.SoftConstantFadeInHint,
                Current = manager.GetBindable<double>(BmsRulesetSetting.SoftConstantFadeIn),
                KeyboardStep = 1,
                LabelFormat = BmsStrings.OffsetMilliseconds,
            }), softConstant),
            new OsuSpriteText
            {
                Text = BmsStrings.BmsVisualOffset,
                Font = OsuFont.GetFont(size: 18),
                Margin = new MarginPadding { Vertical = VERTICAL_PADDING },
                Padding = SettingsPanel.CONTENT_PADDING,
            },
            new VisualOffsetAdjustControl
            {
                Current = manager.GetBindable<double>(BmsRulesetSetting.VisualOffset),
                Margin = new MarginPadding { Bottom = 5 },
            },
            new SettingsItemV2(new FormSliderBar<double>
            {
                Caption = BmsStrings.LongNoteTailVisualOffset,
                Current = manager.GetBindable<double>(BmsRulesetSetting.LongNoteTailVisualOffset),
                KeyboardStep = 1,
                LabelFormat = BmsStrings.OffsetMilliseconds,
                TooltipFormat = BmsStrings.LongNoteTailVisualOffsetTooltip,
            }),
            new SettingsItemV2(new FormCheckBox
            {
                Caption = BmsStrings.AdjustVisualOffsetAutomatically,
                HintText = BmsStrings.AdjustVisualOffsetAutomaticallyTooltip,
                Current = manager.GetBindable<bool>(BmsRulesetSetting.AutomaticallyAdjustVisualOffset),
            }),
            new DifficultyTableSettings(manager),
            new BeatmapManagementSettings
            {
                Children =
                [
                    new SettingsItemV2(new FormCheckBox
                    {
                        Caption = BmsStrings.ShowBms5K,
                        Current = bindable5K,
                    }),
                    new SettingsItemV2(new FormCheckBox
                    {
                        Caption = BmsStrings.ShowBme7K,
                        Current = bindable7K,
                    }),
                    new SettingsItemV2(new FormCheckBox
                    {
                        Caption = BmsStrings.ShowPms9K,
                        Current = bindable9K,
                    }),
                    new SettingsItemV2(new FormCheckBox
                    {
                        Caption = BmsStrings.ShowBms5KDp,
                        Current = bindable5KDp,
                    }),
                    new SettingsItemV2(new FormCheckBox
                    {
                        Caption = BmsStrings.ShowBme7KDp,
                        Current = bindable7KDp,
                    }),
                    new SettingsItemV2(new FormCheckBox
                    {
                        Caption = BmsStrings.ShowPms9KDp,
                        Current = bindable9KDp,
                    }),
                    new RoundedButton
                    {
                        Text = BmsStrings.ImportBmsFiles,
                        RelativeSizeAxes = Axes.X,
                        Height = 36,
                        Action = () => { performer?.PerformFromScreen(menu => menu.Push(new BmsFileImportScreen(manager))); },
                        Padding = SettingsPanel.CONTENT_PADDING,
                    },
                    backbeatSettings,
                    new RoundedButton
                    {
                        Text = BmsStrings.CleanupOrphanedSets,
                        TooltipText = BmsStrings.CleanupOrphanedSetsTooltip,
                        BackgroundColour = colours.YellowDarker,
                        RelativeSizeAxes = Axes.X,
                        Height = 36,
                        Action = confirmCleanupOrphans,
                        Padding = SettingsPanel.CONTENT_PADDING,
                    },
                    new DangerousRoundedButton
                    {
                        Text = BmsStrings.DeleteAllImportedFiles,
                        RelativeSizeAxes = Axes.X,
                        Height = 36,
                        Action = confirmDeleteAllBmsFiles,
                        Padding = SettingsPanel.CONTENT_PADDING,
                    },
                ],
            },
        ];
    }

    private Drawable createBackbeatSettings(BmsRulesetConfigManager manager)
    {
        var enabled = backbeatEnabled = manager.GetBindable<bool>(BmsRulesetSetting.BackbeatEnabled);
        var directory = backbeatDirectory = manager.GetBindable<string>(BmsRulesetSetting.BackbeatDirectory);
        var sync = game is OsuGame desktop && host != null && realm != null && storage != null
            ? BackbeatSynchronizer.GetOrCreate(desktop, host, realm, storage, manager, notifications, beatmapManager)
            : null;

        var location = new OsuTextFlowContainer { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y };
        directory.BindValueChanged(e => location.Text = string.IsNullOrWhiteSpace(e.NewValue)
            ? BmsStrings.BackbeatDirectoryUnset : BmsStrings.BackbeatDirectoryValue(e.NewValue), true);
        var status = new OsuTextFlowContainer { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Text = BmsStrings.BackbeatDisabled };
        var synchronise = new RoundedButton
        {
            Text = BmsStrings.BackbeatSynchronise,
            Action = () => sync?.RequestSync(),
            RelativeSizeAxes = Axes.X,
            Height = 36,
        };
        if (sync != null)
        {
            backbeatStatus = sync.Status.GetBoundCopy();
            backbeatStatus.BindValueChanged(e => status.Text = e.NewValue, true);
            synchronise.Enabled.BindTo(enabled);
        }
        else
            synchronise.Enabled.Value = false;

        return new FillFlowContainer
        {
            RelativeSizeAxes = Axes.X,
            AutoSizeAxes = Axes.Y,
            Direction = FillDirection.Vertical,
            Spacing = new osuTK.Vector2(0, 5),
            Padding = SettingsPanel.CONTENT_PADDING,
            Children =
            [
                new OsuSpriteText { Text = BmsStrings.BackbeatIntegration, Font = OsuFont.GetFont(size: 18) },
                new SettingsItemV2(new FormCheckBox { Caption = BmsStrings.BackbeatEnable, Current = enabled }),
                location,
                new RoundedButton
                {
                    Text = BmsStrings.BackbeatChooseDirectory,
                    RelativeSizeAxes = Axes.X,
                    Height = 36,
                    Action = () => performer?.PerformFromScreen(screen => screen.Push(new BackbeatDirectoryScreen(directory))),
                },
                synchronise,
                status,
            ],
        };
    }

    private sealed partial class BackbeatDirectoryScreen(Bindable<string> directory) : DirectorySelectScreen
    {
        public override LocalisableString HeaderText => BmsStrings.BackbeatChooseDirectory;
        public override bool HideOverlaysOnEnter => true;
        protected override DirectoryInfo? InitialPath => Directory.Exists(directory.Value) ? new DirectoryInfo(directory.Value) : null;

        protected override void OnSelection(DirectoryInfo selected)
        {
            directory.Value = selected.FullName;
            this.Exit();
        }
    }

    private void scoreGraphTargetModeChanged(ValueChangedEvent<BmsScoreGraphTargetMode> change)
    {
        if (customTargetPercentageItem != null)
            customTargetPercentageItem.CanBeShown.Value = change.NewValue == BmsScoreGraphTargetMode.CustomPercentage;
    }

    private sealed partial class BeatmapManagementSettings : SettingsSubsection
    {
        protected override LocalisableString Header => BmsStrings.BeatmapManagement;
    }

    private void reloadCurrentPreview()
    {
        Scheduler.AddOnce(() =>
        {
            if (musicController == null
                || workingBeatmap?.Value is not BmsWorkingBeatmap
                || BmsWorkingBeatmap.ActivePreviewTrack?.PlaybackMode != BmsPreviewTrackPlaybackMode.Preview)
                return;

            var wasPlaying = musicController.IsPlaying;
            musicController.ReloadCurrentTrack();

            if (wasPlaying)
                musicController.Play();
        });
    }

    private void confirmDeleteAllBmsFiles()
    {
        if (bmsImporter == null)
            return;

        // Mirror osu!'s maintenance mass-delete flow: require an explicit (hold-to-)confirm before
        // irreversibly removing every imported BMS beatmap.
        var dialog = new MassDeleteConfirmationDialog(
            () => bmsImporter.DeleteAllBmsFilesAsync(),
            BmsStrings.DeleteAllConfirmation);

        if (dialogOverlay != null)
            dialogOverlay.Push(dialog);
        else
            // No dialog overlay available (e.g. isolated test harness): fall back to direct deletion.
            bmsImporter.DeleteAllBmsFilesAsync();
    }

    private void confirmCleanupOrphans()
    {
        if (bmsImporter == null)
            return;

        var dialog = new MassDeleteConfirmationDialog(
            () => Task.Run(() => bmsImporter.CleanupOrphanedSets()),
            BmsStrings.CleanupOrphansConfirmation);

        if (dialogOverlay != null)
            dialogOverlay.Push(dialog);
        else
            bmsImporter.CleanupOrphanedSets();
    }
}
