namespace TelaPortatil;

internal static class InputMessages
{
    internal const int CancelObservation = 0;
    internal const int MouseMove = 0x0200, LeftDown = 0x0201, LeftUp = 0x0202;
    internal const int RightDown = 0x0204, MiddleDown = 0x0207, Wheel = 0x020A, XDown = 0x020B;
    internal const int RawDeviceChange = 0x00FE, RawInput = 0x00FF;
    internal const int LowLevelKeyboardHook = 13, LowLevelMouseHook = 14;
    internal const int KeyDown = 0x0100, KeyUp = 0x0101, SysKeyDown = 0x0104, SysKeyUp = 0x0105;
    internal const uint FocusEvent = 0x8005, ForegroundEvent = 3;
    internal const uint RawInputData = 0x10000003, InputSink = 0x100, DeviceNotify = 0x2000, RemoveDevice = 1;
}
