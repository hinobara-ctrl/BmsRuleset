import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { mkdtempSync, rmSync, rmdirSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

const referenceSha = "cdd5ffaaef52ca228b01f1b7af2adbf7c4a4a66a";
const [, , referencePath, ecjJar] = process.argv;
if (!referencePath)
    throw new Error("Usage: node <this script> <beatoraja checkout> [ECJ jar if javac is unavailable]");

// Positions are synthetic reported units. The physical turn in this fixture is 144 units.
const traces = {
    head: [[0, 80], [5, 81], [10, 82], [15, 83]],
    reversal: [[0, 80], [5, 83], [48, 84], [60, 83], [70, 82], [80, 81]],
    clockwise_wrap: [[0, 285], [4, 286], [8, 287], [12, 0], [16, 1], [20, 2], [24, 3]],
    slow: [[0, 80], [10, 81], [55, 82], [100, 83], [145, 84], [190, 85]],
    idle_jitter: [[0, 80], [5, 81], [10, 80], [15, 81], [20, 80], [25, 81], [30, 80]],
    active_jitter: [[0, 80], [5, 83], [20, 82], [24, 83], [28, 82], [32, 83]],
    fast_turns: [[0, 80], [5, 83], [12, 80], [19, 83], [26, 80], [33, 83]],
    same_timestamp: [[0, 80], [10, 83], [10, 80], [12, 83]],
    stop_gap_restart: [[0, 80], [5, 83], [15, 84], [90, 85], [95, 86], [100, 87]],
    deadline_tie: [[0, 80], [5, 83], [65, 84], [66, 85]],
    half_period: [[0, 80], [5, 224], [10, 225], [15, 226], [20, 227]],
    discontinuity: [[0, 80], [5, 83], [30, null], [40, 200], [41, 201], [42, 202], [43, 203]],
};
const period = 288;
const unitsPerTurn = 144;
const end = 650;

function signedDelta(previous, current, range) {
    const delta = (current - previous) % range;
    if (Math.abs(delta) * 2 === range)
        return null;
    if (delta > range / 2)
        return delta - range;
    if (delta < -range / 2)
        return delta + range;
    return delta;
}

function reachesAngle(counts, percent, units) {
    return counts !== 0 && Math.abs(counts) * 2400 >= percent * units;
}

// Exploratory model: net travel to activate, opposing excursion from the last peak to reverse,
// and inactivity since peak progress to release. Values are comparison inputs.
function trial(samples, reversalQuarterDegrees, idleMs, frameMs, activationQuarterDegrees = 30, calibratedUnits = unitsPerTurn) {
    const reaches = (counts, quarterDegrees) => counts !== 0 && Math.abs(counts) * 1440 >= quarterDegrees * calibratedUnits;
    const result = [];
    let index = 0;
    let previous = null;
    let direction = 0;
    let travel = 0;
    let peak = 0;
    let lastProgress = null;
    const emit = (time, state, sign) => result.push([time, state, sign]);
    function neutral(time) {
        if (direction)
            emit(time, "up", direction);
        direction = travel = peak = 0;
        lastProgress = null;
    }
    function expire(time, inclusive) {
        if (lastProgress === null)
            return;
        const deadline = lastProgress + idleMs;
        if (deadline < time || (inclusive && deadline === time))
            neutral(deadline);
    }
    function sample(time, position) {
        const old = previous;
        previous = position;
        if (position === null) {
            neutral(time);
            return;
        }
        if (old === null)
            return;
        const delta = signedDelta(old, position, period);
        if (delta === null) {
            neutral(time);
            return;
        }
        if (delta === 0)
            return;
        if (!direction) {
            travel += delta;
            lastProgress = time;
            if (reaches(travel, activationQuarterDegrees)) {
                direction = Math.sign(travel);
                emit(time, "down", direction);
                travel = peak = 0;
            }
            return;
        }

        travel += delta * direction;
        if (reaches(peak - travel, reversalQuarterDegrees) && Math.sign(delta) !== direction) {
            emit(time, "up", direction);
            direction = -direction;
            emit(time, "down", direction);
            travel = peak = 0;
            lastProgress = time;
        } else if (travel > peak) {
            peak = travel;
            lastProgress = time;
        }
    }
    for (let now = 0; now <= end + frameMs; now += frameMs) {
        while (index < samples.length && samples[index][0] <= now) {
            const time = samples[index][0];
            expire(time, false);
            while (index < samples.length && samples[index][0] === time)
                sample(...samples[index++]);
            expire(time, true);
        }
        expire(now, true);
    }
    return result;
}

const javaInput = [];
for (const pollMs of [1, 2, 4]) {
    for (const [name, samples] of Object.entries(traces)) {
        if (name === "discontinuity")
            continue;
        let index = 0;
        for (let time = 0; time <= end; time += pollMs) {
            while (index + 1 < samples.length && samples[index + 1][0] <= time)
                index++;
            const position = samples[index][1] * 2 / (period - 1) - 1;
            javaInput.push([name + "_" + pollMs, time, position].join(","));
        }
    }
}

function runActualReference() {
    const source = execFileSync("git", ["-C", referencePath, "show",
        referenceSha + ":src/bms/player/beatoraja/input/controller/BMControllerInputProcessor.java"], { encoding: "utf8" });
    const tick = source.match(/private static final float TICK_MAX_SIZE = [^;]+;/)?.[0];
    const diff = source.indexOf("public static int computeAnalogDiff(");
    const diffEnd = source.indexOf("private boolean scratchInput(", diff);
    const classes = source.indexOf("private static interface AnalogScratchAlgorithm");
    if (!tick || diff < 0 || diffEnd < 0 || classes < 0)
        throw new Error("The pinned source does not contain the expected analog algorithms");

    // Compile exact methods from the local reference into a temporary probe. Export only the results.
    const wrapper = `import java.io.BufferedReader;
import java.io.InputStreamReader;
public final class ScratchProbe {
    ${tick}
    ${source.slice(diff, diffEnd)}
    ${source.slice(classes, source.lastIndexOf("}"))}
    public static void main(String[] args) throws Exception {
        BufferedReader reader = new BufferedReader(new InputStreamReader(System.in));
        String key = null;
        AnalogScratchAlgorithm[] algorithms = null;
        boolean[][] previous = null;
        String line;
        while ((line = reader.readLine()) != null) {
            String[] fields = line.split(",");
            float position = Float.parseFloat(fields[2]);
            if (!fields[0].equals(key)) {
                key = fields[0];
                algorithms = new AnalogScratchAlgorithm[] {
                    new AnalogScratchAlgorithmVersion1(100), new AnalogScratchAlgorithmVersion2(100)
                };
                for (AnalogScratchAlgorithm algorithm : algorithms)
                    algorithm.reset(position);
                previous = new boolean[2][2];
                continue;
            }
            for (int i = 0; i < algorithms.length; i++) {
                boolean[] next = { algorithms[i].analogScratchInput(position, true), algorithms[i].analogScratchInput(position, false) };
                for (int sign = 0; sign < 2; sign++) {
                    if (previous[i][sign] != next[sign])
                        System.out.println(key + "," + (i + 1) + "," + fields[1] + "," + (next[sign] ? "down" : "up") + "," + (sign == 0 ? 1 : -1));
                }
                previous[i] = next;
            }
        }
    }
}`;
    const temp = mkdtempSync(join(tmpdir(), "bms-scratch-probe-"));
    try {
        const file = join(temp, "ScratchProbe.java");
        writeFileSync(file, wrapper);
        if (ecjJar)
            execFileSync("java", ["-jar", ecjJar, "-encoding", "UTF-8", "-1.8", "-proc:none", "-d", temp, file], { stdio: "inherit" });
        else
            execFileSync("javac", ["-encoding", "UTF-8", "-d", temp, file], { stdio: "inherit" });
        return execFileSync("java", ["-cp", temp, "ScratchProbe"], { input: javaInput.join("\n"), encoding: "utf8" })
            .trim().split(/\r?\n/).filter(Boolean);
    } finally {
        rmSync(join(temp, "ScratchProbe.java"), { force: true });
        for (const name of ["ScratchProbe", "ScratchProbe$AnalogScratchAlgorithm", "ScratchProbe$AnalogScratchAlgorithmVersion1", "ScratchProbe$AnalogScratchAlgorithmVersion2"])
            rmSync(join(temp, name + ".class"), { force: true });
        rmdirSync(temp);
    }
}


assert.deepEqual([
    signedDelta(254, 255, 256), signedDelta(255, 0, 256), signedDelta(0, 255, 256),
    signedDelta(1, 1, 256), signedDelta(0, 128, 256), signedDelta(128, 0, 256),
    signedDelta(2, 0, 3), signedDelta(0, 2, 3),
], [1, 1, -1, 0, null, null, 1, -1]);

for (const [percent, units, minimum] of [[0, 144, 1], [10, 144, 1], [25, 144, 2], [50, 144, 3],
    [75, 144, 5], [100, 144, 6], [50, 288, 6], [50, 220, 5], [50, 65536, 1366]]) {
    assert.equal(reachesAngle(minimum - 1, percent, units), false);
    assert.equal(reachesAngle(minimum, percent, units), true);
    assert.equal(reachesAngle(-minimum, percent, units), true);
}
assert.equal((0x00000010 - 0xfffffff0) >>> 0, 32);
assert.deepEqual(trial(traces.head, 0, 60, 16, 0), [[5, "down", 1], [75, "up", 1]]);
assert.deepEqual(trial(traces.head, 15, 60, 16), [[15, "down", 1], [75, "up", 1]]);
assert.deepEqual(trial(traces.same_timestamp, 15, 60, 16), [
    [10, "down", 1], [10, "up", 1], [10, "down", -1], [12, "up", -1], [12, "down", 1], [72, "up", 1],
]);
assert.deepEqual(trial(traces.discontinuity, 15, 60, 16), [[5, "down", 1], [30, "up", 1], [43, "down", 1], [103, "up", 1]]);
assert.deepEqual(trial(traces.deadline_tie, 15, 60, 16), [[5, "down", 1], [126, "up", 1]]);

console.log("scenario,algorithm,configuration,time_ms,transition,direction");
for (const line of runActualReference()) {
    const [key, version, time, edge, sign] = line.split(",");
    const split = key.lastIndexOf("_");
    console.log([key.slice(0, split), "beatoraja_v" + version, "poll_" + key.slice(split + 1) + "ms", time, edge, sign].join(","));
}
for (const [name, samples] of Object.entries(traces)) {
    const immediate = trial(samples, 0, 60, 1, 0);
    assert.deepEqual(trial(samples, 0, 60, 33, 0), immediate, name + " immediate cadence changed events");
    if (!immediate.length)
        console.log([name, "candidate", "activation_0_reverse_0_idle_60", "", "none", ""].join(","));
    for (const event of immediate)
        console.log([name, "candidate", "activation_0_reverse_0_idle_60", ...event].join(","));
    for (const reverse of [0, 25, 50]) {
        for (const idle of [35, 60, 100]) {
            const events = trial(samples, reverse * 3 / 5, idle, 1);
            for (const frame of [2, 7, 16, 33])
                assert.deepEqual(trial(samples, reverse * 3 / 5, idle, frame), events, name + " cadence changed events");
            if (!events.length)
                console.log([name, "candidate", "reverse_" + reverse + "_idle_" + idle, "", "none", ""].join(","));
            for (const event of events)
                console.log([name, "candidate", "reverse_" + reverse + "_idle_" + idle, ...event].join(","));
        }
    }
}

const anglePairs = [[30, 15], [30, 20], [24, 16], [30, 30]];
const quantizedSteps = [
    [72, [[2, 1], [2, 1], [2, 1], [2, 2]]],
    [144, [[3, 2], [3, 2], [3, 2], [3, 3]]],
    [200, [[5, 3], [5, 3], [4, 3], [5, 5]]],
    [288, [[6, 3], [6, 4], [5, 4], [6, 6]]],
    [360, [[8, 4], [8, 5], [6, 4], [8, 8]]],
    [432, [[9, 5], [9, 6], [8, 5], [9, 9]]],
];
const unitStepTrace = [[0, 80]];
for (let step = 1; step <= 12; step++)
    unitStepTrace.push([step * 5, 80 + step]);
for (let step = 1; step <= 12; step++)
    unitStepTrace.push([(12 + step) * 5, 92 - step]);

for (const [units, expected] of quantizedSteps) {
    for (const [index, [activation, reversal]] of anglePairs.entries()) {
        const [head, turn] = expected[index];
        const result = trial(unitStepTrace, reversal, 60, 1, activation, units);
        assert.deepEqual(result, [[head * 5, "down", 1], [60 + turn * 5, "up", 1],
            [60 + turn * 5, "down", -1], [180, "up", -1]]);
        assert.deepEqual(trial(unitStepTrace, reversal, 60, 33, activation, units), result);
        for (const event of result)
            console.log(["quantization_" + units, "candidate", "angles_" + activation / 4 + "_" + reversal / 4, ...event].join(","));
    }
}
