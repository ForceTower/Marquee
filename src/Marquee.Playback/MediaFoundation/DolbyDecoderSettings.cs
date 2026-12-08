using System.Runtime.InteropServices;

namespace Marquee.Playback.MediaFoundation;

/// <summary>
/// Turns off the dynamic range compression of Windows' Dolby decoder, the Dolby Digital Plus
/// decoder Store package's MFT that decodes DD+, DD+ Atmos and AC-3 for Media Foundation.
///
/// It defaults to RF mode: dialogue normalized to -20 dBFS and the stream's heavy compression
/// always applied. On a film that lifts quiet passages by about 11 dB and pulls the loudest down
/// by about 4.5 dB. Line mode with both compression scales at 0 decodes the mix as mastered, the
/// same as FFmpeg with <c>drc_scale</c> 0 (mpv's <c>ad-lavc-ac3drc=0</c> and Marquee's own decoding).
///
/// The decoder has no ICodecAPI. It reads <c>CODECAPI_AVDecDDOperationalMode</c> and the two
/// <c>CODECAPI_AVDecDDDynamicRangeScale</c> keys from its attribute store, and picks up changes.
/// Windows' player doesn't hand out its decoders, so this patches the decoder class's
/// IMFTransform vtable, shared by every instance: SetInputType (slot 15) and ProcessMessage
/// (slot 23, for the start of streaming) set line mode with no compression on the instance first.
/// One instance stays alive so the DLL, and the patch, stay loaded.
/// </summary>
internal static unsafe class DolbyDecoderSettings
{
    private const uint MF_VERSION = 0x00020070;
    private const uint MFSTARTUP_NOSOCKET = 0x1;
    private const uint MFT_ENUM_FLAG_ALL = 0x3F;
    private const uint MFT_ENUM_FLAG_UNTRUSTED_STOREMFT = 0x400;
    private const uint MFT_SET_TYPE_TEST_ONLY = 0x1;
    private const uint MFT_MESSAGE_NOTIFY_BEGIN_STREAMING = 0x10000000;
    private const uint MFT_MESSAGE_NOTIFY_START_OF_STREAM = 0x10000003;
    private const uint LineMode = 1;

    private static readonly Guid MFT_CATEGORY_AUDIO_DECODER = new("9ea73fb4-ef7a-4559-8d5d-719d8f0426c7");
    private static readonly Guid MFT_FRIENDLY_NAME_Attribute = new("314ffbae-5b41-4c95-9c19-4e7d586face3");
    private static readonly Guid IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    private static readonly Guid MFMediaType_Audio = new("73647561-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFAudioFormat_Dolby_DDPlus = new("a7fb87af-2d02-42fb-a4d4-05cd93843bdd");
    private static readonly Guid MFAudioFormat_Dolby_AC3 = new("e06d802c-db46-11cf-b4d1-00805f6cbbea");
    private static readonly Guid CODECAPI_AVDecDDOperationalMode = new("d6d6c6d1-064e-4fdd-a40e-3ecbfcb7ebd0");
    private static readonly Guid CODECAPI_AVDecDDDynamicRangeScaleHigh = new("50196c21-1f33-4af5-b296-11426d6c8789");
    private static readonly Guid CODECAPI_AVDecDDDynamicRangeScaleLow = new("044e62e4-11a5-42d5-a3b2-3bb2c7c2d7cf");

    [StructLayout(LayoutKind.Sequential)]
    private struct RegisterTypeInfo
    {
        public Guid Major;
        public Guid Sub;
    }

    private sealed record Patch(IntPtr Vtbl, IntPtr SetInputType, IntPtr ProcessMessage);

    private static readonly object Gate = new();
    private static volatile Patch[] s_patches = [];
    private static readonly List<IntPtr> s_pinned = [];
    private static string? s_result;

    /// <summary>Raised (on Media Foundation's threads) each time a decoder instance is switched to line mode.</summary>
    public static event Action<string>? Applied;

    /// <summary>Patches every Dolby decoder class that reads these settings; returns what it did. Runs once.</summary>
    public static string Install()
    {
        lock (Gate)
        {
            if (s_result is not null)
            {
                return s_result;
            }

            try
            {
                CoInitializeEx(IntPtr.Zero, 0);
                int started = MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET);
                if (started < 0)
                {
                    return s_result = $"MFStartup failed 0x{started:X8}";
                }

                var found = new List<string>();
                foreach (var subtype in new[] { MFAudioFormat_Dolby_DDPlus, MFAudioFormat_Dolby_AC3 })
                {
                    PatchDecoders(subtype, found);
                }

                return s_result = found.Count == 0 ? "no Dolby decoder that takes these settings" : string.Join("; ", found);
            }
            catch (Exception ex)
            {
                return s_result = $"failed: {ex.Message}";
            }
        }
    }

