using System.Runtime.InteropServices;

namespace Marquee.Playback.SpatialAudio;

/// <summary>
/// Diagnostics: reports the formats this process opens audio streams with, by patching the vtables
/// of AudioSes' IAudioClient (Initialize, IsFormatSupported, InitializeSharedAudioStream) and
/// ISpatialAudioClient (IsAudioObjectFormatSupported, IsSpatialAudioStreamAvailable,
/// ActivateSpatialAudioStream). Every client of a class shares its vtable, so this sees Media
/// Foundation's renderer and decoders too. Slot numbers are from audioclient.h and
/// spatialaudioclient.h. Install once, before playback starts; it stays for the process's lifetime.
/// </summary>
internal static unsafe class AudioClientTrace
{
    private static delegate* unmanaged<IntPtr, int, uint, long, long, WaveFormat*, Guid*, int> s_initialize;
    private static delegate* unmanaged<IntPtr, int, WaveFormat*, WaveFormat**, int> s_isFormatSupported;
    private static delegate* unmanaged<IntPtr, uint, long, WaveFormat*, Guid*, int> s_initializeShared;
    private static delegate* unmanaged<IntPtr, WaveFormat*, int> s_isObjectFormatSupported;
    private static delegate* unmanaged<IntPtr, Guid*, IntPtr, int> s_isStreamAvailable;
    private static delegate* unmanaged<IntPtr, PropVariantBlob*, Guid*, IntPtr*, int> s_activateStream;
    private static Action<string>? s_log;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSec;
        public ushort BlockAlign, Bits, ExtraSize, ValidBits;
        public uint ChannelMask;
        public Guid SubFormat;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariantBlob
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public uint Size;
        [FieldOffset(16)] public IntPtr Data;
    }

    private static readonly Dictionary<Guid, string> StreamKinds = new()
    {
        [new("BAB5F473-B423-477B-85F5-B5A332A04153")] = "objects",
        [new("BBC9C907-48D5-4A2E-A0C7-F7F0D67C1FB1")] = "objects with metadata",
        [new("E9F4E3E1-8BC2-4A82-A92F-48CC08C5FC90")] = "HRTF objects",
    };

    private static readonly Dictionary<Guid, string> SubFormats = new()
    {
        [new("00000001-0000-0010-8000-00aa00389b71")] = "PCM",
        [new("00000003-0000-0010-8000-00aa00389b71")] = "float",
        [new("a7fb87af-2d02-42fb-a4d4-05cd93843bdd")] = "IEC 61937 DD+",
        [new("0000000a-0cea-0010-8000-00aa00389b71")] = "IEC 61937 DD+ (HDMI)",
        [new("0000000b-0cea-0010-8000-00aa00389b71")] = "IEC 61937 DTS-HD",
        [new("e06d802c-db46-11cf-b4d1-00805f6cbbea")] = "IEC 61937 AC-3",
        [new("a2e58eb7-0fa9-48bb-a40c-fa0e156d0645")] = "DTS-HD",
        [new("fa39cd94-bc64-4ab1-9b71-dcd09d5a7e7a")] = "float spatial objects",
    };

    /// <summary>Patches the vtables (on the default render endpoint's classes) and reports every call to <paramref name="log"/>.</summary>
    public static void Install(Action<string> log)
    {
        if (s_log is not null)
        {
            return;
        }

        s_log = log;
        Guid clsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E"), enumeratorIid = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
        Check(CoCreateInstance(&clsid, IntPtr.Zero, 0x17, &enumeratorIid, out IntPtr enumerator), "MMDeviceEnumerator");
        IntPtr device;
        Check(((delegate* unmanaged<IntPtr, int, int, IntPtr*, int>)Vtbl(enumerator)[4])(enumerator, 0, 1, &device), "GetDefaultAudioEndpoint");

        Guid clientIid = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        IntPtr client;
        Check(((delegate* unmanaged<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Vtbl(device)[3])(device, &clientIid, 0x17, IntPtr.Zero, &client), "Activate(IAudioClient)");
        IntPtr* vtbl = Vtbl(client);
        Unprotect(vtbl, 21);
        s_initialize = (delegate* unmanaged<IntPtr, int, uint, long, long, WaveFormat*, Guid*, int>)vtbl[3];
        s_isFormatSupported = (delegate* unmanaged<IntPtr, int, WaveFormat*, WaveFormat**, int>)vtbl[7];
        s_initializeShared = (delegate* unmanaged<IntPtr, uint, long, WaveFormat*, Guid*, int>)vtbl[20];
        vtbl[3] = (IntPtr)(delegate* unmanaged<IntPtr, int, uint, long, long, WaveFormat*, Guid*, int>)&Initialize;
        vtbl[7] = (IntPtr)(delegate* unmanaged<IntPtr, int, WaveFormat*, WaveFormat**, int>)&IsFormatSupported;
        vtbl[20] = (IntPtr)(delegate* unmanaged<IntPtr, uint, long, WaveFormat*, Guid*, int>)&InitializeShared;

        Guid spatialIid = new("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F");
        IntPtr spatial;
        if (((delegate* unmanaged<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Vtbl(device)[3])(device, &spatialIid, 0x17, IntPtr.Zero, &spatial) >= 0)
        {
            IntPtr* svtbl = Vtbl(spatial);
            Unprotect(svtbl, 11);
            s_isObjectFormatSupported = (delegate* unmanaged<IntPtr, WaveFormat*, int>)svtbl[8];
            s_isStreamAvailable = (delegate* unmanaged<IntPtr, Guid*, IntPtr, int>)svtbl[9];
            s_activateStream = (delegate* unmanaged<IntPtr, PropVariantBlob*, Guid*, IntPtr*, int>)svtbl[10];
            svtbl[8] = (IntPtr)(delegate* unmanaged<IntPtr, WaveFormat*, int>)&IsObjectFormatSupported;
            svtbl[9] = (IntPtr)(delegate* unmanaged<IntPtr, Guid*, IntPtr, int>)&IsStreamAvailable;
            svtbl[10] = (IntPtr)(delegate* unmanaged<IntPtr, PropVariantBlob*, Guid*, IntPtr*, int>)&ActivateStream;
        }

        log($"audio trace installed on {SpatialAudioNative.DefaultEndpointName() ?? "the default output"}");
    }

    private static string Describe(WaveFormat* format)
    {
        if (format == null)
        {
            return "(none)";
        }

        string kind = format->Tag switch
        {
            1 => "PCM",
            3 => "float",
            0xFFFE => SubFormats.GetValueOrDefault(format->SubFormat, format->SubFormat.ToString()),
            var tag => $"format tag 0x{tag:X}",
        };
        string text = $"{kind} {format->Channels}ch {format->Rate} Hz";
        return format->Tag == 0xFFFE ? $"{text} mask 0x{format->ChannelMask:X}" : text;
    }

    private static string Result(int hr) => hr switch
    {
        0 => "ok",
        1 => "not as is",
        _ => $"0x{hr:X8}",
    };

    [UnmanagedCallersOnly]
    private static int Initialize(IntPtr self, int mode, uint flags, long buffer, long period, WaveFormat* format, Guid* session)
    {
        int hr = s_initialize(self, mode, flags, buffer, period, format, session);
        s_log?.Invoke($"IAudioClient.Initialize {(mode == 0 ? "shared" : "exclusive")} {Describe(format)} → {Result(hr)}");
        return hr;
    }

    [UnmanagedCallersOnly]
    private static int IsFormatSupported(IntPtr self, int mode, WaveFormat* format, WaveFormat** closest)
    {
        int hr = s_isFormatSupported(self, mode, format, closest);
        string match = closest != null && *closest != null ? $", closest {Describe(*closest)}" : "";
        s_log?.Invoke($"IAudioClient.IsFormatSupported {(mode == 0 ? "shared" : "exclusive")} {Describe(format)} → {Result(hr)}{match}");
        return hr;
    }

    [UnmanagedCallersOnly]
    private static int InitializeShared(IntPtr self, uint flags, long period, WaveFormat* format, Guid* session)
    {
        int hr = s_initializeShared(self, flags, period, format, session);
        s_log?.Invoke($"IAudioClient3.InitializeSharedAudioStream {Describe(format)} → {Result(hr)}");
        return hr;
    }

    [UnmanagedCallersOnly]
    private static int IsObjectFormatSupported(IntPtr self, WaveFormat* format)
    {
        int hr = s_isObjectFormatSupported(self, format);
        s_log?.Invoke($"ISpatialAudioClient.IsAudioObjectFormatSupported {Describe(format)} → {Result(hr)}");
        return hr;
    }

    private static string StreamKind(Guid* iid) => iid == null ? "?" : StreamKinds.GetValueOrDefault(*iid, iid->ToString());

    [UnmanagedCallersOnly]
    private static int IsStreamAvailable(IntPtr self, Guid* streamIid, IntPtr auxiliary)
    {
        int hr = s_isStreamAvailable(self, streamIid, auxiliary);
        // For a metadata stream the auxiliary PROPVARIANT is the metadata format, a VT_CLSID.
        string metadata = auxiliary != IntPtr.Zero && *(ushort*)auxiliary == 72 && *(Guid**)(auxiliary + 8) != null
            ? $", metadata format {**(Guid**)(auxiliary + 8)}"
            : "";
        s_log?.Invoke($"ISpatialAudioClient.IsSpatialAudioStreamAvailable {StreamKind(streamIid)}{metadata} → {Result(hr)}");
        return hr;
    }

    [UnmanagedCallersOnly]
    private static int ActivateStream(IntPtr self, PropVariantBlob* parameters, Guid* iid, IntPtr* stream)
    {
        int hr = s_activateStream(self, parameters, iid, stream);
        string detail = "";
        if (parameters != null && parameters->Data != IntPtr.Zero)
        {
            // SpatialAudioObjectRenderStreamActivationParams (packed): format, static mask, min and max dynamic objects.
            byte* p = (byte*)parameters->Data;
            detail = $" static 0x{*(uint*)(p + 8):X}, dynamic {*(uint*)(p + 12)}–{*(uint*)(p + 16)}, {Describe(*(WaveFormat**)p)}";
        }

        s_log?.Invoke($"ISpatialAudioClient.ActivateSpatialAudioStream {StreamKind(iid)}{detail} → {Result(hr)}");
        return hr;
    }

    private static void Unprotect(IntPtr* vtbl, int slots)
    {
        if (!VirtualProtect((IntPtr)vtbl, (UIntPtr)(slots * sizeof(IntPtr)), 0x04, out _))
        {
            throw new InvalidOperationException("VirtualProtect failed");
        }
    }

    private static IntPtr* Vtbl(IntPtr com) => *(IntPtr**)com;

    private static void Check(int hr, string what)
    {
        if (hr < 0)
        {
            throw new InvalidOperationException($"{what} failed: 0x{hr:X8}");
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(Guid* clsid, IntPtr outer, uint context, Guid* iid, out IntPtr result);

    [DllImport("kernel32.dll")]
    private static extern bool VirtualProtect(IntPtr address, UIntPtr size, uint protect, out uint old);
}
