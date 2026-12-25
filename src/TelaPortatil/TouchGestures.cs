using System;
using System.Collections.Generic;

namespace TelaPortatil;

/// <summary>A contact either taps or drags; changing direction never turns a drag back into a tap.</summary>
public sealed class TouchGesture
{
    private int? id;
    private double startX, startY;
    public bool Dragged { get; private set; }
    public double DeltaY { get; private set; }
    public bool Begin(int contactId, double x, double y)
    {
        if (id != null) return false;
        id = contactId; startX = x; startY = y; Dragged = false; DeltaY = 0;
        return true;
    }
    public void Move(int contactId, double x, double y)
    {
        if (id != contactId) return;
        DeltaY = y - startY;
        Dragged |= Math.Abs(x - startX) > 12 || Math.Abs(DeltaY) > 12;
    }
    public bool End(int contactId, bool inside)
    {
        if (id != contactId) return false;
        bool tap = inside && !Dragged;
        Cancel();
        return tap;
    }
    public void Cancel() { id = null; Dragged = false; DeltaY = 0; }
}

public sealed record TouchSelection(int X, int Y, long Timestamp);

public static class TouchCoordinates
{
    public static (int X, int Y) Map(uint x, uint y, int minX, int maxX, int minY, int maxY, PixelRect display, uint rotation)
    {
        double u = Math.Clamp(((double)x - minX) / (maxX - (double)minX), 0, 1);
        double v = Math.Clamp(((double)y - minY) / (maxY - (double)minY), 0, 1);
        (u, v) = rotation switch { 2 => (1 - v, u), 3 => (1 - u, 1 - v), 4 => (v, 1 - u), _ => (u, v) };
        return (display.X + (int)Math.Round(u * (display.Width - 1)), display.Y + (int)Math.Round(v * (display.Height - 1)));
    }
}

/// <summary>Only a short single-finger tap can request typing. Dragging and pinching cannot.</summary>
public sealed class RawTouchGesture
{
    private sealed class Contact(int x, int y, long now, bool cancelled)
    {
        internal readonly int StartX = x, StartY = y;
        internal readonly long Started = now;
        internal int X = x, Y = y;
        internal long Updated = now;
        internal bool Cancelled = cancelled;
    }
    private readonly Dictionary<int, Contact> contacts = new();
    private readonly List<int> expired = new();
    public bool HasContact(int id) => contacts.ContainsKey(id);
    internal void Clear() => contacts.Clear();
    public void CancelActive()
    {
        foreach (var contact in contacts.Values) contact.Cancelled = true;
    }
    public (int X, int Y)? Update(int id, bool down, int x, int y, long now)
    {
        // Recover after a device stops reporting before its final release packet.
        expired.Clear();
        foreach (var pair in contacts)
            if (now - pair.Value.Updated > 2000) expired.Add(pair.Key);
        foreach (int stale in expired) contacts.Remove(stale);
        if (down)
        {
            if (contacts.TryGetValue(id, out var current))
            {
                current.X = x; current.Y = y; current.Updated = now;
                current.Cancelled |= Math.Abs(x - current.StartX) > 12 || Math.Abs(y - current.StartY) > 12;
            }
            else
            {
                bool multiple = contacts.Count > 0;
                CancelActive();
                contacts[id] = new(x, y, now, multiple);
            }
            return null;
        }
        if (!contacts.Remove(id, out var ended) || ended.Cancelled || now < ended.Started || now - ended.Started > 1000) return null;
        // HID devices may zero X/Y in the release report. Use the last actual contact.
        return (ended.X, ended.Y);
    }
}

/// <summary>Windows marks promoted touch input with MI_WP_SIGNATURE and the touch bit.
/// See https://learn.microsoft.com/windows/win32/tablet/system-events-and-mouse-messages .</summary>
public sealed class TouchActivationGate
{
    private readonly object sync = new();
    private TouchSelection? pending;
    public const long ValidForMilliseconds = 1200;
    public static bool IsTouch(ulong extraInfo) => (extraInfo & 0xFFFFFF80UL) == 0xFF515780UL;
    public void Record(ulong extraInfo, int x, int y, long now)
    {
        lock (sync) pending = IsTouch(extraInfo) ? new(x, y, now) : null;
    }
    public void RecordTouch(int x, int y, long now)
    {
        lock (sync) pending = new(x, y, now);
    }
    public TouchSelection? Read(long now)
    {
        lock (sync)
        {
            if (pending != null && (now < pending.Timestamp || now - pending.Timestamp > ValidForMilliseconds)) pending = null;
            return pending;
        }
    }
    public bool Consume(TouchSelection selection, long now)
    {
        lock (sync)
        {
            if (Read(now) != selection) return false;
            pending = null;
            return true;
        }
    }
    public void Clear() { lock (sync) pending = null; }
}