    private static void PatchDecoders(Guid subtype, List<string> found)
    {
        var input = new RegisterTypeInfo { Major = MFMediaType_Audio, Sub = subtype };
        IntPtr* activates;
        uint count;
        if (MFTEnumEx(MFT_CATEGORY_AUDIO_DECODER, MFT_ENUM_FLAG_ALL | MFT_ENUM_FLAG_UNTRUSTED_STOREMFT, &input, null, &activates, &count) < 0 &&
            MFTEnumEx(MFT_CATEGORY_AUDIO_DECODER, MFT_ENUM_FLAG_ALL, &input, null, &activates, &count) < 0)
        {
            return;
        }

        try
        {
            for (uint i = 0; i < count; i++)
            {
                IntPtr activate = activates[i];
                string name = GetString(activate, MFT_FRIENDLY_NAME_Attribute) ?? "(unnamed)";
                IntPtr mft;
                Guid iid = IID_IMFTransform;
                if (((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)Vtbl(activate)[33])(activate, &iid, &mft) < 0)
                {
                    Release(activate);
                    continue;
                }

                IntPtr vtbl = *(IntPtr*)mft;
                bool known = s_patches.Any(p => p.Vtbl == vtbl);
                if (known || !ReadsDolbySettings(mft))
                {
                    Release(mft);
                    Release(activate);
                    continue;
                }

                PatchVtbl(vtbl);
                s_pinned.Add(mft);
                s_pinned.Add(activate);
                found.Add($"{name}: line mode, no compression");
            }
        }
        finally
        {
            CoTaskMemFree((IntPtr)activates);
        }
    }

