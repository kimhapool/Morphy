using System.Runtime.InteropServices;

namespace Morphy;

internal static class ShelfPointerInput
{
    public const int Message = 0x00ff; // WM_INPUT
    private const uint ReadInput = 0x10000003;
    private const uint InputSink = 0x100;
    private const uint Remove = 1;
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<RawHeader>();
    private static readonly uint DataSize = (uint)Marshal.SizeOf<RawMouseInput>();
    private static readonly uint DeviceSize = (uint)Marshal.SizeOf<RawDevice>();

    // Do not set RIDEV_NOLEGACY. The app under the cursor must still receive the click.
    public static bool Start(nint window) => RegisterMouse(new RawDevice(1, 2, InputSink, window), 1, DeviceSize);

    public static void Stop() => RegisterMouse(new RawDevice(1, 2, Remove, 0), 1, DeviceSize);

    public static bool IsButtonDown(nint handle)
    {
        var size = DataSize;
        return GetRawInputData(handle, ReadInput, out var input, ref size, HeaderSize) == DataSize &&
            input.Header.Kind == 0 && HasButtonDown(input.ButtonFlags);
    }

    internal static bool HasButtonDown(ushort flags) => (flags & (0x0001 | 0x0004 | 0x0010 | 0x0040 | 0x0100)) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RawDevice(ushort UsagePage, ushort Usage, uint Flags, nint Window);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawHeader
    {
        public uint Kind, Size;
        public nint Device, Parameter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawMouseInput
    {
        public RawHeader Header;
        public ushort Flags, Padding, ButtonFlags, ButtonData;
        public uint RawButtons;
        public int X, Y;
        public uint Extra;
    }

    [DllImport("user32.dll", EntryPoint = "RegisterRawInputDevices", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterMouse(in RawDevice devices, uint count, uint size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(nint input, uint command, out RawMouseInput data, ref uint size, uint headerSize);
}
