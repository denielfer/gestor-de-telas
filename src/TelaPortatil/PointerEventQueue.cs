using System;

namespace TelaPortatil;

/// <summary>Bounded handoff from the hook to the UI. Samples remain ordered;
/// overflow cancels the incomplete gesture instead of inventing a tap.</summary>
internal sealed class PointerEventQueue
{
    private readonly object sync = new();
    private readonly PointerObservation[] items;
    private int head, count;
    private bool scheduled;

    internal PointerEventQueue(int capacity = 256)
    {
        if (capacity < 2) throw new ArgumentOutOfRangeException(nameof(capacity));
        items = new PointerObservation[capacity];
    }
    internal bool Enqueue(PointerObservation item)
    {
        lock (sync)
        {
            if (count == items.Length)
            {
                head = count = 0;
                // A non-touch cancellation also invalidates pending native activation.
                items[count++] = new(InputMessages.CancelObservation, 0, 0, 0, item.Timestamp);
            }
            items[(head + count) % items.Length] = item;
            count++;
            if (scheduled) return false;
            scheduled = true;
            return true;
        }
    }
    internal bool TryTake(out PointerObservation item)
    {
        lock (sync)
        {
            if (count == 0) { item = default; return false; }
            item = items[head]; head = (head + 1) % items.Length; count--;
            return true;
        }
    }
    internal bool CompleteBatch()
    {
        lock (sync)
        {
            if (count != 0) return true;
            scheduled = false;
            return false;
        }
    }
    internal void Clear()
    {
        lock (sync) { head = count = 0; scheduled = false; }
    }
}
