using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TelaPortatil;

internal static class IntegrationChecks
{
    internal static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        CheckWatchdog();
        CheckWindowCloseRequest();
        var app = new App { SkipStartup = true }; app.InitializeComponent();
        var window = new MainWindow(app);
        var tabs = (TabControl)window.FindName("Sections");
        if (tabs.TabStripPlacement != Dock.Left || tabs.Items.Count != 2 || ((TabItem)tabs.Items[1]).Content is not ControleTelas.DisplayPanel)
            throw new Exception("O controle de telas precisa estar na mesma janela.");
        if (window.FindName("ScreenMapCanvas") is not Canvas mapCanvas || window.FindName("WindowList") is not ItemsControl ||
            window.FindName("DragGhost") is not Border || window.FindName("AltTabToggle") is not CheckBox)
            throw new Exception("A interface de arrastar e soltar janelas não foi encontrada.");
        var interop = new WindowInteropHelper(window);
        nint panelHandle = interop.EnsureHandle();
        window.Close();
        if (window.IsVisible || interop.Handle != panelHandle || !Native.IsWindow(panelHandle))
            throw new Exception("Fechar deve ocultar a janela e manter o painel disponível na bandeja.");
        window.RefreshDisplays();
        window.RefreshWindows();
        var activeDisplays = Desktop.Displays();
        if (Desktop.Windows(activeDisplays).Count == 0 && activeDisplays.Count > 0)
        {
            static uint FindPid(string name)
            {
                var procs = Process.GetProcessesByName(name);
                uint pid = procs.Length > 0 ? (uint)procs[0].Id : 0;
                foreach (var p in procs) p.Dispose();
                return pid;
            }

            var portable = activeDisplays[0];
            var secondary = activeDisplays.Skip(1).FirstOrDefault() ?? portable;
            window.LoadPreviewForTest(activeDisplays, portable, new[]
            {
                new DesktopWindow(0, FindPid("msedge"), "navegando", "msedge", false, secondary.Id),
                new DesktopWindow(0, FindPid("claude"), "Claude", "claude", false, secondary.Id),
                new DesktopWindow(0, FindPid("explorer"), "tela-portatil – Explorador de Arquivos", "explorer", false, secondary.Id),
                new DesktopWindow(0, FindPid("Antigravity"), "Antigravity", "Antigravity", true, secondary.Id)
            });
        }
        var panel = (ControleTelas.DisplayPanel)((TabItem)tabs.Items[1]).Content;
        if (app.Windows.Count != 1) throw new Exception("A integração criou uma segunda janela.");
        using var menu = new System.Windows.Forms.ContextMenuStrip();
        window.PopulateTray(menu);
        if (!menu.Items.Cast<System.Windows.Forms.ToolStripItem>().Any(i => i.Text == "Sair"))
            throw new Exception("Menu compartilhado sem encerramento.");
        var view = (FrameworkElement)window.Content; window.Content = null;
        var root = new Border { Background = (Brush)app.FindResource("Page"), Child = view };
        const int panelWidth = 1000;
        const int clientHeight = 620;
        var panelSize = new Size(panelWidth, clientHeight);
        using var source = new HwndSource(new HwndSourceParameters("Unified app visual check")
        { Width = panelWidth, Height = clientHeight, WindowStyle = unchecked((int)0x80000000) });
        source.RootVisual = root;
        TextElement.SetForeground(root, (Brush)app.FindResource("Text"));
        TextElement.SetFontFamily(root, new FontFamily("Segoe UI"));
        foreach (var section in new[] { 0, 1 })
        {
            window.SelectSection(section == 1);
            root.Measure(panelSize); root.Arrange(new Rect(panelSize)); root.UpdateLayout();
            if (section == 0)
            {
                root.UpdateLayout();
                if (mapCanvas.Children.Count == 0) throw new Exception("O mapa de telas não renderizou os monitores.");
            }
            if (tabs.SelectedIndex != section || !((FrameworkElement)((TabItem)tabs.Items[section]).Content).IsVisible)
                throw new Exception("A aba selecionada não está visível.");
            var bitmap = new RenderTargetBitmap(panelWidth, clientHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(folder, section == 0 ? "tela-portatil.png" : "controle-telas.png")); encoder.Save(output);
        }
        var settingsHost = (ContentControl)panel.FindName("SettingsHost");
        if (settingsHost.Content is not ControleTelas.DisplaySettingsView editor || app.Windows.Count != 1)
            throw new Exception("Os ajustes precisam aparecer na mesma página da lista de telas.");
        if (panel.FindName("SettingsButton") is not null || editor.FindName("BackButton") is not null)
            throw new Exception("A página única não deve ter navegação entre lista e ajustes.");
        if (!((FrameworkElement)panel.FindName("MonitorList")).IsVisible || !editor.IsVisible || !panel.CanExit)
            throw new Exception("Lista e ajustes precisam estar visíveis juntos sem bloquear o encerramento.");
        // "Ajustar" in a monitor row selects that monitor in the editor below instead of navigating.
        var picker = (ComboBox)editor.FindName("MonitorPicker");
        var rowButtons = ((Panel)panel.FindName("MonitorList")).Children.OfType<Border>()
            .Select(row => ((Grid)row.Child).Children.OfType<Button>().Single()).Where(button => button.IsEnabled).ToArray();
        var picked = new HashSet<object>();
        foreach (var button in rowButtons)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            picked.Add(picker.SelectedItem);
        }
        if (picked.Count != rowButtons.Length || picked.Count != picker.Items.Count)
            throw new Exception("Ajustar na linha não selecionou a tela correspondente no editor.");
        foreach (var size in new[] { new Size(1000, 1500), new Size(820, 1600) })
        {
            root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(folder, $"controle-telas-pagina-{size.Width}.png")); encoder.Save(output);
        }

        var switcher = new AltTabWindow(app);
        var displays = Desktop.Displays();
        var previewWindows = new List<DesktopWindow>();
        for (int i = 0; i < displays.Count; i++)
        {
            previewWindows.Add(new DesktopWindow(100 + i * 3, 1000, $"Janela principal {i + 1}", "chrome", false, displays[i].Id));
            previewWindows.Add(new DesktopWindow(101 + i * 3, 1001, $"Editor {i + 1}", "Code", false, displays[i].Id));
        }
        var desktopA = new VirtualDesktopInfo(Guid.NewGuid(), 1, "Área de trabalho 1", true);
        var desktopB = new VirtualDesktopInfo(Guid.NewGuid(), 2, "Estudos", false);
        var otherDesktopWindows = new[]
        {
            new DesktopWindow(900, 2000, "Leitura", "msedge", false, displays[0].Id, DesktopId: desktopB.Id),
            new DesktopWindow(901, 2001, "Anotações", "notepad", false, displays[^1].Id, DesktopId: desktopB.Id)
        };
        switcher.LoadPreviewForTest(displays, previewWindows, SwitcherMode.Screens, [desktopA, desktopB], otherDesktopWindows);
        var switcherContent = (FrameworkElement)switcher.Content;
        switcher.Content = null;
        var switcherRoot = new Border { Background = (Brush)app.FindResource("Page"), Child = switcherContent };
        var topHost = (Panel)switcher.FindName("TopRowHost");
        var screenCanvas = (Canvas)switcher.FindName("ScreensCanvas");
        var desktopsHost = (StackPanel)switcher.FindName("DesktopsHost");
        var inputRoot = (Grid)switcher.FindName("SwitcherRoot");
        void SaveSwitcher(string name)
        {
            var bitmap = new RenderTargetBitmap(1440, 900, 96, 96, PixelFormats.Pbgra32); bitmap.Render(switcherRoot);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(folder, name)); encoder.Save(output);
        }
        using (var altSource = new HwndSource(new HwndSourceParameters("AltTab preview") { Width = 1440, Height = 900, WindowStyle = unchecked((int)0x80000000) }))
        {
            altSource.RootVisual = switcherRoot;
            TextElement.SetForeground(switcherRoot, (Brush)app.FindResource("Text"));
            TextElement.SetFontFamily(switcherRoot, new FontFamily("Segoe UI"));
            void Layout() { switcherRoot.Measure(new Size(1440, 900)); switcherRoot.Arrange(new Rect(0, 0, 1440, 900)); switcherRoot.UpdateLayout(); switcherRoot.UpdateLayout(); }
            Layout();

            // Win+Tab: the screen map and the desktops; no recent strip, so each window has exactly one card.
            if (((Border)switcher.FindName("RecentSection")).Visibility != Visibility.Collapsed || topHost.Children.Count != 0 ||
                ((Border)switcher.FindName("DesktopsSection")).Visibility != Visibility.Visible)
                throw new Exception("O Win+Tab deveria mostrar o mapa de telas e as áreas de trabalho, sem a faixa de recentes.");
            if (desktopsHost.Children.Count != 3 || !FindVisibleText(desktopsHost, "Estudos") || !FindVisibleText(desktopsHost, "Nova área de trabalho"))
                throw new Exception("A faixa de áreas de trabalho deveria ter as duas áreas e o cartão de nova área.");
            var firstWin = previewWindows[0];
            var mapMatches = FindBordersWithDataContext(screenCanvas, firstWin).ToArray();
            if (mapMatches.Length != 1) throw new Exception("A janela não apareceu uma vez no mapa de telas.");
            var card = mapMatches[0];
            if (card.Child is not StackPanel content || content.Children[0] is not Grid header)
                throw new Exception("O cabeçalho da miniatura não apareceu.");
            var button = header.Children.OfType<TouchButton>().SingleOrDefault(control =>
                AutomationProperties.GetName(control) == $"Fechar {firstWin.Title}");
            if (button == null || button.Template.FindName("Surface", button) is not Border { Child: ContentPresenter presenter } surface ||
                VisualTreeHelper.GetChildrenCount(presenter) != 1 ||
                VisualTreeHelper.GetChild(presenter, 0) is not System.Windows.Shapes.Path glyph)
                throw new Exception("O botão de fechar da janela não apareceu na miniatura.");
            var icon = header.Children.OfType<Image>().Single();
            icon.Source = new DrawingImage(new GeometryDrawing(Brushes.LightSkyBlue, null, new EllipseGeometry(new Point(8, 8), 7, 7)));
            icon.Visibility = Visibility.Visible;
            header.UpdateLayout();
            var cardCenter = card.TranslatePoint(new Point(card.ActualWidth / 2, card.ActualHeight / 2), inputRoot);
            if (switcher.WindowAtSwitcherPoint(cardCenter) != firstWin)
                throw new Exception("A posição do cursor não identificou a janela no mapa.");
            TouchInput.SetIsPressed(button, true);
            if (surface.Background is not SolidColorBrush red || red.Color.R <= red.Color.G || red.Color.R <= red.Color.B)
                throw new Exception("O botão de fechar não usou a cor de ação destrutiva.");
            TouchInput.SetIsPressed(button, false);
            foreach (var element in header.Children.OfType<FrameworkElement>().Where(element => element.IsVisible).Append(glyph))
            {
                double center = element.TranslatePoint(new Point(0, element.ActualHeight / 2), header).Y;
                if (element.ActualHeight <= 0 || Math.Abs(center - header.ActualHeight / 2) > 1)
                    throw new Exception("Os itens do cabeçalho da miniatura não estão centralizados.");
            }
            card.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
            if (card.BorderThickness.Left < 2.0) throw new Exception("O hover no mapa de telas não destacou o card.");
            card.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
            SaveSwitcher("win-tab.png");

            // A dragged card resting on another desktop shows that desktop's windows in the map; back to the current one after.
            switcher.ViewDesktop(desktopB.Id);
            Layout();
            var viewed = otherDesktopWindows.SelectMany(window => FindBordersWithDataContext(screenCanvas, window)).ToArray();
            if (switcher.ViewedDesktop != desktopB.Id || viewed.Length != otherDesktopWindows.Length ||
                FindBordersWithDataContext(screenCanvas, firstWin).Any() || ((System.Windows.Documents.Run)switcher.FindName("ScreensTitleRun")).Text != "Telas · Estudos")
                throw new Exception("Ao mostrar outra área de trabalho, o mapa deveria trocar para as janelas dela.");
            SaveSwitcher("win-tab-outra-area.png");
            switcher.ViewDesktop(desktopA.Id);
            Layout();
            if (switcher.ViewedDesktop != null || FindBordersWithDataContext(screenCanvas, firstWin).Count() != 1)
                throw new Exception("Voltar para a área atual deveria mostrar as janelas dela de novo.");

            // Alt+Tab: only the recent apps, in the middle, even with several screens.
            switcher.LoadPreviewForTest(displays, previewWindows, SwitcherMode.Recent);
            Layout();
            var recent = (Border)switcher.FindName("RecentSection");
            var recentCenter = recent.TranslatePoint(new Point(recent.ActualWidth / 2, recent.ActualHeight / 2), switcherRoot);
            if (screenCanvas.Children.Count != 0 || topHost.Children.Count != previewWindows.Count ||
                ((Border)switcher.FindName("ScreensSectionBorder")).Visibility != Visibility.Collapsed ||
                ((Border)switcher.FindName("DesktopsSection")).Visibility != Visibility.Collapsed ||
                Math.Abs(recentCenter.X - 720) > 1.5 || Math.Abs(recentCenter.Y - 450) > 1.5)
                throw new Exception("O Alt+Tab deveria mostrar só os aplicativos recentes, no meio da tela.");
            var topFirst = topHost.Children.OfType<Border>().First();
            var topCenter = topFirst.TranslatePoint(new Point(topFirst.ActualWidth / 2, topFirst.ActualHeight / 2), inputRoot);
            if (switcher.WindowAtSwitcherPoint(topCenter) != previewWindows[0])
                throw new Exception("A posição do cursor não identificou a janela na faixa de recentes.");
            // Passing the mouse over a card only highlights it; the selection changes on click.
            nint selectedBeforeHover = switcher.SelectedHandleForTest;
            if (selectedBeforeHover == previewWindows[0].Handle)
                throw new Exception("O teste de hover precisa de um card que não esteja selecionado.");
            topFirst.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
            topFirst.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent });
            if (switcher.SelectedHandleForTest != selectedBeforeHover)
                throw new Exception("Passar o mouse sobre um card do Alt+Tab não deveria mudar a seleção.");
            if (topFirst.BorderThickness.Left < 2.0) throw new Exception("O hover na faixa de recentes não destacou o card.");
            topFirst.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
            SaveSwitcher("alt-tab.png");
        }

        // Reopening reuses card visuals: same windows keep their cards, a renamed window gets its title updated in
        // place, and a closed window's card is gone.
        Border[] AllCards() => topHost.Children.OfType<Border>().ToArray();
        var firstCards = AllCards();
        switcher.LoadPreviewForTest(displays, previewWindows);
        var reopenedCards = AllCards();
        if (reopenedCards.Length != firstCards.Length || !reopenedCards.All(firstCards.Contains))
            throw new Exception("Reabrir o Alt+Tab com as mesmas janelas recriou os cards.");
        var renamed = previewWindows[0] with { Title = previewWindows[0].Title + " (2)" };
        var closed = previewWindows[^1];
        switcher.LoadPreviewForTest(displays, previewWindows.Skip(1).SkipLast(1).Prepend(renamed).ToList());
        var changedCards = AllCards();
        var renamedCards = changedCards.Where(card => Equals(card.DataContext, renamed)).ToArray();
        bool renamedHeadersUpdated = renamedCards.Length == 1 && renamedCards.All(card =>
            card.Child is StackPanel stack && stack.Children[0] is Grid header &&
            header.Children.OfType<TextBlock>().Any(text => text.Text == renamed.Title) &&
            header.Children.OfType<TouchButton>().Any(button => AutomationProperties.GetName(button) == $"Fechar {renamed.Title}"));
        if (!renamedHeadersUpdated || !renamedCards.All(firstCards.Contains) ||
            changedCards.Any(card => card.DataContext is DesktopWindow w && w.Handle == closed.Handle) ||
            !changedCards.All(firstCards.Contains) ||
            topHost.Children.Count != previewWindows.Count - 1)
            throw new Exception("O cache de cards do Alt+Tab não reaproveitou título alterado ou não removeu janela fechada.");
        CheckSingleScreenSwitcher(switcher, switcherRoot, folder);
        switcher.Close();

        panel.Dispose(); app.Shutdown();
        Console.WriteLine("OK: duas abas; lista e ajustes de telas na mesma página; prévias em dois tamanhos.");
        return 0;
    }

    /// <summary>
    /// With one screen the switcher shows only the recent apps, centered, without the screen map, the move bar or
    /// the "T1" tags; connecting a second screen brings the full layout back. Uses synthetic displays so the result does
    /// not depend on how many monitors the test machine has.
    /// </summary>
    private static void CheckSingleScreenSwitcher(AltTabWindow switcher, Border switcherRoot, string folder)
    {
        var only = new DisplayInfo(1, "unica", @"\\.\DISPLAY91", "Tela única", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), true, 1);
        var other = new DisplayInfo(2, "outra", @"\\.\DISPLAY92", "Outra tela", new(1920, 0, 1920, 1080), new(1920, 0, 1920, 1040), false, 1);
        var windows = Enumerable.Range(0, 5)
            .Select(i => new DesktopWindow(700 + i, 3000, $"Aplicativo {i + 1}", "chrome", false, only.Id)).ToList();

        var screens = (Border)switcher.FindName("ScreensSectionBorder");
        var moveBar = (Border)switcher.FindName("QuickMoveSection");
        var recent = (Border)switcher.FindName("RecentSection");
        var canvas = (Canvas)switcher.FindName("ScreensCanvas");
        var topHost = (Panel)switcher.FindName("TopRowHost");
        var hint = (TextBlock)switcher.FindName("HintText");
        var inputRoot = (Grid)switcher.FindName("SwitcherRoot");
        const int width = 1440, height = 900;

        using var source = new HwndSource(new HwndSourceParameters("AltTab uma tela") { Width = width, Height = height, WindowStyle = unchecked((int)0x80000000) });
        source.RootVisual = switcherRoot;
        void Layout()
        {
            switcherRoot.Measure(new Size(width, height)); switcherRoot.Arrange(new Rect(0, 0, width, height)); switcherRoot.UpdateLayout();
            switcherRoot.UpdateLayout(); // the header's SizeChanged adjusts the centering margin in a second pass
        }

        switcher.LoadPreviewForTest([only], windows);
        Layout();
        if (!switcher.SingleScreen || screens.Visibility != Visibility.Collapsed || moveBar.Visibility != Visibility.Collapsed)
            throw new Exception("Com uma tela, o mapa de telas e a barra de mover deveriam sumir.");
        if (canvas.Children.Count != 0 || topHost.Children.Count != windows.Count)
            throw new Exception("Com uma tela, só a faixa de aplicativos recentes deveria ter cards.");
        var center = recent.TranslatePoint(new Point(recent.ActualWidth / 2, recent.ActualHeight / 2), switcherRoot);
        if (Math.Abs(center.X - width / 2.0) > 1.5 || Math.Abs(center.Y - height / 2.0) > 1.5)
            throw new Exception($"Os aplicativos recentes não ficaram no meio da tela (centro em {center.X:F1}, {center.Y:F1}).");
        if (recent.ActualWidth >= width - 64 - 1)
            throw new Exception("Com poucas janelas, a faixa de recentes deveria encolher para o conteúdo.");
        if (FindVisibleText(topHost, "T1"))
            throw new Exception("Com uma tela, os cards não deveriam mostrar a etiqueta T1.");
        if (hint.Text.Contains("1–9") || hint.Text.Contains("arraste") || ((TextBlock)switcher.FindName("SwitcherTitle")).Text.Contains("mover"))
            throw new Exception("Com uma tela, a dica não deveria oferecer mover janelas.");
        var firstCard = topHost.Children.OfType<Border>().First();
        var cardCenter = firstCard.TranslatePoint(new Point(firstCard.ActualWidth / 2, firstCard.ActualHeight / 2), inputRoot);
        if (switcher.WindowAtSwitcherPoint(cardCenter) != windows[0])
            throw new Exception("O card centralizado não identificou a janela sob o cursor.");
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(switcherRoot);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(Path.Combine(folder, "alt-tab-uma-tela.png"))) encoder.Save(output);

        // Two screens: Alt+Tab is still only the recent apps (now tagged with their screen); the map is Win+Tab's.
        switcher.LoadPreviewForTest([only, other], windows);
        Layout();
        if (switcher.SingleScreen || screens.Visibility != Visibility.Collapsed || canvas.Children.Count != 0 || !FindVisibleText(topHost, "T1"))
            throw new Exception("Com duas telas, o Alt+Tab deveria continuar só com os recentes, marcando a tela de cada um.");
        switcher.LoadPreviewForTest([only, other], windows, SwitcherMode.Screens, [new VirtualDesktopInfo(Guid.NewGuid(), 1, "Área de trabalho 1", true)]);
        Layout();
        if (screens.Visibility != Visibility.Visible || moveBar.Visibility != Visibility.Visible || recent.Visibility != Visibility.Collapsed ||
            canvas.Children.Count != 2 || topHost.Children.Count != 0)
            throw new Exception("Com duas telas, o Win+Tab deveria mostrar o mapa e a barra de mover.");
        // The second screen has no windows: its box must still get the map's size instead of shrinking to its header
        // and landing on top of the first one.
        var boxes = canvas.Children.OfType<Border>()
            .Select(box => new Rect(Canvas.GetLeft(box), Canvas.GetTop(box), box.ActualWidth, box.ActualHeight)).ToArray();
        var expected = ScreenMapLayout.Compute([only, other], canvas.ActualWidth, canvas.ActualHeight, 200, 130, 10, 2, orderFallbackByPosition: true);
        bool sized = boxes.Length == expected.Count && boxes.Zip(expected).All(pair =>
            Math.Abs(pair.First.Width - pair.Second.Width) < 0.5 && Math.Abs(pair.First.Height - pair.Second.Height) < 0.5 &&
            Math.Abs(pair.First.X - pair.Second.X) < 0.5 && Math.Abs(pair.First.Y - pair.Second.Y) < 0.5);
        var overlap = Rect.Intersect(boxes[0], boxes[1]);
        if (!sized || (!overlap.IsEmpty && overlap.Width > 0.5 && overlap.Height > 0.5))
            throw new Exception($"As caixas do mapa não ficaram do tamanho calculado ou se sobrepõem: {string.Join(" | ", boxes)}");
        var mapBitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); mapBitmap.Render(switcherRoot);
        var mapEncoder = new PngBitmapEncoder(); mapEncoder.Frames.Add(BitmapFrame.Create(mapBitmap));
        using (var output = File.Create(Path.Combine(folder, "win-tab-tela-vazia.png"))) mapEncoder.Save(output);
        Console.WriteLine("OK: Alt+Tab só com os recentes no meio (uma ou duas telas); Win+Tab com mapa, áreas de trabalho e tela vazia do tamanho certo.");
        source.RootVisual = null;
    }

    private static bool FindVisibleText(DependencyObject root, string text)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock block && block.Text == text && block.IsVisible) return true;
            if (FindVisibleText(child, text)) return true;
        }
        return false;
    }

    private static IEnumerable<Border> FindBordersWithDataContext(DependencyObject root, object dataContext)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Border border && Equals(border.ReadLocalValue(FrameworkElement.DataContextProperty), dataContext))
                yield return border;
            foreach (var match in FindBordersWithDataContext(child, dataContext))
                yield return match;
        }
    }

    private static void CheckWindowCloseRequest()
    {
        using var target = new HwndSource(new HwndSourceParameters("Janela de teste do Alt+Tab")
        {
            PositionX = -32000, PositionY = -32000, Width = 1, Height = 1,
            WindowStyle = unchecked((int)0x90000000), // WS_POPUP | WS_VISIBLE
            ExtendedWindowStyle = 0x08000080 // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
        });
        nint handle = target.Handle;
        var window = new DesktopWindow(handle, (uint)Environment.ProcessId, "Janela de teste do Alt+Tab", "Teste", false, CanMove: false);
        int requests = 0;
        target.AddHook((nint hwnd, int message, nint wParam, nint lParam, ref bool handled) =>
        {
            if (message == 0x0010) handled = ++requests == 1;
            return 0;
        });

        if (RequestClose() || !Native.IsWindowVisible(handle) || requests != 1)
            throw new Exception("Cancelar o fechamento deve manter a janela disponível.");
        if (!RequestClose() || Native.IsWindowVisible(handle) || requests != 2)
            throw new Exception("Aceitar o fechamento deve remover a janela.");
        Console.WriteLine("OK: pedido de fechamento respeita o cancelamento da janela.");

        bool RequestClose()
        {
            var frame = new DispatcherFrame();
            var dispatcher = Dispatcher.CurrentDispatcher;
            var pending = Desktop.RequestCloseAsync(window, handle, CancellationToken.None);
            _ = pending.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            return pending.GetAwaiter().GetResult();
        }
    }

    private static void CheckWatchdog()
    {
        var prefix = @"Local\TelaPortatil.Integration." + Guid.NewGuid().ToString("N");
        var file = Path.Combine(AppContext.BaseDirectory, "integration-watchdog.json");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + ".ready");
        // Pre-confirmed before launch: this test must never change the real display configuration.
        using var keep = new EventWaitHandle(true, EventResetMode.ManualReset, prefix + ".keep");
        using var revert = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + ".revert");
        using var done = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + ".done");
        using var applied = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + ".applied");
        using var gate = new Mutex(false, prefix + ".gate");
        File.WriteAllText(file, JsonSerializer.Serialize(new { Version = 1, Paths = Convert.ToBase64String(new byte[72]), Modes = "", Identities = new Dictionary<string, string>() }));
        try
        {
            var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { typeof(App).Assembly.Location, "--watchdog", file, prefix }) info.ArgumentList.Add(arg);
            using var child = Process.Start(info)!;
            if (!child.WaitForExit(15000)) { child.Kill(); throw new Exception("O watchdog não encerrou."); }
            if (child.ExitCode != 0 || !ready.WaitOne(0) || !done.WaitOne(0) || File.Exists(file) || File.Exists(file + ".error"))
                throw new Exception("O executável unificado não executou o watchdog corretamente.");
            Console.WriteLine("OK: watchdog do app unificado confirmou e encerrou sem alterar monitores.");
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }
}
