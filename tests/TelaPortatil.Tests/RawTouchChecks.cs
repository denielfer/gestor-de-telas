using System.Runtime.InteropServices;
using TelaPortatil;

internal static class RawTouchChecks
{
    [DllImport("hid.dll")] private static extern int HidP_InitializeReportForID(int type, byte id, nint data, byte[] report, uint length);
    [DllImport("hid.dll")] private static extern int HidP_SetUsageValue(int type, ushort page, ushort link, ushort usage, uint value, nint data, byte[] report, uint length);
    [DllImport("hid.dll")] private static extern int HidP_SetUsages(int type, ushort page, ushort link, ushort[] usages, ref uint count, nint data, byte[] report, uint length);

    internal static void Run(Action<string, bool> check)
    {
        var gesture = new RawTouchGesture();
        check("contato HID aguarda o dedo soltar", gesture.Update(1, true, 300, 200, 1000) == null);
        gesture.Update(1, true, 304, 202, 1020);
        check("soltura HID usa última coordenada válida", gesture.Update(1, false, 0, 0, 1100) == (304, 202));
        check("relatório repetido não duplica toque", gesture.Update(1, false, 0, 0, 1110) == null);
        gesture.Update(2, true, 100, 100, 2000);
        gesture.Update(2, true, 100, 160, 2020);
        gesture.Update(2, true, 100, 100, 2050);
        check("rolar e retornar não abre teclado", gesture.Update(2, false, 100, 100, 2100) == null);
        gesture.Update(3, true, 100, 100, 3000);
        gesture.Update(4, true, 200, 200, 3010);
        check("gesto com dois dedos não abre teclado", gesture.Update(3, false, 100, 100, 3100) == null && gesture.Update(4, false, 200, 200, 3110) == null);
        gesture.Update(5, true, 100, 100, 4000);
        check("toque longo não abre teclado", gesture.Update(5, false, 100, 100, 5100) == null);
        gesture.Update(6, true, 100, 100, 6000);
        gesture.Update(7, true, 100, 100, 9000);
        check("recupera contato interrompido ao desconectar", gesture.Update(7, false, 0, 0, 9100) == (100, 100));
        gesture.Update(8, true, 100, 100, 10000); gesture.CancelActive();
        check("mouse durante contato do dedo cancela ativação", gesture.Update(8, false, 100, 100, 10100) == null);
        var screen = new PixelRect(-1920, -100, 1920, 1080);
        check("HID mapeia início da tela com origem negativa", TouchCoordinates.Map(0, 0, 0, 2880, 0, 1620, screen, 1) == (-1920, -100));
        check("HID mapeia fim dentro dos limites da tela", TouchCoordinates.Map(2880, 1620, 0, 2880, 0, 1620, screen, 1) == (-1, 979));
        check("HID respeita faixa lógica que começa fora de zero", TouchCoordinates.Map(100, 200, 100, 2980, 200, 1820, screen, 1) == (-1920, -100));
        check("HID respeita rotação de 90 graus", TouchCoordinates.Map(0, 0, 0, 2880, 0, 1620, screen, 2) == (-1, -100));
        check("HID respeita rotação de 180 graus", TouchCoordinates.Map(0, 0, 0, 2880, 0, 1620, screen, 3) == (-1, 979));
        check("HID respeita rotação de 270 graus", TouchCoordinates.Map(0, 0, 0, 2880, 0, 1620, screen, 4) == (-1920, 979));
        var gate = new TouchActivationGate();
        gate.RecordTouch(50, 80, 1000);
        check("toque nativo abre sem promoção para mouse", gate.Read(1160) == new TouchSelection(50, 80, 1000));
        gate.Clear();
        check("mouse cancela também o toque nativo", gate.Read(1200) == null);
        using (var sink = new RawTouchInput((_, _) => { }, () => { }))
            check("observador de touchscreen registra sem alterar entrada", sink.Registered);

        // Exercise the Windows HID parser against connected touchscreen descriptors.
        // Reports below are generated in memory only: no input is sent to Windows/apps.
        uint count = 0, size = (uint)Marshal.SizeOf<TouchNative.DeviceEntry>();
        TouchNative.GetRawInputDeviceList(null, ref count, size);
        var devices = new TouchNative.DeviceEntry[count];
        if (TouchNative.GetRawInputDeviceList(devices, ref count, size) == uint.MaxValue) return;
        bool verifiedDevice = false;
        foreach (var device in devices.Where(d => d.Type == 2))
        {
            using var reader = TouchDeviceReader.Create(device.Device);
            if (reader == null) continue;
            var contact = reader.Contacts[0];
            var report = new byte[reader.ReportLength];
            check("Windows inicializa relatório HID de teste", HidP_InitializeReportForID(0, contact.X.Report, reader.PreparsedData, report, (uint)report.Length) == TouchNative.Success);
            uint midpointX = (uint)((contact.X.Minimum + contact.X.Maximum) / 2);
            uint midpointY = (uint)((contact.Y.Minimum + contact.Y.Maximum) / 2);
            check("Windows codifica coordenadas HID de teste", Set(1, contact.X.Link, 0x30, midpointX) && Set(1, contact.Y.Link, 0x31, midpointY));
            if (contact.IdLink.HasValue) check("Windows codifica identidade do contato", Set(0x0D, contact.IdLink.Value, 0x51, 7));
            uint usageCount = 1;
            check("Windows codifica contato do dedo", HidP_SetUsages(0, 0x0D, contact.TipLink, [0x42], ref usageCount, reader.PreparsedData, report, (uint)report.Length) == TouchNative.Success);
            var contacts = new RawTouchContact[reader.Contacts.Count];
            int decodedCount = reader.Decode(report, new(0, 0, 1920, 1080), 1, contacts);
            var decoded = contacts.Take(decodedCount).Where(c => c.Down).ToArray();
            check("parser HID encontra só o dedo ativo", decoded.Length == 1);
            check("parser HID extrai coordenadas corretas", decoded[0].X == 960 && decoded[0].Y == 540);
            check("Windows fornece monitor mapeado ao touchscreen", TouchNative.GetPointerDeviceRects(device.Device, out _, out var display) && display.Right > display.Left);
            check("Windows fornece orientação do touchscreen", TouchNative.GetPointerDevice(device.Device, out var info) && info.Rotation >= 1 && info.Rotation <= 4);
            verifiedDevice = true;
            bool Set(ushort page, ushort link, ushort usage, uint value) => HidP_SetUsageValue(0, page, link, usage, value, reader.PreparsedData, report, (uint)report.Length) == TouchNative.Success;
            break;
        }
        if (!verifiedDevice) Console.WriteLine("Sem touchscreen conectado: teste do parser nativo não executado.");
    }
}
