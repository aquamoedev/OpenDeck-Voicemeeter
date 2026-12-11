using System;
using System.Linq;
namespace OpenDeckVoicemeeter {
    internal sealed class LocalMixer:IMixer {
        readonly VmRemote api;
        public LocalMixer(VmRemote vm){api=vm;}
        public void Refresh(){if(!api.Connect())throw new InvalidOperationException(api.LastError);}
        public string Edition{get{return api.Edition;}} public int Strips{get{return api.StripCount;}} public int Buses{get{return api.BusCount;}}
        public int Inputs{get{return api.HardwareInCount;}}public int Outputs{get{return api.HardwareOutCount;}}
        public float Gain(bool b,int i){return api.GetGain(b,i);} public void Gain(bool b,int i,float value){api.SetGain(b,i,value);}
        public bool Mute(bool b,int i){return api.GetMute(b,i);}public void Mute(bool b,int i,bool value){api.SetMute(b,i,value);}
        public string Device(bool b,int i){return api.GetDeviceName(b,i);}
        public Choice[] Devices(bool b,int i){return api.GetDevices(b).Where(d=>d.Supports(b,i)).Select(d=>new Choice(d.Driver,d.Name)).ToArray();}
        public void Select(bool b,int i,Choice item){
            // Resolve against a fresh enumeration: never send stale, unavailable, or arbitrary driver keys.
            var matches=api.GetDevices(b).Where(d=>d.Supports(b,i)&&String.Equals(d.Driver,item.driver,StringComparison.OrdinalIgnoreCase)&&String.Equals(d.Name,item.name,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(matches.Length==0)throw new InvalidOperationException("找不到已配置的设备，请刷新设备列表："+item.name);
            if(matches.Length!=1)throw new InvalidOperationException("存在同驱动同名设备，请先在 Windows 中区分设备名称："+item.name);
            api.SetDevice(b,i,matches[0]);
        }
    }
}
