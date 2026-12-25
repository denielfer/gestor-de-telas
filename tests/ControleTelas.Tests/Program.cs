using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ControleTelas;

if (args.Length == 2 && args[0] == "--brightness-live") return BrightnessLive(args[1]);
if (args.Length == 1 && args[0] == "--modes-live") return ModesLive();
if (args.Length == 2 && args[0] == "--menu-live") return MenuLive(args[1]);
if (args.Length == 2 && args[0] == "--hdr-live") return HdrLive(args[1]);
if (args.Length == 1 && args[0] == "--restore-live") return RestoreLive();

var cases =new (string, Action)[]
{
    ("Settings are an embedded section with in-place selection and confirmation", () => RunSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var snapshot = Fixture();
        var view = new DisplaySettingsView(new EditorState(snapshot, Adjustments(snapshot)), snapshot.Paths[1].Key);
        var picker = (ComboBox)view.FindName("MonitorPicker");
        Equal(snapshot.Paths[1].Key, ((MonitorAdjustment)picker.SelectedItem).Monitor.Key);
        True(view.FindName("BackButton") is null);
        True(view.SelectMonitor(snapshot.Paths[0].Key));
        Equal(snapshot.Paths[0].Key, ((MonitorAdjustment)picker.SelectedItem).Monitor.Key);
        Equal(snapshot.Paths[0].Key, view.SelectedKey);
        True(!view.SelectMonitor("desconhecida"));
        Equal(snapshot.Paths[0].Key, view.SelectedKey);
        var overlay = (Grid)view.FindName("ConfirmationOverlay");
        var keep = view.ConfirmAsync();
        Equal(Visibility.Visible, overlay.Visibility);
        ((Button)view.FindName("KeepButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        True(AwaitConfirmation(keep));
        Equal(Visibility.Collapsed, overlay.Visibility);
        var cancel = view.ConfirmAsync();
        ((Button)view.FindName("RevertButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        True(!AwaitConfirmation(cancel));
        True(!AwaitConfirmation(view.ConfirmAsync(TimeSpan.Zero)));
        var unloaded = view.ConfirmAsync();
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        True(!AwaitConfirmation(unloaded));
        Equal(Visibility.Collapsed, overlay.Visibility);
    })),
    ("Applied and rollback layouts are persisted in the Windows display database", () =>
    {
        var original = Fixture();
        var changed = DisplayService.Keep(original, new HashSet<string> { original.Paths[0].Key });
        // SDC_APPLY alone changes the desktop but leaves Windows' resume layout old.
        // The exact same write policy is used when applying the rollback snapshot.
        foreach (var snapshot in new[] { original, changed })
        {
            var flags = DisplayService.ConfigurationFlags(snapshot, validateOnly: false);
            Equal(0x200u, flags & 0x200u);
            Equal(0xA0u, flags & 0xA0u);
            Equal(0u, flags & 0x40u);
        }
    }),
    ("Validation never applies or saves a layout, including driver-adjustable modes", () =>
    {
        foreach (var allowChanges in new[] { false, true })
        {
            var snapshot = new DisplaySnapshot { AwarenessFlags = 0x20000, AllowDriverChanges = allowChanges };
            var validation = DisplayService.ConfigurationFlags(snapshot, validateOnly: true);
            var application = DisplayService.ConfigurationFlags(snapshot, validateOnly: false);
            Equal(0u, validation & (0x80u | 0x200u));
            Equal(0x60u, validation & 0x60u);
            Equal(0x20000u, validation & 0x20000u);
            Equal(0x20000u, application & 0x20000u);
            Equal(allowChanges ? 0x400u : 0u, validation & 0x400u);
            Equal(allowChanges ? 0x400u : 0u, application & 0x400u);
        }
    }),
    ("Windows SDK ABI", () =>
    {
        Equal(72, Marshal.SizeOf<DisplayPath>());
        Equal(64, Marshal.SizeOf<DisplayMode>());
        Equal(420, Marshal.SizeOf<TargetName>());
        Equal(84, Marshal.SizeOf<SourceName>());
        Equal(80, Marshal.SizeOf<PreferredMode>());
        Equal(32, Marshal.OffsetOf<PreferredMode>(nameof(PreferredMode.Raw0)).ToInt32());
        Equal(32, Marshal.SizeOf<AdvancedColorInfo>());
        Equal(36, Marshal.SizeOf<AdvancedColorInfo2>());
        Equal(24, Marshal.SizeOf<ColorState>());
        Equal(28, Marshal.SizeOf<DxgiMode>());
        Equal(IntPtr.Size == 8 ? 96 : 92, Marshal.SizeOf<DxgiOutputDescription>());
        Equal(28, Marshal.OffsetOf<DisplayMode>(nameof(DisplayMode.X)).ToInt32());
        Equal(32, Marshal.OffsetOf<DisplayMode>(nameof(DisplayMode.VerticalSync)).ToInt32());
    }),
    ("Unchanged settings retain signal timings", () =>
    {
        var snapshot = Fixture(); var edits = Adjustments(snapshot);
        var plan = DisplayPreferences.Build(snapshot, edits);
        True(!plan.DisplayChanged && !plan.HdrChanged);
        foreach (var path in plan.Snapshot.Paths)
            Equal(0xF123456789ABCDEFUL, plan.Snapshot.Modes[path.Target.ModeIndex].Raw0);
    }),
    ("Monitor names are reused only within the snapshot that read them", () =>
    {
        var before = Fixture(); var after = Fixture(); var path = before.Paths[0];
        before.TargetNames.Add(path.Key, new TargetName { FriendlyName = "Original", DevicePath = "original", Technology = 5 });
        after.TargetNames.Add(path.Key, new TargetName { FriendlyName = "Replacement", DevicePath = "replacement", Technology = 10 });
        var described = DisplayService.WithDescriptions(before, before.Monitors);
        Equal("Original", DisplayService.GetName(described, path).FriendlyName);
        Equal("Replacement", DisplayService.GetName(after, path).FriendlyName);
        Equal("original", DisplayService.GetName(before, path).DevicePath);
    }),
    ("Map drag retains visuals and does not invalidate layout", () => RunSta(() =>
    {
        var edits = Adjustments(Fixture()); var canvas = new Canvas();
        var map = new DisplayMap(canvas, (_, _) => { });
        map.Update(edits, edits[0], 0.1, 10, 20);
        canvas.Measure(new Size(1000, 300)); canvas.Arrange(new Rect(0, 0, 1000, 300));
        var original = canvas.Children.Cast<Border>().ToArray();
        var transform = (TranslateTransform)original[0].RenderTransform;
        for (var i = 0; i < 1000; i++) map.Move(edits[0], i, -i);
        Equal(999d, transform.X); Equal(-999d, transform.Y);
        True(canvas.IsMeasureValid && canvas.IsArrangeValid);
        True(original.All(b => b.IsMeasureValid && b.IsArrangeValid));
        True(original.SequenceEqual(canvas.Children.Cast<Border>()));
        True(ReferenceEquals(transform, original[0].RenderTransform));
    })),
    ("Map updates selection, rotation and primary without rebuilding tiles", () => RunSta(() =>
    {
        var edits = Adjustments(Fixture()); var canvas = new Canvas();
        var map = new DisplayMap(canvas, (_, _) => { });
        map.Update(edits, edits[0], 0.1, 10, 20);
        var tile = (Border)canvas.Children[0]; var selectedBrush = tile.Background;
        edits[0].Rotation = 2; edits[0].Primary = false; edits[1].Primary = true;
        edits[0].X = -1080;
        map.Update(edits, edits[1], 0.2, 30, 40);
        True(ReferenceEquals(tile, canvas.Children[0]));
        True(!ReferenceEquals(selectedBrush, tile.Background));
        True(ReferenceEquals(selectedBrush, ((Border)canvas.Children[1]).Background));
        True(tile.Background.IsFrozen && tile.BorderBrush.IsFrozen);
        Equal(216d, tile.Width); Equal(384d, tile.Height);
        Equal(-186d, ((TranslateTransform)tile.RenderTransform).X);
        Equal("1080 × 1920", ((TextBlock)((StackPanel)tile.Child).Children[1]).Text);
        var next = Adjustments(Fixture()).Take(1).ToArray();
        map.Update(next, next[0], 0.1, 0, 0);
        Equal(1, canvas.Children.Count);
        True(!ReferenceEquals(tile, canvas.Children[0]));
    })),
    ("Frequency change requests driver timing selection only for that monitor", () =>
    {
        var snapshot = Fixture(); var edits = Adjustments(snapshot);
        edits[0].Mode = edits[0].Modes.First(m => m.Numerator == 120);
        var plan = DisplayPreferences.Build(snapshot, edits);
        True(plan.DisplayChanged && !plan.HdrChanged);
        Equal(uint.MaxValue, plan.Snapshot.Paths[0].Target.ModeIndex);
        Equal(120u, plan.Snapshot.Paths[0].Target.Refresh.Numerator);
        Equal(1920u, DisplayService.SourceMode(plan.Snapshot, plan.Snapshot.Paths[0]).Width);
        Equal(0xF123456789ABCDEFUL, plan.Snapshot.Modes[plan.Snapshot.Paths[1].Target.ModeIndex].Raw0);
        Equal(144u, snapshot.Paths[0].Target.Refresh.Numerator);
    }),
    ("Fractional refresh rate is preserved exactly", () =>
    {
        var snapshot = Fixture(); var edits = Adjustments(snapshot);
        edits[0].Mode = edits[0].Modes.First(m => m.Denominator == 1001);
        var plan = DisplayPreferences.Build(snapshot, edits);
        Equal(60000u, plan.Snapshot.Paths[0].Target.Refresh.Numerator);
        Equal(1001u, plan.Snapshot.Paths[0].Target.Refresh.Denominator);
        True(DisplayPreferences.SameRate(new(1920, 1080, 120000, 2002), edits[0].Mode));
    }),
    ("Unadvertised modes and HDR blocked by policy are rejected", () =>
    {
        var snapshot = Fixture(); var edits = Adjustments(snapshot);
        edits[0].Mode = new VideoMode(9999, 7777, 999, 1);
        Throws(() => DisplayPreferences.Build(snapshot, edits));
        edits = Adjustments(snapshot);
        edits[1].HdrEnabled = !edits[1].Hdr.Enabled;
        Throws(() => DisplayPreferences.Build(snapshot, edits));
    }),
    ("Portrait orientation swaps desktop dimensions and keeps physical mode", () =>
    {
        var snapshot = Fixture(); var edits = Adjustments(snapshot);
        edits[0].Rotation = 2; edits[1].X = 1080; edits[2].X = 4920;
        var plan = DisplayPreferences.Build(snapshot, edits);
        var source = DisplayService.SourceMode(plan.Snapshot, plan.Snapshot.Paths[0]);
        Equal(1080u, source.Width); Equal(1920u, source.Height);
        Equal(2u, plan.Snapshot.Paths[0].Target.Rotation);
        True(plan.Snapshot.AllowDriverChanges);
        Equal(0xF123456789ABCDEFUL, plan.Snapshot.Modes[plan.Snapshot.Paths[0].Target.ModeIndex].Raw0);
        Equal(1920u, edits[0].Mode.Width); Equal(1080u, edits[0].Mode.Height);
    }),
    ("Changing primary rebases all monitors and keeps relative positions", () =>
    {
        var snapshot = Fixture(); var edits = Adjustments(snapshot);
        edits[0].Primary = false; edits[2].Primary = true;
        var plan = DisplayPreferences.Build(snapshot, edits);
        Equal(-5760, DisplayService.SourceMode(plan.Snapshot, plan.Snapshot.Paths[0]).X);
        Equal(-3840, DisplayService.SourceMode(plan.Snapshot, plan.Snapshot.Paths[1]).X);
        Equal(0, DisplayService.SourceMode(plan.Snapshot, plan.Snapshot.Paths[2]).X);
    }),
    ("HDR-only edit does not change video timings", () =>
    {
        var snapshot = Fixture(); var edits = Adjustments(snapshot);
        edits[0].HdrEnabled = true;
        var plan = DisplayPreferences.Build(snapshot, edits);
        True(!plan.DisplayChanged && plan.HdrChanged);
        True(plan.Snapshot.HdrStates[snapshot.Paths[0].Key]);
        Equal(0xF123456789ABCDEFUL, plan.Snapshot.Modes[plan.Snapshot.Paths[0].Target.ModeIndex].Raw0);
    }),
    ("Catalog restores saved HDR for inactive monitors and preserves current HDR changes", () =>
    {
        var all = Fixture(); all.HdrStates[all.Paths[1].Key] = true;
        var current = DisplayService.Keep(all, new HashSet<string> { all.Paths[0].Key });
        current.HdrStates[all.Paths[0].Key] = true;
        var known = MonitorCatalog.Remember(all, current, [all.Monitors[0]]);
        True(known.HdrStates[all.Paths[0].Key] && known.HdrStates[all.Paths[1].Key]);
        var result = MonitorCatalog.Select(known, current, new HashSet<string> { all.Paths[0].Key, all.Paths[1].Key }, all);
        True(result.HdrStates[all.Paths[0].Key] && result.HdrStates[all.Paths[1].Key]);
        True(!MonitorCatalog.Equivalent(all, known));
    }),
    ("HDR decoding distinguishes HDR, WCG and user-enabled inactive state", () =>
    {
        var wcg = HdrService.DecodeModern(1 | 2 | 64 | 128, 1, 10);
        True(!wcg.Supported && !wcg.Enabled && !wcg.Active);
        var enabled = HdrService.DecodeModern(1 | 16 | 32, 2, 10);
        True(enabled.Supported && enabled.Enabled && enabled.Active && enabled.CanChange);
        var inactive = HdrService.DecodeModern(1 | 16 | 32, 0, 10);
        True(inactive.Enabled && !inactive.Active);
        True(!HdrService.DecodeModern(1 | 16 | 8, 0, 8).CanChange);
    }),
    ("Screen map rejects overlaps and gaps, accepts corner contact like Windows", () =>
    {
        LayoutGeometry.Validate([new("a", 0, 0, 1920, 1080), new("b", 1920, -100, 2560, 1440)]);
        Throws(() => LayoutGeometry.Validate([new("a", 0, 0, 1920, 1080), new("b", 1919, 0, 2560, 1440)]));
        Throws(() => LayoutGeometry.Validate([new("a", 0, 0, 1920, 1080), new("b", 1921, 0, 2560, 1440)]));
        // Corner-only contact: Windows restores such layouts itself (a screen above-left of the main one).
        LayoutGeometry.Validate([new("a", 0, 0, 1920, 1080), new("b", 1920, 1080, 2560, 1440)]);
        LayoutGeometry.Validate([new("main", 0, 0, 1920, 1080), new("wide", -1680, -1050, 1680, 1050), new("side", 1920, 0, 1280, 1024)]);
        Throws(() => LayoutGeometry.Validate([new("a", 0, 0, 1920, 1080), new("b", 1921, 1081, 2560, 1440)]));
        Equal((1920, 0), LayoutGeometry.Snap(new("b", 1950, 0, 2560, 1440), [new("a", 0, 0, 1920, 1080)]));
    }),
    ("Duplicate displays reject inconsistent edits", () =>
    {
        var snapshot = Fixture(); snapshot.Paths[1].Source = snapshot.Paths[0].Source;
        var edits = Adjustments(snapshot); edits[1].X = 100;
        Throws(() => DisplayPreferences.Build(snapshot, edits));
    }),
    ("Stale settings detect external resolution and HDR changes", () =>
    {
        var left = Fixture(); var right = Fixture();
        True(DisplaySettingsView.SameConfiguration(left, right));
        right.Modes[0].Width = 1280;
        True(!DisplaySettingsView.SameConfiguration(left, right));
        right = Fixture(); right.HdrStates[right.Paths[0].Key] = true;
        True(!DisplaySettingsView.SameConfiguration(left, right));
    }),
    ("HDR edit survives a different HDR snapshot without a false stale-state rejection", () =>
    {
        var baseline = Fixture(); baseline.HdrStates.Clear();
        var draft = Adjustments(baseline); draft[0].HdrEnabled = true;
        var live = Fixture(); var current = Adjustments(live);
        True(!DisplaySettingsView.SameConfiguration(baseline, live));
        var merged = SettingsSession.Rebase(baseline, draft, new(live, current));
        var plan = DisplayPreferences.Build(live, merged);
        True(plan.HdrChanged && !plan.DisplayChanged);
        True(plan.Snapshot.HdrStates[live.Paths[0].Key]);
        True(!live.HdrStates[live.Paths[0].Key] && !current[0].HdrEnabled && draft[0].HdrEnabled);
    }),
    ("HDR-only edit preserves an external frequency adjustment", () =>
    {
        var baseline = Fixture(); var draft = Adjustments(baseline); draft[0].HdrEnabled = true;
        var live = Fixture(); live.Paths[0].Target.Refresh = new Rational { Numerator = 120, Denominator = 1 };
        var merged = SettingsSession.Rebase(baseline, draft, new(live, Adjustments(live)));
        var plan = DisplayPreferences.Build(live, merged);
        Equal(120d, merged[0].Mode.Hertz);
        True(plan.HdrChanged && !plan.DisplayChanged);
    }),
    ("HDR-only edit preserves an externally changed screen layout", () =>
    {
        var baseline = Fixture(); var draft = Adjustments(baseline); draft[0].HdrEnabled = true;
        var live = Fixture(); live.Modes[2].X = 0; live.Modes[2].Y = 1080; live.Modes[4].X = 3840; live.Modes[4].Y = 1080;
        var merged = SettingsSession.Rebase(baseline, draft, new(live, Adjustments(live)));
        var plan = DisplayPreferences.Build(live, merged);
        Equal(0, merged[1].X); Equal(1080, merged[1].Y);
        Equal(3840, merged[2].X); Equal(1080, merged[2].Y);
        True(plan.HdrChanged && !plan.DisplayChanged);
    }),
    ("Frequency-only intent follows a newly selected external resolution", () =>
    {
        var baseline = Fixture(); var draft = Adjustments(baseline); draft[0].Mode = draft[0].Modes.First(m => m.Numerator == 120);
        var live = Fixture(); live.Modes[0].Width = 1280; live.Modes[0].Height = 720; live.Modes[2].X = 1280; live.Modes[4].X = 5120;
        var merged = SettingsSession.Rebase(baseline, draft, new(live, Adjustments(live)));
        Equal(1280u, merged[0].Mode.Width); Equal(720u, merged[0].Mode.Height); Equal(120d, merged[0].Mode.Hertz);
        True(DisplayPreferences.Build(live, merged).DisplayChanged);
    }),
    ("An HDR request already fulfilled externally becomes a no-op", () =>
    {
        var baseline = Fixture(); var draft = Adjustments(baseline); draft[0].HdrEnabled = true;
        var live = Fixture(); live.HdrStates[live.Paths[0].Key] = true;
        var current = Adjustments(live); current[0] = WithHdr(current[0], true);
        var merged = SettingsSession.Rebase(baseline, draft, new(live, current));
        var plan = DisplayPreferences.Build(live, merged);
        True(!plan.DisplayChanged && !plan.HdrChanged);
    }),
    ("Resolution-only intent preserves an externally changed refresh rate", () =>
    {
        var baseline = Fixture(); var draft = Adjustments(baseline);
        draft[0].Mode = new(2560, 1440, 144, 1);
        var live = Fixture(); live.Paths[0].Target.Refresh = new Rational { Numerator = 120, Denominator = 1 };
        var current = Adjustments(live);
        current[0] = WithModes(current[0], [.. current[0].Modes, new(2560, 1440, 144, 1), new(2560, 1440, 120, 1)]);
        var merged = SettingsSession.Rebase(baseline, draft, new(live, current));
        Equal(2560u, merged[0].Mode.Width); Equal(1440u, merged[0].Mode.Height); Equal(120d, merged[0].Mode.Hertz);
        Equal(144d, draft[0].Mode.Hertz); Equal(1920u, current[0].Mode.Width);
    }),
    ("Resolution-only intent refuses to silently replace an unavailable external refresh rate", () =>
    {
        var baseline = Fixture(); var draft = Adjustments(baseline);
        draft[0].Mode = new(2560, 1440, 144, 1); draft[0].HdrEnabled = true;
        var live = Fixture(); live.Paths[0].Target.Refresh = new Rational { Numerator = 120, Denominator = 1 };
        var current = Adjustments(live);
        current[0] = WithModes(current[0], [.. current[0].Modes, new(2560, 1440, 144, 1)]);
        var state = new EditorState(live, current);
        Throws(() => SettingsSession.Rebase(baseline, draft, state));
        var merged = SettingsSession.Rebase(baseline, draft, state, refreshing: true);
        Equal(1920u, merged[0].Mode.Width); Equal(120d, merged[0].Mode.Hertz); True(merged[0].HdrEnabled);
    }),
    ("HDR on an untouched monitor is preserved when edited elsewhere", () =>
    {
        var baseline = Fixture(); baseline.HdrStates[baseline.Paths[1].Key] = false;
        var draft = Adjustments(baseline); draft[1] = WithHdr(draft[1], false); draft[0].HdrEnabled = true;
        var live = Fixture(); live.HdrStates[live.Paths[1].Key] = true;
        var current = Adjustments(live); current[1] = WithHdr(current[1], true);
        var merged = SettingsSession.Rebase(baseline, draft, new(live, current));
        var plan = DisplayPreferences.Build(live, merged);
        True(plan.Snapshot.HdrStates[live.Paths[0].Key] && plan.Snapshot.HdrStates[live.Paths[1].Key]);
    }),
    ("Topology changes require refresh and retain compatible edits on remaining monitors", () =>
    {
        var baseline = Fixture(); var draft = Adjustments(baseline); draft[0].HdrEnabled = true;
        var live = DisplayService.Keep(Fixture(), baseline.Paths.Take(2).Select(p => p.Key).ToHashSet());
        live = DisplayService.WithDescriptions(live, baseline.Monitors.Take(2).ToArray());
        var state = new EditorState(live, Adjustments(live));
        Throws(() => SettingsSession.Rebase(baseline, draft, state));
        var merged = SettingsSession.Rebase(baseline, draft, state, refreshing: true);
        Equal(2, merged.Length); True(merged[0].HdrEnabled);
        True(DisplayPreferences.Build(live, merged).HdrChanged);
    }),
    ("A mode removed by the driver cannot be applied and refresh keeps other pending edits", () =>
    {
        var baseline = Fixture(); var draft = Adjustments(baseline);
        draft[0].Mode = draft[0].Modes.First(m => m.Numerator == 120); draft[0].HdrEnabled = true;
        var live = Fixture(); var current = Adjustments(live); var model = current[0];
        current[0] = new MonitorAdjustment { Monitor = model.Monitor, Modes = [model.Mode], Mode = model.Mode,
            Hdr = model.Hdr, HdrEnabled = model.HdrEnabled, X = model.X, Y = model.Y, Rotation = model.Rotation, Primary = model.Primary };
        var state = new EditorState(live, current);
        Throws(() => SettingsSession.Rebase(baseline, draft, state));
        var merged = SettingsSession.Rebase(baseline, draft, state, refreshing: true);
        Equal(144d, merged[0].Mode.Hertz); True(merged[0].HdrEnabled);
        True(DisplayPreferences.Build(live, merged).HdrChanged);
    }),
    ("Inactive connected monitor remains visible and can be reactivated alone", () =>
    {
        var all = Fixture();
        var current = DisplayService.Keep(all, new HashSet<string> { all.Paths[0].Key });
        current.Paths[0].Target.Refresh = new Rational { Numerator = 240, Denominator = 1 };
        current.Modes[current.Paths[0].Target.ModeIndex].VerticalSync = new Rational { Numerator = 240, Denominator = 1 };
        var known = MonitorCatalog.Remember(all, current, all.Monitors.Take(1).ToArray());
        var states = MonitorCatalog.States(known, current, all);
        Equal(3, states.Length); Equal(1, states.Count(s => s.Active));
        True(states[1].Connected && !states[1].Active);
        Equal("Screen 1", states[1].Info.Name);
        var selected = new HashSet<string> { all.Paths[0].Key, all.Paths[1].Key };
        var result = MonitorCatalog.Select(known, current, selected, all);
        True(result.Paths.Select(p => p.Key).ToHashSet().SetEquals(selected));
        True(result.Paths.All(p => p.Key != all.Paths[2].Key));
        Equal(240d, DisplayService.RefreshRate(result, result.Paths.Single(p => p.Key == all.Paths[0].Key)));
    }),
    ("Swap one active monitor for an inactive one without changing count", () =>
    {
        var all = Fixture();
        var current = DisplayService.Keep(all, new HashSet<string> { all.Paths[0].Key, all.Paths[2].Key });
        var selected = new HashSet<string> { all.Paths[0].Key, all.Paths[1].Key };
        var result = MonitorCatalog.Select(all, current, selected, all);
        Equal(current.Paths.Length, result.Paths.Length);
        True(result.Paths.Select(p => p.Key).ToHashSet().SetEquals(selected));
    }),
    ("Reactivation resolves a GPU source reused by another monitor", () =>
    {
        var all = Fixture();
        var current = DisplayService.Keep(all, new HashSet<string> { all.Paths[0].Key, all.Paths[2].Key });
        current.Paths[1].Source.Id = 1;
        current.Modes[current.Paths[1].Source.ModeIndex].Id = 1;
        var extraRoute = all.Paths[1]; extraRoute.Source.Id = 9;
        var connected = new DisplaySnapshot { Paths = all.Paths.Append(extraRoute).ToArray(), Modes = all.Modes, Identities = all.Identities };
        var result = MonitorCatalog.Select(all, current, all.Paths.Select(p => p.Key).ToHashSet(), connected);
        Equal(9u, result.Paths.Single(p => p.Key == all.Paths[1].Key).Source.Id);
        Equal(1u, result.Paths.Single(p => p.Key == all.Paths[2].Key).Source.Id);
        foreach (var path in result.Paths) DisplayService.SourceMode(result, path);
    }),
    ("Cloned monitor can be reactivated with the same GPU source", () =>
    {
        var all = Fixture(); all.Paths[1].Source = all.Paths[0].Source;
        var current = DisplayService.Keep(all, new HashSet<string> { all.Paths[0].Key });
        var result = MonitorCatalog.Select(all, current, new HashSet<string> { all.Paths[0].Key, all.Paths[1].Key }, all);
        Equal(result.Paths[0].Source.ModeIndex, result.Paths[1].Source.ModeIndex);
    }),
    ("Catalog without a remembered primary keeps the current origin on reactivation", () =>
    {
        var all = Fixture();
        var current = DisplayService.Keep(all, new HashSet<string> { all.Paths[1].Key, all.Paths[2].Key });
        var known = MonitorCatalog.Remember(all, current, all.Monitors.Skip(1).ToArray());
        Equal(all.Paths[1].Key, known.PreferredPrimary);
        var result = MonitorCatalog.Select(known, current, all.Paths.Select(p => p.Key).ToHashSet(), all);
        Equal(0, DisplayService.SourceMode(result, result.Paths.Single(p => p.Key == all.Paths[1].Key)).X);
        Equal(-1920, DisplayService.SourceMode(result, result.Paths.Single(p => p.Key == all.Paths[0].Key)).X);
    }),
    ("Reactivating the disabled primary makes it primary again", () =>
    {
        var all = Fixture();
        var known = MonitorCatalog.Remember(null, all, all.Monitors);
        Equal(all.Paths[0].Key, known.PreferredPrimary);
        var current = DisplayService.Keep(all, new HashSet<string> { all.Paths[1].Key, all.Paths[2].Key });
        Equal(0, DisplayService.SourceMode(current, current.Paths[0]).X); // Windows moved the origin.
        known = MonitorCatalog.Remember(known, current, all.Monitors.Skip(1).ToArray());
        Equal(all.Paths[0].Key, known.PreferredPrimary);
        known = MonitorCatalog.Remember(known, current, all.Monitors.Skip(1).ToArray()); // Later refreshes keep it.
        Equal(all.Paths[0].Key, known.PreferredPrimary);
        var result = MonitorCatalog.Select(known, current, all.Paths.Select(p => p.Key).ToHashSet(), all);
        int X(int i) => DisplayService.SourceMode(result, result.Paths.Single(p => p.Key == all.Paths[i].Key)).X;
        Equal(0, X(0)); Equal(1920, X(1)); Equal(5760, X(2));
        var partial = MonitorCatalog.Select(known, current, new HashSet<string> { all.Paths[0].Key, all.Paths[1].Key }, all);
        Equal(0, DisplayService.SourceMode(partial, partial.Paths.Single(p => p.Key == all.Paths[0].Key)).X);
        Equal(1920, DisplayService.SourceMode(partial, partial.Paths.Single(p => p.Key == all.Paths[1].Key)).X);
        Equal(all.Paths[0].Key, MonitorCatalog.Remember(known, result, all.Monitors).PreferredPrimary);
    }),
    ("Reactivating another screen keeps the current origin while the primary stays disabled", () =>
    {
        var all = Fixture();
        var known = MonitorCatalog.Remember(null, all, all.Monitors);
        var current = DisplayService.Keep(all, new HashSet<string> { all.Paths[1].Key });
        known = MonitorCatalog.Remember(known, current, [all.Monitors[1]]);
        var result = MonitorCatalog.Select(known, current, new HashSet<string> { all.Paths[1].Key, all.Paths[2].Key }, all);
        Equal(0, DisplayService.SourceMode(result, result.Paths.Single(p => p.Key == all.Paths[1].Key)).X);
        Equal(3840, DisplayService.SourceMode(result, result.Paths.Single(p => p.Key == all.Paths[2].Key)).X);
        Equal(all.Paths[0].Key, MonitorCatalog.Remember(known, result, [all.Monitors[1], all.Monitors[2]]).PreferredPrimary);
    }),
    ("Choosing another primary while the old one is active replaces the remembered primary", () =>
    {
        var all = Fixture();
        var known = MonitorCatalog.Remember(null, all, all.Monitors);
        var rebased = Fixture();
        for (var i = 0; i < 3; i++) rebased.Modes[i * 2].X -= 1920; // Screen 1 is now at the origin.
        known = MonitorCatalog.Remember(known, rebased, rebased.Monitors);
        Equal(all.Paths[1].Key, known.PreferredPrimary);
        var withOtherPrimary = new DisplaySnapshot { Paths = known.Paths, Modes = known.Modes, Identities = known.Identities,
            AwarenessFlags = known.AwarenessFlags, Monitors = known.Monitors, HdrStates = known.HdrStates, PreferredPrimary = all.Paths[2].Key };
        True(!MonitorCatalog.Equivalent(known, withOtherPrimary));
        True(MonitorCatalog.Equivalent(known, DisplayService.WithDescriptions(known, known.Monitors)));
    }),
    ("Disconnected monitors stay visible but cannot be reactivated", () =>
    {
        var all = Fixture();
        var current = DisplayService.Keep(all, new HashSet<string> { all.Paths[0].Key });
        var connected = Fixture(); connected.Paths[1].Target.Available = 0;
        var states = MonitorCatalog.States(all, current, connected);
        Equal(3, states.Length); True(!states[1].Connected && !states[1].Active);
        Throws(() => MonitorCatalog.Select(all, current, new HashSet<string> { all.Paths[0].Key, all.Paths[1].Key }, connected));
    }),
    ("Repeated catalog updates do not accumulate modes or lose inactive monitors", () =>
    {
        var all = Fixture();
        var current = DisplayService.Keep(all, new HashSet<string> { all.Paths[0].Key, all.Paths[2].Key });
        var known = MonitorCatalog.Remember(all, current, [all.Monitors[0], all.Monitors[2]]);
        for (var i = 0; i < 100; i++)
        {
            var next = MonitorCatalog.Remember(known, current, [all.Monitors[0], all.Monitors[2]]);
            True(MonitorCatalog.Equivalent(known, next)); known = next;
        }
        Equal(6, known.Modes.Length); Equal(3, known.Paths.Length); Equal(3, known.Monitors.Length);
    }),
    ("Show physical 240 Hz instead of virtual 60 Hz", () =>
    {
        var snapshot = Fixture();
        snapshot.Paths[0].Target.Refresh = new Rational { Numerator = 60, Denominator = 1 };
        snapshot.Modes[1].VerticalSync = new Rational { Numerator = 240, Denominator = 1 };
        Equal(240d, DisplayService.RefreshRate(snapshot, snapshot.Paths[0]));
        snapshot.Modes[1].VerticalSync = new Rational { Numerator = 60000, Denominator = 1001 };
        True(Math.Abs(DisplayService.RefreshRate(snapshot, snapshot.Paths[0]) - 59.94005994) < 0.000001);
        snapshot.Modes[1].VerticalSync.Denominator = 0;
        Equal(60d, DisplayService.RefreshRate(snapshot, snapshot.Paths[0]));
        snapshot.Modes[1].VerticalSync.Denominator = 1;
        snapshot.Modes[1].Id = 999;
        Equal(60d, DisplayService.RefreshRate(snapshot, snapshot.Paths[0]));
    }),
    ("Restore keeps newer refresh rate and original monitor positions", () =>
    {
        var saved = Fixture();
        var current = DisplayService.Keep(Fixture(), new HashSet<string> { saved.Paths[0].Key, saved.Paths[2].Key });
        current.Paths[0].Target.Refresh = new Rational { Numerator = 240, Denominator = 1 };
        current.Modes[current.Paths[0].Target.ModeIndex].VerticalSync = new Rational { Numerator = 240, Denominator = 1 };
        current.Modes[current.Paths[0].Source.ModeIndex].X = -100;
        var result = DisplayService.PrepareRestore(saved, current);
        Equal(3, result.Paths.Length);
        Equal(240u, result.Paths[0].Target.Refresh.Numerator);
        Equal(240d, DisplayService.RefreshRate(result, result.Paths[0]));
        Equal(0, DisplayService.SourceMode(result, result.Paths[0]).X);
        Equal(1920, DisplayService.SourceMode(result, result.Paths[1]).X);
        Equal(144u, saved.Paths[0].Target.Refresh.Numerator);
        Equal(222UL, saved.Modes[1].Raw2);
    }),
    ("Do not merge timings for replaced or differently sized monitors", () =>
    {
        var saved = Fixture(); var current = Fixture();
        current.Paths[0].Target.Refresh = new Rational { Numerator = 240, Denominator = 1 };
        current.Identities[current.Paths[0].Key] = "replacement";
        Equal(144u, DisplayService.PrepareRestore(saved, current).Paths[0].Target.Refresh.Numerator);
        current.Identities[current.Paths[0].Key] = saved.Identities[saved.Paths[0].Key];
        current.Modes[0].Width = 1280;
        Equal(144u, DisplayService.PrepareRestore(saved, current).Paths[0].Target.Refresh.Numerator);
    }),
    ("Startup command quotes executable and starts in tray", () =>
    {
        Equal("\"C:\\a folder\\ControleTelas.exe\" --tray", StartupRegistration.CommandFor(@"C:\a folder\ControleTelas.exe"));
    }),
    ("Reject disabling last screen", () => Throws(() => DisplayService.Keep(Fixture(), new HashSet<string>()))),
    ("Last selected connected monitor cannot be unchecked", () =>
    {
        var connected = new HashSet<string> { "A", "B", "C" };
        var selected = new HashSet<string> { "A" };
        True(!MonitorSelection.CanDeselect("A", selected, connected));
        True(MonitorSelection.CanDeselect("B", selected, connected));
        selected.Add("B");
        True(MonitorSelection.CanDeselect("A", selected, connected));
        selected.Remove("A");
        True(!MonitorSelection.CanDeselect("B", selected, connected));
    }),
    ("A selected disconnected screen cannot bypass last monitor protection", () =>
    {
        var connected = new HashSet<string> { "A" };
        var selected = new HashSet<string> { "A", "unplugged" };
        True(!MonitorSelection.CanDeselect("A", selected, connected));
        ThrowsMessage(() => MonitorSelection.EnsureNotEmpty(new HashSet<string> { "unplugged" }, connected), MonitorSelection.MinimumMessage);
        ThrowsMessage(() => MonitorSelection.EnsureNotEmpty(new HashSet<string>(), connected), MonitorSelection.MinimumMessage);
    }),
    ("Empty catalog selection and inactive-only native paths are refused before driver validation", () =>
    {
        var snapshot = Fixture();
        Throws(() => MonitorCatalog.Select(snapshot, snapshot, new HashSet<string>(), snapshot));
        for (var i = 0; i < snapshot.Paths.Length; i++) snapshot.Paths[i].Flags = 0;
        ThrowsMessage(() => DisplayService.Validate(snapshot), MonitorSelection.MinimumMessage);
        for (var i = 0; i < snapshot.Paths.Length; i++)
        { snapshot.Paths[i].Flags = 1; snapshot.Paths[i].Target.Available = 0; }
        ThrowsMessage(() => DisplayService.Validate(snapshot), MonitorSelection.MinimumMessage);
        ThrowsMessage(() => DisplayService.Validate(new DisplaySnapshot()), MonitorSelection.MinimumMessage);
    }),
    ("Reject stale monitor", () => Throws(() => DisplayService.Keep(Fixture(), new HashSet<string> { "missing" }))),
    ("Keep timings and layout for two of three displays", () =>
    {
        var before = Fixture();
        var result = DisplayService.Keep(before, new HashSet<string> { before.Paths[0].Key, before.Paths[2].Key });
        Equal(2, result.Paths.Length); Equal(4, result.Modes.Length);
        Equal(0, DisplayService.SourceMode(result, result.Paths[0]).X);
        Equal(5760, DisplayService.SourceMode(result, result.Paths[1]).X);
        Equal(144u, result.Paths[1].Target.Refresh.Numerator);
        Equal(0xF123456789ABCDEFUL, result.Modes[result.Paths[1].Target.ModeIndex].Raw0);
        Equal(3u, result.Modes[result.Paths[1].Target.ModeIndex].Id);
        Equal(1920, before.Modes[2].X); // Original snapshot never mutated.
    }),
    ("Removing primary rebases remaining positions", () =>
    {
        var before = Fixture();
        var result = DisplayService.Keep(before, new HashSet<string> { before.Paths[1].Key, before.Paths[2].Key });
        Equal(0, DisplayService.SourceMode(result, result.Paths[0]).X);
        Equal(3840, DisplayService.SourceMode(result, result.Paths[1]).X);
        Equal(5760, before.Modes[4].X);
    }),
    ("Clone paths share one remapped source", () =>
    {
        var before = Fixture();
        before.Paths[1].Source = before.Paths[0].Source;
        var result = DisplayService.Keep(before, new HashSet<string> { before.Paths[0].Key, before.Paths[1].Key });
        Equal(result.Paths[0].Source.ModeIndex, result.Paths[1].Source.ModeIndex);
        Equal(3, result.Modes.Length);
    }),
    ("Rollback requires matching physical monitor identity", () =>
    {
        var before = Fixture();
        DisplayService.EnsureConnected(before, Fixture());
        var changed = Fixture();
        changed.Identities[changed.Paths[0].Key] = "other physical monitor";
        Throws(() => DisplayService.EnsureConnected(before, changed));
        var unplugged = Fixture(); unplugged.Paths[1].Target.Available = 0;
        Throws(() => DisplayService.EnsureConnected(before, unplugged));
    }),
    ("A refused layout names the missing screens and tells unplugged from renumbered outputs", () =>
    {
        static string Path(string model, int uid) => $@"\\?\DISPLAY#{model}#5&2f1d0c9a&0&UID{uid}#{{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}}";
        static string Refusal(DisplaySnapshot saved, DisplaySnapshot connected, MonitorInfo[]? known = null)
        {
            try { DisplayService.EnsureConnected(saved, connected, known); return ""; }
            catch (InvalidOperationException ex) { return ex.Message; }
        }
        DisplaySnapshot Screens(uint adapter = 123, params int[] unplugged)
        {
            var snapshot = Fixture();
            snapshot.Identities.Clear();
            for (var i = 0; i < 3; i++)
            {
                snapshot.Paths[i].Target.Adapter.Low = adapter;
                snapshot.Paths[i].Target.Available = unplugged.Contains(i) ? 0 : 1;
                snapshot.Identities[snapshot.Paths[i].Key] = Path("ABC000" + i, i);
            }
            // Backups made by older versions have no descriptions.
            return DisplayService.WithDescriptions(snapshot, []);
        }
        var saved = Screens();
        var known = new[] { new MonitorInfo("old", Path("ABC0001", 1), "Portátil", "DISPLAY2", 1920, 1080, 0, 0, 60, false, "HDMI") };
        Equal("", Refusal(saved, Screens()));
        var one = Refusal(saved, Screens(123, 1), known);
        True(one.Contains("usa 3 telas, e 1 não está conectada") && one.Contains("Portátil (1920 × 1080, HDMI)") && one.Contains("Reconecte"));
        True(!one.Contains("ABC0000") && !one.Contains("identificação"));
        var two = Refusal(saved, Screens(123, 1, 2), known);
        True(two.Contains("2 não estão conectadas") && two.Contains("Portátil") && two.Contains("ABC0002")); // unknown name: the model id
        var restarted = Refusal(saved, Screens(456));
        True(restarted.StartsWith("As telas estão conectadas") && restarted.Contains("religar") && !restarted.Contains("Reconecte"));
        var both = Refusal(saved, Screens(456, 1, 2), known);
        True(both.Contains("2 não estão conectadas") && both.Contains("Reconectar não basta") && !both.Contains("Reconecte"));
        var elsewhere = Screens(123, 1);
        elsewhere.Paths[1].Target.Id = 9; elsewhere.Paths[1].Target.Available = 1;
        elsewhere.Identities[elsewhere.Paths[1].Key] = Path("ABC0001", 9);
        True(Refusal(saved, elsewhere, known).Contains("Portátil (1920 × 1080, HDMI) — está ligada em outra saída"));
    }),
    ("A layout saved before a restart is relinked to the new adapter id", () =>
    {
        DisplaySnapshot Restarted(uint low, params int[] unplugged)
        {
            var snapshot = Fixture();
            for (var i = 0; i < 3; i++)
            {
                snapshot.Paths[i].Source.Adapter.Low = snapshot.Paths[i].Target.Adapter.Low = low;
                snapshot.Paths[i].Target.Available = unplugged.Contains(i) ? 0 : 1;
                snapshot.Modes[i * 2].Adapter.Low = snapshot.Modes[i * 2 + 1].Adapter.Low = low;
                snapshot.Identities[snapshot.Paths[i].Key] = "physical-monitor-" + i;
            }
            return snapshot;
        }
        var saved = Fixture();
        var now = Restarted(999);
        Throws(() => DisplayService.EnsureConnected(saved, now));
        var relinked = DisplayService.Relink(saved, now);
        DisplayService.EnsureConnected(relinked, now);
        True(relinked.Paths.Select(p => p.Key).SequenceEqual(now.Paths.Select(p => p.Key)));
        for (var i = 0; i < 3; i++)
        {
            var before = DisplayService.SourceMode(saved, saved.Paths[i]); var after = DisplayService.SourceMode(relinked, relinked.Paths[i]);
            True(before.X == after.X && before.Width == after.Width && after.Adapter.Low == 999);
            Equal(999u, relinked.Modes[relinked.Paths[i].Target.ModeIndex].Adapter.Low);
        }
        True(relinked.HdrStates.ContainsKey(now.Paths[0].Key) && relinked.Identities.Count == 3);
        Equal(123u, saved.Paths[0].Target.Adapter.Low); // the loaded backup is not modified
        // The backup can be renewed again, and newer timings are kept, as before the restart.
        True(!DisplayService.SameTopology(saved, relinked) && DisplayService.SameTopology(relinked,
            new DisplaySnapshot { Paths = now.Paths, Identities = now.Paths.ToDictionary(p => p.Key, p => now.Identities[p.Key]) }));
        now.Paths[0].Target.Refresh.Numerator = 240;
        Equal(240u, DisplayService.PrepareRestore(relinked, now).Paths[0].Target.Refresh.Numerator);
        // One screen left: the rest is reported as unplugged, not as renumbered.
        var partial = Restarted(999, 1, 2);
        try { DisplayService.EnsureConnected(DisplayService.Relink(saved, partial), partial); throw new Exception("Expected refusal"); }
        catch (InvalidOperationException ex) { True(ex.Message.Contains("2 não estão conectadas") && ex.Message.Contains("Reconecte")); }
        // Nothing to do, or no certain match: the layout stays as it was.
        True(ReferenceEquals(saved, DisplayService.Relink(saved, Fixture())));
        var other = Restarted(999);
        foreach (var path in other.Paths) other.Identities[path.Key] = "another monitor " + path.Target.Id;
        True(ReferenceEquals(saved, DisplayService.Relink(saved, other)));
        var split = Restarted(999);
        split.Paths[1].Target.Adapter.Low = 555; split.Identities[split.Paths[1].Key] = "physical-monitor-1";
        True(ReferenceEquals(saved, DisplayService.Relink(saved, split)));
    }),
    ("Confirmed changes disarm watchdog even when revert also signaled", () =>
    {
        var prefix = @"Local\ControleTelas.Test." + Guid.NewGuid().ToString("N");
        var file = Path.Combine(AppContext.BaseDirectory, "guard-test-" + Guid.NewGuid() + ".json");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + ".ready");
        using var keep = new EventWaitHandle(true, EventResetMode.ManualReset, prefix + ".keep");
        using var revert = new EventWaitHandle(true, EventResetMode.ManualReset, prefix + ".revert");
        using var done = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + ".done");
        using var applied = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + ".applied");
        using var gate = new Mutex(false, prefix + ".gate");
        try
        {
            SnapshotStore.Save(file, Fixture());
            Equal(0, DisplayGuard.Run(["--watchdog", file, prefix]));
            True(ready.WaitOne(0)); True(done.WaitOne(0));
            True(!File.Exists(file)); True(!File.Exists(file + ".error"));
        }
        finally { if (File.Exists(file)) File.Delete(file); if (File.Exists(file + ".error")) File.Delete(file + ".error"); }
    }),
    ("Backup preserves binary timing data and identities", () =>
    {
        var file = Path.Combine(AppContext.BaseDirectory, "controle-telas-test-" + Guid.NewGuid() + ".json");
        try
        {
            var before = Fixture();
            before.TargetNames.Add(before.Paths[0].Key, new TargetName { FriendlyName = "Temporary driver metadata" });
            SnapshotStore.Save(file, before);
            var after = SnapshotStore.Load(file);
            Equal(0, after.TargetNames.Count);
            True(MemoryMarshal.AsBytes(before.Paths.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(after.Paths.AsSpan())));
            True(MemoryMarshal.AsBytes(before.Modes.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(after.Modes.AsSpan())));
            Equal(before.Identities[before.Paths[2].Key], after.Identities[after.Paths[2].Key]);
            Equal(before.AwarenessFlags, after.AwarenessFlags);
            True(before.Monitors.SequenceEqual(after.Monitors));
            Equal(before.HdrStates.Count, after.HdrStates.Count);
            True(before.HdrStates.All(p => after.HdrStates[p.Key] == p.Value));
            Equal<string?>(null, after.PreferredPrimary);
            var catalog = MonitorCatalog.Remember(null, before, before.Monitors);
            SnapshotStore.Save(file, catalog);
            Equal(before.Paths[0].Key, SnapshotStore.Load(file).PreferredPrimary);
            File.WriteAllText(file, "{\"Version\":99,\"Paths\":\"\",\"Modes\":\"\",\"Identities\":{}}");
            Throws(() => SnapshotStore.Load(file));
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }),
    ("Brightness ceiling scales the slider into the monitor's range", () =>
    {
        Equal(50u, BrightnessScale.ToMonitor(new BrightnessSetting(100, 50), 100));
        Equal(15u, BrightnessScale.ToMonitor(new BrightnessSetting(50, 30), 100));
        Equal(0u, BrightnessScale.ToMonitor(new BrightnessSetting(0, 30), 100));
        Equal(128u, BrightnessScale.ToMonitor(new BrightnessSetting(100, 50), 255));
        Equal(100u, BrightnessScale.ToMonitor(new BrightnessSetting(250, 100), 100));
        // A ceiling below the minimum is raised instead of turning the slider off.
        Equal(10u, BrightnessScale.ToMonitor(new BrightnessSetting(100, 0), 100));
        Equal(30u, BrightnessScale.Ceiling(30, 100));
        Equal(50, BrightnessScale.FromMonitor(15, 30, 100));
        Equal(100, BrightnessScale.FromMonitor(80, 30, 100));
        Equal(0, BrightnessScale.FromMonitor(40, 50, 0));
        True(BrightnessScale.Caps.Contains(100) && BrightnessScale.Caps.Contains(50) && BrightnessScale.Caps.Contains(30));
    }),
    ("Brightness reconciliation always restores the level chosen in the app", () =>
    {
        var (fresh, none) = BrightnessScale.Reconcile(null, 40, 100);
        Equal(new BrightnessSetting(40, 100), fresh); Equal<uint?>(null, none);
        var saved = new BrightnessSetting(51, 30);
        // 51% of a 30 ceiling rounds to 15: reading 15 back keeps 51 instead of jumping to 50.
        var (kept, noWrite) = BrightnessScale.Reconcile(saved, 15, 100);
        Equal(saved, kept); Equal<uint?>(null, noWrite);
        var (pulled, write) = BrightnessScale.Reconcile(saved, 100, 100);
        Equal(saved, pulled); Equal<uint?>(15u, write);
        // Waking from sleep the monitor came back with its own, lower value: restore too.
        var (restored, restoreWrite) = BrightnessScale.Reconcile(saved, 6, 100);
        Equal(saved, restored); Equal<uint?>(15u, restoreWrite);
        // No ceiling: any other value after sleep goes back to the chosen level.
        Equal<uint?>(9u, BrightnessScale.Reconcile(new BrightnessSetting(9, 100), 50, 100).Write);
        Equal<uint?>(9u, BrightnessScale.Reconcile(new BrightnessSetting(9, 100), 0, 100).Write);
        // Forced (after a trigger): re-sent even when the monitor reports it already.
        Equal<uint?>(15u, BrightnessScale.Reconcile(saved, 15, 100, force: true).Write);
        Equal<uint?>(null, BrightnessScale.Reconcile(null, 15, 100, force: true).Write);
    }),
    ("Brightness settings persist per monitor and survive a damaged file", () =>
    {
        var file = Path.Combine(AppContext.BaseDirectory, "brilho-test-" + Guid.NewGuid() + ".json");
        try
        {
            var store = new BrightnessStore(file);
            True(store.IsEmpty);
            store.Set(@"\\?\DISPLAY#ABC0001#1", new BrightnessSetting(150, 0));
            var reloaded = new BrightnessStore(file);
            Equal(new BrightnessSetting(100, BrightnessScale.MinimumCap), reloaded.Get(@"\\?\display#abc0001#1"));
            Equal<BrightnessSetting?>(null, reloaded.Get("other"));
            File.WriteAllText(file, "{not json");
            True(new BrightnessStore(file).IsEmpty);
        }
        finally { if (File.Exists(file)) File.Delete(file); if (File.Exists(file + ".tmp")) File.Delete(file + ".tmp"); }
    }),
    ("Brightness service saves choices and re-applies only saved ceilings", () =>
    {
        var file = Path.Combine(AppContext.BaseDirectory, "brilho-test-" + Guid.NewGuid() + ".json");
        try
        {
            var device = new FakeBrightness { ["DISPLAY1"] = 0, ["DISPLAY2"] = 70 };
            var service = new BrightnessService(device, new BrightnessStore(file));
            Equal(new BrightnessState(new BrightnessSetting(0, 100), 100), service.Load("DISPLAY1", "portatil"));
            True(!service.HasSettings && device.Writes.Count == 0);
            Equal<BrightnessState?>(null, service.Load("DISPLAY9", "missing"));
            True(service.Apply("DISPLAY1", "portatil", new BrightnessSetting(100, 50), 100));
            Equal(50u, device["DISPLAY1"]);
            True(service.HasSettings);
            device["DISPLAY1"] = 100; // raised in the monitor menu or reset on reconnect
            var monitors = new[]
            {
                new MonitorInfo("k1", "portatil", "Portátil", "DISPLAY1", 1920, 1080, 0, 0, 60, false),
                new MonitorInfo("k2", "outra", "Outra tela", "DISPLAY2", 3840, 2160, 1920, 0, 60, true)
            };
            Equal(1, service.Enforce(monitors));
            Equal(50u, device["DISPLAY1"]);
            Equal(70u, device["DISPLAY2"]);
            Equal(new BrightnessSetting(100, 50), new BrightnessStore(file).Get("portatil"));
            device["DISPLAY1"] = 25; // the monitor's own value after waking from sleep
            Equal(new BrightnessSetting(100, 50), service.Load("DISPLAY1", "portatil")!.Setting);
            Equal(50u, device["DISPLAY1"]);
            Equal(new BrightnessSetting(100, 50), new BrightnessStore(file).Get("portatil"));
            var log = new List<string>();
            BrightnessService.Log = log.Add;
            try
            {
                device["DISPLAY1"] = 80;
                Equal(1, service.Enforce(monitors, "voltou da suspensão"));
                True(log.Count == 1 && log[0].Contains("voltou da suspensão") && log[0].Contains("80/100") && log[0].Contains("reaplicado 50"));
                // After standby the monitor may report the saved value while showing its own:
                // triggers always re-send it, and say so in the log.
                var writes = device.Writes.Count;
                Equal(1, service.Enforce(monitors, "desbloqueou"));
                True(device.Writes.Count == writes + 1 && device.Writes[^1] == ("DISPLAY1", 50u));
                True(log.Count == 2 && log[1].Contains("desbloqueou") && log[1].Contains("lido 50/100, reenviado 50"));
                // Opening the list only reads when nothing differs.
                service.Load("DISPLAY1", "portatil");
                Equal(writes + 1, device.Writes.Count);
                device.Remove("DISPLAY1"); // asleep / not answering yet
                Equal(0, service.Enforce(monitors, "tela ligou"));
                True(log.Count == 3 && log[2].Contains("não respondeu"));
            }
            finally { BrightnessService.Log = null; }
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }),
    ("Brightness is re-checked after sleep, display on and screen changes", () =>
    {
        Equal("telas mudaram", BrightnessTriggers.Reason(0x007E, IntPtr.Zero, IntPtr.Zero));
        Equal("voltou da suspensão", BrightnessTriggers.Reason(0x0218, 0x12, IntPtr.Zero));
        Equal("voltou da suspensão", BrightnessTriggers.Reason(0x0218, 0x7, IntPtr.Zero));
        Equal<string?>(null, BrightnessTriggers.Reason(0x0218, 0x4, IntPtr.Zero)); // going to sleep
        Equal<string?>(null, BrightnessTriggers.Reason(0x0010, IntPtr.Zero, IntPtr.Zero));
        Equal("desbloqueou", BrightnessTriggers.Reason(0x02B1, 0x8, IntPtr.Zero));
        Equal("sessão voltou", BrightnessTriggers.Reason(0x02B1, 0x1, IntPtr.Zero));
        Equal<string?>(null, BrightnessTriggers.Reason(0x02B1, 0x7, IntPtr.Zero)); // locking
        string? Display(uint state, Guid id)
        {
            var data = new BrightnessTriggers.PowerSetting { Id = id, Length = 4, Data = state };
            var memory = Marshal.AllocHGlobal(Marshal.SizeOf<BrightnessTriggers.PowerSetting>());
            try { Marshal.StructureToPtr(data, memory, false); return BrightnessTriggers.Reason(0x0218, 0x8013, memory); }
            finally { Marshal.FreeHGlobal(memory); }
        }
        Equal("tela ligou", Display(1, BrightnessTriggers.ConsoleDisplayState));
        Equal<string?>(null, Display(0, BrightnessTriggers.ConsoleDisplayState));
        Equal<string?>(null, Display(2, BrightnessTriggers.ConsoleDisplayState));
        Equal<string?>(null, Display(1, Guid.NewGuid()));
        Equal(20, Marshal.OffsetOf<BrightnessTriggers.PowerSetting>(nameof(BrightnessTriggers.PowerSetting.Data)).ToInt32());
        True(BrightnessTriggers.Attempts.Length >= 3 && BrightnessTriggers.Attempts.Zip(BrightnessTriggers.Attempts.Skip(1)).All(p => p.First < p.Second));
    }),
    ("Brightness row shows the slider, applies the ceiling and coalesces drags", () => RunSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var file = Path.Combine(AppContext.BaseDirectory, "brilho-test-" + Guid.NewGuid() + ".json");
        try
        {
            var device = new FakeBrightness { ["DISPLAY1"] = 40 };
            var service = new BrightnessService(device, new BrightnessStore(file));
            var monitor = new MonitorInfo("k1", "portatil", "Portátil", "DISPLAY1", 1920, 1080, 0, 0, 60, false);
            var control = new BrightnessControl(monitor, service);
            Pump(control.LoadAsync());
            Equal(Visibility.Collapsed, control.Status.Visibility);
            Equal(40d, control.Level.Value); Equal<object>(100, control.Cap.SelectedItem);
            control.Cap.SelectedItem = 50;
            Pump(control.FlushAsync());
            Equal(20u, device["DISPLAY1"]);
            for (var value = 41; value <= 100; value++) control.Level.Value = value;
            Pump(control.FlushAsync());
            Equal(50u, device["DISPLAY1"]);
            True(device.Writes.Count <= 3);
            Equal("100%  ·  monitor 50", control.Value.Text);
            var offline = new BrightnessControl(monitor with { GdiName = "DISPLAY9" }, service);
            Pump(offline.LoadAsync());
            True(offline.Status.Text.Contains("DDC/CI"));
            Equal(Visibility.Visible, offline.Status.Visibility);
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    })),
    ("Picture profiles persist per monitor, clamp values and survive a damaged file", () =>
    {
        var file = Path.Combine(AppContext.BaseDirectory, "perfis-test-" + Guid.NewGuid() + ".json");
        try
        {
            var store = new PictureProfileStore(file);
            Equal<IReadOnlyDictionary<PictureControl, int>?>(null, store.Get("ABC1234", "Jogo"));
            store.Set("ABC1234", "Jogo", new Dictionary<PictureControl, int> { [PictureControl.Brightness] = 30, [PictureControl.Blue] = 180 });
            store.Set("XYZ0001", "Jogo", new Dictionary<PictureControl, int> { [PictureControl.Contrast] = 5 });
            var saved = new PictureProfileStore(file).Get("abc1234", "Jogo")!;
            True(saved.Count == 2 && saved[PictureControl.Brightness] == 30 && saved[PictureControl.Blue] == 100);
            Equal(5, new PictureProfileStore(file).Get("XYZ0001", "Jogo")![PictureControl.Contrast]);
            File.WriteAllText(file, "{not json");
            Equal<IReadOnlyDictionary<PictureControl, int>?>(null, new PictureProfileStore(file).Get("ABC1234", "Jogo"));
        }
        finally { if (File.Exists(file)) File.Delete(file); if (File.Exists(file + ".tmp")) File.Delete(file + ".tmp"); }
    }),
    ("Picture service scales to the monitor range and keeps the brightness ceiling", () => WithPicture((device, service, brightness, monitor) =>
    {
        device.Max = 200;
        True(brightness.Apply(monitor.GdiName, monitor.DevicePath, new BrightnessSetting(100, 50), 200));
        var levels = service.Load(monitor);
        Equal(5, levels.Count);
        Equal(new PictureLevel(100, 200, 50), levels[PictureControl.Brightness]);
        Equal(new PictureLevel(20, 200), levels[PictureControl.Contrast]); // 40 of 200
        True(service.Apply(monitor, PictureControl.Contrast, levels[PictureControl.Contrast] with { Level = 75 }));
        Equal(150u, device[PictureControl.Contrast]);
        True(service.Apply(monitor, PictureControl.Brightness, levels[PictureControl.Brightness] with { Level = 40 }));
        Equal(40u, device[PictureControl.Brightness]); // 40% of a 50% ceiling of 200
        // Saved as the reference: a later re-check does not bring the old level back.
        Equal(new BrightnessSetting(40, 50), brightness.Load(monitor.GdiName, monitor.DevicePath)!.Setting);
        // The monitor skips the first answers: the menu still gets every setting.
        foreach (var skipped in new[] { 1, 2, 3 }) { device.Skip = skipped; Equal(5, service.Load(monitor).Count); }
        device.Remove(PictureControl.Red);
        True(!service.Load(monitor).ContainsKey(PictureControl.Red));
        device.Clear();
        device.Reads.Clear();
        Equal(0, service.Load(monitor).Count);
        True(!device.Reads.Contains(PictureControl.Blue)); // a silent monitor is not asked for everything
    })),
    ("Picture profiles follow the monitor to another port", () => WithPicture((device, service, brightness, monitor) =>
    {
        service.SaveProfile(monitor, "Noite", new Dictionary<PictureControl, int> { [PictureControl.Brightness] = 3 });
        Equal(3, service.Profile(monitor with { DevicePath = monitor.DevicePath.Replace("UID4096", "UID8192") }, "Noite")![PictureControl.Brightness]);
        Equal<IReadOnlyDictionary<PictureControl, int>?>(null, service.Profile(monitor with { DevicePath = monitor.DevicePath.Replace("ABC1234", "XYZ0001") }, "Noite"));
    })),
    ("The monitor menu coalesces drags, applies profiles, undoes and reports a silent monitor", () => RunSta(() => WithPicture((device, service, brightness, monitor) =>
    {
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var menu = new MonitorMenuWindow(monitor, service, new FakeHdr(null), new System.Drawing.Rectangle(0, 0, 1920, 1040)); // never shown
        Pump(menu.LoadAsync());
        Equal(5, menu.Sliders.Count);
        Equal(40d, menu.Sliders[PictureControl.Contrast].Value);
        Equal(0, device.Writes.Count);
        var status = (TextBlock)menu.FindName("Status"); var undo = (Button)menu.FindName("UndoButton");
        True(!undo.IsEnabled);
        for (var value = 41; value <= 90; value++) menu.Sliders[PictureControl.Contrast].Value = value;
        Pump(menu.FlushAsync());
        Equal(90u, device[PictureControl.Contrast]);
        True(device.Writes.Count == 1 && undo.IsEnabled);
        menu.SaveProfile("Jogo");
        True(status.Text.Contains("Jogo"));
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(menu.FlushAsync());
        Equal(40u, device[PictureControl.Contrast]);
        True(!undo.IsEnabled);
        // Replacing a saved profile needs a second click; another button cancels it.
        menu.SaveProfile("Jogo");
        Equal(90, service.Profile(monitor, "Jogo")![PictureControl.Contrast]);
        menu.UseProfile("Jogo");
        Pump(menu.FlushAsync());
        Equal(90u, device[PictureControl.Contrast]);
        menu.Sliders[PictureControl.Contrast].Value = 60;
        menu.SaveProfile("Jogo");
        Equal(60, service.Profile(monitor, "Jogo")![PictureControl.Contrast]);
        Pump(menu.FlushAsync());
        device.Fail = true;
        menu.Sliders[PictureControl.Red].Value = 10;
        Pump(menu.FlushAsync());
        True(status.Text.Contains("não respondeu"));
        device.Fail = false;
        menu.Sliders[PictureControl.Red].Value = 11;
        Pump(menu.FlushAsync());
        Equal(11u, device[PictureControl.Red]);
        True(!status.Text.Contains("não respondeu"));
        device.Clear();
        var silent = new MonitorMenuWindow(monitor, service, new FakeHdr(false, supported: false), new System.Drawing.Rectangle(0, 0, 1920, 1040));
        Pump(silent.LoadAsync());
        True(((TextBlock)silent.FindName("Status")).Text.Contains("DDC/CI"));
        Equal(Visibility.Collapsed, ((StackPanel)silent.FindName("Controls")).Visibility);
    }))),
    ("The monitor menu switches HDR, rereads the picture, undoes and reports a refusal", () => RunSta(() => WithPicture((device, service, brightness, monitor) =>
    {
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var area = new System.Drawing.Rectangle(0, 0, 1920, 1040);
        MonitorMenuWindow Open(FakeHdr source)
        {
            var window = new MonitorMenuWindow(monitor, service, source, area) { HdrSettle = TimeSpan.FromMilliseconds(20) }; // never shown
            Pump(window.LoadAsync());
            return window;
        }
        static string Text(MonitorMenuWindow window) => ((TextBlock)window.HdrSwitch!.Content).Text;
        // The monitor uses other picture values while in HDR.
        var hdr = new FakeHdr(false) { Changed = on => device[PictureControl.Contrast] = on ? 80u : 40u };
        var menu = Open(hdr);
        var status = (TextBlock)menu.FindName("Status"); var undo = (Button)menu.FindName("UndoButton");
        True(menu.HdrSwitch!.IsChecked == false && menu.HdrSwitch.IsEnabled && !undo.IsEnabled && hdr.Writes.Count == 0);
        menu.HdrSwitch.IsChecked = true;
        Pump(menu.FlushAsync());
        True(hdr.Enabled && undo.IsEnabled);
        Equal("Ligado", Text(menu));
        Equal(80d, menu.Sliders[PictureControl.Contrast].Value);
        Equal(0, device.Writes.Count); // reread, not sent back
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(menu.FlushAsync());
        True(!hdr.Enabled && menu.HdrSwitch.IsChecked == false && !undo.IsEnabled);
        Equal(40d, menu.Sliders[PictureControl.Contrast].Value);
        // Clicks during a change end in the last choice.
        hdr.Writes.Clear();
        menu.HdrSwitch.IsChecked = true; menu.HdrSwitch.IsChecked = false; menu.HdrSwitch.IsChecked = true;
        Pump(menu.FlushAsync());
        True(hdr.Enabled && hdr.Writes.Count == 1);
        // A refusal puts the switch back, and it can be tried again.
        hdr.Fail = true;
        menu.HdrSwitch.IsChecked = false;
        Pump(menu.FlushAsync());
        True(hdr.Enabled && menu.HdrSwitch.IsChecked == true && status.Text.Contains("O HDR não mudou"));
        hdr.Fail = false;
        menu.HdrSwitch.IsChecked = false;
        Pump(menu.FlushAsync());
        True(!hdr.Enabled && !status.Text.Contains("HDR"));
        Equal("Desligado", Text(menu));
        var unsupported = Open(new FakeHdr(false, supported: false));
        True(!unsupported.HdrSwitch!.IsEnabled && Text(unsupported).Contains("Não suportado"));
        var blocked = Open(new FakeHdr(false, canChange: false));
        True(!blocked.HdrSwitch!.IsEnabled && Text(blocked).Contains("Bloqueado"));
        True(Open(new FakeHdr(null)).HdrSwitch is null);
        // An HDR change moves nothing; another resolution, place or monitor closes the menu.
        True(menu.SamePlace(monitor with { Hertz = 144 }));
        True(!menu.SamePlace(monitor with { Width = 1280 }) && !menu.SamePlace(monitor with { X = 10 }) && !menu.SamePlace(monitor with { Key = "k2" }));
        // HDR is Windows' own: it works on a monitor that does not answer DDC/CI.
        device.Clear();
        var other = new FakeHdr(false);
        var silent = Open(other);
        Equal(Visibility.Visible, ((StackPanel)silent.FindName("Controls")).Visibility);
        Equal(Visibility.Collapsed, ((FrameworkElement)silent.FindName("Profiles")).Visibility);
        silent.HdrSwitch!.IsChecked = true;
        Pump(silent.FlushAsync());
        True(other.Enabled && ((TextBlock)silent.FindName("Status")).Text.Contains("DDC/CI"));
    }))),
    ("Monitor identity ignores the port and uses the EDID serial", () =>
    {
        const string onHdmi = @"\\?\DISPLAY#ABC1234#5&2f1d0c9a&0&UID4096#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
        const string onDp = @"\\?\DISPLAY#ABC1234#5&2f1d0c9a&0&UID8192#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
        Equal(@"DISPLAY\ABC1234\5&2f1d0c9a&0&UID4096", MonitorIdentity.InstancePath(onHdmi));
        Equal("ABC1234", MonitorIdentity.HardwareId(onHdmi.Replace("ABC1234", "abc1234")));
        var both = Edid(12345678u, "SN-0001");
        Equal("ABC1234/SN-0001", MonitorIdentity.Key(onHdmi, _ => both));
        Equal(MonitorIdentity.Key(onHdmi, _ => both), MonitorIdentity.Key(onDp, _ => both));
        Equal("ABC1234/12345678", MonitorIdentity.Key(onHdmi, _ => Edid(12345678u, null)));
        Equal("ABC1234/12345678", MonitorIdentity.Key(onHdmi, _ => Edid(12345678u, "   ")));
        Equal("ABC1234", MonitorIdentity.Key(onHdmi, _ => Edid(0, null)));
        Equal("ABC1234", MonitorIdentity.Key(onHdmi, _ => null));
        Equal("ABC1234", MonitorIdentity.Key(onHdmi, _ => new byte[20]));
        string? asked = null;
        MonitorIdentity.Key(onDp, instance => { asked = instance; return null; });
        Equal(@"DISPLAY\ABC1234\5&2f1d0c9a&0&UID8192", asked);
        Equal<string?>(null, MonitorIdentity.Key("", _ => both));
        Equal<string?>(null, MonitorIdentity.Key(@"\\?\DISPLAY##x#{guid}", _ => both));
    }),
    ("Remembered modes persist with the on/off switch and survive a damaged file", () =>
    {
        var file = Path.Combine(AppContext.BaseDirectory, "modos-test-" + Guid.NewGuid() + ".json");
        try
        {
            var store = new ModeMemoryStore(file);
            True(store.Enabled && store.Monitors.Count == 0);
            True(store.Remember("ABC1234/SN-0001", new SavedMode(1920, 1080, 60, 1, "Display"), out var first));
            Equal<SavedMode?>(null, first);
            True(!store.Remember("ABC1234/SN-0001", new SavedMode(1920, 1080, 60, 1, "Display"), out _));
            True(store.Remember("ABC1234/SN-0001", new SavedMode(3840, 2160, 24, 1, "Display"), out var old));
            Equal(new SavedMode(1920, 1080, 60, 1, "Display"), old);
            store.Enabled = false;
            var reloaded = new ModeMemoryStore(file);
            True(!reloaded.Enabled);
            Equal(new SavedMode(3840, 2160, 24, 1, "Display"), reloaded.Monitors["abc1234/sn-0001"]);
            File.WriteAllText(file, "{ quebrado");
            var damaged = new ModeMemoryStore(file);
            True(damaged.Enabled && damaged.Monitors.Count == 0);
            File.WriteAllText(file, """{"Enabled":true,"Monitors":{"A":{"Width":0,"Height":1080,"Numerator":60,"Denominator":1},"B":{"Width":1920,"Height":1080,"Numerator":60,"Denominator":1}}}""");
            Equal(1, new ModeMemoryStore(file).Monitors.Count);
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }),
    ("Mode memory learns changes and restores only monitors that just appeared", () =>
    {
        VideoMode fullHd = new(1920, 1080, 60, 1), fourK = new(3840, 2160, 24, 1), main = new(2560, 1440, 240, 1);
        ModeObservation Portable(VideoMode mode, string path = "a:256") => new("ABC1234/SN-0001", path, "Display", mode);
        var monitor = new ModeObservation("XYZ0042", "a:268", "Principal", main);
        var saved = new Dictionary<string, SavedMode> { ["ABC1234/SN-0001"] = SavedMode.From(fullHd, "Display"), ["XYZ0042"] = SavedMode.From(main, "Principal") };
        // First sight: every unknown monitor is registered with what Windows saved; nothing is applied.
        var start = ModeMemory.Decide(null, [monitor, Portable(fourK)], new Dictionary<string, SavedMode>(), true);
        Equal(2, start.Learn.Count); Equal(0, start.Restore.Count);
        Equal(SavedMode.From(fourK, "Display"), start.Learn.Single(l => l.Identity.StartsWith("ABC")).Mode);
        // Plugged in on a new port: Windows picked its default, the remembered mode is restored.
        var plugged = ModeMemory.Decide(new Dictionary<string, VideoMode> { ["XYZ0042"] = main }, [monitor, Portable(fourK, "a:4352")], saved, true);
        Equal(0, plugged.Learn.Count);
        Equal(1, plugged.Restore.Count);
        Equal("a:4352", plugged.Restore[0].Monitor.PathKey); Equal(saved["ABC1234/SN-0001"], plugged.Restore[0].Target);
        // The app starting is an appearance too.
        Equal(1, ModeMemory.Decide(null, [monitor, Portable(fourK)], saved, true).Restore.Count);
        // Switched off: nothing is applied.
        var off = ModeMemory.Decide(new Dictionary<string, VideoMode> { ["XYZ0042"] = main }, [monitor, Portable(fourK)], saved, false);
        True(off.Restore.Count == 0 && off.Learn.Count == 0);
        // Appeared already in the remembered mode (Windows knew this combination).
        var known = ModeMemory.Decide(new Dictionary<string, VideoMode> { ["XYZ0042"] = main }, [monitor, Portable(fullHd)], saved, true);
        True(known.Restore.Count == 0 && known.Learn.Count == 0);
        // Changed while connected (this app, Windows Settings, driver panel): learned, not undone.
        var before = new Dictionary<string, VideoMode>(StringComparer.OrdinalIgnoreCase) { ["XYZ0042"] = main, ["abc1234/SN-0001"] = fullHd };
        var changed = ModeMemory.Decide(before, [monitor, Portable(fourK)], saved, true);
        Equal(0, changed.Restore.Count);
        Equal(("ABC1234/SN-0001", SavedMode.From(fourK, "Display")), changed.Learn.Single());
        True(ModeMemory.Decide(before, [monitor, Portable(fullHd)], saved, false).Learn.Count == 0);
        // Still connected in a mode that differs from the remembered one (restore failed): left alone.
        var stuck = ModeMemory.Decide(new Dictionary<string, VideoMode> { ["XYZ0042"] = main, ["ABC1234/SN-0001"] = fourK }, [monitor, Portable(fourK)], saved, true);
        True(stuck.Restore.Count == 0 && stuck.Learn.Count == 0);
        // 59.94 Hz is not 60 Hz, but the same rate written as another fraction is.
        Equal(1, ModeMemory.Decide(null, [Portable(new(1920, 1080, 60000, 1001))], saved, true).Restore.Count);
        var ntsc = new Dictionary<string, SavedMode> { ["ABC1234/SN-0001"] = new(1920, 1080, 60000, 1001) };
        Equal(0, ModeMemory.Decide(null, [Portable(new(1920, 1080, 120000, 2002))], ntsc, true).Restore.Count);
        // Two identical monitors without a serial number cannot be told apart: left alone.
        var twins = ModeMemory.Decide(null, [Portable(fourK, "a:1"), Portable(fourK, "a:2")], saved, true);
        True(twins.Restore.Count == 0 && twins.Learn.Count == 0);
    }),
    ("Mode memory keeps the store, logs and hands restores over", () =>
    {
        var file = Path.Combine(AppContext.BaseDirectory, "modos-test-" + Guid.NewGuid() + ".json");
        var log = new List<string>();
        ModeMemory.Log = log.Add;
        try
        {
            VideoMode fullHd = new(1920, 1080, 60, 1), fourK = new(3840, 2160, 24, 1);
            var main = new ModeObservation("XYZ0042", "a:268", "Principal", new(2560, 1440, 240, 1));
            var screens = new ModeObservation[] { main, new("ABC1234/SN-0001", "a:256", "Display", fullHd) };
            var restored = new List<(ModeObservation Monitor, SavedMode Target)>();
            var store = new ModeMemoryStore(file);
            var memory = new ModeMemory(store, () => screens, (items, reason) => restored.AddRange(items));
            memory.Check("início");
            Equal(2, store.Monitors.Count);
            True(log.Count == 2 && log.All(l => l.Contains("registrado")) && log.Any(l => l.Contains("Display") && l.Contains("1920×1080 @ 60 Hz")));
            screens = [main];
            memory.Check("telas mudaram");
            screens = [main, new("ABC1234/SN-0001", "a:4352", "Display", fourK)];
            memory.Check("telas mudaram");
            Equal(1, restored.Count);
            Equal(new SavedMode(1920, 1080, 60, 1, "Display"), restored[0].Target);
            // The default mode of the new connection is not learned as a choice.
            Equal(new SavedMode(1920, 1080, 60, 1, "Display"), store.Monitors["ABC1234/SN-0001"]);
            screens = [main, new("ABC1234/SN-0001", "a:4352", "Display", fullHd)];
            memory.Check("telas mudaram");
            Equal(1, restored.Count);
            Equal(2, log.Count);
            memory.Enabled = false;
            True(!new ModeMemoryStore(file).Enabled);
            screens = [main];
            memory.Check("telas mudaram");
            screens = [main, new("ABC1234/SN-0001", "a:256", "Display", fourK)];
            memory.Check("telas mudaram");
            Equal(1, restored.Count);
            memory.Enabled = true;
        }
        finally { ModeMemory.Log = null; if (File.Exists(file)) File.Delete(file); }
    }),
    ("The page footer and the tray menu switch the per-monitor modes on and off", () => RunSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var file = Path.Combine(AppContext.BaseDirectory, "modos-test-" + Guid.NewGuid() + ".json");
        var shared = ModeMemory.Shared;
        try
        {
            var memory = new ModeMemory(new ModeMemoryStore(file), () => [], (_, _) => throw new Exception("No restore expected"));
            ModeMemory.Shared = memory;
            var panel = new DisplayPanel(true); // preview: reads the screens, never changes them
            var check = (CheckBox)panel.FindName("ModeMemoryCheck");
            True(check.IsChecked == true && memory.Enabled);
            check.IsChecked = false;
            True(!memory.Enabled && !new ModeMemoryStore(file).Enabled);
            True(((TextBlock)panel.FindName("StatusText")).Text.Contains("desativad"));
            using (var menu = panel.CreateTrayPreview())
            {
                var item = menu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().Single(i => i.Text!.Contains("Lembrar resolução"));
                True(!item.Checked);
                item.PerformClick();
            }
            True(memory.Enabled && check.IsChecked == true);
            panel.Dispose();
        }
        finally { ModeMemory.Shared = shared; if (File.Exists(file)) File.Delete(file); }
    })),
    ("Shortcuts are saved, can be left empty and are refused when unsafe, repeated or taken", () => WithHotkeys((file, store) =>
    {
        const uint ctrlAlt = Hotkey.Control | Hotkey.Alt;
        Equal("Ctrl + Alt + F10", store.Get(HotkeyAction.Restore)!.ToString());
        Equal("Ctrl + Alt + F9", store.Get(HotkeyAction.MonitorMenu)!.ToString());
        Equal("Ctrl + Alt + Shift + Win + M", new Hotkey(15, 0x4D).ToString());
        Equal("Num 5", new Hotkey(0, 0x65).ToString());
        True(new Hotkey(0, 0x77).Problem() is null && new Hotkey(ctrlAlt, 0x4D).Problem() is null && new Hotkey(Hotkey.Shift | Hotkey.Win, 0x31).Problem() is null);
        foreach (var unsafeKey in new Hotkey[] { new(0, 0x4D), new(Hotkey.Control, 0x43), new(Hotkey.Shift, 0x4D), new(Hotkey.Alt, 0x73), new(ctrlAlt, 0x09), new(ctrlAlt, 0), new(32, 0x77) })
            True(unsafeKey.Problem() is not null);
        var windows = new Dictionary<HotkeyAction, Hotkey>(); var taken = new HashSet<Hotkey>();
        var registry = new HotkeyRegistry(store, (action, hotkey) => !taken.Contains(hotkey) && windows.TryAdd(action, hotkey), action => windows.Remove(action));
        // Nothing is registered before the window exists, but the choice is saved.
        var f7 = new Hotkey(ctrlAlt, 0x76); var f8 = new Hotkey(ctrlAlt, 0x77);
        Equal<string?>(null, registry.Set(HotkeyAction.MonitorMenu, f8));
        registry.Suspend(); registry.Resume();
        Equal(0, windows.Count);
        registry.Start();
        Equal(2, windows.Count); Equal(f8, windows[HotkeyAction.MonitorMenu]);
        registry.Suspend(); Equal(0, windows.Count); True(!registry.Taken(HotkeyAction.Restore));
        registry.Resume(); Equal(2, windows.Count);
        Equal<string?>(null, registry.Set(HotkeyAction.MonitorMenu, f7));
        Equal(f7, windows[HotkeyAction.MonitorMenu]); Equal(f7, new HotkeyStore(file).Get(HotkeyAction.MonitorMenu)!);
        // Refused: the previous one stays, saved and working.
        True(registry.Set(HotkeyAction.Restore, f7)!.Contains("outro atalho"));
        taken.Add(f8);
        True(registry.Set(HotkeyAction.MonitorMenu, f8)!.Contains("em uso"));
        True(registry.Set(HotkeyAction.MonitorMenu, new(Hotkey.Control, 0x43)) is not null);
        Equal(f7, windows[HotkeyAction.MonitorMenu]); Equal(f7, new HotkeyStore(file).Get(HotkeyAction.MonitorMenu)!);
        // No shortcut at all, also after reopening the app.
        Equal<string?>(null, registry.Set(HotkeyAction.MonitorMenu, null));
        Equal<string?>(null, registry.Set(HotkeyAction.Restore, null));
        Equal(0, windows.Count);
        var reopened = new HotkeyStore(file);
        True(reopened.Get(HotkeyAction.MonitorMenu) is null && reopened.Get(HotkeyAction.Restore) is null && !registry.Taken(HotkeyAction.Restore));
        // Taken when the app opens: reported, and it can be tried again.
        Equal<string?>(null, registry.Set(HotkeyAction.Restore, f7));
        registry.Stop(); taken.Add(f7); registry.Start();
        True(registry.Taken(HotkeyAction.Restore) && registry.Working(HotkeyAction.Restore) is null);
        taken.Clear();
        Equal<string?>(null, registry.Set(HotkeyAction.Restore, f7));
        Equal(f7, registry.Working(HotkeyAction.Restore)!);
        File.WriteAllText(file, "{ quebrado");
        Equal(HotkeyStore.Default(HotkeyAction.Restore), new HotkeyStore(file).Get(HotkeyAction.Restore)!);
        File.WriteAllText(file, "{\"Restore\":{\"Modifiers\":2,\"Key\":67}}"); // Ctrl + C, by hand
        Equal(HotkeyStore.Default(HotkeyAction.Restore), new HotkeyStore(file).Get(HotkeyAction.Restore)!);
    })),
    ("The shortcut field waits for the key to go up, cancels and clears", () => RunSta(() => WithHotkeys((file, store) =>
    {
        const System.Windows.Input.ModifierKeys ctrlAlt = System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt;
        var windows = new Dictionary<HotkeyAction, Hotkey>();
        var registry = new HotkeyRegistry(store, windows.TryAdd, action => windows.Remove(action));
        registry.Start();
        var editor = new HotkeyEditor(HotkeyAction.MonitorMenu, "Menu", registry);
        Equal("Ctrl + Alt + F9", (string)editor.Input.Content);
        editor.Input.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Equal(0, windows.Count); // pressing the current shortcut now does not run it
        True(editor.Press(System.Windows.Input.Key.LeftCtrl, System.Windows.Input.ModifierKeys.Control));
        Equal("Ctrl + …", (string)editor.Input.Content);
        True(editor.Press(System.Windows.Input.Key.F8, ctrlAlt));
        Equal("Ctrl + Alt + F8", (string)editor.Input.Content);
        True(windows.Count == 0 && store.Get(HotkeyAction.MonitorMenu)!.Key == 0x78); // still held down
        editor.Release(System.Windows.Input.Key.LeftCtrl, System.Windows.Input.ModifierKeys.Alt);
        Equal(0, windows.Count);
        editor.Release(System.Windows.Input.Key.F8, System.Windows.Input.ModifierKeys.None);
        True(windows.Count == 2 && windows[HotkeyAction.MonitorMenu].Key == 0x77 && editor.Note == "");
        // A refused combination keeps waiting for another; Esc goes back.
        editor.Begin();
        editor.Press(System.Windows.Input.Key.C, System.Windows.Input.ModifierKeys.Control);
        True(editor.Note.Contains("pelo menos dois"));
        editor.Release(System.Windows.Input.Key.C, System.Windows.Input.ModifierKeys.Control);
        Equal(0, windows.Count);
        editor.Press(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None);
        True((string)editor.Input.Content == "Ctrl + Alt + F8" && windows.Count == 2 && editor.Note == "");
        // Repeating the other line's shortcut is explained.
        editor.Begin();
        editor.Press(System.Windows.Input.Key.F10, ctrlAlt); editor.Release(System.Windows.Input.Key.F10, ctrlAlt);
        True(editor.Note.Contains("outro atalho") && windows[HotkeyAction.MonitorMenu].Key == 0x77);
        editor.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        True((string)editor.Input.Content == "Nenhum" && !editor.Clear.IsEnabled && !windows.ContainsKey(HotkeyAction.MonitorMenu));
        editor.Begin();
        True(!editor.Press(System.Windows.Input.Key.Tab, System.Windows.Input.ModifierKeys.None));
        editor.Press(System.Windows.Input.Key.Back, System.Windows.Input.ModifierKeys.None);
        True((string)editor.Input.Content == "Nenhum" && windows.Count == 1);
    }))),
    ("The page lists both shortcuts and the tray shows only one that works", () => RunSta(() => WithHotkeys((file, store) =>
    {
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        store.Set(HotkeyAction.Restore, null);
        HotkeyStore.Shared = store;
        var panel = new DisplayPanel(true); // preview: registers nothing
        var editors = ((StackPanel)panel.FindName("Shortcuts")).Children.OfType<HotkeyEditor>().ToArray();
        Equal(2, editors.Length);
        Equal("Nenhum", (string)editors[0].Input.Content); Equal("Ctrl + Alt + F9", (string)editors[1].Input.Content);
        using (var menu = panel.CreateTrayPreview())
            True(menu.Items.Cast<System.Windows.Forms.ToolStripItem>().Any(i => i.Text == "Menu do monitor"));
        panel.Dispose();
    }))),
    ("Restoring a smaller or larger mode keeps the screens touching", () =>
    {
        var snapshot = Fixture(); // 1920 primary at 0, 3840 at 1920, 1920 at 5760
        ScreenRectangle[] Rects(MonitorAdjustment[] edits) => edits.Select(e => new ScreenRectangle(e.Monitor.Key, e.X, e.Y, e.DesktopWidth, e.DesktopHeight)).ToArray();
        var right = Adjustments(snapshot);
        ModeMemory.Resize(right, right[1], new(1920, 1080, 60, 1));
        Equal(1920, right[1].X); Equal(3840, right[2].X); Equal(0, right[0].X);
        LayoutGeometry.Validate(Rects(right));
        var left = Adjustments(snapshot);
        left[1].X = -3840; left[2].X = -5760;
        ModeMemory.Resize(left, left[1], new(1920, 1080, 60, 1));
        Equal(-1920, left[1].X); Equal(-3840, left[2].X); Equal(0, left[0].X);
        LayoutGeometry.Validate(Rects(left));
        var primary = Adjustments(snapshot);
        ModeMemory.Resize(primary, primary[0], new(1280, 720, 60, 1));
        Equal(0, primary[0].X); Equal(1280, primary[1].X); Equal(5120, primary[2].X);
        LayoutGeometry.Validate(Rects(primary));
        var above = Adjustments(snapshot);
        above[1].X = 0; above[1].Y = -2160; above[2].X = 1920; above[2].Y = 0;
        ModeMemory.Resize(above, above[1], new(1920, 1080, 60, 1));
        Equal(-1080, above[1].Y); Equal(0, above[1].X);
        LayoutGeometry.Validate(Rects(above));
        var grow = Adjustments(snapshot);
        ModeMemory.Resize(grow, grow[2], new(3840, 2160, 60, 1));
        Equal(5760, grow[2].X); Equal(3840u, grow[2].DesktopWidth);
        LayoutGeometry.Validate(Rects(grow));
    })
};
var failures = 0;
foreach (var (name, test) in cases)
{
    try { test(); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failures++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
}
Console.WriteLine($"{cases.Length - failures}/{cases.Length} passed. No display changes performed.");
return failures == 0 ? 0 : 1;

static void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}"); }
static bool AwaitConfirmation(Task<bool> task)
{
    var deadline = DateTime.UtcNow.AddSeconds(3);
    while (!task.IsCompleted && DateTime.UtcNow < deadline)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background, new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
    if (!task.IsCompleted) throw new Exception("Confirmation did not complete.");
    return task.GetAwaiter().GetResult();
}
// Live check against the real monitors: reads each active screen over DDC/CI with the
// app's own code, writes the value it read back (no visible change) and renders the row.
static int BrightnessLive(string png)
{
    var file = Path.Combine(Path.GetTempPath(), "brilho-live-" + Guid.NewGuid() + ".json");
    var exit = 1;
    RunSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var service = new BrightnessService(new DdcBrightnessDevice(), new BrightnessStore(file));
        var monitors = DisplayService.Describe(DisplayService.Query());
        var list = new StackPanel { Width = 940, Background = new SolidColorBrush(Color.FromRgb(16, 21, 30)) };
        foreach (var monitor in monitors)
        {
            var state = service.Load(monitor.GdiName, monitor.DevicePath);
            var rewrite = state is not null && service.Apply(monitor.GdiName, "", state.Setting, state.Max);
            Console.WriteLine($"{monitor.GdiName} {monitor.Name}: " + (state is null ? "sem DDC/CI" :
                $"nível {state.Setting.Level} teto {state.Setting.Cap} máx {state.Max} · regravar mesmo valor: {(rewrite ? "ok" : "falhou")}"));
            var control = new BrightnessControl(monitor, service);
            Pump(control.LoadAsync());
            list.Children.Add(new Border { Padding = new Thickness(20), Margin = new Thickness(0, 0, 0, 10), Background = new SolidColorBrush(Color.FromRgb(27, 37, 52)),
                Child = new StackPanel { Children = { new TextBlock { Text = $"{monitor.GdiName}  ·  {monitor.Name}  ·  Ativa", Foreground = Brushes.White, FontWeight = FontWeights.SemiBold }, control } } });
            if (state is not null) exit = 0;
        }
        list.Measure(new Size(940, double.PositiveInfinity)); list.Arrange(new Rect(list.DesiredSize));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(list.ActualWidth), (int)Math.Ceiling(list.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(list);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(png);
        encoder.Save(stream);
    });
    if (File.Exists(file)) File.Delete(file);
    return exit;
}
// Read-only: pretends the current layout was saved before a restart (other adapter ids), relinks it and
// asks the driver to validate it; then the same for the connected part of the real saved layout.
static int RestoreLive()
{
    var current = DisplayService.Query();
    var connected = DisplayService.Query(NativeDisplay.AllPaths);
    static Luid Older(Luid id) => new() { Low = id.Low ^ 0x5A5A5A, High = id.High };
    var paths = current.Paths.Select(p => { p.Source.Adapter = Older(p.Source.Adapter); p.Target.Adapter = Older(p.Target.Adapter); return p; }).ToArray();
    var old = new DisplaySnapshot { Paths = paths, Modes = current.Modes.Select(m => { m.Adapter = Older(m.Adapter); return m; }).ToArray(),
        AwarenessFlags = current.AwarenessFlags, Identities = paths.Zip(current.Paths).ToDictionary(p => p.First.Key, p => current.Identities[p.Second.Key]) };
    try { DisplayService.EnsureConnected(old, connected); Console.WriteLine("simulação inválida"); return 1; } catch (InvalidOperationException) { }
    var relinked = DisplayService.PrepareRestore(DisplayService.Relink(old, connected), current);
    DisplayService.EnsureConnected(relinked, connected);
    DisplayService.Validate(relinked);
    Console.WriteLine($"reinício simulado: {relinked.Paths.Length} tela(s) religada(s), validado pelo driver, sem aplicar");
    if (!File.Exists(SnapshotStore.BackupPath)) return 0;
    var backup = SnapshotStore.Load(SnapshotStore.BackupPath);
    var real = DisplayService.Relink(backup, connected);
    var present = real.Paths.Where(p => connected.Paths.Any(c => c.Key == p.Key && c.Target.Available != 0) &&
        real.Identities[p.Key] == connected.Identities[p.Key]).Select(p => p.Key).ToHashSet();
    Console.WriteLine($"layout salvo: {present.Count} de {real.Paths.Length} tela(s) encontradas agora ({backup.Paths[0].Key} → {real.Paths[0].Key})");
    if (present.Count == 0) return 1;
    var part = DisplayService.PrepareRestore(DisplayService.Keep(real, present), current);
    DisplayService.EnsureConnected(part, connected);
    DisplayService.Validate(part);
    Console.WriteLine("parte conectada do layout salvo: validada pelo driver, sem aplicar");
    return 0;
}

