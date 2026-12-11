using System;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace OpenDeckVoicemeeter {
    // Only contiguous equivalent, same-direction packets are interchangeable. A reversal
    // must flush first because clamping at a fader stop is not commutative.
    internal sealed class DialBurst {
        readonly Action<Map,int,int> dispatch;
        readonly JavaScriptSerializer json=new JavaScriptSerializer();
        Map first; string identity; int ticks,count;
        public long Due {get;private set;}
        public DialBurst(Action<Map,int,int> dispatch){this.dispatch=dispatch;Due=Int64.MaxValue;}
        public void Flush(){if(first==null)return;var m=first;int t=ticks,n=count;first=null;identity=null;count=ticks=0;Due=Int64.MaxValue;dispatch(m,t,n);}
        public void Add(Map m,long now){
            Map p=Fields.Obj(m,"payload");object raw=Fields.Value(p,"ticks");
            if(Fields.Text(m,"event")!="dialRotate" || !(raw is int) || (int)raw<Int16.MinValue || (int)raw>Int16.MaxValue || (int)raw==0){Flush();dispatch(m,0,0);return;}
            int t=(int)raw;string key=json.Serialize(new object[]{Fields.Value(m,"context"),Fields.Value(m,"action"),Fields.Value(p,"controller"),Fields.Value(p,"settings")});
            if(first!=null && (now>=Due || identity!=key || Math.Sign(ticks)!=Math.Sign(t) || count>=1024))Flush();
            if(first==null){first=m;identity=key;Due=now+16;}
            ticks+=t;count++;
        }
    }
}
