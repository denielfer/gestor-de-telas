using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using TelaPortatil;

internal static class DragDropChecks
{
    public static void Run(Action<string, bool> check)
    {
        CheckScreenMapLayout(check);
        CheckInteractiveDragDrop(check);
        CheckDesktopDisplayAssociation(check);
    }

    private static void CheckScreenMapLayout(Action<string, bool> check)
    {
        check("mapa vazio sem telas", ScreenMapLayout.Compute(Array.Empty<DisplayInfo>(), 800, 140).Count == 0);
        check("formatação de contagem de janelas",
            ScreenMapLayout.FormatWindowCount(0) == "Sem janelas" &&
            ScreenMapLayout.FormatWindowCount(1) == "1 janela" &&
            ScreenMapLayout.FormatWindowCount(4) == "4 janelas");

        var d1 = new DisplayInfo(1, "d1", @"\\.\DISPLAY1", "Monitor A", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), true, 1.0);
        var d2 = new DisplayInfo(2, "d2", @"\\.\DISPLAY2", "Monitor B", new(0, -1080, 1920, 1080), new(0, -1080, 1920, 1040), false, 1.0);
        var d3 = new DisplayInfo(3, "d3", @"\\.\DISPLAY3", "Monitor C", new(1920, 0, 1920, 1080), new(1920, 0, 1920, 1040), false, 1.5);

        var single = ScreenMapLayout.Compute(new[] { d1 }, 900, 140);
        check("tela única centralizada proporcionalmente",
            single.Count == 1 && single[0].Number == 1 &&
            single[0].X > 200 && single[0].X + single[0].Width < 700 &&
            single[0].Height >= ScreenMapLayout.MinTileHeight);

        var multi = ScreenMapLayout.Compute(new[] { d1, d2, d3 }, 400, 360);
        check("três telas preservam posições relativas e tamanho tocável",
            multi.Count == 3 &&
            multi[1].Y + multi[1].Height <= multi[0].Y && // d2 above d1
            multi[2].X >= multi[0].X + multi[0].Width && // d3 right of d1
            multi.All(t => t.Width >= ScreenMapLayout.MinTileWidth && t.Height >= ScreenMapLayout.MinTileHeight));

        var hit2 = ScreenMapLayout.HitTest(multi, multi[1].X + multi[1].Width / 2, multi[1].Y + multi[1].Height / 2);
        var hitMiss = ScreenMapLayout.HitTest(multi, 2, 2);
        check("hit test identifica tela correta e ignora área vazia", hit2?.Display.Id == "d2" && hitMiss == null);

