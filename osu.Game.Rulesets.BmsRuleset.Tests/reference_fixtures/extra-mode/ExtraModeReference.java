package bms.player.beatoraja.pattern;

import java.nio.file.Path;
import java.util.List;
import java.util.ArrayList;
import bms.model.BMSDecoder;
import bms.model.BMSModel;
import bms.model.LongNote;
import bms.model.MineNote;

public class ExtraModeReference {
    public static void main(String[] args) {
        BMSModel model = new BMSDecoder().decode(Path.of(args[0]));
        new ExtraNoteModifier(0, Integer.parseInt(args[1]), Boolean.parseBoolean(args[2])).modify(model);
        List<String> rows = new ArrayList<>();
        for (var timeline : model.getAllTimeLines()) {
            long tick = Math.round(timeline.getSection() * 192);
            long time = timeline.getMicroTime();
            for (int lane = 0; lane < model.getMode().key; lane++) {
                var note = timeline.getNote(lane);
                if (note == null || note instanceof LongNote ln && ln.isEnd())
                    continue;

                // The fixtures use 5K and define WAV00 to WAV03 in slot order.
                int column = (lane + 1) % 6;
                String kind = note instanceof LongNote ? "hold" : note instanceof MineNote ? "mine" : "tap";
                long duration = note instanceof LongNote ln ? ln.getPair().getMicroTime() - time : 0;
                rows.add(row(tick, time, column, note.getWav(), kind, duration));
            }
            for (var note : timeline.getBackGroundNotes())
                rows.add(row(tick, time, -1, note.getWav(), "bgm", 0));
        }
        rows.stream().sorted().forEach(System.out::println);
    }

    private static String row(long tick, long time, int column, int sample, String kind, long duration) {
        return tick + "," + time + "," + column + "," + sample + "," + kind + "," + duration;
    }
}

// The modifier only uses its superclass to record the assist flag. The rest of
// PatternModifier depends on the client and unrelated modifiers.
abstract class PatternModifier {
    enum AssistLevel { NONE, ASSIST }

    public abstract void modify(BMSModel model);

    protected void setAssistLevel(AssistLevel assist) { }
}
