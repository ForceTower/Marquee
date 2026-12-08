using System.Runtime.InteropServices;
using Windows.Media.Audio;

namespace Marquee.Playback.SpatialAudio;

/// <summary>Static spatial audio channel types (spatialaudioclient.h AudioObjectType).</summary>
[Flags]
internal enum AudioObjectType : uint
{
    None = 0,
    Dynamic = 1 << 0,
    FrontLeft = 1 << 1,
    FrontRight = 1 << 2,
    FrontCenter = 1 << 3,
    LowFrequency = 1 << 4,
    SideLeft = 1 << 5,
    SideRight = 1 << 6,
    BackLeft = 1 << 7,
    BackRight = 1 << 8,
}

/// <summary>
/// Raw vtable calls into MMDevice and ISpatialAudioClient (slot numbers from mmdeviceapi.h and
/// spatialaudioclient.h). Must be used from an MTA thread.
/// </summary>
internal static unsafe class SpatialAudioNative
{
    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IID_ISpatialAudioClient = new("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F");
    private static readonly Guid IID_ISpatialAudioObjectRenderStream = new("BAB5F473-B423-477B-85F5-B5A332A04153");
    private const uint CLSCTX_ALL = 0x17;
    private const uint AudioCategory_Movie = 10;
    private const ushort VT_BLOB = 65;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct ActivationParams
    {
        public IntPtr ObjectFormat;
        public uint StaticObjectTypeMask;
        public uint MinDynamicObjectCount;
        public uint MaxDynamicObjectCount;
        public uint Category;
        public IntPtr EventHandle;
        public IntPtr NotifyObject;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariantBlob
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public uint Size;
        [FieldOffset(16)] public IntPtr Data;
    }

    public sealed record StreamInfo(IntPtr Client, IntPtr Stream, string DeviceId, int SampleRate, int BitsPerSample,
        uint MaxDynamicObjects, uint FramesPerBuffer);

    /// <summary>
    /// What an output does with channel-based audio: whether Spatial Sound is on (dynamic objects
    /// offered), which spatial format is active, and whether shared mode takes the layout as is
    /// rather than mixing it down.
    /// </summary>
    public sealed record OutputInfo(string Name, uint DynamicObjects, string? SpatialFormat, bool TakesLayout)
    {
        public bool SpatialSoundOn => DynamicObjects > 0;

        /// <summary>A DTS format (Headphone:X, DTS:X): the only kind DTS Sound Unbound's decoder can send objects to.</summary>
        public bool DtsSpatialFormat => SpatialFormatName(SpatialFormat).StartsWith("DTS", StringComparison.Ordinal);
    }