// Live check: opens the menu over the main screen for a moment without taking the focus,
// moves the contrast by 5 and undoes it, and renders the menu to a PNG.
static int MenuLive(string png)
{
    var folder = Path.Combine(Path.GetTempPath(), "menu-live-" + Guid.NewGuid());
    var exit = 1;
    RunSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        BrightnessService.Log = Console.WriteLine;
        var device = new DdcBrightnessDevice();
        var service = new PictureService(device, new BrightnessService(device, new BrightnessStore(Path.Combine(folder, "brilho.json"))),
            new PictureProfileStore(Path.Combine(folder, "perfis.json")), MonitorIdentity.ReadEdid);
        var screen = System.Windows.Forms.Screen.PrimaryScreen!;
        var monitor = DisplayService.Describe(DisplayService.Query()).Single(m => @"\\.\" + m.GdiName == screen.DeviceName);
        var menu = new MonitorMenuWindow(monitor, service, new WindowsHdrDevice(), screen.WorkingArea) { ShowActivated = false };
        menu.Show();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Pump(menu.LoadAsync());
        Console.WriteLine($"leitura: {watch.ElapsedMilliseconds} ms · " + string.Join(", ", menu.Sliders.Select(p => $"{p.Key} {p.Value.Value}")));
        var missing = Enumerable.Range(0, 15).Select(_ => service.Load(monitor)).Where(levels => levels.Count < 5).ToArray();
        Console.WriteLine($"15 leituras seguidas, incompletas: {missing.Length} {string.Join(" | ", missing.Select(l => string.Join(",", l.Keys)))}");
        if (menu.Sliders.TryGetValue(PictureControl.Contrast, out var contrast))
        {
            var before = device.Read(monitor.GdiName, PictureControl.Contrast)!.Value.Current;
            contrast.Value += contrast.Value > 50 ? -5 : 5;
            Pump(menu.FlushAsync());
            var changed = device.Read(monitor.GdiName, PictureControl.Contrast)?.Current;
            menu.SaveProfile("Jogo");
            ((Button)menu.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(menu.FlushAsync());
            var after = device.Read(monitor.GdiName, PictureControl.Contrast)?.Current;
            Console.WriteLine($"contraste: {before} → {changed} → {after}");
            if (changed != before && after == before) exit = 0;
        }
        Pump(Task.Delay(700));
        var card = (FrameworkElement)menu.Content;
        var corner = card.PointToScreen(new Point());
        Console.WriteLine($"posição {corner.X:0},{corner.Y:0} tamanho {card.ActualWidth:0}x{card.ActualHeight:0} em {screen.WorkingArea}");
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)card.ActualWidth * 2, (int)card.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(card);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using (var stream = File.Create(png)) encoder.Save(stream);
        menu.Close();
        // Again with the focus, as the shortcut opens it: Esc closes it.
        var focused = new MonitorMenuWindow(monitor, service, new WindowsHdrDevice(), screen.WorkingArea);
        var closed = false;
        focused.Closed += (_, _) => closed = true;
        focused.Show(); focused.Activate();
        Pump(focused.LoadAsync());
        var byFocus = closed;
        if (!closed) focused.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(focused)!, 0, System.Windows.Input.Key.Escape) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
        Console.WriteLine($"Esc fechou o menu: {closed && !byFocus}");
        if (!closed || byFocus || missing.Length > 0) exit = 1;
    });
    if (Directory.Exists(folder)) Directory.Delete(folder, true);
    return exit;
}

