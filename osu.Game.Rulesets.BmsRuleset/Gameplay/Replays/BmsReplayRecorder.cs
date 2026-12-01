using System.Collections.Generic;
using System.Linq;
using osu.Framework.Input;
using osu.Game.Replays;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.Replays;
using osu.Game.Rulesets.UI;
using osu.Game.Scoring;
using osuTK;

namespace osu.Game.Rulesets.BmsRuleset.Gameplay.Replays;

public partial class BmsReplayRecorder(
    Score score,
    BmsJudgementAlgorithm algorithm = BmsJudgementAlgorithm.Combo) : ReplayRecorder<BmsAction>(score)
{
    private readonly Replay replay = score.Replay;
    private BmsReplayFrame? terminal;
    private BmsReplayFrame? lastControllerFrame;
    private BmsInputManager? inputManager;
    private double inputTime => inputManager?.ControllerActionTime ?? Time.Current;

    protected override void LoadComplete()
    {
        base.LoadComplete();
        inputManager = GetContainingInputManager() as BmsInputManager;
    }

    public override void RecordFrame(bool important)
    {
        if (terminal != null && ReferenceEquals(replay.Frames.LastOrDefault(), terminal))
            replay.Frames.RemoveAt(replay.Frames.Count - 1);

        if (important || replay.Frames.Count == 0)
            base.RecordFrame(important);
        var time = inputTime;
        if (replay.Frames.LastOrDefault() is BmsReplayFrame last && (last == lastControllerFrame ? last.Time < time : last.Time != time))
        {
            // One mutable endpoint preserves early termination without accumulating idle samples.
            terminal ??= new BmsReplayFrame();
            terminal.Time = time;
            terminal.Actions.Clear();
            terminal.Actions.AddRange(last.Actions);
            replay.Frames.Add(terminal);
        }
    }

    protected override ReplayFrame? HandleFrame(Vector2 mousePosition, List<BmsAction> actions, ReplayFrame? previousFrame)
    {
        if (previousFrame is BmsReplayFrame previous && previous.Actions.Count == actions.Count && previous.Actions.All(actions.Contains))
            return null;

        var frame = new BmsReplayFrame(inputTime, actions.ToArray())
        {
            Algorithm = previousFrame == null ? algorithm : BmsJudgementAlgorithm.Combo,
        };

        // A controller edge can occupy the next representable instant after the current checkpoint.
        lastControllerFrame = inputManager?.ControllerActionTime.HasValue == true ? frame : null;
        return frame;
    }
}
