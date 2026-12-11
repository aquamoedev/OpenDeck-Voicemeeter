using System;

namespace OpenDeckVoicemeeter
{
    // While enabled, a visible binding follows the Windows default multimedia endpoint.
    // The caller serializes access and refreshes the mixer before each operation.
    internal sealed class VolumeBinding
    {
        private readonly IMixer mixer;
        private readonly ISystemVolume windows;
        private string edition, endpoint, outputDevice;
        private int bus = -1;
        private float lastPercent, sampledPercent;
        private bool haveBaseline, syncRoute;
        private const float PercentTolerance = 0.01f, DbTolerance = 0.05f;

        public VolumeBinding(IMixer mixer, ISystemVolume windows)
        {
            if (mixer == null) throw new ArgumentNullException("mixer");
            if (windows == null) throw new ArgumentNullException("windows");
            this.mixer = mixer;
            this.windows = windows;
        }

        public string WindowsKey { get { return "windows:" + endpoint; } }
        public float SampledPercent
        {
            get
            {
                if (!haveBaseline) throw new InvalidOperationException("等待播放设备恢复");
                return sampledPercent;
            }
        }

        public void Bind(int index)
        {
            if (index < 0 || index >= mixer.Buses || String.IsNullOrEmpty(mixer.Edition))
                throw new InvalidOperationException("没有可绑定的总线，请确认 Voicemeeter 已连接");
            bus = index;
            edition = mixer.Edition;
            syncRoute = true;
            Synchronize();
        }

        public void OutputSelected() { syncRoute = true; }

        // After a temporary outage on the same route, establish a new baseline.
        public void Offline() { haveBaseline = false; }

        public float ReadPercent()
        {
            try
            {
                if (bus < 0 || bus >= mixer.Buses || !String.Equals(edition, mixer.Edition, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Voicemeeter 版本或总线已变更，请重新确认通道");
                string device = bus < mixer.Outputs ? mixer.Device(true, bus) ?? "" : null;
                string id;
                float percent;
                if (!windows.TryRead(out id, out percent) || String.IsNullOrEmpty(id) || !(percent >= 0f && percent <= 100f))
                    throw new InvalidOperationException("默认播放设备不可用");

                if (!String.Equals(device, outputDevice, StringComparison.Ordinal) || !String.Equals(id, endpoint, StringComparison.Ordinal))
                    syncRoute = true;
                outputDevice = device;
                endpoint = id;
                if (!haveBaseline) lastPercent = percent;
                haveBaseline = true;
                sampledPercent = percent;
                return percent;
            }
            catch { Offline(); throw; }
        }

        // Use the endpoint sampled for this gesture. If the default changed since that
        // sample, the next poll adopts it and a subsequent gesture can control it.
        public void SetPercent(float percent)
        {
            if (!(percent >= 0f && percent <= 100f)) throw new ArgumentOutOfRangeException("percent");
            if (!haveBaseline || !windows.TrySet(endpoint, percent))
            {
                Offline();
                throw new InvalidOperationException("默认设备已改变或音量设置失败");
            }
        }

        private void Synchronize()
        {
            float percent = ReadPercent();
            if (!syncRoute && Math.Abs(percent - lastPercent) <= PercentTolerance) return;

            float target = VolumeScale.ToDb(percent);
            float current = mixer.Gain(true, bus);
            if (Single.IsNaN(current) || Single.IsInfinity(current))
                throw new InvalidOperationException("无效的总线增益");
            lastPercent = percent;
            if (Math.Abs(current - target) > DbTolerance) mixer.Gain(true, bus, target);
            syncRoute = false;
        }

        public void Tick()
        {
            try { Synchronize(); }
            catch (Exception) { Offline(); }
        }
    }
}