// Live check: opens the menu on the first screen with HDR, switches HDR, renders the menu
// to a PNG and undoes it. The menu must survive the display changes this causes.
static int HdrLive(string png)
{
    var folder = Path.Combine(Path.GetTempPath(), "hdr-live-" + Guid.NewGuid());
    var exit = 1;
    RunSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        BrightnessService.Log = Console.WriteLine;
        var hdr = new WindowsHdrDevice();
        var monitor = DisplayService.Describe(DisplayService.Query()).FirstOrDefault(m => hdr.Read(m) is { CanChange: true });
        if (monitor is null) { Console.WriteLine("nenhuma tela ativa permite mudar o HDR"); return; }
        var device = new DdcBrightnessDevice();
        var service = new PictureService(device, new BrightnessService(device, new BrightnessStore(Path.Combine(folder, "brilho.json"))),
            new PictureProfileStore(Path.Combine(folder, "perfis.json")), MonitorIdentity.ReadEdid);
        var screen = System.Windows.Forms.Screen.AllScreens.Single(s => s.DeviceName == @"\\.\" + monitor.GdiName);
        var before = hdr.Read(monitor)!.Enabled;
        try
        {
            var menu = new MonitorMenuWindow(monitor, service, hdr, screen.WorkingArea) { ShowActivated = false };
            int changes = 0; var closed = false;
            menu.Closed += (_, _) => closed = true;
            menu.Show();
            // As the panel does on WM_DISPLAYCHANGE.
            System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(menu).Handle).AddHook(
                (IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                { if (message == BrightnessTriggers.DisplayChange) { changes++; menu.CheckDisplay(); } return IntPtr.Zero; });
            Pump(menu.LoadAsync());
            string Levels() => string.Join(", ", menu.Sliders.Select(p => $"{p.Key} {p.Value.Value}"));
            Console.WriteLine($"{monitor.GdiName}: HDR {before} · {Levels()}");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            menu.HdrSwitch!.IsChecked = !before;
            Pump(menu.FlushAsync());
            var switched = hdr.Read(monitor)!;
            Console.WriteLine($"HDR {switched.Enabled} (ativo {switched.Active}) em {watch.ElapsedMilliseconds} ms · avisos {changes} · menu aberto {!closed} · {Levels()}");
            var card = (FrameworkElement)menu.Content;
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)card.ActualWidth * 2, (int)card.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(card);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var stream = File.Create(png)) encoder.Save(stream);
            ((Button)menu.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(menu.FlushAsync());
            Pump(Task.Delay(500)); Pump(menu.FlushAsync());
            var after = hdr.Read(monitor)!.Enabled;
            Console.WriteLine($"desfeito: HDR {after} · avisos {changes} · menu aberto {!closed} · {Levels()}");
            if (switched.Enabled != before && after == before && !closed) exit = 0;
            if (!closed) menu.Close();
        }
        finally { if (hdr.Read(monitor)?.Enabled != before) hdr.Write(monitor, before); }
    });
    if (Directory.Exists(folder)) Directory.Delete(folder, true);
    return exit;
}
static void WithHotkeys(Action<string, HotkeyStore> test)
{
    var file = Path.Combine(AppContext.BaseDirectory, "atalhos-test-" + Guid.NewGuid() + ".json");
    var shared = HotkeyStore.Shared;
    try { test(file, new HotkeyStore(file)); }
    finally { HotkeyStore.Shared = shared; if (File.Exists(file)) File.Delete(file); }
}
static void WithPicture(Action<FakePicture, PictureService, BrightnessService, MonitorInfo> test)
{
    var id = Guid.NewGuid();
    var files = new[] { "brilho-test-", "perfis-test-" }.Select(name => Path.Combine(AppContext.BaseDirectory, name + id + ".json")).ToArray();
    try
    {
        var device = new FakePicture { [PictureControl.Brightness] = 40, [PictureControl.Contrast] = 40, [PictureControl.Red] = 50, [PictureControl.Green] = 50, [PictureControl.Blue] = 50 };
        var brightness = new BrightnessService(device, new BrightnessStore(files[0]));
        var monitor = new MonitorInfo("k1", @"\\?\DISPLAY#ABC1234#5&2f1d0c9a&0&UID4096#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", "Monitor", "DISPLAY1", 1920, 1080, 0, 0, 60, true);
        test(device, new PictureService(device, brightness, new PictureProfileStore(files[1]), _ => null), brightness, monitor);
    }
    finally { foreach (var file in files) if (File.Exists(file)) File.Delete(file); }
}
static void Pump(Task task)
{
    var deadline = DateTime.UtcNow.AddSeconds(10);
    while (!task.IsCompleted && DateTime.UtcNow < deadline)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background, new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
    if (!task.IsCompleted) throw new Exception("Task did not complete.");
    task.GetAwaiter().GetResult();
}
static void RunSta(Action action)
{
    Exception? failure = null;
    var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start(); thread.Join();
    if (failure is not null) throw failure;
}
static void True(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
static void Throws(Action action) { try { action(); } catch { return; } throw new Exception("Expected rejection"); }
static void ThrowsMessage(Action action, string message)
{
    try { action(); }
    catch (InvalidOperationException ex) { Equal(message, ex.Message); return; }
    throw new Exception("Expected validation rejection");
}
static DisplaySnapshot Fixture()
{
    var adapter = new Luid { Low = 123, High = 1 };
    var paths = new DisplayPath[3]; var modes = new DisplayMode[6];
    var identities = new Dictionary<string, string>();
    for (var i = 0; i < 3; i++)
    {
        paths[i] = new DisplayPath { Source = new PathSource { Adapter = adapter, Id = (uint)i, ModeIndex = (uint)i * 2 },
            Target = new PathTarget { Adapter = adapter, Id = (uint)i + 1, ModeIndex = (uint)i * 2 + 1, Available = 1,
                Rotation = 1, Scaling = 1, Refresh = new Rational { Numerator = 144, Denominator = 1 } }, Flags = 1 };
        modes[i * 2] = new DisplayMode { Type = 1, Adapter = adapter, Id = (uint)i,
            Width = i == 1 ? 3840u : 1920u, Height = i == 1 ? 2160u : 1080u, X = i == 0 ? 0 : i == 1 ? 1920 : 5760 };
        modes[i * 2 + 1] = new DisplayMode { Type = 2, Adapter = adapter, Id = (uint)i + 1,
            Raw0 = 0xF123456789ABCDEFUL, Raw1 = 111, Raw2 = 222, Raw3 = 333, Raw4 = 444, Raw5 = 555 };
        identities[paths[i].Key] = "physical-monitor-" + i;
    }
    return new DisplaySnapshot { Paths = paths, Modes = modes, Identities = identities, AwarenessFlags = NativeDisplay.SetRefreshAware,
        HdrStates = new() { [paths[0].Key] = false },
        Monitors = paths.Select((p, i) => new MonitorInfo(p.Key, identities[p.Key], "Screen " + i, "DISPLAY" + (i + 1),
            modes[i * 2].Width, modes[i * 2].Height, modes[i * 2].X, modes[i * 2].Y, 144, i == 0, "DisplayPort")).ToArray() };
}

// A 128-byte EDID with a numeric serial (bytes 12–15) and, optionally, a serial text descriptor (tag 0xFF).
static byte[] Edid(uint number, string? text)
{
    var edid = new byte[128];
    BitConverter.GetBytes(number).CopyTo(edid, 12);
    edid[54] = 0x01; edid[55] = 0x1D; // a detailed timing (non-zero pixel clock) in the first slot
    if (text is not null)
    {
        edid[75] = 0xFF;
        var bytes = System.Text.Encoding.ASCII.GetBytes((text + "\n").PadRight(13));
        Array.Copy(bytes, 0, edid, 77, 13);
    }
    return edid;
}

// Read-only: what the mode memory sees for each active screen right now.
static int ModesLive()
{
    var saved = DisplayService.Describe(DisplayService.Query());
    ModeMemory.Log = Console.WriteLine;
    foreach (var item in ModeMemory.Observe())
    {
        var active = saved.FirstOrDefault(m => m.Key == item.PathKey);
        Console.WriteLine($"{item.Name} [{item.Identity}] saída {item.PathKey}: salvo no Windows {SavedMode.From(item.Mode, "").Label}" +
            (active is null ? "" : $" · ativo {active.Width}×{active.Height} @ {active.Hertz:0.##} Hz ({active.GdiName})"));
        // Plan a switch to another advertised mode and let the driver validate it, without applying.
        var modes = DisplayPreferences.Load(DisplayService.Query()).Single(m => m.Monitor.Key == item.PathKey).Modes;
        var other = modes.FirstOrDefault(m => m.Width != item.Mode.Width && m.Height != item.Mode.Height && m.Hertz >= 50);
        if (other is null) continue;
        var plan = ModeMemory.Plan([(item, SavedMode.From(other, item.Name))], "teste");
        if (plan is null) { Console.WriteLine("  plano vazio"); continue; }
        DisplayService.Validate(plan.Value.Snapshot);
        Console.WriteLine($"  validado pelo driver, sem aplicar: {string.Join("; ", plan.Value.Changes)}");
    }
    var store = new ModeMemoryStore(ModeMemoryStore.DefaultPath);
    Console.WriteLine($"Lembrar por monitor: {(store.Enabled ? "ligado" : "desligado")}");
    foreach (var (identity, mode) in store.Monitors) Console.WriteLine($"  lembrado {mode.Name} [{identity}]: {mode.Label}");
    return 0;
}

static MonitorAdjustment[] Adjustments(DisplaySnapshot snapshot) => snapshot.Paths.Select((path, i) =>
{
    var source = DisplayService.SourceMode(snapshot, path);
    var mode = DisplayPreferences.CurrentMode(snapshot, path);
    return new MonitorAdjustment { Monitor = snapshot.Monitors.Single(m => m.Key == path.Key), Mode = mode,
        Modes = [mode, new(mode.Width, mode.Height, 120, 1), new(mode.Width, mode.Height, 60000, 1001)],
        Hdr = new HdrInfo(i == 0, false, false, i == 0, true, 10, "HDR indisponível"),
        Rotation = path.Target.Rotation, X = source.X, Y = source.Y, Primary = i == 0, HdrEnabled = false };
}).ToArray();

static MonitorAdjustment WithHdr(MonitorAdjustment model, bool enabled) => new()
{
    Monitor = model.Monitor, Modes = model.Modes, Mode = model.Mode,
    Hdr = new HdrInfo(true, enabled, enabled, true, true, 10, enabled ? "HDR ativado" : "HDR desativado"),
    HdrEnabled = enabled, X = model.X, Y = model.Y, Rotation = model.Rotation, Primary = model.Primary
};

static MonitorAdjustment WithModes(MonitorAdjustment model, VideoMode[] modes) => new()
{
    Monitor = model.Monitor, Modes = modes, Mode = model.Mode, Hdr = model.Hdr, HdrEnabled = model.HdrEnabled,
    X = model.X, Y = model.Y, Rotation = model.Rotation, Primary = model.Primary
};

internal sealed class FakeHdr(bool? enabled, bool supported = true, bool canChange = true) : IHdrDevice
{
    internal bool Enabled { get; private set; } = enabled == true;
    internal bool Fail { get; set; }
    internal Action<bool>? Changed { get; init; }
    internal List<bool> Writes { get; } = new();
    public HdrInfo? Read(MonitorInfo monitor) => enabled is null ? null : new(supported, Enabled, Enabled, supported && canChange, true, 10, "");
    public void Write(MonitorInfo monitor, bool on)
    {
        if (Fail) throw new InvalidOperationException("recusado");
        Enabled = on; Writes.Add(on); Changed?.Invoke(on);
    }
}

internal sealed class FakePicture : IBrightnessDevice, IPictureDevice
{
    private readonly Dictionary<PictureControl, uint> values = new();
    internal List<(PictureControl Control, uint Value)> Writes { get; } = new();
    internal List<PictureControl> Reads { get; } = new();
    internal uint Max { get; set; } = 100;
    internal bool Fail { get; set; }
    internal int Skip { get; set; }
    internal uint this[PictureControl control] { get => values[control]; set => values[control] = value; }
    internal void Remove(PictureControl control) => values.Remove(control);
    internal void Clear() => values.Clear();
    public BrightnessReading? Read(string gdiName, PictureControl control)
    {
        Reads.Add(control);
        if (Skip > 0) { Skip--; return null; }
        return values.TryGetValue(control, out var value) ? new BrightnessReading(value, Max) : null;
    }
    public bool Write(string gdiName, PictureControl control, uint value)
    {
        if (Fail || !values.ContainsKey(control)) return false;
        values[control] = value; Writes.Add((control, value));
        return true;
    }
    public BrightnessReading? Read(string gdiName) => Read(gdiName, PictureControl.Brightness);
    public bool Write(string gdiName, uint value) => Write(gdiName, PictureControl.Brightness, value);
}

internal sealed class FakeBrightness : IBrightnessDevice, IEnumerable<KeyValuePair<string, uint>>
{
    private readonly Dictionary<string, uint> values = new();
    internal List<(string Monitor, uint Value)> Writes { get; } = new();
    internal uint this[string monitor] { get => values[monitor]; set => values[monitor] = value; }
    internal void Remove(string monitor) => values.Remove(monitor);
    public BrightnessReading? Read(string gdiName) => values.TryGetValue(gdiName, out var value) ? new BrightnessReading(value, 100) : null;
    public bool Write(string gdiName, uint value)
    {
        if (!values.ContainsKey(gdiName)) return false;
        values[gdiName] = value; Writes.Add((gdiName, value));
        return true;
    }
    public IEnumerator<KeyValuePair<string, uint>> GetEnumerator() => values.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
