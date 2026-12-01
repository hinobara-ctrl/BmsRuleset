using System.Collections.Generic;
using System.Linq;
using osu.Framework.Bindables;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Localisation;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.BmsRuleset.Beatmaps;
using osu.Game.Rulesets.BmsRuleset.Beatmaps.Objects;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Localisation;
using osu.Game.Rulesets.BmsRuleset.UI.Icons;
using osu.Game.Rulesets.Mods;
using osu.Game.Configuration;

namespace osu.Game.Rulesets.BmsRuleset.Gameplay.Mods;

public enum BmsExtraModeLevel
{
    [LocalisableDescription(typeof(BmsStrings), nameof(BmsStrings.ExtraModeLevelAuto))]
    Auto,

    [LocalisableDescription(typeof(BmsStrings), nameof(BmsStrings.ExtraModeLevel1))]
    Level1,

    [LocalisableDescription(typeof(BmsStrings), nameof(BmsStrings.ExtraModeLevel2))]
    Level2,
}

public class BmsModExtraMode : Mod, IApplicableAfterBeatmapConversion
{
    public override string Name => "Extra Mode";
    public override string Acronym => "EXT";
    public override IconUsage? Icon => BmsIcons.ExtraMode;
    public override LocalisableString Description => BmsStrings.ModExtraMode;

    public override ModType Type => ModType.Fun;

    [SettingSource(typeof(BmsStrings), nameof(BmsStrings.IncludeScratch), nameof(BmsStrings.IncludeScratchExtraDescription))]
    public Bindable<bool> IncludeScratch { get; } = new();

    [SettingSource(typeof(BmsStrings), nameof(BmsStrings.ExtraModeLevel), nameof(BmsStrings.ExtraModeLevelDescription))]
    public Bindable<BmsExtraModeLevel> Level { get; } = new(BmsExtraModeLevel.Auto);

    [SettingSource(typeof(BmsStrings), nameof(BmsStrings.KeepLongNotes), nameof(BmsStrings.KeepLongNotesDescription))]
    public Bindable<bool> KeepLongNotes { get; } = new();

    public void ApplyToBeatmap(IBeatmap beatmap)
    {
        if (beatmap is not BmsBeatmap bmsBeatmap)
            return;

        var releases = KeepLongNotes.Value ? null : removeLongNotes(bmsBeatmap);
        BmsExtraChartProcessor.Apply(bmsBeatmap, IncludeScratch.Value, Level.Value);

        // Release sounds are preserved as automatic audio, outside the pool of promotion candidates.
        if (releases is { Count: > 0 })
            bmsBeatmap.BackgroundSampleEvents = bmsBeatmap.BackgroundSampleEvents.Concat(releases)
                .OrderBy(evt => evt.Time).ThenBy(evt => evt.Tick).ToArray();
    }

    private static IReadOnlyList<BmsSampleEvent> removeLongNotes(BmsBeatmap beatmap)
    {
        var tailEvents = beatmap.LongNoteTailSampleEvents;
        beatmap.LongNoteTailSampleEvents = [];

        if (!beatmap.HitObjects.Any(n => n is BmsLongNote))
            return [];

        var sourceReleases = tailEvents.ToLookup(evt => (evt.Tick, evt.SampleKey, evt.Volume));
        var releases = new List<BmsSampleEvent>(tailEvents.Count);
        var notes = beatmap.HitObjects.ToList();
        for (var i = 0; i < notes.Count; i++)
        {
            if (notes[i] is not BmsLongNote hold)
                continue;

            var tap = hold.CreateSyntheticEndpoint(hold.StartTime);
            tap.SourceChannel = BmsLayout.NormaliseChannel(hold.SourceChannel);
            tap.Samples = hold.Samples;
            notes[i] = tap;

            // Earlier mods can remove a hold or move its audio to BGM. Only migrate releases owned by live holds.
            if (hold.TailSampleKey is not { } key || !beatmap.SampleDefinitions.TryGetValue(key, out var path) || string.IsNullOrWhiteSpace(path))
                continue;

            var tick = hold.EndTick ?? 0;
            releases.Add(sourceReleases[(tick, key, hold.TailSampleVolume)].FirstOrDefault()
                         ?? new BmsSampleEvent(hold.EndTime, tick, key, hold.TailSampleVolume));
        }

        beatmap.HitObjects = notes;
        return releases;
    }
}
