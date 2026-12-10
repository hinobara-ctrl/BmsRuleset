using System.Collections.Generic;
using System.Threading;

namespace osu.Game.Rulesets.BmsRuleset.IO.Input;

internal sealed class BmsControllerTrace
{
    private const int capacity = 256;
    private readonly Lock gate = new();
    private readonly List<string> lines = new(capacity);
    private int omitted;

    internal bool AcceptsEvents
    {
        get
        {
            lock (gate)
            {
                if (lines.Count < capacity - 24)
                    return true;
                omitted++;
                return false;
            }
        }
    }

    internal void Record(string line)
    {
        lock (gate)
        {
            if (lines.Count == capacity)
                omitted++;
            else
                lines.Add((line.Length > 512 ? line[..512] : line).Replace('\r', ' ').Replace('\n', ' '));
        }
    }

    internal string Export()
    {
        lock (gate)
            return $"BMS controller trace v1\n{string.Join('\n', lines)}\nomitted={omitted}";
    }
}
