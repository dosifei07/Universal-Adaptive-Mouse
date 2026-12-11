using System.Runtime.InteropServices;

namespace UAM.Input.Linux.Native;

/// <summary>
/// The libc entry points and Linux input constants the evdev and uinput code
/// needs. Nothing here is called on a host that is not Linux: the adapter
/// checks <see cref="OperatingSystem.IsLinux"/> before it opens a device.
/// </summary>
internal static class LinuxNative
{
    // open(2) flags.
    public const int ORdonly = 0;
    public const int OWronly = 1;
    public const int ONonblock = 0x800;

    // access(2) modes.
    public const int WOk = 2;

    // poll(2).
    public const short PollIn = 0x001;
    public const short PollErr = 0x008;
    public const short PollHup = 0x010;

    // Event types.
    public const ushort EvSyn = 0x00;
    public const ushort EvKey = 0x01;
    public const ushort EvRel = 0x02;

    // Event codes.
    public const ushort SynReport = 0x00;
    public const ushort SynDropped = 0x03;
    public const ushort RelX = 0x00;
    public const ushort RelY = 0x01;
    public const ushort RelHWheel = 0x06;
    public const ushort RelWheel = 0x08;
    public const ushort RelWheelHiRes = 0x0b;
    public const ushort RelHWheelHiRes = 0x0c;
    public const ushort BtnLeft = 0x110;
    public const ushort BtnRight = 0x111;
    public const ushort BtnMiddle = 0x112;
    public const ushort BtnSide = 0x113;
    public const ushort BtnExtra = 0x114;
    public const ushort KeyLeftShift = 0x2a;
    public const ushort KeyRightShift = 0x36;
    public const ushort KeyLeftCtrl = 0x1d;
    public const ushort KeyRightCtrl = 0x61;
    public const ushort KeyX = 0x2d;

    // uinput values.
    public const ushort BusUsb = 0x03;
    public const uint AnyType = 0;

    /// <summary>
    /// The size of <c>struct input_event</c> on this host. It is 24 bytes on a
    /// 64-bit kernel and 16 on a 32-bit one, so it is measured, not assumed.
    /// </summary>
    public static int EventStructSize => Marshal.SizeOf<RawInputEvent>();

    private const uint IoctlNone = 0;
    private const uint IoctlWrite = 1;
    private const uint IoctlRead = 2;

    /// <summary>EVIOCGRAB: _IOW('E', 0x90, int).</summary>
    public static readonly nuint EvIocGrab = Request(IoctlWrite, 'E', 0x90, 4);

    /// <summary>EVIOCGNAME(len): _IOC(_IOC_READ, 'E', 0x06, len).</summary>
    public static nuint EvIocGName(int length) => Request(IoctlRead, 'E', 0x06, length);

    /// <summary>EVIOCGBIT(ev, len): _IOC(_IOC_READ, 'E', 0x20 + ev, len).</summary>
    public static nuint EvIocGBit(int eventType, int length) =>
        Request(IoctlRead, 'E', 0x20 + eventType, length);

    public static readonly nuint UiSetEvBit = Request(IoctlWrite, 'U', 100, 4);
    public static readonly nuint UiSetKeyBit = Request(IoctlWrite, 'U', 101, 4);
    public static readonly nuint UiSetRelBit = Request(IoctlWrite, 'U', 102, 4);
    public static readonly nuint UiDevSetup = Request(IoctlWrite, 'U', 3, 92);
    public static readonly nuint UiDevCreate = Request(IoctlNone, 'U', 1, 0);
    public static readonly nuint UiDevDestroy = Request(IoctlNone, 'U', 2, 0);

    public static nuint Request(uint direction, char type, int number, int size) =>
        ((nuint)direction << 30) |
        ((nuint)size << 16) |
        ((nuint)type << 8) |
        (uint)number;

    /// <summary>The kernel's struct input_event: timeval, type, code, value.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RawInputEvent
    {
        /// <summary>tv_sec. A pointer-sized field matches long on 32- and 64-bit Linux.</summary>
        public nint TimeSeconds;

        /// <summary>tv_usec.</summary>
        public nint TimeMicroseconds;

        public ushort Type;

        public ushort Code;

        public int Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int FileDescriptor;

        public short Events;

        public short Revents;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InputId
    {
        public ushort BusType;

        public ushort Vendor;

        public ushort Product;

        public ushort Version;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UinputSetup
    {
        public InputId Id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 80)]
        public byte[] Name;

        public uint FfEffectsMax;
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    public static extern int Open(string pathname, int flags);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    public static extern int Close(int fileDescriptor);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static extern int Ioctl(int fileDescriptor, nuint request, nint argument);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static extern int IoctlInt(
        int fileDescriptor,
        nuint request,
        ref int argument);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static extern int IoctlBytes(
        int fileDescriptor,
        nuint request,
        [Out] byte[] argument);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static extern int IoctlSetup(
        int fileDescriptor,
        nuint request,
        ref UinputSetup argument);

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    public static extern nint Read(
        int fileDescriptor,
        [Out] byte[] buffer,
        nuint count);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    public static extern nint Write(
        int fileDescriptor,
        byte[] buffer,
        nuint count);

    [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
    public static extern int Poll(
        [In, Out] PollFd[] descriptors,
        nuint count,
        int timeoutMilliseconds);

    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    public static extern int Access(string pathname, int mode);

    [DllImport("libc", EntryPoint = "strerror", SetLastError = false)]
    private static extern nint StrError(int errorNumber);

    /// <summary>The errno text of the last failed call, for an honest message.</summary>
    public static string LastErrorText()
    {
        var code = Marshal.GetLastPInvokeError();

        if (code == 0)
        {
            return "unknown error";
        }

        var pointer = StrError(code);
        var text = pointer == 0 ? null : Marshal.PtrToStringUTF8(pointer);

        return $"{text ?? "error"} (errno {code})";
    }
}