        var tall1 = new DisplayInfo(10, "t1", "D1", "M1", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), true, 1);
        var tall2 = new DisplayInfo(11, "t2", "D2", "M2", new(0, 1080, 1920, 1080), new(0, 1080, 1920, 1040), false, 1);
        var tall3 = new DisplayInfo(12, "t3", "D3", "M3", new(0, 2160, 1920, 1080), new(0, 2160, 1920, 1040), false, 1);
        var tall4 = new DisplayInfo(13, "t4", "D4", "M4", new(0, 3240, 1920, 1080), new(0, 3240, 1920, 1040), false, 1);
        var fallbackRow = ScreenMapLayout.Compute(new[] { tall1, tall2, tall3, tall4 }, 800, 140);
        check("empilhamento extremo em área larga usa faixa horizontal legível",
            fallbackRow.Count == 4 &&
            fallbackRow[0].Y == fallbackRow[1].Y &&
            fallbackRow[1].X > fallbackRow[0].X &&
            fallbackRow.All(t => t.Width >= ScreenMapLayout.MinTileWidth && t.Height >= ScreenMapLayout.MinTileHeight));

        var wide1 = new DisplayInfo(20, "w1", "D1", "W1", new(0, 0, 2560, 1440), new(0, 0, 2560, 1400), true, 1);
        var wide2 = new DisplayInfo(21, "w2", "D2", "W2", new(2560, 0, 2560, 1440), new(2560, 0, 2560, 1400), false, 1);
        var wide3 = new DisplayInfo(22, "w3", "D3", "W3", new(5120, 0, 2560, 1440), new(5120, 0, 2560, 1400), false, 1);
        var wide4 = new DisplayInfo(23, "w4", "D4", "W4", new(7680, 0, 2560, 1440), new(7680, 0, 2560, 1400), false, 1);
        var fallbackCol = ScreenMapLayout.Compute(new[] { wide1, wide2, wide3, wide4 }, 400, 360);
        check("fila ultra-larga em painel lateral usa coluna empilhada tocável",
            fallbackCol.Count == 4 &&
            fallbackCol[0].X == fallbackCol[1].X &&
            fallbackCol[1].Y > fallbackCol[0].Y &&
            fallbackCol.All(t => t.Width >= ScreenMapLayout.MinTileWidth && t.Height >= ScreenMapLayout.MinTileHeight));

        // Tela 21:9 ao lado de uma 4K, mapa no tamanho inicial da janela (~329x238 DIP): em escala real
        // o ultrawide ficaria com ~47 DIP de altura. Antes virava dois blocos iguais; agora mantém a proporção.
        var uw = new DisplayInfo(30, "uw", @"\\.\DISPLAY1", "Ultrawide", new(0, 0, 2560, 1080), new(0, 0, 2560, 1040), true, 1.0);
        var k4 = new DisplayInfo(31, "k4", @"\\.\DISPLAY2", "Display", new(2560, 0, 3840, 2160), new(2560, 0, 3840, 2120), false, 2.0);
        var small = ScreenMapLayout.Compute(new[] { uw, k4 }, 329, 238);
        check("mapa pequeno com ultrawide mantém fileira proporcional e tocável",
            small.Count == 2 &&
            small[0].Display.Id == "uw" && small[1].Display.Id == "k4" &&
            small[1].X >= small[0].X + small[0].Width &&                 // 4K à direita, como no Windows
            Math.Abs(small[0].Y - small[1].Y) < 0.5 &&                   // alinhadas pelo topo, como no Windows
            small[1].Width > small[0].Width && small[1].Height > small[0].Height + 20 &&
            small.All(t => t.Width >= ScreenMapLayout.MinTileWidth && t.Height >= ScreenMapLayout.MinTileHeight) &&
            small.All(t => t.X >= 0 && t.Y >= 0 && t.X + t.Width <= 329 && t.Y + t.Height <= 238));

        var reversed = ScreenMapLayout.Compute(new[] { k4, uw }, 329, 238);
        check("fileira proporcional devolve na ordem da lista, mas posiciona pela posição real",
            reversed.Count == 2 &&
            reversed[0].Display.Id == "k4" && reversed[0].Number == 1 &&
            reversed[1].Display.Id == "uw" && reversed[1].Number == 2 &&
            reversed[0].X >= reversed[1].X + reversed[1].Width);

        var roomy = ScreenMapLayout.Compute(new[] { uw, k4 }, 420, 300);
        check("com espaço suficiente o mapa continua em escala real",
            roomy.Count == 2 &&
            Math.Abs(roomy[1].Width / (roomy[0].Width + 6) - 1.5) < 0.05);

        var crowded = ScreenMapLayout.Compute(new[] { uw, k4, wide3, wide4 }, 180, 600);
        check("sem espaço para fileira proporcional cai na coluna e segue tocável",
            crowded.Count == 4 &&
            crowded.All(t => t.Width >= ScreenMapLayout.MinTileWidth && t.Height >= ScreenMapLayout.MinTileHeight) &&
            !HasOverlap(crowded));
    }

    private static bool HasOverlap(IReadOnlyList<ScreenTileLayout> tiles)
    {
        for (int i = 0; i < tiles.Count; i++)
            for (int j = i + 1; j < tiles.Count; j++)
            {
                var a = tiles[i];
                var b = tiles[j];
                if (a.X < b.X + b.Width && a.X + a.Width > b.X && a.Y < b.Y + b.Height && a.Y + a.Height > b.Y)
                    return true;
            }
        return false;
    }

    private static void CheckInteractiveDragDrop(Action<string, bool> check)
    {
        using var source = new HwndSource(new HwndSourceParameters("DragDrop checks")
        { Width = 900, Height = 560, WindowStyle = unchecked((int)0x80000000) });

        var d1 = new DisplayInfo(1, "d1", "D1", "Principal", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), true, 1);
        var d2 = new DisplayInfo(2, "d2", "D2", "Portatil", new(1920, 0, 1920, 1080), new(1920, 0, 1920, 1040), false, 1);
        var d3 = new DisplayInfo(3, "d3", "D3", "Lateral", new(3840, 0, 1920, 1080), new(3840, 0, 1920, 1040), false, 1);
        var displays = new[] { d1, d2, d3 };

        var host = new Grid { Width = 900, Height = 560 };
        var mainStack = new Grid();
        mainStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(160) });
        mainStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var mapCanvas = new Canvas { Width = 880, Height = 140, Margin = new Thickness(10) };
        Grid.SetRow(mapCanvas, 0);
        mainStack.Children.Add(mapCanvas);

        var scroller = new ScrollViewer { Width = 880, Height = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, PanningMode = PanningMode.VerticalOnly };
        var listPanel = new StackPanel();
        scroller.Content = listPanel;
        Grid.SetRow(scroller, 1);
        mainStack.Children.Add(scroller);

        var ghostTitle = new TextBlock();
        var ghostSubtitle = new TextBlock();
        var ghostTargetText = new TextBlock();
        var ghostTargetBadge = new Border { Child = ghostTargetText };
        var ghostTransform = new TranslateTransform();
        var ghost = new Border { Visibility = Visibility.Collapsed, RenderTransform = ghostTransform, Child = new StackPanel { Children = { ghostTitle, ghostSubtitle, ghostTargetBadge } } };
        var overlay = new Canvas { IsHitTestVisible = false, Children = { ghost } };

        host.Children.Add(mainStack);
        host.Children.Add(overlay);
        source.RootVisual = host;

        var map = new ScreenDropMap(mapCanvas);
        DisplayInfo? tappedTile = null;
        map.TileTapped += (d, _) => tappedTile = d;
        map.Update(displays, d2, new Dictionary<string, int> { ["d1"] = 2, ["d2"] = 1 });

        long clockMs = 1000;
        bool mouseDown = false;
        bool mouseCaptured = false;
        Point mousePoint = default;
        var drops = new List<(DesktopWindow Window, DisplayInfo Display)>();
        bool dragActive = false;

        var controller = new WindowDragDropController(
            host,
            scroller,
            pt => map.HitTest(host.TranslatePoint(pt, mapCanvas)),
            map.SetHovered,
            active => dragActive = active,
            (obj, display) => { if (obj is DesktopWindow w) drops.Add((w, display)); },
            ghost,
            ghostTransform,
            ghostTitle,
            ghostSubtitle,
            ghostTargetBadge,
            ghostTargetText,
            d => d.Name,
            () => clockMs,
            () => mouseDown,
            _ => mousePoint,
            () => mouseCaptured = true,
            () => mouseCaptured = false);

        var win = new DesktopWindow(101, 202, "Navegador", "chrome", false, "d1");
        var handle = new Border { Width = 40, Height = 50, Background = Brushes.Gray };
        var bringButton = new TouchButton { Content = "Trazer", Width = 90, Height = 44 };
        int bringClicks = 0;
        bringButton.Click += (_, _) => bringClicks++;

        var cardRow = new StackPanel { Orientation = Orientation.Horizontal };
        cardRow.Children.Add(handle);
        cardRow.Children.Add(new TextBlock { Text = "Navegador", Width = 300, Height = 44 });
        cardRow.Children.Add(bringButton);
        var card = new Border { Width = 840, Height = 64, Background = Brushes.DarkSlateGray, Child = cardRow, DataContext = win };
        listPanel.Children.Add(card);
        listPanel.Children.Add(new Border { Height = 600 });

        controller.AttachItem(card, handle, () => card.DataContext, () => (win.Title, win.AppName));
        Layout(host);

        Point TileCenterInHost(int index)
        {
            var layout = map.CurrentLayouts[index];
            return mapCanvas.TranslatePoint(new Point(layout.X + layout.Width / 2, layout.Y + layout.Height / 2), host);
        }

        // 1. Tap on screen tile reports tile tapped
        var tile2Center = TileCenterInHost(1);
        using (var finger = new TouchInputChecks.Finger(201, source, host))
        {
            var tileElement = mapCanvas.Children.OfType<Border>().ElementAt(1);
            finger.Send(tileElement, UIElement.PreviewTouchDownEvent, new Point(20, 20));
            finger.Send(tileElement, UIElement.PreviewTouchUpEvent, new Point(20, 20));
            check("toque direto em tela do mapa notifica seleção informativa", tappedTile?.Id == "d2");
        }

        // 2. Mouse click on card without exceeding threshold does not drag
        mouseDown = true;
        mousePoint = new Point(200, 190);
        card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        mousePoint = new Point(203, 192);
        host.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.PreviewMouseMoveEvent });
        mouseDown = false;
        host.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
        check("clique simples no card sem arrastar não inicia drag", !controller.IsDragging && drops.Count == 0 && !mouseCaptured);

        // 3. Mouse click on Trazer button invokes Click and does not drag
        mouseDown = true;
        mousePoint = bringButton.TranslatePoint(new Point(20, 20), host);
        bringButton.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        mousePoint = TileCenterInHost(1);
        host.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.PreviewMouseMoveEvent });
        check("botão Trazer dentro do card não dispara drag", !controller.IsDragging && !mouseCaptured);
        mouseDown = false;
        bringButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check("botão Trazer continua clicável normalmente", bringClicks == 1);

        // 4. Mouse drag from card body onto screen 2 drops on screen 2
        mouseDown = true;
        mousePoint = new Point(200, 190);
        card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        mousePoint = TileCenterInHost(1);
        host.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.PreviewMouseMoveEvent });
        check("arrasto com mouse exibe prévia flutuante sobre tela 2",
            controller.IsDragging && dragActive && ghost.Visibility == Visibility.Visible &&
            ghostTargetText.Text.Contains("Portatil") && card.Opacity < 1);
        mouseDown = false;
        host.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
        check("soltar com mouse move aplicativo para tela alvo e restaura card",
            drops.Count == 1 && drops[0] == (win, d2) && !controller.IsDragging && !dragActive &&
            ghost.Visibility == Visibility.Collapsed && card.Opacity == 1);

        // 5. Touch drag from DragHandle drops immediately onto screen 3 without scrolling
        using (var finger = new TouchInputChecks.Finger(202, source, host))
        {
            finger.Send(handle, UIElement.PreviewTouchDownEvent, new Point(20, 20));
            check("toque na alça inicia arrasto imediatamente e captura dedo", controller.IsDragging && finger.Captured == host);
            var target3 = TileCenterInHost(2);
            finger.Send(host, UIElement.PreviewTouchMoveEvent, target3);
            check("arrasto por toque acompanha alvo tela 3", ghostTargetText.Text.Contains("Lateral"));
            using (var second = new TouchInputChecks.Finger(203, source, host))
            {
                second.Send(host, UIElement.PreviewTouchDownEvent, new Point(50, 50));
                second.Send(host, UIElement.PreviewTouchUpEvent, new Point(50, 50));
                check("segundo dedo não interrompe arrasto ativo", controller.IsDragging && drops.Count == 1);
            }
            finger.Send(host, UIElement.PreviewTouchUpEvent, target3);
            check("soltar dedo na tela 3 move aplicativo para tela 3",
                drops.Count == 2 && drops[1] == (win, d3) && !controller.IsDragging && finger.Captured == null && scroller.VerticalOffset == 0);
        }

        // 6. Touch swipe on card body scrolls list instead of dragging
        using (var finger = new TouchInputChecks.Finger(204, source, host))
        {
            finger.Send(card, UIElement.PreviewTouchDownEvent, new Point(150, 30));
            finger.Send(card, UIElement.PreviewTouchMoveEvent, new Point(150, 5));
            clockMs += WindowDragDropController.HoldDelayMs;
            controller.Tick();
            check("movimento imediato sobre o corpo do card cancela hold e não arrasta", !controller.IsDragging);
            finger.Send(card, UIElement.PreviewTouchUpEvent, new Point(150, 5));
        }

        // 7. Touch press-and-hold on card body starts drag and can cancel outside tiles
        using (var finger = new TouchInputChecks.Finger(205, source, host))
        {
            finger.Send(card, UIElement.PreviewTouchDownEvent, new Point(150, 30));
            clockMs += WindowDragDropController.HoldDelayMs;
            controller.Tick();
            check("pressionar e segurar no corpo do card inicia arrasto por toque", controller.IsDragging && finger.Captured == host);
            finger.Send(host, UIElement.PreviewTouchMoveEvent, new Point(150, 300));
            finger.Send(host, UIElement.PreviewTouchUpEvent, new Point(150, 300));
            check("soltar fora das telas cancela sem mover janela", drops.Count == 2 && !controller.IsDragging);
        }

        // 8. Touch drag canceled on Cancel()
        using (var finger = new TouchInputChecks.Finger(206, source, host))
        {
            finger.Send(handle, UIElement.PreviewTouchDownEvent, new Point(20, 20));
            finger.Send(host, UIElement.PreviewTouchMoveEvent, TileCenterInHost(0));
            controller.Cancel();
            finger.Send(host, UIElement.PreviewTouchUpEvent, TileCenterInHost(0));
            check("cancelamento encerra captura sem soltar janela", drops.Count == 2 && !controller.IsDragging && finger.Captured == null);
        }

        mouseDown = true;
        mousePoint = new Point(200, 190);
        card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        mousePoint = TileCenterInHost(1);
        host.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.PreviewMouseMoveEvent });
        mouseDown = false;
        mousePoint = new Point(150, 300);
        host.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
        check("soltura fora sem movimento intermediário não usa a última tela apontada",
            drops.Count == 2 && !controller.IsDragging && !mouseCaptured);

        using (var finger = new TouchInputChecks.Finger(207, source, host))
        {
            finger.Send(handle, UIElement.PreviewTouchDownEvent, new Point(20, 20));
            finger.Send(host, UIElement.PreviewTouchMoveEvent, TileCenterInHost(1));
            finger.Send(host, UIElement.PreviewTouchUpEvent, new Point(150, 300));
            check("toque soltando fora também descarta o último alvo", drops.Count == 2 && !controller.IsDragging);
        }

        var newD2 = d2 with { Work = new PixelRect(1920, 50, 1920, 990), Scale = 1.5 };
        map.Update([d1, newD2, d3], newD2, new Dictionary<string, int>());
        check("alvo do mapa recebe escala e área útil novas mesmo com limites iguais",
            map.HitTest(host.TranslatePoint(TileCenterInHost(1), mapCanvas)) == newD2);
    }

    private static void CheckDesktopDisplayAssociation(Action<string, bool> check)
    {
        var displays = Desktop.Displays();
        var windows = Desktop.Windows(displays);
        var ids = displays.Select(d => d.Id).ToHashSet();
        check("janelas externas identificam tela válida quando associadas",
            windows.All(w => w.DisplayId == null || ids.Contains(w.DisplayId)));
        var explicitWin = new DesktopWindow(1, 2, "Teste", "app", false, "disp-x");
        check("record DesktopWindow preserva DisplayId", explicitWin.DisplayId == "disp-x");
    }

    private static void Layout(FrameworkElement root)
    {
        root.Measure(new Size(900, 560));
        root.Arrange(new Rect(0, 0, 900, 560));
        root.UpdateLayout();
    }
}
