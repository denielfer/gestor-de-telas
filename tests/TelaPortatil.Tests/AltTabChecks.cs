using System.Windows.Threading;
using TelaPortatil;

internal static class AltTabChecks
{
    public static void Run(Action<string, bool> check)
    {
        CheckInterceptor(check);
        CheckHookLifecycle(check);
        CheckElevationIpc(check);
        CheckThumbnailMath(check);
        CheckGridModel(check);
        CheckDesktopRegistry(check);
        CheckRecentLayout(check);
        check("tamanho ainda não definido (NaN) conta como diferente e é aplicado",
            AltTabWindow.Differs(double.NaN, 120) && AltTabWindow.Differs(100, 120) && !AltTabWindow.Differs(120.004, 120));
    }

    private static void CheckInterceptor(Action<string, bool> check)
    {
        var downKeys = new HashSet<int>();
        nint foreground = 123;
        var interceptor = new AltTabInterceptor(downKeys.Contains, () => foreground);

        (bool Suppress, AltTabCommand? Command) Key(int msg, int vk)
        {
            // The hook runs before Windows updates the async state, and only passed keys update it.
            var result = interceptor.ProcessKey(msg, vk);
            if (!result.Suppress)
            {
                if (msg is InputMessages.KeyDown or InputMessages.SysKeyDown) downKeys.Add(vk);
                else if (msg is InputMessages.KeyUp or InputMessages.SysKeyUp) downKeys.Remove(vk);
            }
            return result;
        }

        // Plain Tab is never intercepted.
        var plainTab = Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkTab);
        check("Tab isolado não é interceptado", !plainTab.Suppress && plainTab.Command == null);

