using System.Runtime.InteropServices;

namespace ScamBluetooth.Core.Native;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct ScamEngineConfigNative
{
    public int Mode;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string InputDeviceId;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string OutputDeviceId;
    public uint UseProcessLoopback;
    public uint TargetLoopbackPid;
    public uint PreferredSampleRate;
    public uint BufferFrames;
    public uint PreferExclusiveMode;
    public int InputTransportKind;
    public int OutputTransportKind;
    public uint PassthroughMonitorOnly;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    public string A2dpSourceHint;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string LoopbackFallbackEndpointId;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct ScamEngineTelemetryNative
{
    public int State;
    public int LastErrorCode;
    public uint InputSampleRate;
    public uint OutputSampleRate;
    public ushort InputChannels;
    public ushort OutputChannels;
    public uint EffectiveBufferFrames;
    public uint ResamplingActive;
    public uint ExclusiveModeActive;
    public float MeasuredEngineLatencyMs;
    public float MeasuredBufferLatencyMs;
    public float EstimatedBluetoothLatencyMs;
    public float InputPeakLeft;
    public float InputPeakRight;
    public float OutputPeakLeft;
    public float OutputPeakRight;
    public ulong FramesProcessed;
    public ulong UnderrunCount;
    public ulong OverrunCount;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string StatusMessage;
    public int CaptureModeKind;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    public string ActiveSessionInfo;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct ScamEndpointInfoNative
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string Id;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string FriendlyName;
    public int Direction;
    public int TransportKind;
    public uint DefaultSampleRate;
    public ushort Channels;
    public byte IsActive;
    public byte IsDefault;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct ScamA2dpSessionProbeNative
{
    public byte FoundSession;
    public byte IsAudioActive;
    public byte ProcessLoopbackSupported;
    public byte Reserved;
    public uint SessionProcessId;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string HostRenderEndpointId;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string HostRenderFriendlyName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
    public string SessionDisplayName;
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void ScamDeviceChangedCallbackNative(IntPtr userContext);

public static class AudioEngineInterop
{
    private const string DllName = "ScamBluetooth.AudioEngine.dll";

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int scam_engine_create(out IntPtr outHandle);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void scam_engine_destroy(IntPtr handle);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int scam_engine_start(IntPtr handle, ref ScamEngineConfigNative config);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int scam_engine_stop(IntPtr handle);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int scam_engine_get_telemetry(IntPtr handle, out ScamEngineTelemetryNative outTelemetry);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int scam_engine_enumerate_endpoints(
        IntPtr handle,
        [Out] ScamEndpointInfoNative[] outArray,
        int maxCount,
        out int outCount);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    public static extern int scam_engine_probe_a2dp_session(
        IntPtr handle,
        string? sourceNameHint,
        out ScamA2dpSessionProbeNative outProbe);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int scam_engine_register_device_callback(
        IntPtr handle,
        ScamDeviceChangedCallbackNative? callback,
        IntPtr userContext);
}
