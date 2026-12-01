using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Bindables;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets.BmsRuleset.Beatmaps;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Judgement;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Mods;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Replays;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Scoring;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Scoring.Events;
using osu.Game.Rulesets.BmsRuleset.UI.Ranking;
using osu.Game.Rulesets.BmsRuleset.UI.SongSelect.Lamp;
using osu.Game.Scoring;
using osu.Game.Screens.Play;

namespace osu.Game.Rulesets.BmsRuleset.UI.HudComponents;

internal sealed class BmsScoreGraphDifferenceProvider : IDisposable
{
    internal Bindable<int> PersonalBestDifference { get; } = new();
    internal Bindable<int> TargetDifference { get; } = new();

    internal int PersonalBestFinalScore { get; private set; }
    internal int[] PersonalBestProgression { get; private set; } = [];
    internal IReadOnlyList<BmsJudgementEvent> PersonalBestJudgementEvents { get; private set; } = [];
    internal bool IsInitialised { get; private set; }

    private readonly Bindable<BmsScoreGraphTargetMode> targetMode = new(BmsScoreGraphTargetMode.NextRank);
    private readonly Bindable<double> customTargetPercentage = new(0.9);
    private BmsScoreProcessor? scoreProcessor;
    private int maximumExScore;
    private int totalScoringEvents;
    private int targetFinalScore;
    private int currentScore;
    private int judgedEvents;
    private long displayedStatisticsVersion = -1;

    internal void Initialise(
        GameplayState? gameplayState,
        BmsScoreProcessor? scoreProcessor,
        RealmAccess? realm,
        ScoreManager? scoreManager,
        BeatmapManager? beatmapManager,
        BmsRulesetConfigManager? config)
    {
        if (IsInitialised)
            throw new InvalidOperationException("The score graph difference provider has already been initialised.");

        config ??= BmsRulesetRuntime.ConfigManager;
        config?.BindWith(BmsRulesetSetting.ScoreGraphTargetMode, targetMode);
        config?.BindWith(BmsRulesetSetting.ScoreGraphCustomTargetPercentage, customTargetPercentage);
        targetMode.BindValueChanged(_ => updateTarget(), true);
        customTargetPercentage.BindValueChanged(_ => updateTarget(), true);

        if (targetMode.Value == BmsScoreGraphTargetMode.PersonalBest)
            targetMode.Value = BmsScoreGraphTargetMode.NextRank;

        this.scoreProcessor = scoreProcessor;

        if (scoreProcessor != null)
        {
            maximumExScore = BmsExScore.Calculate(scoreProcessor.MaximumStatistics);
            totalScoringEvents = maximumExScore / 2;
        }

        loadPersonalBest(gameplayState, realm, scoreManager, beatmapManager);
        IsInitialised = true;
        updateTarget();
        Update();
    }

    internal void Update()
    {
        if (scoreProcessor == null || displayedStatisticsVersion == scoreProcessor.StatisticsVersion)
            return;

        displayedStatisticsVersion = scoreProcessor.StatisticsVersion;
        currentScore = BmsExScore.Calculate(scoreProcessor.Statistics);
        judgedEvents = scoreProcessor.ScoringJudgementEventCount;
        updateDifferences();
    }

    public void Dispose()
    {
        targetMode.UnbindAll();
        customTargetPercentage.UnbindAll();
    }

    private void loadPersonalBest(GameplayState? gameplayState, RealmAccess? realm, ScoreManager? scoreManager, BeatmapManager? beatmapManager)
    {
        if (gameplayState == null || realm == null || scoreManager == null || maximumExScore <= 0)
            return;

        try
        {
            var beatmapHash = gameplayState.Score.ScoreInfo.BeatmapHash;
            var rulesetShortName = gameplayState.Ruleset.RulesetInfo.ShortName;
            var localUserId = gameplayState.Score.ScoreInfo.UserID;

            var scores = realm.Run(r => r.All<ScoreInfo>()
                .Where(score => score.BeatmapHash == beatmapHash && !score.DeletePending)
                .ToArray()
                .Where(score => score.Ruleset.ShortName == rulesetShortName)
                .Where(score => score.UserID == localUserId || score.UserID <= 1)
                .Select(score => score.DeepClone())
                .ToArray());

            var personalBest = BmsLampScoreSelector.SelectBest(scores, gameplayState.Mods, maximumExScore);

            if (personalBest == null)
                return;

            PersonalBestFinalScore = BmsExScore.Calculate(personalBest, maximumExScore);

            var scoreWithReplay = scoreManager.GetScore(personalBest);

            if (scoreWithReplay == null)
                return;

            var replay = scoreWithReplay.Replay;
            if (beatmapManager != null && replay.HasReceivedAllFrames && replay.Frames.Count > 0)
            {
                var mods = scoreWithReplay.ScoreInfo.Mods;
                using var windows = BmsJudgementProfileProvider.UseWindowMods(mods.OfType<IApplicableToJudgementWindow>().ToArray());
                var beatmap = beatmapManager.GetWorkingBeatmap(personalBest.BeatmapInfo).GetPlayableBeatmap(personalBest.Ruleset, mods);
                if (beatmap is BmsBeatmap bmsBeatmap)
                    PersonalBestJudgementEvents = BmsReplaySimulation.Run(bmsBeatmap, replay, scoreWithReplay.ScoreInfo).Judgements;
            }

            PersonalBestProgression = BmsExScore.CreateProgression(PersonalBestJudgementEvents);
        }
        catch (Exception exception)
        {
            BmsLogger.Error(exception, "Failed to load the BMS score graph personal best.");
        }
    }

    private void updateTarget()
    {
        targetFinalScore = BmsScoreGraph.CalculateTargetScore(targetMode.Value, PersonalBestFinalScore, maximumExScore, customTargetPercentage.Value);
        updateDifferences();
    }

    private void updateDifferences()
    {
        if (maximumExScore <= 0)
            return;

        var personalBestScore = BmsScoreGraph.ScoreAtProgress(
            PersonalBestFinalScore,
            PersonalBestProgression,
            judgedEvents,
            totalScoringEvents);
        var targetScore = BmsScoreGraph.ScoreAtProgress(targetFinalScore, [], judgedEvents, totalScoringEvents);

        PersonalBestDifference.Value = currentScore - personalBestScore;
        TargetDifference.Value = currentScore - targetScore;
    }
}