    /// <summary>Whether the decoder's attribute store holds the Dolby operational mode, i.e. it's configured through it.</summary>
    private static bool ReadsDolbySettings(IntPtr mft)
    {
        IntPtr attributes;
        if (((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(mft)[8])(mft, &attributes) < 0 || attributes == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return GetUInt32(attributes, CODECAPI_AVDecDDOperationalMode) is not null;
        }
        finally
        {
            Release(attributes);
        }
    }

    private static void PatchVtbl(IntPtr vtbl)
    {
        IntPtr* slots = (IntPtr*)vtbl;
        if (!VirtualProtect(vtbl, (UIntPtr)(24 * sizeof(IntPtr)), 0x04, out _))
        {
            throw new InvalidOperationException("VirtualProtect failed");
        }

        var patch = new Patch(vtbl, slots[15], slots[23]);
        s_patches = [.. s_patches, patch];
        slots[15] = (IntPtr)(delegate* unmanaged<IntPtr, uint, IntPtr, uint, int>)&SetInputType;
        slots[23] = (IntPtr)(delegate* unmanaged<IntPtr, uint, nuint, int>)&ProcessMessage;
    }

    private static Patch? PatchFor(IntPtr self)
    {
        IntPtr vtbl = *(IntPtr*)self;
        foreach (var patch in s_patches)
        {
            if (patch.Vtbl == vtbl)
            {
                return patch;
            }
        }

        return null;
    }

    [UnmanagedCallersOnly]
    private static int SetInputType(IntPtr self, uint stream, IntPtr type, uint flags)
    {
        var patch = PatchFor(self);
        int hr = ((delegate* unmanaged<IntPtr, uint, IntPtr, uint, int>)patch!.SetInputType)(self, stream, type, flags);
        if (hr >= 0 && type != IntPtr.Zero && (flags & MFT_SET_TYPE_TEST_ONLY) == 0)
        {
            Apply(self);
        }

        return hr;
    }

    [UnmanagedCallersOnly]
    private static int ProcessMessage(IntPtr self, uint message, nuint parameter)
    {
        var patch = PatchFor(self);
        if (message is MFT_MESSAGE_NOTIFY_BEGIN_STREAMING or MFT_MESSAGE_NOTIFY_START_OF_STREAM)
        {
            Apply(self);
        }

        return ((delegate* unmanaged<IntPtr, uint, nuint, int>)patch!.ProcessMessage)(self, message, parameter);
    }

    /// <summary>Line mode with no compression, unless the instance already has it.</summary>
    private static void Apply(IntPtr self)
    {
        try
        {
            IntPtr attributes;
            if (((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(self)[8])(self, &attributes) < 0 || attributes == IntPtr.Zero)
            {
                return;
            }

            try
            {
                uint? mode = GetUInt32(attributes, CODECAPI_AVDecDDOperationalMode);
                uint? high = GetUInt32(attributes, CODECAPI_AVDecDDDynamicRangeScaleHigh);
                uint? low = GetUInt32(attributes, CODECAPI_AVDecDDDynamicRangeScaleLow);
                if (mode == LineMode && high == 0 && low == 0)
                {
                    return;
                }

                SetUInt32(attributes, CODECAPI_AVDecDDOperationalMode, LineMode);
                SetUInt32(attributes, CODECAPI_AVDecDDDynamicRangeScaleHigh, 0);
                SetUInt32(attributes, CODECAPI_AVDecDDDynamicRangeScaleLow, 0);
                Applied?.Invoke($"Dolby decoder: mode {mode?.ToString() ?? "?"} (2 is RF), compression {high?.ToString() ?? "?"}/{low?.ToString() ?? "?"} " +
                                $"→ line mode, no compression (now {GetUInt32(attributes, CODECAPI_AVDecDDOperationalMode)}, " +
                                $"{GetUInt32(attributes, CODECAPI_AVDecDDDynamicRangeScaleHigh)}/{GetUInt32(attributes, CODECAPI_AVDecDDDynamicRangeScaleLow)})");
            }
            finally
            {
                Release(attributes);
            }
        }
        catch (Exception)
        {
            // Never let anything escape into Media Foundation's threads.
        }
    }

    // IMFAttributes: 7 GetUINT32, 13 GetAllocatedString, 21 SetUINT32.
    private static uint? GetUInt32(IntPtr attributes, Guid key)
    {
        uint value;
        return ((delegate* unmanaged<IntPtr, Guid*, uint*, int>)Vtbl(attributes)[7])(attributes, &key, &value) < 0 ? null : value;
    }

    private static void SetUInt32(IntPtr attributes, Guid key, uint value) =>
        ((delegate* unmanaged<IntPtr, Guid*, uint, int>)Vtbl(attributes)[21])(attributes, &key, value);

    private static string? GetString(IntPtr attributes, Guid key)
    {
        IntPtr value;
        uint length;
        if (((delegate* unmanaged<IntPtr, Guid*, IntPtr*, uint*, int>)Vtbl(attributes)[13])(attributes, &key, &value, &length) < 0)
        {
            return null;
        }

        string? text = Marshal.PtrToStringUni(value);
        CoTaskMemFree(value);
        return text;
    }

    private static IntPtr* Vtbl(IntPtr com) => *(IntPtr**)com;

    private static void Release(IntPtr com)
    {
        if (com != IntPtr.Zero)
        {
            ((delegate* unmanaged<IntPtr, uint>)Vtbl(com)[2])(com);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr p);

    [DllImport("kernel32.dll")]
    private static extern bool VirtualProtect(IntPtr address, UIntPtr size, uint protect, out uint old);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFTEnumEx(Guid category, uint flags, RegisterTypeInfo* input, RegisterTypeInfo* output, IntPtr** activates, uint* count);
}
