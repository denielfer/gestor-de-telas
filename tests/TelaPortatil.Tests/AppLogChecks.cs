using System.IO;
using TelaPortatil;

internal static class AppLogChecks
{
    internal static void Run(Action<string, bool> check)
    {
        string folder = Path.Combine(Path.GetTempPath(), "TelaPortatil-applog-" + Environment.ProcessId);
        Directory.CreateDirectory(folder);
        try
        {
            var today = DateTime.Now.Date;
            string old = Path.Combine(folder, today.AddDays(-AppLog.KeepDays).ToString("yyyy-MM-dd") + ".log");
            string recent = Path.Combine(folder, today.AddDays(-(AppLog.KeepDays - 1)).ToString("yyyy-MM-dd") + ".log");
            string other = Path.Combine(folder, "anotacoes.log");
            foreach (string file in new[] { old, recent, other }) File.WriteAllText(file, "x");
            AppLog.DeleteOld(folder, DateTime.Now);
            check("log apaga dias além do limite", !File.Exists(old));
            check("log mantém dias dentro do limite", File.Exists(recent));
            check("log não apaga arquivos que não são dele", File.Exists(other));

            AppLog.Write("antes de iniciar");
            AppLog.Start(folder);
            AppLog.Write("linha de teste");
            AppLog.Displays("teste", new[] { new DisplayInfo(1, "id", @"\.\DISPLAY9", "Tela", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), true, 1.25) });
            AppLog.Stop();
            string written = File.ReadAllText(Path.Combine(folder, today.ToString("yyyy-MM-dd") + ".log"));
            check("log grava entradas com data e processo", written.Contains("linha de teste") && written.Contains($"[{Environment.ProcessId}:"));
            check("log descreve telas com escala e área útil", written.Contains("1.25x") && written.Contains("útil=0,0 1920x1040"));
            check("log ignora escrita antes de iniciar", !written.Contains("antes de iniciar"));
            AppLog.Write("depois de parar");
            check("log desligado após parar", !AppLog.Enabled);
        }
        finally
        {
            AppLog.Stop();
            Directory.Delete(folder, recursive: true);
        }
    }
}
