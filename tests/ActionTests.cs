using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace OpenDeckVoicemeeter {
    // Intentionally never creates VmRemote: these tests cannot modify the local mixer.
    internal static class ActionTests {
        sealed class Mock:IMixer {
            public string Edition{get{return "Banana";}} public int Strips{get{return 5;}} public int Buses{get{return 5;}} public int Inputs{get{return 3;}} public int Outputs{get{return 3;}}
            public bool online=true,stale=false;public float gain=-5,staleGain=-5;public bool muted, staleMute, staleMuted;public string selected="音箱";public int writes;
            public string last;public void Refresh(){if(!online)throw new Exception("offline");}
            public bool individual;public readonly Dictionary<string,float> channels=new Dictionary<string,float>();
            public float Gain(bool b,int i){if(stale)return staleGain;if(!individual)return gain;float value;return channels.TryGetValue((b?"B":"I")+i,out value)?value:-5;}
            public void Gain(bool b,int i,float v){last=(b?"B":"I")+i;gain=v;channels[last]=v;writes++;}
            public bool Mute(bool b,int i){return staleMute ? staleMuted : muted;}public void Mute(bool b,int i,bool v){last=(b?"B":"I")+i;muted=v;writes++;}
            public string Device(bool b,int i){return selected;}public Choice[] Devices(bool b,int i){return new[]{new Choice("wdm","耳机"),new Choice("wdm","音箱")};}
            public void Select(bool b,int i,Choice item){if(!Devices(b,i).Any(d=>d.name==item.name&&d.driver==item.driver))throw new Exception("unplugged");selected=item.name;last=(b?"B":"I")+i;writes++;}
        }
        static Mock m=new Mock();static List<Map> sent=new List<Map>();static JavaScriptSerializer json=new JavaScriptSerializer();static Actions a=new Actions(m,o=>sent.Add((Map)json.DeserializeObject(json.Serialize(o))));static int count;
        static void Check(bool ok,string s){if(!ok)throw new Exception(s);Console.WriteLine("PASS "+s);count++;}
        static Map Msg(string ev,string act,string ctx,object payload){return (Map)json.DeserializeObject(json.Serialize(new {@event=ev,action="com.local.voicemeeter."+act,context=ctx,payload=payload}));}
        static void Event(string ev,string act,string ctx,string payload){a.Handle(Msg(ev,act,ctx,json.DeserializeObject(payload)));}
        static bool Near(float v,float expected){return Math.Abs(v-expected)<0.002f;}
        static Map RotateMsg(string context,int ticks,object settings){return Msg("dialRotate","gain",context,new {controller="Encoder",ticks=ticks,settings=settings});}
        sealed class MockWindows:ISystemVolume {
            public string id="endpoint-A",swapOnSet;public float value=50;public bool available=true;public int writes;
            public bool TryRead(out string endpointId,out float percent){endpointId=id;percent=value;return available;}
            public bool TrySet(string expectedEndpointId,float percent){if(swapOnSet!=null){id=swapOnSet;swapOnSet=null;}if(id!=expectedEndpointId||!available)return false;value=percent;writes++;return true;}
        }
        static void Key(string act,string settings){Event("keyDown",act,"test","{\"settings\":"+settings+"}");}
        static int Alerts(){return sent.Count(x=>Fields.Text(x,"event")=="showAlert");}
        static void PercentTests(){
            Check(VolumeScale.ToDb(-1)==-60 && VolumeScale.ToDb(101)==12 && VolumeScale.ToPercent(-72)==0 && VolumeScale.ToPercent(12)==100,"percentage spans -60 to +12 dB");
            Check(VolumeScale.ToDb(50)==-24 && Near(VolumeScale.ToPercent(0),100f*60f/72f),"50% is -24 dB and unity is about 83.3%");
            Check(VolumeScale.ToDb(0.1f)>-60 && Near(VolumeScale.ToPercent(VolumeScale.ToDb(0.1f)),0.1f),"fine percent step can leave silence");
            var mix=new Mock{individual=true};var engine=new Actions(mix,o=>{});var settings=new {channel="strip:1",dialStepPercent=0.1};
            mix.channels["I1"]=-60;engine.Handle(RotateMsg("fine",1,settings));Check(Near(VolumeScale.ToPercent(mix.gain),0.1f),"unbound default encoder 0.1 percent step from zero");
            engine.Handle(RotateMsg("fine",-1,settings));Check(mix.gain==-60&&mix.muted,"one fine step down from 0.1% reaches zero and mutes");
            engine.Handle(RotateMsg("fine",32767,settings));Check(mix.gain==12&&!mix.muted,"turning up from zero unmutes and stops at +12 dB");
            engine.Handle(Msg("keyDown","gain","pctkey",new {settings=new {channel="bus:0",gainMode="set",gainPercent=50}}));Check(Near(mix.gain,VolumeScale.ToDb(50)),"new absolute key uses percentage");
            engine.Handle(Msg("keyDown","gain","pctkey",new {settings=new {channel="bus:0",gainMode="step",gainPercent=-0.1}}));Check(Near(VolumeScale.ToPercent(mix.gain),49.9f),"percentage key applies a fractional relative step");
        }
        static void VolumeMuteTests() {
            var mix = new Mock { staleMute = true };
            var messages = new List<Map>();
            var engine = new Actions(mix, o => messages.Add((Map)json.DeserializeObject(json.Serialize(o))), clock: () => 0);
            var low = new { channel = "strip:1", gainMode = "set", gainPercent = 0 };
            var raised = new { channel = "strip:1", dialStepPercent = 0.1 };
            engine.Handle(Msg("keyDown", "gain", "button", new { settings = low }));
            Check(mix.gain == -60 && mix.muted && messages.Any(m => Fields.Text(m, "event") == "setState"
                && (int)Fields.Obj(m, "payload")["state"] == 1), "fixed 0% sets the floor and the mute state immediately");
            engine.Handle(RotateMsg("dial", 1, raised));
            Check(mix.writes == 4 && !mix.muted && Near(mix.gain, -59.928f)
                && Fields.Text(Fields.Obj(messages.Last(), "payload"), "value") == "0.1%", "first upward tick clears pending mute before mixer readback");

            mix = new Mock { gain = -20, muted = true };
            engine = new Actions(mix, o => {});
            var db = new { channel = "strip:1", gainUnit = "db", dialStepDb = 1 };
            engine.Handle(RotateMsg("dial", -1, db));
            Check(mix.gain == -21 && mix.muted && mix.writes == 1, "lowering a manually muted channel above the floor keeps mute");
            engine.Handle(RotateMsg("dial", 1, db));
            Check(mix.gain == -20 && !mix.muted, "raising dB gain clears channel mute");
            engine.Handle(RotateMsg("dial", -40, db));
            Check(mix.gain == -60 && mix.muted, "direct dB adjustment to the floor also mutes");
        }
        static void BoundVolumeMuteTests() {
            var mix = new Mock();
            var win = new MockWindows { value = 0.005f };
            var engine = new Actions(mix, o => {}, win);
            var settings = new { channel = "bus:0", bindSystemVolume = true, dialStepPercent = 0.1 };
            engine.Handle(Msg("willAppear", "gain", "dial", new { controller = "Encoder", settings }));
            engine.Tick();
            engine.Handle(RotateMsg("dial", -1, settings));
            engine.Tick();
            Check(win.value == 0 && mix.gain == -60 && mix.muted && mix.last == "B0", "bound dial reaches exact floor and mutes the selected bus");
            engine.Handle(RotateMsg("dial", 1, settings));
            engine.Tick();
            Check(Near(win.value, 0.1f) && Near(mix.gain, -59.928f) && !mix.muted, "first Windows volume step from zero unmutes the bus");
            engine.Handle(RotateMsg("dial", 1000, settings));
            engine.Tick();
            Check(win.value == 100 && mix.gain == 12 && !mix.muted, "Windows volume at 100% synchronizes to +12 dB");
        }
        static void TaskbarMuteTests() {
            var mix = new Mock { muted = true };
            var win = new MockWindows { value = 40 };
            var engine = new Actions(mix, o => {}, win);
            var settings = new { channel = "bus:1", bindSystemVolume = true };
            engine.Handle(Msg("willAppear", "gain", "dial", new { controller = "Encoder", settings }));
            engine.Tick();
            win.value = 25; engine.Tick();
            Check(mix.muted, "lowering taskbar volume above zero preserves manual mute");
            win.value = 26; engine.Tick();
            Check(!mix.muted, "raising taskbar volume clears manual mute");
            win.value = 0; engine.Tick();
            Check(mix.muted && mix.last == "B1" && mix.gain == -60, "taskbar zero mutes the bound bus");
            int writes = mix.writes; engine.Tick();
            Check(mix.writes == writes, "unchanged taskbar zero does not repeat mute writes");
            win.value = 0.005f; engine.Tick();
            Check(!mix.muted && mix.gain > -60 && win.writes == 0, "first positive taskbar step restores audio without writing Windows");
            engine.Handle(RotateMsg("dial", 1, settings));
            engine.Handle(Msg("dialDown", "gain", "dial", new { controller = "Encoder", settings }));
            engine.Tick();
            Check(mix.muted, "polling a dial write preserves a subsequent manual mute");
        }
        static void FeedbackTests(bool bound){
            long time=1;var mix=new Mock{stale=true,staleGain=VolumeScale.ToDb(40)};var win=new MockWindows{value=40};var values=new List<string>();
            var engine=new Actions(mix,o=>{var msg=(Map)json.DeserializeObject(json.Serialize(o));if(Fields.Text(msg,"event")=="setFeedback")values.Add(Fields.Text(Fields.Obj(msg,"payload"),"value"));},win,()=>time);
            var s=new {channel="bus:0",bindSystemVolume=bound};
            engine.Handle(Msg("willAppear","gain","r",new {controller="Encoder",settings=s}));engine.Tick();
            engine.Handle(RotateMsg("r",10,s));time+=500;engine.Tick();time+=500;engine.Tick();
            Check(values.SequenceEqual(new[]{"40%","50%"}),"40 to 50 never redisplays stale VM feedback over two polls, bound="+bound);
            engine.Handle(RotateMsg("r",1,s));Check(values.Last()=="51%","next gesture starts from 50, bound="+bound);
            mix.stale=false;time+=500;engine.Tick();if(bound)win.value=38;else mix.gain=VolumeScale.ToDb(38);time+=500;engine.Tick();
            Check(values.Last()=="38%","external edit visible after readback confirmation, bound="+bound);
            if(!bound){mix.staleGain=mix.gain;mix.stale=true;engine.Handle(RotateMsg("r",10,s));int writes=mix.writes;time+=1600;engine.Tick();Check(values.Last()=="38%"&&mix.writes==writes,"unconfirmed target expires without retrying mixer write");}
        }
        static void BindingTests(){
            var mix=new Mock{individual=true};var win=new MockWindows();var engine=new Actions(mix,o=>{},win);
            var rotary=new {channel="bus:1",gainUnit="percent",bindSystemVolume=true,dialStepPercent=1};
            var btn=new {channel="bus:4",gainUnit="percent",bindSystemVolume=true,gainMode="set",gainPercent=70};
            var encoderPayload=new {controller="Encoder",settings=rotary};var buttonPayload=new {settings=btn};
            engine.Tick();Check(mix.writes==0&&win.writes==0,"no configuration means no system or mixer writes");
            engine.Handle(Msg("willAppear","gain","rot",encoderPayload));engine.Handle(Msg("willAppear","gain","btn",buttonPayload));engine.Tick();
            Check(mix.writes==2&&Near(mix.Gain(true,1),VolumeScale.ToDb(50))&&Near(mix.Gain(true,4),mix.Gain(true,1))&&win.writes==0,"two visible checked buses align once without writing Windows");
            win.value=60;engine.Tick();engine.Tick();Check(mix.writes==4&&Near(mix.Gain(true,1),VolumeScale.ToDb(60))&&Near(mix.Gain(true,4),mix.Gain(true,1))&&win.writes==0,"external Windows change propagates exactly once to each bus");
            mix.channels["B4"]=-44;engine.Tick();Check(mix.writes==4&&mix.Gain(true,4)==-44&&win.writes==0,"external VM fade never feeds back into Windows");
            engine.Handle(Msg("keyDown","gain","btn",buttonPayload));engine.Tick();Check(win.writes==1&&Near(win.value,70)&&Near(mix.Gain(true,4),VolumeScale.ToDb(70))&&Near(mix.Gain(true,1),mix.Gain(true,4)),"bound key writes Windows once; both buses follow");
            var burst=new DialBurst(engine.Dispatch);for(int i=0;i<5;i++)burst.Add(RotateMsg("rot",1,rotary),100+i);burst.Flush();engine.Tick();
            Check(win.writes==2&&Near(win.value,75)&&Near(mix.Gain(true,4),VolumeScale.ToDb(75))&&Near(mix.Gain(true,1),mix.Gain(true,4)),"five rotary packets give one system write and synchronize both buses");
            var relative=new {settings=new {channel="bus:4",gainMode="step",gainPercent=1}};
            engine.Handle(Msg("keyDown","gain","other",relative));engine.Tick();Check(win.writes==3&&Near(win.value,76)&&Near(mix.Gain(true,4),VolumeScale.ToDb(76)),"plain key on an already bound bus controls Windows once");
            int before=mix.writes;mix.online=false;engine.Tick();win.value=21;mix.online=true;engine.Tick();Check(mix.writes==before&&win.writes==3,"VM reconnect discards missed system changes");
            win.available=false;engine.Tick();win.value=22;win.available=true;engine.Tick();Check(mix.writes==before&&win.writes==3,"Windows reconnect establishes baseline without replay");
            engine.Handle(Msg("willDisappear","gain","rot",new {}));win.value=30;engine.Tick();Check(mix.writes==before+1&&mix.last=="B4","hidden page bus stops following; other bus remains active");
            engine.Handle(Msg("willAppear","gain","rot",encoderPayload));engine.Tick();Check(Near(mix.Gain(true,1),VolumeScale.ToDb(30)),"return to checked control rearms its bus against current Windows level");
            engine.Handle(Msg("willAppear","gain","duplicate",encoderPayload));engine.Tick();engine.Handle(Msg("willDisappear","gain","rot",new {}));before=mix.writes;win.value=40;engine.Tick();
            Check(mix.writes==before+2&&Near(mix.Gain(true,1),VolumeScale.ToDb(40)),"one of two contexts leaving the same bus does not unbind the survivor");
            var disabled=new {channel="bus:1",bindSystemVolume=false};engine.Handle(Msg("didReceiveSettings","gain","duplicate",new {controller="Encoder",settings=disabled}));before=mix.writes;win.value=50;engine.Tick();
            Check(mix.writes==before+1&&mix.last=="B4"&&Near(mix.Gain(true,1),VolumeScale.ToDb(40)),"clearing final checkbox releases exactly that bus");
            before=mix.writes;int os=win.writes;win.swapOnSet="endpoint-B";engine.Handle(Msg("keyDown","gain","btn",buttonPayload));
            Check(win.writes==os&&mix.writes==before,"gesture cannot write its old target to a newly switched Windows endpoint");
            win.value=42;engine.Tick();
            Check(win.writes==os&&Near(VolumeScale.ToPercent(mix.Gain(true,4)),42),"poll adopts the new Windows endpoint without writing its master volume");
            engine.Handle(Msg("willDisappear","gain","btn",new {}));var dbButton=new {settings=new {channel="bus:0",gainUnit="db",bindSystemVolume=true,gainMode="set",gainDb=-12}};
            engine.Handle(Msg("willAppear","gain","legacy-db",dbButton));engine.Tick();engine.Handle(Msg("keyDown","gain","legacy-db",dbButton));engine.Tick();
            Check(win.writes==os+1&&Near(win.value,VolumeScale.ToPercent(-12))&&Near(mix.Gain(true,0),-12),"bound dB key converts physical dB to one Windows percentage write");
        }
        static void DeviceSwitchTests(bool pollFirst, bool switchDefault) {
            long time = 0;
            var mix = new Mock { individual = true };
            var win = new MockWindows { value = 40 };
            Map feedback = null;
            var engine = new Actions(mix, o => {
                var msg = (Map)json.DeserializeObject(json.Serialize(o));
                if (Fields.Text(msg, "event") == "setFeedback") feedback = Fields.Obj(msg, "payload");
            }, win, () => time);
            var gain = new { channel = "bus:1", bindSystemVolume = true };
            var dial = new { controller = "Encoder", settings = gain };
            engine.Handle(Msg("willAppear", "gain", "dial", dial));
            engine.Tick();
            Check(Fields.Text(feedback, "title") == "A2 Win" && Fields.Text(feedback, "value") == "40%", "bound dial displays Windows volume");

            var change = new { settings = new { channel = "bus:1", devices = new[] { new { driver = "wdm", name = "耳机" } } } };
            engine.Handle(Msg("keyDown", "device", "device", change));
            mix.channels["B1"] = VolumeScale.ToDb(25);
            if (switchDefault) {
                win.id = "endpoint-B";
                win.value = 30;
            }
            if (pollFirst) {
                win.available = false;
                time += 500;
                engine.Tick();
                Check(win.writes == 0 && Near(VolumeScale.ToPercent(mix.Gain(true, 1)), 25), "device switch waits while Windows is unavailable");
                win.available = true;
                time += 500;
                engine.Tick();
                Check(Fields.Text(feedback, "title") == "A2 Win" && Fields.Text(feedback, "value") == "40%"
                    && Near(VolumeScale.ToPercent(mix.Gain(true, 1)), 40) && win.writes == 0,
                    "binding resynchronizes the bus once Windows recovers");
            }
            engine.Handle(RotateMsg("dial", 2, gain));
            float expected = switchDefault ? 32 : 42;
            string expectedDisplay = switchDefault ? "32%" : "42%";
            Check(mix.selected == "耳机" && win.writes == 1 && Near(win.value, expected)
                && Fields.Text(feedback, "title") == "A2 Win" && Fields.Text(feedback, "value") == expectedDisplay,
                "first rotation after switching still writes Windows, new default=" + switchDefault);
            time += 500;
            engine.Tick();
            Check(Near(VolumeScale.ToPercent(mix.Gain(true, 1)), expected), "bus follows the first rotation after the route change");
            int writes = mix.writes;
            win.value = 80;
            time += 500;
            engine.Tick();
            Check(mix.writes == writes + 1 && Near(VolumeScale.ToPercent(mix.Gain(true, 1)), 80) && win.writes == 1,
                "bus continues following external Windows volume changes");
        }
        static void DialMuteTests() {
            long time = 0;
            var mix = new Mock { staleMute = true };
            var win = new MockWindows { value = 40 };
            Map feedback = null;
            var engine = new Actions(mix, o => {
                var msg = (Map)json.DeserializeObject(json.Serialize(o));
                if (Fields.Text(msg, "event") == "setFeedback") feedback = Fields.Obj(msg, "payload");
            }, win, () => time);
            var gain = new { channel = "bus:0", bindSystemVolume = true, gainMode = "set", gainPercent = 80 };
            var dial = new { controller = "Encoder", settings = gain };
            engine.Handle(Msg("willAppear", "gain", "dial", dial));
            engine.Tick();
            var queue = new DialBurst(engine.Dispatch);
            queue.Add(RotateMsg("dial", 1, gain), time);
            queue.Add(Msg("dialDown", "gain", "dial", new { controller = "Encoder" }), time);
            Check(mix.muted && mix.last == "B0" && Near(win.value, 41) && win.writes == 1 && mix.writes == 2
                && Fields.Text(feedback, "title") == "A1 Win MUTE" && Fields.Text(feedback, "value") == "41%"
                && Fields.Text(feedback, "icon") == "icons/mute.png",
                "dial down flushes rotation first, toggles only bus mute and keeps numeric feedback");
            foreach (string ev in new[] { "dialUp", "keyDown", "touchTap" }) engine.Handle(Msg(ev, "gain", "dial", dial));
            Check(mix.muted && mix.writes == 2 && win.writes == 1, "release, touch and keypad events do not toggle the encoder");
            engine.Handle(Msg("dialDown", "gain", "dial", dial));
            Check(!mix.muted && mix.writes == 3 && win.writes == 1 && Fields.Text(feedback, "title") == "A1 Win" && Fields.Text(feedback, "icon") == "icons/gain.png",
                "second press reverses pending mute before Voicemeeter readback");
            var input = new { controller = "Encoder", settings = new { channel = "strip:3" } };
            engine.Handle(Msg("dialDown", "gain", "input", input));
            Check(mix.muted && mix.last == "I3" && win.writes == 1, "dial down supports inputs");
            time += 400;
            mix.staleMuted = true;
            engine.Handle(RotateMsg("dial", -1, gain));
            Check(mix.muted && win.writes == 2 && Fields.Text(feedback, "title") == "A1 Win MUTE", "rotation still adjusts gain while muted");
            time += 500;
            mix.online = false;
            engine.Tick();
            Check(Fields.Text(feedback, "title") == "VM OFFLINE", "encoder offline status uses ASCII glyphs");
            mix.online = true;
            time += 500;
            engine.Tick();
            Check(Fields.Text(feedback, "title").StartsWith("A1 Win") && Fields.Text(feedback, "value") == "40%", "dial restores numeric feedback on reconnect");
        }
        static void GainStateTests() {
            var mix = new Mock();
            var output = new List<Map>();
            var engine = new Actions(mix, o => output.Add((Map)json.DeserializeObject(json.Serialize(o))));
            var settings = new { channel = "strip:0" };
            engine.Handle(Msg("willAppear", "gain", "button", new { controller = "Keypad", settings }));
            engine.Handle(Msg("willAppear", "gain", "dial", new { controller = "Encoder", settings }));
            engine.Tick();
            output.Clear();
            mix.muted = true;
            engine.Tick();
            var states = output.Where(x => Fields.Text(x, "event") == "setState").ToArray();
            Check(states.Length == 2 && states.All(x => (int)Fields.Obj(x,"payload")["state"] == 1), "external mute selects state 1 on button and dial");
            var image = Fields.Obj(output.Single(x => Fields.Text(x, "event") == "setImage"), "payload");
            Check((int)image["state"] == 0 && Fields.Text(image, "image") == "icons/mute", "saved one-state keypad receives mute icon on state 0");
            var feedback = Fields.Obj(output.Single(x => Fields.Text(x, "event") == "setFeedback"), "payload");
            Check(Fields.Text(feedback, "icon") == "icons/mute.png" && Fields.Text(feedback, "value").EndsWith("%"), "encoder pixmap and numeric feedback coexist");
            output.Clear();
            engine.Tick();
            Check(output.Count == 0, "polling unchanged mute state sends no duplicate image updates");
            mix.muted = false;
            engine.Tick();
            states = output.Where(x => Fields.Text(x, "event") == "setState").ToArray();
            image = Fields.Obj(output.Single(x => Fields.Text(x, "event") == "setImage"), "payload");
            feedback = Fields.Obj(output.Single(x => Fields.Text(x, "event") == "setFeedback"), "payload");
            Check(states.Length == 2 && states.All(x => (int)Fields.Obj(x,"payload")["state"] == 0) && image["image"] == null
                && Fields.Text(feedback, "icon") == "icons/gain.png", "external unmute restores both normal states and images");
        }
        static void MuteButtonStateTests() {
            long time = 0;
            var mix = new Mock { muted = true };
            var output = new List<Map>();
            var engine = new Actions(mix, o => output.Add((Map)json.DeserializeObject(json.Serialize(o))), clock: () => time);
            var button = new { controller = "Keypad", settings = new { channel = "strip:1" } };
            Action<int, string, string> checkDisplay = (state, image, message) => {
                var statePayload = Fields.Obj(output.Single(x => Fields.Text(x, "event") == "setState"), "payload");
                var imagePayload = Fields.Obj(output.Single(x => Fields.Text(x, "event") == "setImage"), "payload");
                Check((int)statePayload["state"] == state && (int)imagePayload["state"] == 0
                    && Fields.Text(imagePayload, "image") == image, message);
                output.Clear();
            };

            engine.Handle(Msg("willAppear", "mute", "mute-button", button));
            engine.Tick();
            checkDisplay(1, "icons/mute", "mute button starts with the icon matching the mixer");
            engine.Handle(Msg("keyDown", "mute", "mute-button", button));
            Check(!mix.muted && mix.last == "I1" && mix.writes == 1, "mute button unmutes its configured channel");
            checkDisplay(0, "icons/unmute", "unmute press immediately restores the speaker icon on both profile versions");
            engine.Handle(Msg("keyUp", "mute", "mute-button", button));
            time += 500;
            engine.Tick();
            Check(mix.writes == 1 && output.Count == 0, "mute button release and unchanged polling leave its state alone");
            mix.muted = true;
            engine.Tick();
            checkDisplay(1, "icons/mute", "external mute updates the mute button icon");
            mix.muted = false;
            engine.Tick();
            checkDisplay(0, "icons/unmute", "external unmute updates the mute button icon");
        }
        static void BurstTests(){
            var log=new List<string>();var queue=new DialBurst((msg,t,p)=>log.Add(Fields.Text(msg,"event")+":"+Fields.Text(msg,"context")+":"+t+":"+p));
            var opts=new {channel="bus:2",dialStepPercent=1};var other=new {channel="bus:2",dialStepPercent=2};
            Check(queue.Due==long.MaxValue,"idle burst has no deadline");
            for(int i=0;i<10;i++)queue.Add(RotateMsg("A",2,opts),100+i);
            Check(log.Count==0&&queue.Due==116,"10 homogeneous packets share the first packet's 16 ms deadline");
            queue.Add(RotateMsg("A",1,opts),117);Check(log.SequenceEqual(new[]{"dialRotate:A:20:10"}),"elapsed window flushes signed tick sum and packet count");
            queue.Add(RotateMsg("A",-1,opts),118);queue.Add(RotateMsg("B",-2,opts),119);queue.Add(RotateMsg("B",-3,other),120);
            Check(log.SequenceEqual(new[]{"dialRotate:A:20:10","dialRotate:A:1:1","dialRotate:A:-1:1","dialRotate:B:-2:1"}),"direction, context and settings changes never merge");
            queue.Add(Msg("willDisappear","gain","B",new {}),121);Check(log.Count==6&&log[4]=="dialRotate:B:-3:1"&&log[5].StartsWith("willDisappear:B:"),"non-dial event drains previous rotation before dispatch");
            queue.Flush();queue.Flush();Check(log.Count==6&&queue.Due==long.MaxValue,"flush is idempotent and restores idle deadline");
        }
        public static int Main(){
            Key("gain","{\"channel\":\"bus:4\",\"gainMode\":\"set\",\"gainDb\":10}");Check(m.last=="B4"&&m.gain==10,"absolute virtual bus gain");
            Key("gain","{\"channel\":\"bus:4\",\"gainDb\":3}");Check(m.gain==12,"upper clamp");
            m.gain=-59;Key("gain","{\"channel\":\"strip:2\",\"gainDb\":-5}");Check(m.gain==-60&&m.last=="I2","lower clamp input");
            m.stale=true;Key("gain","{\"gainDb\":-3}");Key("gain","{\"gainDb\":-3}");Check(m.gain==-11,"legacy dB steps stay cumulative before remote readback");m.stale=false;
            m.muted=true;Key("mute","{\"channel\":\"strip:4\"}");Check(m.last=="I4"&&!m.muted,"unmute virtual input from external state");Key("mute","{\"channel\":\"strip:4\"}");Check(m.muted,"toggle mute back");
            int w=m.writes,al=Alerts();Key("mute","{\"channel\":\"bus:5\"}");Key("mute","{\"channelEdition\":\"potato\"}");Key("gain","{\"gainDb\":\"NaN\"}");Key("device","{\"channel\":\"bus:3\"}");Check(m.writes==w&&Alerts()==al+4,"invalid range / edition / numeric value / virtual device safely rejected");
            string dev="{\"channel\":\"bus:1\",\"devices\":[{\"driver\":\"wdm\",\"name\":\"耳机\"},{\"driver\":\"wdm\",\"name\":\"音箱\"}]}";
            Key("device",dev);Check(m.last=="B1"&&m.selected=="耳机","cycle wraps from actual output name");Key("device",dev);Check(m.selected=="音箱","cycle advances");m.selected="unassigned";Key("device",dev);Check(m.selected=="耳机","cycle begins at first item if unmatched");
            Key("device","{\"channel\":\"strip:1\",\"devices\":[{\"driver\":\"wdm\",\"name\":\"音箱\"}]}");Check(m.last=="I1"&&m.selected=="音箱","single device assignment");
            w=m.writes;al=Alerts();Key("device",dev.Replace("音箱","耳机"));Key("device",dev.Replace("耳机","missing"));Check(m.writes==w&&Alerts()==al+2,"duplicate names and unavailable target rejected");
            Event("sendToPlugin","device","pi","{\"request\":\"devices\",\"channel\":\"strip:1\"}");var reply=Fields.Obj(sent.Last(),"payload");Check(Fields.Text(sent.Last(),"context")=="pi"&&Fields.Text(reply,"channel")=="strip:1"&&((object[])reply["devices"]).Length==2,"inspector enumeration response");
            Event("sendToPlugin","gain","pi","{\"request\":\"status\"}");Check((int)Fields.Obj(sent.Last(),"payload")["busCount"]==5,"edition/status response");
            Event("willAppear","mute","visible","{\"settings\":{\"channel\":\"bus:4\"}}");a.Tick();Check(Fields.Text(Fields.Obj(sent.Last(),"payload"),"title").StartsWith("B2\n"),"poll reports actual bus B2");int n=sent.Count;a.Tick();Check(sent.Count==n,"unchanged title not retransmitted");
            Event("willDisappear","mute","visible","{}");m.muted=!m.muted;a.Tick();Check(sent.Count==n,"hidden key removed from polling");
            m.online=false;w=m.writes;al=Alerts();Key("mute","{}");Check(m.writes==w&&Alerts()==al+1,"offline action not written or queued");Event("sendToPlugin","device","pi","{\"request\":\"status\"}");Check(Fields.Text(Fields.Obj(sent.Last(),"payload"),"error")=="offline","offline diagnostic for inspector");
            m.online=true;Event("didReceiveSettings","mute","new","{\"settings\":{\"channel\":\"strip:1\"}}");n=m.writes;Event("keyUp","mute","new","{}");Check(m.writes==n,"release does not double-toggle");Event("keyDown","mute","new","{}");Check(m.last=="I1","settings change used after recovery");
            string dial="{\"controller\":\"Encoder\",\"ticks\":3,\"settings\":{\"channel\":\"bus:2\",\"gainMode\":\"set\",\"gainDb\":12,\"dialStepDb\":0.5}}";
            m.gain=-5;m.stale=true;Event("dialRotate","gain","knob",dial);Check(m.last=="B2"&&m.gain==-3.5f&&Fields.Text(sent.Last(),"event")=="setFeedback"&&Fields.Text(Fields.Obj(sent.Last(),"payload"),"value")=="-3.5 dB","clockwise multi-tick relative gain and encoder display");
            Event("dialRotate","gain","knob",dial.Replace("ticks\":3","ticks\":-2"));Check(m.gain==-4.5f,"counterclockwise rapid ticks use pending gain");m.stale=false;
            Event("dialRotate","gain","knob",dial.Replace("ticks\":3","ticks\":32767"));Check(m.gain==12,"encoder upper limit");Event("dialRotate","gain","knob",dial.Replace("ticks\":3","ticks\":-32768"));Check(m.gain==-60,"encoder lower limit");
            w=m.writes;foreach(string ignored in new[]{"dialUp","touchTap"})Event(ignored,"gain","knob",dial);foreach(string ticks in new[]{"0","1.5","32768","null"})Event("dialRotate","gain","knob",dial.Replace("ticks\":3","ticks\":"+ticks));Event("dialRotate","mute","knob",dial);Check(w==m.writes,"no writes on release, touch, bad ticks or non-gain rotation");
            m.gain=-8;Event("dialRotate","gain","knob","{\"controller\":\"Encoder\",\"ticks\":1,\"settings\":{\"channel\":\"strip:3\"}}");Check(m.last=="I3"&&Near(VolumeScale.ToPercent(m.gain),VolumeScale.ToPercent(-8)+1),"new input defaults to one percent per tick");w=m.writes;Event("dialRotate","gain","knob",dial.Replace("0.5","-1"));Event("dialRotate","gain","knob",dial.Replace("\"bus:2\"","\"bus:2\",\"channelEdition\":\"potato\""));m.online=false;Event("dialRotate","gain","knob",dial);Check(w==m.writes,"invalid step, edition mismatch or offline rotation never writes");
            PercentTests();VolumeMuteTests();BoundVolumeMuteTests();TaskbarMuteTests();BindingTests();BurstTests();FeedbackTests(false);FeedbackTests(true);DeviceSwitchTests(false, true);DeviceSwitchTests(true, false);DialMuteTests();GainStateTests();MuteButtonStateTests();
            Console.WriteLine(count+" checks passed");return 0;
        }
    }
}
