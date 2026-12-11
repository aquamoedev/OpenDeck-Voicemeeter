using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace OpenDeckVoicemeeter {
    // All access (including the polling tick) is serialized by the WebSocket event loop.
    internal interface IMixer {
        void Refresh(); string Edition { get; } int Strips { get; } int Buses { get; }
        int Inputs { get; } int Outputs { get; }
        float Gain(bool bus,int i); void Gain(bool bus,int i,float value);
        bool Mute(bool bus,int i); void Mute(bool bus,int i,bool value);
        string Device(bool output,int i); Choice[] Devices(bool output,int i); void Select(bool output,int i,Choice item);
    }
    internal sealed class Choice {
        public string driver {get;set;} public string name {get;set;}
        public Choice(string d,string n){driver=d;name=n;}
    }
    internal static class Fields {
        public static object Value(Map m,string k){object x;return m!=null&&m.TryGetValue(k,out x)?x:null;}
        public static string Text(Map m,string k,string fallback=""){return Value(m,k) as string ?? fallback;}
        public static Map Obj(Map m,string k){return Value(m,k) as Map;}
    }
    internal sealed class Actions {
        const string Prefix="com.local.voicemeeter.";
        readonly IMixer vm; readonly Action<object> emit; readonly JavaScriptSerializer json=new JavaScriptSerializer();
        sealed class Key {
            public string action, title, feedbackValue;
            public bool encoder, visible, feedbackWindows;
            public bool? muted;
            public object context;
            public Map settings;
            public long hold;
        }
        sealed class Pending { public float value; public long until; }
        readonly Func<long> now; // Monotonic milliseconds; injectable for delayed-readback tests.
        const int GainSettleMs=1500; // Three normal refresh intervals. Never retry a write on timeout.
        readonly Dictionary<string,Key> keys=new Dictionary<string,Key>();
        readonly Dictionary<string,Pending> pending=new Dictionary<string,Pending>();
        readonly ISystemVolume windows;
        readonly Dictionary<string,VolumeBinding> bindings=new Dictionary<string,VolumeBinding>();
        long clockwise, counterclockwise, batches, packets;
        public Actions(IMixer mixer,Action<object> send,ISystemVolume system=null,Func<long> clock=null){vm=mixer;emit=send;windows=system;var timer=System.Diagnostics.Stopwatch.StartNew();now=clock??(()=>timer.ElapsedMilliseconds);}
        static string Route(Key k){return k.action=="gain" && Object.Equals(Fields.Value(k.settings,"bindSystemVolume"),true) && Fields.Text(k.settings,"channel").StartsWith("bus:",StringComparison.Ordinal) ? Fields.Text(k.settings,"channel") : null;}
        void PruneBindings(){var wanted=new HashSet<string>(keys.Values.Where(k=>k.visible).Select(Route));foreach(var id in bindings.Keys.Where(id=>!wanted.Contains(id)).ToArray())bindings.Remove(id);}
        VolumeBinding Bound(Key k,Channel c){
            if(!c.bus)return null;string id=c.id;VolumeBinding b;
            if(!bindings.TryGetValue(id,out b)){
                var owner=keys.Values.FirstOrDefault(x=>x.visible && Route(x)==id && (Fields.Text(x.settings,"channelEdition")=="" || Fields.Text(x.settings,"channelEdition")==NormalEdition(vm.Edition)));
                if(owner==null){if(Route(k)!=null)throw new InvalidOperationException("绑定动作必须可见");return null;}
                if(windows==null)throw new InvalidOperationException("系统音量不可用");
                b = new VolumeBinding(vm, windows, muted => SetChannelMute(c, muted));
                bindings.Add(id, b);
                b.Bind(c.index);
            }
            return b;
        }
        static bool Percent(Key k){var u=Fields.Text(k.settings,"gainUnit");if(u=="percent")return true;if(u=="db")return false;if(u!="")throw new FormatException("未知音量单位");return !k.settings.ContainsKey("gainDb")&&!k.settings.ContainsKey("dialStepDb");}
        static float Number(Map s,string name,float fallback,float min,float max){float x;object value=Fields.Value(s,name)??fallback;if(!Single.TryParse(Convert.ToString(value,CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out x)||!(x>=min && x<=max))throw new FormatException(name+" 超出范围");return x;}
        static string FormatGain(bool percent, float db) {
            if (!percent) return db.ToString("0.##", CultureInfo.InvariantCulture) + " dB";
            float level = VolumeScale.ToPercent(db);
            return level > 0 && level < 0.05f ? "<0.1%" : level.ToString("0.#", CultureInfo.InvariantCulture) + "%";
        }
        struct Channel { public bool bus; public int index; public string id; }
        static string NormalEdition(string s){s=(s??"").ToLowerInvariant();return s.Contains("potato")?"potato":s.Contains("banana")?"banana":s=="basic"||s=="standard"||s=="voicemeeter"?"basic":s;}
        Channel ParseChannel(Map settings,bool device){
            string saved=Fields.Text(settings,"channelEdition");
            if(saved!="" && saved!=NormalEdition(vm.Edition)) throw new InvalidOperationException("版本已变更，请重新确认通道");
            string id=Fields.Text(settings,"channel","strip:0"); string[] pair=id.Split(':'); int i;
            if(pair.Length!=2 || (pair[0]!="bus"&&pair[0]!="strip") || !Int32.TryParse(pair[1],NumberStyles.None,CultureInfo.InvariantCulture,out i)) throw new FormatException("通道格式不正确");
            bool b=pair[0]=="bus"; int count=device?(b?vm.Outputs:vm.Inputs):(b?vm.Buses:vm.Strips);
            if(i<0||i>=count) throw new InvalidOperationException(device?"此通道不支持硬件设备":"当前版本没有此通道");
            return new Channel{bus=b,index=i,id=id};
        }
        string Label(Channel c,bool device){if(!c.bus)return "IN "+(c.index+1);if(device)return "A"+(c.index+1);int physical=vm.Buses==2?1:vm.Outputs;return c.index<physical?"A"+(c.index+1):"B"+(c.index-physical+1);}
        void Title(Key k, string title) {
            if (k.title == title) return;
            emit(new { @event = "setTitle", context = k.context, payload = new { title, target = 0 } });
            k.title = title;
        }
        void Feedback(Key k, string title, string value) {
            if (k.title == title && k.feedbackValue == value) return;
            var payload = new Map { { "title", title }, { "value", value } };
            if (k.muted.HasValue) payload["icon"] = k.muted.Value ? "icons/mute.png" : "icons/gain.png";
            emit(new { @event = "setFeedback", context = k.context, payload });
            k.title = title;
            k.feedbackValue = value;
        }
        void Status(Key k, string button, string dial) {
            if (k.encoder) {
                Feedback(k, dial, "");
                k.feedbackWindows = false;
            } else Title(k, button);
        }
        string DialTitle(Channel c, bool windows, bool muted) {
            return Label(c, false) + (windows ? " Win" : "") + (muted ? " MUTE" : "");
        }
        bool IsMuted(Channel c) {
            return Effective(MuteId(c), vm.Mute(c.bus, c.index) ? 1 : 0) >= 0.5f;
        }
        void SetMuteState(Key k, bool muted) {
            if (k.muted == muted) return;
            // Update state 0 for OpenDeck profiles saved with a single keypad state.
            if (!k.encoder) {
                // OpenDeck's setImage handler resolves the DPI suffix and extension.
                string image = muted ? "icons/mute" : k.action == "mute" ? "icons/unmute" : null;
                emit(new { @event = "setImage", context = k.context, payload = new { state = 0, image } });
            }
            emit(new { @event = "setState", context = k.context, payload = new { state = muted ? 1 : 0 } });
            k.muted = muted;
        }
        void ShowMute(Key k, Channel c, bool muted) {
            SetMuteState(k, muted);
            Title(k, Label(c, false) + (muted ? "\n已静音" : "\n未静音"));
        }
        void ShowGain(Key k, Channel c, float db, bool bound) {
            bool percent = Percent(k);
            bool muted = k.muted ?? false;
            // Keep the last mute indication if a valid gain arrives without a mute read.
            try {
                muted = IsMuted(c);
                SetMuteState(k, muted);
            } catch (InvalidOperationException) { }
            if (!k.encoder) {
                Title(k, Label(c, false) + "\n" + FormatGain(percent, db) + (bound ? " · Win" : ""));
                return;
            }
            Feedback(k, DialTitle(c, bound, muted), FormatGain(percent, db));
            k.feedbackWindows = bound;
        }
        static string Short(string s){var info=new StringInfo(s??"");return info.LengthInTextElements>10?info.SubstringByTextElements(0,9)+"…":info.String;}
        void Display(Key k){
            if(k.hold>now())return;
            bool dev=k.action=="device"; var c=ParseChannel(k.settings,dev); string status;
            if(dev){string name=vm.Device(c.bus,c.index);status=String.IsNullOrWhiteSpace(name)?"未分配":Short(name);}
            else if (k.action == "mute") {
                ShowMute(k, c, IsMuted(c));
                return;
            }
            else {
                var b = Bound(k, c);
                float db = b == null ? Effective(GainId(c), vm.Gain(c.bus, c.index)) : VolumeScale.ToDb(Effective(b.WindowsKey, b.SampledPercent));
                ShowGain(k, c, db, b != null);
                return;
            }
            Title(k,Label(c,dev)+"\n"+status);
        }
        public void Tick(){
            if(keys.Count==0)return;
            try{vm.Refresh();}catch(Exception){pending.Clear();foreach(var b in bindings.Values)b.Offline();foreach(var k in keys.Values)if(k.hold<=now())Status(k,"VM 离线","VM OFFLINE");return;}
            foreach(var b in bindings.Values)b.Tick();
            foreach(var k in keys.Values){if(!k.visible)continue;try{Display(k);}catch(Exception){Status(k,Route(k)==null?"检查通道":"检查绑定\n请重新确认",Route(k)==null?"CHECK CHANNEL":"CHECK BINDING");}}
        }
        // Remote writes are asynchronous. Two quick presses must not both act on the old reading.
        float Effective(string id,float actual){Pending p;if(pending.TryGetValue(id,out p)&&now()<p.until && Math.Abs(actual-p.value)>0.001f)return p.value;pending.Remove(id);return actual;}
        void Remember(string id,float v,int ms=350){pending[id]=new Pending{value=v,until=now()+ms};}
        static Choice[] ReadChoices(Map s){
            IEnumerable list=Fields.Value(s,"devices") as IList;
            if(list==null)throw new FormatException("请在配置中添加设备");
            var items=new List<Choice>();foreach(var item in list){Map m=item as Map;string d=Fields.Text(m,"driver"),n=Fields.Text(m,"name");
                if(String.IsNullOrWhiteSpace(n)||String.IsNullOrWhiteSpace(d))throw new FormatException("设备配置不完整");
                // The Remote API's current Device.name cannot distinguish two drivers with the same name.
                if(items.Any(x=>String.Equals(x.name,n,StringComparison.OrdinalIgnoreCase)))throw new FormatException("循环列表中的设备名称必须唯一");items.Add(new Choice(d,n));}
            if(items.Count==0)throw new FormatException("请在配置中添加设备");return items.ToArray();
        }
        string GainId(Channel c){return vm.Edition+":gain:"+c.id;}
        string MuteId(Channel c){return vm.Edition+":mute:"+c.id;}
        void WriteMute(Channel c, bool muted) {
            vm.Mute(c.bus, c.index, muted);
            Remember(MuteId(c), muted ? 1 : 0);
        }
        void SetChannelMute(Channel c, bool muted) {
            if (IsMuted(c) != muted) WriteMute(c, muted);
        }
        void ApplyGain(Key k, Channel c, bool relative, float value) {
            bool percent = Percent(k);
            var binding = Bound(k, c);
            string key = GainId(c);
            float current, currentPercent;
            if (binding == null) {
                current = VolumeScale.ClampDb(Effective(key, vm.Gain(c.bus, c.index)));
                currentPercent = VolumeScale.ToPercent(current);
            } else {
                float sampled = binding.ReadPercent();
                key = binding.WindowsKey;
                currentPercent = Effective(key, sampled);
                current = VolumeScale.ToDb(currentPercent);
            }

            float currentLevel = percent ? currentPercent : current;
            float level = relative ? currentLevel + value : value;
            float target;
            if (percent && relative && binding == null) target = VolumeScale.StepDb(current, value);
            else target = percent ? VolumeScale.ToDb(level) : VolumeScale.ClampDb(level);
            if (binding == null) {
                vm.Gain(c.bus, c.index, target);
                Remember(key, target, GainSettleMs);
            } else {
                float systemPercent = percent ? VolumeScale.ClampPercent(level) : VolumeScale.ToPercent(target);
                binding.SetPercent(systemPercent);
                Remember(key, systemPercent, GainSettleMs);
                pending.Remove(GainId(c));
            }

            // Apply mute only after this gesture's gain write succeeds. Lowering a
            // manually muted channel above the floor keeps it muted.
            if (target == VolumeScale.MinDb) {
                SetChannelMute(c, true);
            } else if (level > currentLevel && target > current) {
                SetChannelMute(c, false);
            }
            ShowGain(k, c, target, binding != null);
        }
        void Rotate(Key k,int ticks){
            bool pct=Percent(k);float step=Number(k.settings,pct?"dialStepPercent":"dialStepDb",1,0.1f,pct?100f:12f);
            vm.Refresh();ApplyGain(k,ParseChannel(k.settings,false),true,ticks*step);batches++;
            k.hold=now()+250;
        }
        void Press(Key k){
            vm.Refresh();bool dev=k.action=="device";var c=ParseChannel(k.settings,dev);
            if (k.action == "mute" || k.encoder) {
                bool muted = !IsMuted(c);
                WriteMute(c, muted);
                if (k.encoder) {
                    SetMuteState(k, muted);
                    Feedback(k, DialTitle(c, k.feedbackWindows, muted), k.feedbackValue ?? "");
                } else ShowMute(k, c, muted);
            } else if(k.action=="gain"){
                bool pct=Percent(k);string mode=Fields.Text(k.settings,"gainMode","step");bool rel=mode=="step";
                if(!rel && mode!="set")throw new FormatException("未知增益模式");
                float value=Number(k.settings,pct?"gainPercent":"gainDb",rel?-3:0,pct?(rel?-100:0):(rel?-72:-60),pct?100:(rel?72:12));
                ApplyGain(k,c,rel,value);
            }else{
                var items=ReadChoices(k.settings);int at=-1;
                if(items.Length>1){string current=vm.Device(c.bus,c.index);at=Array.FindIndex(items,x=>String.Equals(x.name,current,StringComparison.OrdinalIgnoreCase));}
                Choice choice=items[(at+1)%items.Length];
                vm.Select(c.bus,c.index,choice);
                VolumeBinding binding;
                if (c.bus && bindings.TryGetValue(c.id, out binding)) binding.OutputSelected();
                pending.Remove(GainId(c));
                Title(k,Label(c,true)+"\n切换中");
            }
            k.hold=now()+(dev?500:250);
        }
        void Inspector(Key k,Map p){
            string req=Fields.Text(p,"request");var reply=new Map{{"request",req}};
            if(req!="status"&&req!="devices")return;
            if(req=="status")reply["dialStats"]="旋钮累计：右 "+clockwise+" 格，左 "+counterclockwise+" 格；收到 "+packets+" 包，成功 "+batches+" 批";
            if(req=="devices"){reply["channel"]=Fields.Text(p,"channel","strip:0");reply["devices"]=new Choice[0];}
            try{vm.Refresh();if(req=="status"){reply["edition"]=vm.Edition;reply["stripCount"]=vm.Strips;reply["busCount"]=vm.Buses;reply["hardwareInCount"]=vm.Inputs;reply["hardwareOutCount"]=vm.Outputs;}
                else{var c=ParseChannel(p,true);reply["devices"]=vm.Devices(c.bus,c.index);}}
            catch(Exception e){reply["error"]=e.Message;}
            emit(new {@event="sendToPropertyInspector",action=Prefix+k.action,context=k.context,payload=reply});
        }
        public void Handle(Map m){var raw=Fields.Value(Fields.Obj(m,"payload"),"ticks");int n=raw is int && (int)raw>=Int16.MinValue && (int)raw<=Int16.MaxValue?(int)raw:0;Dispatch(m,n,n==0?0:1);}
        public void Dispatch(Map m,int ticks,int packetCount){
            string ev=Fields.Text(m,"event");object ctx=Fields.Value(m,"context");if(ctx==null)return;string id=json.Serialize(ctx);
            if(ev=="willDisappear"){keys.Remove(id);PruneBindings();return;}
            if(ev!="willAppear"&&ev!="didReceiveSettings"&&ev!="keyDown"&&ev!="dialRotate"&&ev!="dialDown"&&ev!="sendToPlugin")return;
            Key k;keys.TryGetValue(id,out k);string a=Fields.Text(m,"action",k==null?"":Prefix+k.action);
            if(a!=Prefix+"gain"&&a!=Prefix+"mute"&&a!=Prefix+"device")return;
            if(k==null||Prefix+k.action!=a)k=new Key{action=a.Substring(Prefix.Length),context=ctx,settings=new Map()};
            Map p=Fields.Obj(m,"payload"),s=Fields.Obj(p,"settings");if(s!=null)k.settings=s;
            bool dialEvent = ev == "dialRotate" || ev == "dialDown";
            if (dialEvent && (k.action != "gain" || Fields.Text(p, "controller", "Encoder") != "Encoder")) return;
            if (dialEvent || Fields.Text(p,"controller") == "Encoder") k.encoder = true;
            if(ev=="sendToPlugin"){Inspector(k,p);return;}
            if(ev=="willAppear"||ev=="didReceiveSettings"){if(ev=="willAppear")k.visible=true;k.title=null;k.feedbackValue=null;k.feedbackWindows=false;k.muted=null;k.hold=0;keys[id]=k;PruneBindings();return;}
            try{if(ev=="dialRotate"){if(ticks==0)return;packets+=packetCount;if(ticks>0)clockwise+=ticks;else counterclockwise-=(long)ticks;Rotate(k,ticks);}else if(ev=="dialDown"||!k.encoder)Press(k);}catch(Exception e){Status(k,"未执行\n检查配置","CHECK CONFIG");k.hold=now()+2000;emit(new {@event="showAlert",context=ctx});emit(new {@event="logMessage",payload=new {message="Voicemeeter: "+e.Message}});}
        }
    }
}
