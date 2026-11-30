using System.Collections.Generic;
using UnityEngine;

namespace ElectricTrainsLan.Game
{
    /// <summary>
    /// Shared timestamped snapshot buffer using sender-clock pacing + smoothed offset
    /// so packet arrival bursts never compress or stretch playback speed.
    /// </summary>
    public class SnapshotBuffer<T>
    {
        private struct Entry
        {
            public float Time;
            public T Data;
        }

        private readonly List<Entry> entries = new List<Entry>(32);
        private const int MaxEntries = 60;
        private const float MaxExtrapolateSeconds = 0.08f;

        private bool hasClockOffset;
        private float clockOffset;
        private float lastSenderTime;
        private int largeDriftCount;

        public int Count
        {
            get { return entries.Count; }
        }

        public bool TryGetLatest(out T data)
        {
            if (entries.Count == 0)
            {
                data = default(T);
                return false;
            }
            data = entries[entries.Count - 1].Data;
            return true;
        }

        public void Push(float senderTime, float localNow, T data)
        {
            if (hasClockOffset && senderTime <= lastSenderTime)
            {
                return; // drop out-of-order / duplicate timestamp
            }
            lastSenderTime = senderTime;

            float rawOffset = localNow - senderTime;
            if (!hasClockOffset)
            {
                clockOffset = rawOffset;
                hasClockOffset = true;
                largeDriftCount = 0;
            }
            else
            {
                float error = localNow - (senderTime + clockOffset);
                if (Mathf.Abs(error) > 2.0f)
                {
                    largeDriftCount++;
                    if (largeDriftCount >= 5)
                    {
                        clockOffset = rawOffset;
                        largeDriftCount = 0;
                    }
                }
                else
                {
                    largeDriftCount = 0;
                    // Asymmetric filter: track min-latency downward faster than jitter upward spikes.
                    float rate = error < 0f ? 0.15f : 0.015f;
                    clockOffset = Mathf.Lerp(clockOffset, rawOffset, rate);
                }
            }

            float time = senderTime + clockOffset;
            if (entries.Count > 0 && time <= entries[entries.Count - 1].Time)
            {
                time = entries[entries.Count - 1].Time + 0.001f;
            }

            entries.Add(new Entry { Time = time, Data = data });
            if (entries.Count > MaxEntries)
            {
                entries.RemoveRange(0, entries.Count - MaxEntries);
            }
        }

        public void Clear()
        {
            entries.Clear();
            hasClockOffset = false;
            clockOffset = 0f;
            lastSenderTime = 0f;
            largeDriftCount = 0;
        }

        public bool Sample(float renderTime, out T from, out T to, out float t)
        {
            int count = entries.Count;
            if (count == 0)
            {
                from = default(T);
                to = default(T);
                t = 0f;
                return false;
            }

            while (entries.Count > 2 && entries[1].Time <= renderTime)
            {
                entries.RemoveAt(0);
            }
            count = entries.Count;

            if (count == 1 || renderTime <= entries[0].Time)
            {
                from = entries[0].Data;
                to = from;
                t = 0f;
                return true;
            }

            Entry last = entries[count - 1];
            if (renderTime >= last.Time)
            {
                Entry prev = entries[count - 2];
                float span = last.Time - prev.Time;
                float ahead = Mathf.Min(renderTime - last.Time, MaxExtrapolateSeconds);
                if (span >= 0.005f && ahead > 0f)
                {
                    from = prev.Data;
                    to = last.Data;
                    t = Mathf.Min(1.5f, 1f + ahead / span);
                }
                else
                {
                    from = last.Data;
                    to = last.Data;
                    t = 0f;
                }
                return true;
            }

            for (int i = 0; i < count - 1; i++)
            {
                if (entries[i].Time <= renderTime && renderTime <= entries[i + 1].Time)
                {
                    from = entries[i].Data;
                    to = entries[i + 1].Data;
                    float span = entries[i + 1].Time - entries[i].Time;
                    t = span > 0.0001f ? Mathf.Clamp01((renderTime - entries[i].Time) / span) : 1f;
                    return true;
                }
            }

            from = last.Data;
            to = last.Data;
            t = 0f;
            return true;
        }
    }
}