        // Ctrl+Alt+Tab and AltGr+Tab are never intercepted.
        Key(InputMessages.KeyDown, AltTabInterceptor.VkLControl);
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkRMenu);
        var altGrTab = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkRMenu);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkLControl);
        check("AltGr+Tab / Ctrl+Alt+Tab não são interceptados", !altGrTab.Suppress && altGrTab.Command == null && !interceptor.IsActive);

        // Win+Tab opens the screens switcher: Tab, digits and arrows are swallowed, releasing Win commits and reaches Windows.
        var winDown = Key(InputMessages.KeyDown, AltTabInterceptor.VkLWin);
        var winTab = Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        var winTabUp = Key(InputMessages.KeyUp, AltTabInterceptor.VkTab);
        check("Win+Tab abre a grade de telas e suprime o Tab",
            !winDown.Suppress && winTab.Suppress && winTabUp.Suppress && interceptor.IsActive &&
            winTab.Command is { Kind: AltTabCommandKind.StepForward, StartsSession: true, Mode: SwitcherMode.Screens });
        var winDigit = Key(InputMessages.KeyDown, 0x32);
        var winDigitUp = Key(InputMessages.KeyUp, 0x32);
        var winSecondTab = Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkTab);
        check("Win+dígito move para a tela e não chega à barra de tarefas; Tab segue navegando",
            winDigit.Suppress && winDigitUp.Suppress && winDigit.Command is { Kind: AltTabCommandKind.MoveToScreen, ScreenNumber: 2, Mode: SwitcherMode.Screens } &&
            winSecondTab.Command is { Kind: AltTabCommandKind.StepForward, StartsSession: false });
        var winUp = Key(InputMessages.KeyUp, AltTabInterceptor.VkLWin);
        check("soltar Win confirma sem suprimir a soltura do Win",
            !winUp.Suppress && winUp.Command is { Kind: AltTabCommandKind.Commit, Mode: SwitcherMode.Screens } &&
            winUp.Command.Value.SessionId == winTab.Command!.Value.SessionId && !interceptor.IsActive);

        Key(InputMessages.KeyDown, AltTabInterceptor.VkRWin);
        Key(InputMessages.KeyDown, AltTabInterceptor.VkLWin);
        Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkTab);
        var oneWinUp = Key(InputMessages.KeyUp, AltTabInterceptor.VkLWin);
        var otherWinUp = Key(InputMessages.KeyUp, AltTabInterceptor.VkRWin);
        check("soltar um Win com o outro ainda pressionado não confirma",
            oneWinUp.Command == null && otherWinUp.Command?.Kind == AltTabCommandKind.Commit);

        Key(InputMessages.KeyDown, AltTabInterceptor.VkLControl);
        Key(InputMessages.KeyDown, AltTabInterceptor.VkLWin);
        var ctrlWinTab = Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkLWin);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkLControl);
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        Key(InputMessages.KeyDown, AltTabInterceptor.VkLWin);
        var altWinTab = Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkLWin);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkLMenu);
        check("Ctrl+Win+Tab e Alt+Win+Tab ficam com o Windows",
            !ctrlWinTab.Suppress && ctrlWinTab.Command == null && !altWinTab.Suppress && altWinTab.Command == null && !interceptor.IsActive);

        interceptor.SetModes(recent: true, screens: false);
        Key(InputMessages.KeyDown, AltTabInterceptor.VkLWin);
        var winTabOff = Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkLWin);
        interceptor.SetModes(recent: false, screens: true);
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var altTabOff = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkLMenu);
        interceptor.SetModes(recent: true, screens: true);
        check("cada atalho pode ser desligado sem afetar o outro",
            !winTabOff.Suppress && winTabOff.Command == null && !altTabOff.Suppress && altTabOff.Command == null && !interceptor.IsActive);

        // LeftAlt + Tab activates, Shift+Tab steps backward, arrows & digits control switcher, releasing Alt commits without suppressing Alt UP.
        var altDown = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        check("Alt pressionado não é suprimido", !altDown.Suppress);
        var tab1 = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        var tab1Up = Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        check("Alt+Tab abre e suprime Tab", tab1.Suppress && tab1.Command is { Kind: AltTabCommandKind.StepForward, StartsSession: true, Foreground: 123, Mode: SwitcherMode.Recent } && tab1Up.Suppress && interceptor.IsActive);

        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLShift);
        var shiftTab = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkLShift);
        check("Alt+Shift+Tab retrocede seleção", shiftTab.Suppress && shiftTab.Command is { Kind: AltTabCommandKind.StepBackward, StartsSession: false } && shiftTab.Command.Value.SessionId == tab1.Command!.Value.SessionId);

        var right = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkRight);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkRight);
        var digit2 = Key(InputMessages.SysKeyDown, 0x32);
        var digit2Up = Key(InputMessages.SysKeyUp, 0x32);
        check("setas e dígitos 1-9 controlam grade ativa",
            right.Suppress && right.Command?.Kind == AltTabCommandKind.MoveRight &&
            digit2.Suppress && digit2.Command is { Kind: AltTabCommandKind.MoveToScreen, ScreenNumber: 2 } && digit2Up.Suppress);
        var keypad3 = Key(InputMessages.SysKeyDown, 0x63);
        var keypad3Up = Key(InputMessages.SysKeyUp, 0x63);
        check("teclado numérico seleciona a tela correspondente",
            keypad3.Suppress && keypad3.Command is { Kind: AltTabCommandKind.MoveToScreen, ScreenNumber: 3 } && keypad3Up.Suppress);

        var altUp = Key(InputMessages.KeyUp, AltTabInterceptor.VkLMenu);
        check("soltar Alt confirma troca sem suprimir soltura do Alt", !altUp.Suppress && altUp.Command is { Kind: AltTabCommandKind.Commit } && altUp.Command.Value.SessionId == tab1.Command!.Value.SessionId && !interceptor.IsActive);

        // Esc cancels and consumes Esc Up.
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        var escDown = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkEscape);
        var escUp = Key(InputMessages.SysKeyUp, AltTabInterceptor.VkEscape);
        var altAfterEsc = Key(InputMessages.KeyUp, AltTabInterceptor.VkLMenu);
        check("Esc cancela sem disparar Commit ao soltar Alt",
            escDown.Suppress && escDown.Command?.Kind == AltTabCommandKind.Cancel &&
            escUp.Suppress && !interceptor.IsActive && altAfterEsc.Command == null);

        // Pinned mode keeps the switcher open on Alt release, but reserved combinations remain native.
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var pinnedStart = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        long pinnedSession = pinnedStart.Command!.Value.SessionId;
        interceptor.SetPinned(pinnedSession);
        var pinnedAltUp = Key(InputMessages.KeyUp, AltTabInterceptor.VkLMenu);
        check("modo fixado por mouse/toque mantém grade aberta após soltar Alt",
            pinnedAltUp.Command == null && interceptor.IsActive);

        Key(InputMessages.KeyDown, AltTabInterceptor.VkLWin);
        var pinnedWinTab = Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        var pinnedWinTabUp = Key(InputMessages.KeyUp, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkLWin);
        check("Win+Tab com grade fixada passa ao Windows e fecha a grade",
            !pinnedWinTab.Suppress && !pinnedWinTabUp.Suppress &&
            pinnedWinTab.Command?.Kind == AltTabCommandKind.Cancel && !interceptor.IsActive);

        Key(InputMessages.KeyDown, AltTabInterceptor.VkLControl);
        Key(InputMessages.KeyDown, AltTabInterceptor.VkRControl);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkLControl);
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var rightCtrlTab = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkLMenu);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkRControl);
        check("soltar um Ctrl não libera Alt+Tab se o outro segue pressionado", !rightCtrlTab.Suppress);

        var nativeDown = Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var nativeRepeat = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        var nativeUp = Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        check("um Tab que começou nativo continua nativo até soltar",
            !nativeDown.Suppress && !nativeRepeat.Suppress && !nativeUp.Suppress && !interceptor.IsActive);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkLMenu);

        // A key held before Alt+Tab went to Windows: its repeats and its up must stay native inside the session.
        var heldRight = Key(InputMessages.KeyDown, AltTabInterceptor.VkRight);
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var heldSession = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        var heldRepeat = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkRight);
        var heldUp = Key(InputMessages.SysKeyUp, AltTabInterceptor.VkRight);
        check("tecla segurada antes do Alt+Tab continua nativa até soltar",
            !heldRight.Suppress && heldSession.Command is { StartsSession: true } &&
            !heldRepeat.Suppress && heldRepeat.Command == null && !heldUp.Suppress && !downKeys.Contains(AltTabInterceptor.VkRight));
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkLMenu);

        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var nextTab = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        var nextCommit = Key(InputMessages.SysKeyUp, AltTabInterceptor.VkLMenu);
        var repeatAfterCommit = Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        var releaseAfterCommit = Key(InputMessages.KeyUp, AltTabInterceptor.VkTab);
        check("Tab interceptado mantém dono até a soltura mesmo após confirmar",
            nextTab.Suppress && nextCommit.Command?.Kind == AltTabCommandKind.Commit &&
            repeatAfterCommit.Suppress && repeatAfterCommit.Command == null && releaseAfterCommit.Suppress);

        var pinned = interceptor.StartPinned(foreground);
        var enter = Key(InputMessages.KeyDown, AltTabInterceptor.VkReturn);
        var enterRepeat = Key(InputMessages.KeyDown, AltTabInterceptor.VkReturn);
        var enterUp = Key(InputMessages.KeyUp, AltTabInterceptor.VkReturn);
        check("Enter interceptado não repete na janela focada",
            enter.Command?.SessionId == pinned && enter.Suppress && enterRepeat.Suppress &&
            enterRepeat.Command == null && enterUp.Suppress);

        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var withFocus = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab).Command!.Value;
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        interceptor.SetWindow(withFocus.SessionId, foreground);
        foreground = 456;
        var afterFocusLost = Key(InputMessages.SysKeyUp, AltTabInterceptor.VkLMenu);
        check("Alt solto após perder o foco cancela a sessão exibida",
            afterFocusLost.Command?.Kind == AltTabCommandKind.Cancel && afterFocusLost.Command?.SessionId == withFocus.SessionId);

        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var movingSession = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab).Command!.Value.SessionId;
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        interceptor.SetWindow(movingSession, foreground);
        interceptor.SetMovementWindow(movingSession, 789);
        foreground = 789;
        var afterMoveFocus = Key(InputMessages.SysKeyUp, AltTabInterceptor.VkLMenu);
        check("Alt solto confirma enquanto somente a janela movida recebe foco temporário",
            afterMoveFocus.Command?.Kind == AltTabCommandKind.Commit && afterMoveFocus.Command?.SessionId == movingSession);

        interceptor.StartPinned(foreground);
        foreground = 123;
        var outsideEnter = Key(InputMessages.KeyDown, AltTabInterceptor.VkReturn);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkReturn);
        check("grade aberta pelo painel deixa Enter passar após perder o foco",
            !outsideEnter.Suppress && outsideEnter.Command?.Kind == AltTabCommandKind.Cancel);

        var oldSession = interceptor.StartPinned(foreground);
        var newSession = interceptor.StartPinned(foreground);
        interceptor.EndSession(oldSession);
        var freshArrow = Key(InputMessages.KeyDown, AltTabInterceptor.VkRight);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkRight);
        interceptor.EndSession(newSession);
        check("encerrar sessão antiga preserva comandos da sessão nova", freshArrow.Command?.SessionId == newSession);

        Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        downKeys.Remove(AltTabInterceptor.VkTab); // Native Tab up was not seen by the hook.
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var recoveredTab = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkLMenu);
        check("Tab nativo perdido não bloqueia um novo gesto válido", recoveredTab.Command?.StartsSession == true);

        // Stale Alt recovery when physical Alt UP was missed (e.g. elevated window).
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        downKeys.Remove(AltTabInterceptor.VkLMenu); // Alt UP missed by hook.
        var staleTab = interceptor.ProcessKey(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        check("estado preso de Alt é reconciliado pelo estado físico", !staleTab.Suppress && staleTab.Command == null && !interceptor.IsActive);
        downKeys.Clear();

        // Disabled interceptor lets Alt+Tab pass through.
        interceptor.SetEnabled(false);
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var disabledTab = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkLMenu);
        check("desabilitar opção restaura Alt+Tab nativo", !disabledTab.Suppress && disabledTab.Command == null);

        interceptor.SetEnabled(true);
        downKeys.Clear();

        // LLKHF_ALTDOWN allows fast Alt+Tab even before GetAsyncKeyState catches up, while Ctrl+Alt+Tab stays native.
        var fastAltTab = interceptor.ProcessKey(InputMessages.SysKeyDown, AltTabInterceptor.VkTab, allowCommands: true, flags: AltTabInterceptor.LlkhfAltDown);
        interceptor.ProcessKey(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        var fastAltCommit = interceptor.ProcessKey(InputMessages.KeyUp, AltTabInterceptor.VkLMenu);
        downKeys.Add(AltTabInterceptor.VkLControl);
        var fastCtrlAltTab = interceptor.ProcessKey(InputMessages.SysKeyDown, AltTabInterceptor.VkTab, allowCommands: true, flags: AltTabInterceptor.LlkhfAltDown);
        interceptor.ProcessKey(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        downKeys.Clear();
        check("LLKHF_ALTDOWN inicia Alt+Tab rápido mas preserva Ctrl+Alt+Tab nativo",
            fastAltTab.Suppress && fastAltTab.Command is { StartsSession: true, Mode: SwitcherMode.Recent } &&
            fastAltCommit.Command?.Kind == AltTabCommandKind.Commit &&
            !fastCtrlAltTab.Suppress && fastCtrlAltTab.Command == null && !interceptor.IsActive);

        // Losing focus closes the stale session and lets a fresh Alt+Tab start immediately instead of leaking Tab to Windows.
        interceptor.StartPinned(foreground);
        foreground = 777;
        var plainLostTab = Key(InputMessages.KeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.KeyUp, AltTabInterceptor.VkTab);
        bool cancelledByPlainTab = !plainLostTab.Suppress && plainLostTab.Command?.Kind == AltTabCommandKind.Cancel && !interceptor.IsActive;
        interceptor.StartPinned(foreground);
        foreground = 888;
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var freshAfterLost = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        var freshAfterLostCommit = Key(InputMessages.KeyUp, AltTabInterceptor.VkLMenu);
        downKeys.Clear();
        check("novo Alt+Tab após perda de foco inicia nova sessão em vez de vazar Tab",
            cancelledByPlainTab &&
            freshAfterLost.Suppress && freshAfterLost.Command is { StartsSession: true, Mode: SwitcherMode.Recent } &&
            freshAfterLostCommit.Command?.Kind == AltTabCommandKind.Commit && !interceptor.IsActive);

        // Unactivated fallback foreground keeps keyboard session alive until focus moves to a third window.
        foreground = 500;
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var unactStart = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab).Command!.Value;
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        interceptor.SetWindow(unactStart.SessionId, 999, unactivatedForeground: 500);
        var unactStep = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab);
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        var unactCommit = Key(InputMessages.KeyUp, AltTabInterceptor.VkLMenu);
        Key(InputMessages.SysKeyDown, AltTabInterceptor.VkLMenu);
        var unactStart2 = Key(InputMessages.SysKeyDown, AltTabInterceptor.VkTab).Command!.Value;
        Key(InputMessages.SysKeyUp, AltTabInterceptor.VkTab);
        interceptor.SetWindow(unactStart2.SessionId, 999, unactivatedForeground: 500);
        foreground = 600;
        var thirdWinCommit = Key(InputMessages.KeyUp, AltTabInterceptor.VkLMenu);
        downKeys.Clear();
        check("alternador visível sem foco continua navegável até o foco ir para uma terceira janela",
            unactStep.Suppress && unactStep.Command?.SessionId == unactStart.SessionId &&
            unactCommit.Command?.Kind == AltTabCommandKind.Commit &&
            thirdWinCommit.Command?.Kind == AltTabCommandKind.Cancel);
    }

    private static void CheckRecentLayout(Action<string, bool> check)
    {
        // Measured on the Windows 11 Alt+Tab at 100%: 240-tall thumbnails, width from the window's shape.
        check("card do Alt+Tab acompanha o formato da janela com miniatura de 240",
            RecentLayout.CardWidth(2.5, 240) == 2.5 * 240 + 12 && RecentLayout.CardWidth(1.5, 240) == 372);
        check("formato absurdo ou desconhecido fica dentro dos limites",
            RecentLayout.ClampAspect(10) == RecentLayout.MaxAspect && RecentLayout.ClampAspect(0.1) == RecentLayout.MinAspect &&
            RecentLayout.ClampAspect(null) == RecentLayout.DefaultAspect && RecentLayout.ClampAspect(double.NaN) == RecentLayout.DefaultAspect);
        var few = new[] { 1.6, 1.6, 2.4 };
        check("poucas janelas numa tela grande usam o tamanho cheio", RecentLayout.ThumbHeight(few, 2400, 800) == RecentLayout.MaxThumbHeight);
        var many = Enumerable.Repeat(1.6, 30).ToArray();
        double shrunk = RecentLayout.ThumbHeight(many, 1800, 800);
        int rows = RecentLayout.Rows(many, shrunk, 1800);
        check("muitas janelas encolhem até as linhas caberem na altura",
            shrunk < RecentLayout.MaxThumbHeight && shrunk >= RecentLayout.MinThumbHeight &&
            rows * (RecentLayout.CardHeight(shrunk) + RecentLayout.Gap) <= 800);
        check("sem espaço nem no mínimo, fica no mínimo (e a lista rola)",
            RecentLayout.ThumbHeight(Enumerable.Repeat(1.6, 200).ToArray(), 1000, 500) == RecentLayout.MinThumbHeight);
        check("quebra de linha conta a margem entre cards",
            RecentLayout.Rows(new[] { 1.6, 1.6 }, 240, 2 * (RecentLayout.CardWidth(1.6, 240) + RecentLayout.Gap)) == 1 &&
            RecentLayout.Rows(new[] { 1.6, 1.6 }, 240, 2 * (RecentLayout.CardWidth(1.6, 240) + RecentLayout.Gap) - 1) == 2);
    }

    private static void CheckDesktopRegistry(Action<string, bool> check)
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var bytes = a.ToByteArray().Concat(b.ToByteArray()).Concat(new byte[5]).ToArray();
        var ids = VirtualDesktopRegistry.ParseIds(bytes);
        check("lista de áreas do registro vira GUIDs na ordem, ignorando bytes soltos", ids.SequenceEqual(new[] { a, b }));
        check("área atual do registro só aceita 16 bytes",
            VirtualDesktopRegistry.ParseId(b.ToByteArray()) == b && VirtualDesktopRegistry.ParseId(new byte[3]) == null);

        var built = VirtualDesktopRegistry.Build(ids, b, id => id == a ? "  Trabalho " : null);
        check("áreas ganham número, nome dado pelo usuário ou o padrão, e a atual marcada",
            built.Count == 2 && built[0] is { Number: 1, Name: "Trabalho", IsCurrent: false } &&
            built[1] is { Number: 2, Name: "Área de trabalho 2", IsCurrent: true });
        var single = VirtualDesktopRegistry.Build(Array.Empty<Guid>(), null, _ => null);
        check("sem lista no registro há uma área, a atual", single.Count == 1 && single[0].IsCurrent && single[0].Name == "Área de trabalho 1");
    }

    private static void CheckHookLifecycle(Action<string, bool> check)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        using var hook = new AltTabHook(dispatcher, _ => { });
        check("hook de Alt+Tab instala em thread dedicada", hook.Installed && hook.ProbeAsync().Wait(1000));

        // Pump the dispatcher over 1.4s so multiple ping cycles complete without false expiration.
        var frame = new DispatcherFrame();
        var stop = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(1450) };
        stop.Tick += (_, _) => { stop.Stop(); frame.Continue = false; };
        stop.Start();
        Dispatcher.PushFrame(frame);
        check("ping do hook mantém disponibilidade após ociosidade acima de 1,25 s", hook.IsAvailable(Environment.TickCount64));

        hook.Dispose();
        hook.Dispose();
        check("dispose remove hook de Alt+Tab imediatamente", !hook.Installed);
    }

    private static void CheckElevationIpc(Action<string, bool> check)
    {
        string suffix = Guid.NewGuid().ToString("N");
        string mutexName = @"Local\TelaPortatil-Test-" + suffix;
        string eventName = @"Local\TelaPortatil-TestEvent-" + suffix;

        using var mutex = Elevation.CreateSingleInstanceMutex(mutexName, out bool created);
        bool detectedRunning = Elevation.IsInstanceRunning(mutexName);
        using var duplicate = Elevation.CreateSingleInstanceMutex(mutexName, out bool createdSecond);
        using var evt = Elevation.CreateUserEvent(eventName);
        bool signaled = Elevation.TrySignalEvent(eventName);
        bool waited = evt.WaitOne(200);
        bool missingSignaled = Elevation.TrySignalEvent(eventName + "-missing");

        check("mutex e eventos com ACL do usuário permitem IPC de instância única",
            mutex != null && created && detectedRunning && !createdSecond && signaled && waited && !missingSignaled);
    }

    private static void CheckThumbnailMath(Action<string, bool> check)
    {
        var viewport = new Native.DwmRect { Left = 0, Top = 100, Right = 800, Bottom = 500 };

        var centered = DwmThumbnailLayout.FitAndClip(
            1920, 1080,
            new Native.DwmRect { Left = 20, Top = 120, Right = 240, Bottom = 234 },
            viewport);
        check("miniatura mantém proporção 16:9 dentro do card",
            centered.Visible &&
            centered.Destination.Bottom - centered.Destination.Top == 114 &&
            centered.Destination.Right - centered.Destination.Left == 203 &&
            centered.Source.Right == 1920 && centered.Source.Bottom == 1080);

        var clippedTop = DwmThumbnailLayout.FitAndClip(
            1000, 500,
            new Native.DwmRect { Left = 20, Top = 50, Right = 220, Bottom = 150 },
            viewport);
        check("miniatura parcialmente rolada para cima recorta origem e destino",
            clippedTop.Visible &&
            clippedTop.Destination.Top == 100 && clippedTop.Destination.Bottom == 150 &&
            clippedTop.Source.Top == 250 && clippedTop.Source.Bottom == 500);

        var offscreen = DwmThumbnailLayout.FitAndClip(
            1000, 500,
            new Native.DwmRect { Left = 20, Top = 10, Right = 220, Bottom = 90 },
            viewport);
        check("miniatura fora da área visível fica oculta", !offscreen.Visible);
    }

    private static void CheckGridModel(Action<string, bool> check)
    {
        var d1 = new DisplayInfo(1, "d1", "D1", "Principal", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), true, 1);
        var d2 = new DisplayInfo(2, "d2", "D2", "Portatil", new(1920, 0, 1920, 1080), new(1920, 0, 1920, 1040), false, 1);
        var d3 = new DisplayInfo(3, "d3", "D3", "Vazia", new(3840, 0, 1920, 1080), new(3840, 0, 1920, 1040), false, 1);

        var w1 = new DesktopWindow(101, 1, "Editor", "code", false, "d1");
        var w2 = new DesktopWindow(102, 2, "Navegador", "chrome", false, "d2");
        var w3 = new DesktopWindow(103, 3, "Terminal", "wt", false, "d1");
        var w4 = new DesktopWindow(104, 4, "Música", "spotify", true, "d1");

        var model = new AltTabGridModel();
        model.Load(new[] { d1, d2, d3 }, new[] { w1, w2, w3, w4 }, selectPrevious: true);

        check("grade agrupa por tela mantendo tela vazia para drop e pré-seleciona janela anterior",
            model.Groups.Count == 3 &&
            model.Groups[0].Windows.Count == 3 &&
            model.Groups[1].Windows.Count == 1 &&
            model.Groups[2].Windows.Count == 0 &&
            model.SelectedHandle == w2.Handle);

        model.Step(1);
        check("Step avança na ordem recente estilo Alt+Tab padrão", model.SelectedHandle == w3.Handle);
        model.Step(1);
        model.Step(1);
        check("Step dá volta circular na linha de recentes", model.SelectedHandle == w1.Handle);
        model.MoveVertical(1);
        check("MoveVertical salta para o próximo monitor com janelas", model.SelectedHandle == w2.Handle);
        check("dígito seleciona tela correspondente e ignora fora do limite",
            model.DisplayForDigit(3)?.Id == "d3" && model.DisplayForDigit(9) == null && model.NumberOf("d2") == 2);

        model.Clear();
        check("Clear limpa seleção para próxima abertura", model.SelectedHandle == 0);

        model.Load(new[] { d1 }, new[] { w1, w3, w4 }, selectPrevious: true);
        model.MoveVertical(1);
        model.MoveVertical(-1);
        check("com uma tela, setas verticais não mudam a seleção", model.SelectedHandle == w3.Handle);
        model.Clear();

        model.BeginKeyboardSession([d1, d2], [w1, w2, w3], w1.Handle, -1);
        check("primeiro Alt+Shift+Tab parte da janela ativa e seleciona a última", model.SelectedHandle == w3.Handle);
        model.BeginKeyboardSession([d1, d2], [w1, w2, w3], w2.Handle, 1);
        check("Alt+Tab parte do HWND ativo, mesmo fora do topo da lista", model.SelectedHandle == w3.Handle);
        model.BeginKeyboardSession([d1, d2], [w1, w2, w3], 999, 1);
        check("foreground fora da lista não pula o primeiro aplicativo", model.SelectedHandle == w1.Handle);

        // Fallback ordering by Windows coordinates preserves display Number.
        var f1 = new DisplayInfo(1, "f1", "D1", "Direita", new(3840, 0, 1920, 1080), new(3840, 0, 1920, 1040), true, 1);
        var f2 = new DisplayInfo(2, "f2", "D2", "Esquerda", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), false, 1);
        var f3 = new DisplayInfo(3, "f3", "D3", "Meio", new(1920, 0, 1920, 1080), new(1920, 0, 1920, 1040), false, 1);
        var f4 = new DisplayInfo(4, "f4", "D4", "Extra", new(5760, 0, 1920, 1080), new(5760, 0, 1920, 1040), false, 1);
        var ordered = ScreenMapLayout.Compute(new[] { f1, f2, f3, f4 }, 900, 400, 260, 150, 10, 2, orderFallbackByPosition: true);
        check("ordenação pelo layout do Windows mantém numeração original",
            ordered.Count == 4 && ordered[0].Display.Id == "f2" && ordered[0].Number == 2 && ordered[2].Display.Id == "f1" && ordered[2].Number == 1);
    }
}
