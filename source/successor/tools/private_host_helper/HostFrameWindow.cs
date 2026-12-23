using System;
using System.Text;

namespace EHR.PrivateHost;

// Local diagnostics only. Sample once per Unity Update, never per
// FixedUpdate or per guest. No scene, actor or chat data enters this window.
internal sealed class HostFrameWindow
{
    private readonly int[] ms = new int[251];
    private long totalUs;
    private int count, maxUs, over50;

    internal void Add(float seconds)
    {
        if (!float.IsFinite(seconds) || seconds <= 0 || seconds > 3600 || count >= 1000000) return;
        int us = (int)Math.Min(int.MaxValue - 1000d, Math.Round(seconds * 1000000d));
        if (us == 0) return;
        ++ms[Math.Min(250, (us + 500) / 1000)];
        ++count;
        totalUs += us;
        maxUs = Math.Max(maxUs, us);
        if (us > 50000) ++over50;
    }

    internal void Reset()
    {
        Array.Clear(ms, 0, ms.Length);
        count = maxUs = over50 = 0;
        totalUs = 0;
    }

    // Sparse, mergeable histogram. Times round to the nearest ms. The
    // last bucket includes slower frames, while the max uses the real time.
    internal string Flush()
    {
        if (count == 0) return "frames=0";
        var line = new StringBuilder($"frames={count} sumUs={totalUs} maxUs={maxUs} over50={over50} msBuckets=");
        for (int i = 0; i < ms.Length; ++i)
            if (ms[i] != 0) line.Append(i).Append(':').Append(ms[i]).Append(',');
        --line.Length;
        Reset();
        return line.ToString();
    }
}
