using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace OpenDeckVoicemeeter
{
    // The W APIs enumerate a public name plus a driver type. HardwareId is useful for
    // remembering an endpoint, but the SDK accepts only the PUBLIC NAME on selection.
    public sealed class VmDevice
    {
        public string Name { get; private set; }
        public string Driver { get; private set; }
        public string HardwareId { get; private set; }
        public bool Output { get; private set; }

        internal VmDevice(bool output, string driver, string name, string hardwareId)
        {
            Output = output; Driver = driver; Name = name; HardwareId = hardwareId;
        }

        // Combine this with the connected edition's HardwareInCount/HardwareOutCount.
        public bool Supports(bool output, int index)
        {
            return index >= 0 && Output == output && (Driver != "asio" || (output && index == 0));
        }

        public override string ToString() { return Driver.ToUpperInvariant() + ": " + Name; }
    }

    // One instance per client process. Call Connect() on the controller's poll/action
    // thread before reading or writing: it refreshes the SDK's parameter snapshot.
    // It is safe to retry Connect() while the mixer is stopped or changes edition.
    public sealed class VmRemote : IDisposable
    {
        private readonly object gate = new object();
        private VmNative api;
        private bool loggedIn, disposed;
        private int kind;
        private string error = "";

        public string LastError { get { lock (gate) return error; } }
        public string Edition { get { lock (gate) return kind == 1 ? "Basic" : kind == 2 ? "Banana" : kind == 3 ? "Potato" : ""; } }
        public int StripCount { get { lock (gate) return kind == 1 ? 3 : kind == 2 ? 5 : kind == 3 ? 8 : 0; } }
        public int BusCount { get { lock (gate) return kind == 1 ? 2 : kind == 2 ? 5 : kind == 3 ? 8 : 0; } }
        public int HardwareInCount { get { lock (gate) return kind == 1 ? 2 : kind == 2 ? 3 : kind == 3 ? 5 : 0; } }
        // Basic has A and B *mix buses*, not separate A1/A2 mix buses. Only expose
        // its documented physical bus A here; never treat the virtual B as A2.
        public int HardwareOutCount { get { lock (gate) return kind == 1 ? 1 : kind == 2 ? 3 : kind == 3 ? 5 : 0; } }

        public bool Connect()
        {
            lock (gate)
            {
                CheckDisposed();
                try
                {
                    if (api == null) api = new VmNative();
                    if (!loggedIn)
                    {
                        int login = api.Login();
                        if (login != 0 && login != 1) return Offline("VBVMR_Login returned " + login);
                        // Both 0 and 1 register the client. Never repeatedly log in or
                        // start Voicemeeter when login returns 1 (mixer not running).
                        loggedIn = true;
                    }
                    int dirty = api.Dirty();
                    if (dirty < 0) return Offline("Voicemeeter is unavailable (VBVMR_IsParametersDirty: " + dirty + "). Start Voicemeeter and retry.");
                    int nextKind;
                    int rc = api.GetTypeCode(out nextKind);
                    if (rc != 0) return Offline("VBVMR_GetVoicemeeterType returned " + rc);
                    if (nextKind < 1 || nextKind > 3) return Offline("Unsupported or not-yet-ready Voicemeeter type: " + nextKind);
                    kind = nextKind;
                    error = "";
                    return true;
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is System.ComponentModel.Win32Exception ||
                        ex is EntryPointNotFoundException || ex is DllNotFoundException || ex is BadImageFormatException ||
                        ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is PlatformNotSupportedException)) throw;
                    return Offline(ex.Message);
                }
            }
        }

        private bool Offline(string reason) { kind = 0; error = reason; return false; }
        private void CheckDisposed() { if (disposed) throw new ObjectDisposedException("VmRemote"); }
        private void Ready()
        {
            CheckDisposed();
            if (kind == 0) throw new InvalidOperationException(error.Length == 0 ? "Call Connect() before accessing Voicemeeter." : error);
        }

        private string Channel(bool bus, int index, bool hardware)
        {
            Ready();
            int count = hardware ? (bus ? HardwareOutCount : HardwareInCount) : (bus ? BusCount : StripCount);
            if (index < 0 || index >= count)
                throw new ArgumentOutOfRangeException("index", "Unavailable " + (hardware ? "hardware " : "") + (bus ? "bus" : "strip") + " on " + Edition + ".");
            return (bus ? "Bus[" : "Strip[") + index.ToString(CultureInfo.InvariantCulture) + "]";
        }

        private void Check(int rc, string operation)
        {
            if (rc == 0) return;
            error = operation + " failed (Voicemeeter return " + rc.ToString(CultureInfo.InvariantCulture) + ").";
            throw new InvalidOperationException(error);
        }

        private float ReadFloat(string key)
        {
            float value;
            Check(api.GetFloat(key, out value), key);
            return value;
        }

        public float GetGain(bool bus, int index)
        {
            lock (gate) return ReadFloat(Channel(bus, index, false) + ".Gain");
        }

        public void SetGain(bool bus, int index, float db)
        {
            lock (gate)
            {
                string key = Channel(bus, index, false) + ".Gain";
                if (float.IsNaN(db) || db < -60f || db > 12f) throw new ArgumentOutOfRangeException("db", "Gain must be -60 to +12 dB.");
                Check(api.SetFloat(key, db), key);
            }
        }

        public bool GetMute(bool bus, int index)
        {
            lock (gate) return ReadFloat(Channel(bus, index, false) + ".Mute") != 0f;
        }

        public void SetMute(bool bus, int index, bool mute)
        {
            lock (gate)
            {
                string key = Channel(bus, index, false) + ".Mute";
                Check(api.SetFloat(key, mute ? 1f : 0f), key);
            }
        }

        public string GetDeviceName(bool output, int index)
        {
            lock (gate)
            {
                string key = Channel(output, index, true) + ".Device.name";
                var value = new StringBuilder(512);
                Check(api.GetString(key, value), key);
                return value.ToString();
            }
        }

        public VmDevice[] GetDevices(bool output)
        {
            lock (gate)
            {
                Ready();
                int count = (output ? api.OutputCount : api.InputCount)();
                if (count < 0) Check(count, (output ? "Output" : "Input") + "_GetDeviceNumber");
                var desc = output ? api.OutputDesc : api.InputDesc;
                var result = new List<VmDevice>();
                for (int i = 0; i < count; ++i)
                {
                    int type;
                    var name = new StringBuilder(512);
                    var id = new StringBuilder(512);
                    int rc = desc(i, out type, name, id);
                    // A stale/hot-unplugged enumeration must not silently alter a cycle.
                    Check(rc, (output ? "Output" : "Input") + "_GetDeviceDescW[" + i + "]");
                    string driver = type == 1 ? "mme" : type == 3 ? "wdm" : type == 4 ? "ks" : type == 5 && output ? "asio" : null;
                    if (driver != null && name.Length > 0) result.Add(new VmDevice(output, driver, name.ToString(), id.ToString()));
                }
                return result.ToArray();
            }
        }

        // Success is acknowledgement by the SDK, NOT proof the OS opened the endpoint.
        public void SetDevice(bool output, int index, VmDevice device)
        {
            lock (gate)
            {
                string channel = Channel(output, index, true);
                if (device == null) throw new ArgumentNullException("device");
                if (!device.Supports(output, index)) throw new ArgumentException("Incompatible device direction or ASIO on a slot other than A1.", "device");
                string key = channel + ".Device." + device.Driver;
                Check(api.SetString(key, device.Name), key);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true; kind = 0;
                try { if (loggedIn) api.Logout(); }
                finally { loggedIn = false; if (api != null) api.Dispose(); api = null; }
            }
        }
    }
}