    /// <summary>A Windows spatial sound format's name, from its subtype GUID string.</summary>
    public static string SpatialFormatName(string? format)
    {
        if (string.IsNullOrEmpty(format))
        {
            return "none";
        }

        (string Name, string Value)[] known =
        [
            ("Dolby Atmos for Headphones", SpatialAudioFormatSubtype.DolbyAtmosForHeadphones),
            ("Dolby Atmos for Home Theater", SpatialAudioFormatSubtype.DolbyAtmosForHomeTheater),
            ("Dolby Atmos for Speakers", SpatialAudioFormatSubtype.DolbyAtmosForSpeakers),
            ("Windows Sonic", SpatialAudioFormatSubtype.WindowsSonic),
            ("DTS Headphone:X", SpatialAudioFormatSubtype.DTSHeadphoneX),
            ("DTS:X Ultra", SpatialAudioFormatSubtype.DTSXUltra),
            ("DTS:X for Home Theater", SpatialAudioFormatSubtype.DTSXForHomeTheater),
        ];
        foreach (var (name, value) in known)
        {
            if (string.Equals(value, format, StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return format;
    }

    /// <summary>The active spatial sound format of an MMDevice endpoint (by its IMMDevice id), or null.</summary>
    private static string? ActiveSpatialFormat(string endpointId)
    {
        try
        {
            // WinRT names an endpoint by its MMDevice id inside the audio render interface's path.
            string deviceId = $@"\\?\SWD#MMDEVAPI#{endpointId}#{{e6327cad-dcec-4949-ae8a-991e976a79d2}}";
            return SpatialAudioDeviceConfiguration.GetForDeviceId(deviceId).ActiveSpatialAudioFormat;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? EndpointId(IntPtr device)
    {
        IntPtr id;
        if (((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(device)[5])(device, &id) < 0)
        {
            return null;
        }

        string? value = Marshal.PtrToStringUni(id);
        Marshal.FreeCoTaskMem(id);
        return value;
    }

    private static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>
    /// Checks the output named <paramref name="deviceName"/> (Windows' default if null or not
    /// found) for a float stream with this channel layout (a WAVEFORMATEXTENSIBLE speaker mask).
    /// Null if there's no output.
    /// </summary>
    public static OutputInfo? DescribeOutput(string? deviceName, int channels, uint channelMask)
    {
        IntPtr enumerator = CreateEnumerator();
        IntPtr device = IntPtr.Zero, audioClient = IntPtr.Zero, spatialClient = IntPtr.Zero;
        try
        {
            device = FindEndpoint(enumerator, deviceName);
            if (device == IntPtr.Zero)
            {
                return null;
            }

            uint dynamicObjects = 0;
            Guid spatialIid = IID_ISpatialAudioClient;
            if (((delegate* unmanaged<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Vtbl(device)[3])(device, &spatialIid, CLSCTX_ALL, IntPtr.Zero, &spatialClient) >= 0)
            {
                ((delegate* unmanaged<IntPtr, uint*, int>)Vtbl(spatialClient)[5])(spatialClient, &dynamicObjects);
            }

            // IAudioClient::IsFormatSupported(shared) is S_OK only for a format the engine takes as
            // is; S_FALSE with a closest match means it would be mixed to that match.
            bool takesLayout = false;
            Guid clientIid = IID_IAudioClient;
            if (((delegate* unmanaged<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Vtbl(device)[3])(device, &clientIid, CLSCTX_ALL, IntPtr.Zero, &audioClient) >= 0)
            {
                byte* wave = stackalloc byte[40];
                new Span<byte>(wave, 40).Clear();
                *(ushort*)wave = 0xFFFE;
                *(ushort*)(wave + 2) = (ushort)channels;
                *(uint*)(wave + 4) = 48000;
                *(uint*)(wave + 8) = (uint)(48000 * channels * 4);
                *(ushort*)(wave + 12) = (ushort)(channels * 4);
                *(ushort*)(wave + 14) = 32;
                *(ushort*)(wave + 16) = 22;
                *(ushort*)(wave + 18) = 32;
                *(uint*)(wave + 20) = channelMask;
                *(Guid*)(wave + 24) = KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
                IntPtr closest = IntPtr.Zero;
                int hr = ((delegate* unmanaged<IntPtr, int, byte*, IntPtr*, int>)Vtbl(audioClient)[7])(audioClient, 0, wave, &closest);
                Marshal.FreeCoTaskMem(closest);
                takesLayout = hr == 0;
            }

            string? format = EndpointId(device) is { } endpointId ? ActiveSpatialFormat(endpointId) : null;
            return new OutputInfo(FriendlyName(device) ?? "?", dynamicObjects, format, takesLayout);
        }
        finally
        {
            Release(spatialClient);
            Release(audioClient);
            Release(device);
            Release(enumerator);
        }
    }

    /// <summary>Windows' default output's name, or null if there's none.</summary>
    public static string? DefaultEndpointName()
    {
        IntPtr enumerator = CreateEnumerator();
        IntPtr device = FindEndpoint(enumerator, null);
        try
        {
            return device == IntPtr.Zero ? null : FriendlyName(device);
        }
        finally
        {
            Release(device);
            Release(enumerator);
        }
    }

    private static IntPtr CreateEnumerator()
    {
        Guid clsid = CLSID_MMDeviceEnumerator;
        Guid iid = IID_IMMDeviceEnumerator;
        Check(CoCreateInstance(&clsid, IntPtr.Zero, CLSCTX_ALL, &iid, out IntPtr enumerator), "CoCreateInstance(MMDeviceEnumerator)");
        return enumerator;
    }

    /// <summary>The active render endpoint with this friendly name, else the default one (eMultimedia); zero if none.</summary>
    private static IntPtr FindEndpoint(IntPtr enumerator, string? name)
    {
        if (name is { Length: > 0 })
        {
            // IMMDeviceEnumerator::EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE)
            IntPtr collection;
            if (((delegate* unmanaged<IntPtr, int, uint, IntPtr*, int>)Vtbl(enumerator)[3])(enumerator, 0, 1, &collection) >= 0)
            {
                try
                {
                    uint count;
                    ((delegate* unmanaged<IntPtr, uint*, int>)Vtbl(collection)[3])(collection, &count);
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr candidate;
                        if (((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(collection)[4])(collection, i, &candidate) < 0)
                        {
                            continue;
                        }

                        if (string.Equals(FriendlyName(candidate), name, StringComparison.OrdinalIgnoreCase))
                        {
                            return candidate;
                        }

                        Release(candidate);
                    }
                }
                finally
                {
                    Release(collection);
                }
            }
        }

        IntPtr device;
        return ((delegate* unmanaged<IntPtr, int, int, IntPtr*, int>)Vtbl(enumerator)[4])(enumerator, 0, 1, &device) >= 0 ? device : IntPtr.Zero;
    }

    /// <summary>PKEY_Device_FriendlyName through IMMDevice::OpenPropertyStore and IPropertyStore::GetValue.</summary>
    private static string? FriendlyName(IntPtr device)
    {
        IntPtr store;
        if (((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(device)[4])(device, 0, &store) < 0)
        {
            return null;
        }

        try
        {
            byte* key = stackalloc byte[20];
            *(Guid*)key = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");
            *(uint*)(key + 16) = 14;
            byte* value = stackalloc byte[24];
            new Span<byte>(value, 24).Clear();
            if (((delegate* unmanaged<IntPtr, byte*, byte*, int>)Vtbl(store)[5])(store, key, value) < 0)
            {
                return null;
            }

            string? name = *(ushort*)value == 31 ? Marshal.PtrToStringUni(*(IntPtr*)(value + 8)) : null;
            PropVariantClear(value);
            return name;
        }
        finally
        {
            Release(store);
        }
    }

    /// <summary>
    /// Activates a spatial object render stream on the output named <paramref name="deviceName"/>,
    /// or Windows' default output if it's null or not found.
    /// </summary>
    public static StreamInfo OpenEndpoint(string? deviceName, AudioObjectType staticMask, uint dynamicObjects, IntPtr eventHandle)
    {
        IntPtr enumerator = CreateEnumerator();
        IntPtr device = IntPtr.Zero, client = IntPtr.Zero, formats = IntPtr.Zero;
        try
        {
            device = FindEndpoint(enumerator, deviceName);
            if (device == IntPtr.Zero)
            {
                throw new InvalidOperationException("No audio output");
            }

            IntPtr idPtr;
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(device)[5])(device, &idPtr), "IMMDevice::GetId");
            string deviceId = Marshal.PtrToStringUni(idPtr) ?? "?";
            Marshal.FreeCoTaskMem(idPtr);

            Guid clientIid = IID_ISpatialAudioClient;
            Check(((delegate* unmanaged<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Vtbl(device)[3])(device, &clientIid, CLSCTX_ALL, IntPtr.Zero, &client),
                "IMMDevice::Activate(ISpatialAudioClient)");

            uint maxDynamic;
            Check(((delegate* unmanaged<IntPtr, uint*, int>)Vtbl(client)[5])(client, &maxDynamic), "GetMaxDynamicObjectCount");
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(client)[6])(client, &formats), "GetSupportedAudioObjectFormatEnumerator");
            IntPtr format;
            Check(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(formats)[4])(formats, 0, &format), "IAudioFormatEnumerator::GetFormat");
            int sampleRate = Marshal.ReadInt32(format, 4);
            int bits = Marshal.ReadInt16(format, 14);

            var parameters = new ActivationParams
            {
                ObjectFormat = format,
                StaticObjectTypeMask = (uint)staticMask,
                MinDynamicObjectCount = 0,
                MaxDynamicObjectCount = Math.Min(dynamicObjects, maxDynamic),
                Category = AudioCategory_Movie,
                EventHandle = eventHandle,
                NotifyObject = IntPtr.Zero,
            };
            var blob = new PropVariantBlob { Vt = VT_BLOB, Size = (uint)sizeof(ActivationParams), Data = (IntPtr)(&parameters) };
            Guid streamIid = IID_ISpatialAudioObjectRenderStream;
            IntPtr stream;
            Check(((delegate* unmanaged<IntPtr, PropVariantBlob*, Guid*, IntPtr*, int>)Vtbl(client)[10])(client, &blob, &streamIid, &stream),
                "ActivateSpatialAudioStream");

            uint frames;
            Check(((delegate* unmanaged<IntPtr, IntPtr, uint*, int>)Vtbl(client)[7])(client, format, &frames), "GetMaxFrameCount");
            return new StreamInfo(client, stream, deviceId, sampleRate, bits, maxDynamic, frames);
        }
        catch
        {
            Release(client);
            throw;
        }
        finally
        {
            Release(formats);
            Release(device);
            Release(enumerator);
        }
    }

    // ISpatialAudioObjectRenderStreamBase: 5 Start, 6 Stop, 8 BeginUpdatingAudioObjects, 9 EndUpdatingAudioObjects.
    // ISpatialAudioObjectRenderStream: 10 ActivateSpatialAudioObject.
    public static void Start(IntPtr stream) => Check(((delegate* unmanaged<IntPtr, int>)Vtbl(stream)[5])(stream), "Start");

    public static void Stop(IntPtr stream) => ((delegate* unmanaged<IntPtr, int>)Vtbl(stream)[6])(stream);

    public static int BeginUpdating(IntPtr stream, out uint availableDynamic, out uint frames)
    {
        uint available, count;
        int hr = ((delegate* unmanaged<IntPtr, uint*, uint*, int>)Vtbl(stream)[8])(stream, &available, &count);
        availableDynamic = available;
        frames = count;
        return hr;
    }

    public static int EndUpdating(IntPtr stream) => ((delegate* unmanaged<IntPtr, int>)Vtbl(stream)[9])(stream);

    public static IntPtr ActivateObject(IntPtr stream, AudioObjectType type)
    {
        IntPtr obj;
        Check(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(stream)[10])(stream, (uint)type, &obj), $"ActivateSpatialAudioObject({type})");
        return obj;
    }

    // ISpatialAudioObjectBase: 3 GetBuffer. ISpatialAudioObject: 7 SetPosition, 8 SetVolume.
    public static float* GetBuffer(IntPtr obj, out uint bytes)
    {
        byte* buffer;
        uint length;
        Check(((delegate* unmanaged<IntPtr, byte**, uint*, int>)Vtbl(obj)[3])(obj, &buffer, &length), "GetBuffer");
        bytes = length;
        return (float*)buffer;
    }

    public static void SetPosition(IntPtr obj, float x, float y, float z) =>
        ((delegate* unmanaged<IntPtr, float, float, float, int>)Vtbl(obj)[7])(obj, x, y, z);

    public static void SetVolume(IntPtr obj, float volume) =>
        ((delegate* unmanaged<IntPtr, float, int>)Vtbl(obj)[8])(obj, volume);

    public static void Release(IntPtr com)
    {
        if (com != IntPtr.Zero)
        {
            ((delegate* unmanaged<IntPtr, uint>)Vtbl(com)[2])(com);
        }
    }

    private static void** Vtbl(IntPtr com) => *(void***)com;

    private static void Check(int hr, string what)
    {
        if (hr < 0)
        {
            throw new InvalidOperationException($"{what} failed: 0x{hr:X8}");
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(Guid* clsid, IntPtr outer, uint context, Guid* iid, out IntPtr result);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(byte* value);
}
