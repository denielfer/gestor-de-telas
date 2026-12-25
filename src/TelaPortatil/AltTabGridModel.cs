using System;
using System.Collections.Generic;
using System.Linq;

namespace TelaPortatil;

public sealed record AltTabScreenGroup(DisplayInfo Display, int Number, IReadOnlyList<DesktopWindow> Windows);

/// <summary>Pure model keeping standard MRU window order for the top strip and per-screen groups for the Windows layout map.</summary>
public sealed class AltTabGridModel
{
    private readonly List<AltTabScreenGroup> groups = new();
    private readonly List<DesktopWindow> recent = new();

    public IReadOnlyList<AltTabScreenGroup> Groups => groups;
    public IReadOnlyList<DesktopWindow> RecentWindows => recent;
    public IReadOnlyList<DesktopWindow> Ordered => recent;
    public nint SelectedHandle { get; private set; }

    public DesktopWindow? SelectedWindow =>
        recent.FirstOrDefault(w => w.Handle == SelectedHandle) ?? recent.FirstOrDefault();

    public void Load(IReadOnlyList<DisplayInfo> displays, IReadOnlyList<DesktopWindow> zOrderedWindows, bool selectPrevious = true)
    {
        groups.Clear();
        recent.Clear();
        recent.AddRange(zOrderedWindows);

        var byDisplay = new Dictionary<string, List<DesktopWindow>>();
        var unmapped = new List<DesktopWindow>();
        var displayIds = displays.Select(d => d.Id).ToHashSet();

        foreach (var w in zOrderedWindows)
        {
            if (w.DisplayId != null && displayIds.Contains(w.DisplayId))
            {
                if (!byDisplay.TryGetValue(w.DisplayId, out var list))
                {
                    list = new List<DesktopWindow>();
                    byDisplay[w.DisplayId] = list;
                }
                list.Add(w);
            }
            else
            {
                unmapped.Add(w);
            }
        }

        for (int i = 0; i < displays.Count; i++)
        {
            var d = displays[i];
            var list = byDisplay.TryGetValue(d.Id, out var found) ? found : new List<DesktopWindow>();
            if (i == 0 && unmapped.Count > 0) list.AddRange(unmapped);
            groups.Add(new AltTabScreenGroup(d, i + 1, list));
        }

        if (recent.Count == 0)
        {
            SelectedHandle = 0;
            return;
        }

        if (SelectedHandle != 0 && recent.Any(w => w.Handle == SelectedHandle))
            return;

        SelectedHandle = selectPrevious && recent.Count >= 2 ? recent[1].Handle : recent[0].Handle;
    }

    internal void BeginKeyboardSession(
        IReadOnlyList<DisplayInfo> displays, IReadOnlyList<DesktopWindow> orderedWindows, nint foreground, int direction)
    {
        Clear();
        Load(displays, orderedWindows, selectPrevious: false);
        if (recent.Count == 0) return;

        if (recent.Any(window => window.Handle == foreground))
        {
            SelectedHandle = foreground;
            Step(direction);
        }
        else if (direction < 0)
        {
            SelectedHandle = recent[^1].Handle;
        }
    }

    public void Select(nint handle)
    {
        if (recent.Any(w => w.Handle == handle))
            SelectedHandle = handle;
    }

    public void Step(int delta)
    {
        if (recent.Count == 0) { SelectedHandle = 0; return; }
        int index = recent.FindIndex(w => w.Handle == SelectedHandle);
        if (index < 0) index = 0;
        int next = ((index + delta) % recent.Count + recent.Count) % recent.Count;
        SelectedHandle = recent[next].Handle;
    }

    public void MoveVertical(int screenDelta)
    {
        // With one screen there is no other group to jump to; wrapping onto the same one would just reset the selection.
        if (groups.Count <= 1 || recent.Count == 0) return;
        int currentGroup = groups.FindIndex(g => g.Windows.Any(w => w.Handle == SelectedHandle));
        if (currentGroup < 0) { SelectedHandle = recent[0].Handle; return; }
        for (int step = 1; step <= groups.Count; step++)
        {
            int next = ((currentGroup + step * Math.Sign(screenDelta)) % groups.Count + groups.Count) % groups.Count;
            if (groups[next].Windows.Count > 0)
            {
                SelectedHandle = groups[next].Windows[0].Handle;
                return;
            }
        }
    }

    public DisplayInfo? DisplayForDigit(int number) =>
        number >= 1 && number <= groups.Count ? groups[number - 1].Display : null;

    public int NumberOf(string? displayId)
    {
        if (displayId == null) return 0;
        for (int i = 0; i < groups.Count; i++)
            if (groups[i].Display.Id == displayId) return groups[i].Number;
        return 0;
    }

    public void Clear()
    {
        groups.Clear();
        recent.Clear();
        SelectedHandle = 0;
    }
}
