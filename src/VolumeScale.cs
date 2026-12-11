using System;

namespace OpenDeckVoicemeeter {
    // Linear amplitude between the VM fader floor and unity. Unlike a clamped log(p),
    // this is invertible even in the bottom 0.1%, so a fine dial can leave zero.
    internal static class VolumeScale {
        public static float ToDb(float percent) {
            double p=Math.Max(0,Math.Min(100,percent));
            return (float)(20*Math.Log10(0.001 + 0.999*p/100));
        }
        public static float ToPercent(float db) {
            if(db<=-60)return 0; if(db>=0)return 100;
            return (float)((Math.Pow(10,db/20.0)-0.001)*100/0.999);
        }
    }
}
