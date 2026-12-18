using System.Runtime.InteropServices;

namespace Lumivent.Core.Lighting.Gpu;

/// <summary>
/// Accesso minimo al bus I2C delle schede NVIDIA tramite NVAPI (nvapi64.dll, installata col driver).
/// Serve solo a parlare col controller dei LED della scheda video: nessuna funzione di clock,
/// tensioni o ventole viene caricata.
/// </summary>
public sealed class NvApiI2c
{
    private const uint IdInitialize = 0x0150E828;
    private const uint IdEnumPhysicalGpus = 0xE5AC921F;
    private const uint IdGetPciIdentifiers = 0x2DDFB66E;
    private const uint IdI2cWriteEx = 0x283AC65A;
    private const uint IdI2cReadEx = 0x4D7B0709;

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitializeFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int EnumGpusFn([Out] IntPtr[] handles, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int PciIdsFn(IntPtr gpu, out uint deviceId, out uint subSystemId, out uint revisionId, out uint extDeviceId);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int I2cFn(IntPtr gpu, ref I2cInfoV3 info, out uint unknown);

    [StructLayout(LayoutKind.Sequential)]
    private struct I2cInfoV3
    {
        public uint Version;
        public uint DisplayMask;
        public byte IsDdcPort;
        public byte DevAddress;
        public IntPtr RegAddress;
        public uint RegAddrSize;
        public IntPtr Data;
        public uint Size;
        public uint I2cSpeed;      // deprecato: 0xFFFF
        public int I2cSpeedKhz;    // 0 = predefinita
        public byte PortId;
        public uint IsPortIdSet;
    }

    private readonly I2cFn _write;
    private readonly I2cFn _read;
    private readonly object _lock = new();

    public record GpuInfo(IntPtr Handle, uint DeviceId, uint SubSystemId)
    {
        public ushort VendorId => (ushort)(DeviceId & 0xFFFF);
        public ushort PciDevice => (ushort)(DeviceId >> 16);
        public ushort SubVendor => (ushort)(SubSystemId & 0xFFFF);
        public ushort SubDevice => (ushort)(SubSystemId >> 16);
        public override string ToString() => $"{VendorId:X4}:{PciDevice:X4} sub {SubVendor:X4}:{SubDevice:X4}";
    }

    public IReadOnlyList<GpuInfo> Gpus { get; }

    private NvApiI2c(I2cFn write, I2cFn read, IReadOnlyList<GpuInfo> gpus)
    {
        _write = write;
        _read = read;
        Gpus = gpus;
    }

    /// <summary>Carica NVAPI; null se il driver NVIDIA non c'e' o non risponde.</summary>
    public static NvApiI2c? TryOpen()
    {
        try
        {
            var init = Get<InitializeFn>(IdInitialize);
            var enumGpus = Get<EnumGpusFn>(IdEnumPhysicalGpus);
            var pciIds = Get<PciIdsFn>(IdGetPciIdentifiers);
            var write = Get<I2cFn>(IdI2cWriteEx);
            var read = Get<I2cFn>(IdI2cReadEx);
            if (init == null || enumGpus == null || pciIds == null || write == null || read == null) return null;
            if (init() != 0) return null;

            var handles = new IntPtr[64];
            if (enumGpus(handles, out int count) != 0) return null;
            var gpus = new List<GpuInfo>();
            for (int i = 0; i < count; i++)
            {
                if (pciIds(handles[i], out uint dev, out uint sub, out _, out _) == 0)
                    gpus.Add(new GpuInfo(handles[i], dev, sub));
            }
            return new NvApiI2c(write, read, gpus);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }
    }

    private static T? Get<T>(uint id) where T : Delegate
    {
        var p = QueryInterface(id);
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    /// <summary>Scrittura I2C "grezza" (nessun registro) all'indirizzo a 7 bit indicato, sulla porta 1 della scheda.</summary>
    public int Write(GpuInfo gpu, byte address, ReadOnlySpan<byte> data) => Transfer(gpu, address, data.ToArray(), write: true);

    /// <summary>Lettura I2C grezza di <paramref name="buffer"/>.Length byte.</summary>
    public int Read(GpuInfo gpu, byte address, byte[] buffer) => Transfer(gpu, address, buffer, write: false);

    private int Transfer(GpuInfo gpu, byte address, byte[] buffer, bool write)
    {
        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            var info = new I2cInfoV3
            {
                Version = (uint)Marshal.SizeOf<I2cInfoV3>() | (3u << 16),
                DisplayMask = 0,
                IsDdcPort = 0,
                DevAddress = (byte)(address << 1),
                RegAddress = IntPtr.Zero,
                RegAddrSize = 0,
                Data = pin.AddrOfPinnedObject(),
                Size = (uint)buffer.Length,
                I2cSpeed = 0xFFFF,
                I2cSpeedKhz = 0,
                PortId = 1,          // porta dove le schede collegano il controller RGB
                IsPortIdSet = 1,
            };
            lock (_lock)
                return write ? _write(gpu.Handle, ref info, out _) : _read(gpu.Handle, ref info, out _);
        }
        finally
        {
            pin.Free();
        }
    }
}
