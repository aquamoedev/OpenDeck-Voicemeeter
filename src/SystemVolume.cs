using System;
using System.Runtime.InteropServices;

namespace OpenDeckVoicemeeter
{
    // One coherent sample from one endpoint. Percent is 0..100, not dB.
    // Polling only calls TryRead. Explicit user controls may set an absolute value,
    // using the endpoint identity from that gesture's read.
    internal interface ISystemVolume
    {
        bool TryRead(out string endpointId, out float percent);
        bool TrySet(string expectedEndpointId, float percent);
    }

    internal sealed class SystemVolume : ISystemVolume
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class EnumeratorClass { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IntPtr collection);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice endpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint clsctx, IntPtr activationParams, [MarshalAs(UnmanagedType.Interface)] out IVolume volume);
            [PreserveSig] int OpenPropertyStore(uint access, out IntPtr store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IVolume
        {
            // Preserve all preceding slots for the native vtable layout.
            [PreserveSig] int RegisterControlChangeNotify(IntPtr callback);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr callback);
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetMasterVolumeLevel(float db, IntPtr context);
            [PreserveSig] int SetMasterVolumeLevelScalar(float scalar, IntPtr context);
            [PreserveSig] int GetMasterVolumeLevel(out float db);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float scalar);
        }

        public bool TryRead(out string endpointId, out float percent)
        {
            return Access(null, 0f, out endpointId, out percent);
        }

        public bool TrySet(string expectedEndpointId, float percent)
        {
            if (String.IsNullOrEmpty(expectedEndpointId) || !(percent >= 0f && percent <= 100f)) return false;
            string ignoredId; float ignoredPercent;
            return Access(expectedEndpointId, percent, out ignoredId, out ignoredPercent);
        }

        private static bool Access(string writeId, float requestedPercent, out string endpointId, out float percent)
        {
            endpointId = null;
            percent = 0;
            IDeviceEnumerator enumerator = null;
            IDevice device = null;
            IVolume volume = null;
            try
            {
                // Resolve eRender/eMultimedia on every poll; retaining the old default
                // would silently let a disconnected/replaced device drive the binding.
                enumerator = (IDeviceEnumerator)new EnumeratorClass();
                if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) < 0 || device == null) return false;
                string id;
                if (device.GetId(out id) < 0 || String.IsNullOrEmpty(id)) return false;
                // Verify identity and operate on THIS device object (do not look up
                // the default again to write; that could target a different endpoint).
                if (writeId != null && !String.Equals(writeId, id, StringComparison.Ordinal)) return false;
                Guid iid = typeof(IVolume).GUID;
                if (device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out volume) < 0 || volume == null) return false;
                if (writeId != null) return volume.SetMasterVolumeLevelScalar(requestedPercent / 100f, IntPtr.Zero) >= 0;
                float scalar;
                if (volume.GetMasterVolumeLevelScalar(out scalar) < 0 || !(scalar >= 0f && scalar <= 1f)) return false;
                endpointId = id;
                percent = scalar * 100f;
                return true;
            }
            catch (COMException) { return false; }
            finally
            {
                if (volume != null) Marshal.ReleaseComObject(volume);
                if (device != null) Marshal.ReleaseComObject(device);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }
    }
}
