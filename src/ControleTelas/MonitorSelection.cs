using System;
using System.Collections.Generic;
using System.Linq;

namespace ControleTelas;

internal static class MonitorSelection
{
    internal const string MinimumMessage = "Pelo menos uma tela com monitor conectado deve permanecer ativa.";

    internal static bool CanDeselect(string key, ISet<string> selected, ISet<string> connected) =>
        !selected.Contains(key) || selected.Any(other => other != key && connected.Contains(other));

    internal static void EnsureNotEmpty(ISet<string> selected, ISet<string> connected)
    {
        if (!selected.Any(connected.Contains)) throw new InvalidOperationException(MinimumMessage);
    }
}
