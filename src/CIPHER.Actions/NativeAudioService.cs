using System.Runtime.InteropServices;

namespace CIPHER.Actions;

/// <summary>
/// Direct Windows CoreAudio COM client (<c>IMMDeviceEnumerator</c> + <c>IAudioEndpointVolume</c>).
/// Controls master speaker volume and mute state with hardware/mixer read-back verification,
/// and degrades cleanly on headless machines with no audio render endpoint.
/// </summary>
public sealed class NativeAudioService
{
    private const int HResultElementNotFound = unchecked((int)0x80070490);
    private static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    public sealed record AudioEndpointStatus(
        bool IsAvailable,
        int VolumePercent,
        bool IsMuted,
        string? UnavailableReason = null);

    public AudioEndpointStatus GetStatus()
    {
        return WithEndpointVolume(
            volume =>
            {
                Marshal.ThrowExceptionForHR(volume.GetMasterVolumeLevelScalar(out var level));
                Marshal.ThrowExceptionForHR(volume.GetMute(out var muted));
                return new AudioEndpointStatus(true, (int)Math.Round(level * 100f), muted);
            });
    }

    public (AudioEndpointStatus Status, bool Verified) SetVolumePercent(int targetPercent)
    {
        var clamped = Math.Clamp(targetPercent, 0, 100);
        AudioEndpointStatus status = new(false, 0, false, "Audio endpoint unavailable.");
        var verified = false;

        status = WithEndpointVolume(volume =>
        {
            var scalar = clamped / 100f;
            var eventCtx = Guid.Empty;
            Marshal.ThrowExceptionForHR(volume.SetMasterVolumeLevelScalar(scalar, ref eventCtx));
            if (clamped > 0)
            {
                _ = volume.SetMute(false, ref eventCtx);
            }

            Marshal.ThrowExceptionForHR(volume.GetMasterVolumeLevelScalar(out var readBack));
            Marshal.ThrowExceptionForHR(volume.GetMute(out var mutedAfter));
            var actualPct = (int)Math.Round(readBack * 100f);
            verified = Math.Abs(actualPct - clamped) <= 2;
            return new AudioEndpointStatus(true, actualPct, mutedAfter);
        });

        return (status, verified && status.IsAvailable);
    }

    public (AudioEndpointStatus Status, bool Verified) AdjustVolumePercent(int deltaPercent)
    {
        var current = GetStatus();
        if (!current.IsAvailable)
        {
            return (current, false);
        }

        return SetVolumePercent(Math.Clamp(current.VolumePercent + deltaPercent, 0, 100));
    }

    public (AudioEndpointStatus Status, bool Verified) SetMute(bool mute)
    {
        var verified = false;
        var status = WithEndpointVolume(volume =>
        {
            var eventCtx = Guid.Empty;
            Marshal.ThrowExceptionForHR(volume.SetMute(mute, ref eventCtx));
            Marshal.ThrowExceptionForHR(volume.GetMute(out var actualMute));
            Marshal.ThrowExceptionForHR(volume.GetMasterVolumeLevelScalar(out var level));
            verified = actualMute == mute;
            return new AudioEndpointStatus(true, (int)Math.Round(level * 100f), actualMute);
        });

        return (status, verified && status.IsAvailable);
    }

    private static AudioEndpointStatus WithEndpointVolume(Func<IAudioEndpointVolume, AudioEndpointStatus> operation)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? endpointObject = null;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            var hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out device);
            if (hr == HResultElementNotFound || device is null)
            {
                return new AudioEndpointStatus(false, 0, false, "No active playback audio device is connected to this PC.");
            }

            Marshal.ThrowExceptionForHR(hr);
            var iid = IidAudioEndpointVolume;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out endpointObject));
            if (endpointObject is not IAudioEndpointVolume volume)
            {
                return new AudioEndpointStatus(false, 0, false, "Windows CoreAudio endpoint volume interface is unavailable.");
            }

            return operation(volume);
        }
        catch (COMException ex)
        {
            return new AudioEndpointStatus(false, 0, false, $"Windows CoreAudio unavailable (0x{ex.HResult:X8}).");
        }
        catch (Exception ex)
        {
            return new AudioEndpointStatus(false, 0, false, $"Audio control failed: {ex.Message}");
        }
        finally
        {
            if (endpointObject is not null && Marshal.IsComObject(endpointObject))
            {
                Marshal.ReleaseComObject(endpointObject);
            }

            if (device is not null && Marshal.IsComObject(device))
            {
                Marshal.ReleaseComObject(device);
            }

            if (enumerator is not null && Marshal.IsComObject(enumerator))
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
    }

    private enum EDataFlow
    {
        Render = 0
    }

    private enum ERole
    {
        Multimedia = 1
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IntPtr ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? ppEndpoint);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);

        int GetMasterVolumeLevel(out float pfLevelDB);

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float pfLevel);

        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
