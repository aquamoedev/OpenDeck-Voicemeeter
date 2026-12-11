using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace OpenDeckVoicemeeter {
    internal static class Program {
        static readonly JavaScriptSerializer Json=new JavaScriptSerializer{MaxJsonLength=1024*1024};
        static async Task<string> ReadMessage(ClientWebSocket ws){
            byte[] buf=new byte[4096];using(var bytes=new MemoryStream()){
                while(true){var part=await ws.ReceiveAsync(new ArraySegment<byte>(buf),CancellationToken.None).ConfigureAwait(false);
                    if(part.MessageType==WebSocketMessageType.Close)return null;
                    if(part.MessageType!=WebSocketMessageType.Text||bytes.Length+part.Count>1024*1024)throw new InvalidDataException("Invalid OpenDeck message");
                    bytes.Write(buf,0,part.Count);if(part.EndOfMessage)return Encoding.UTF8.GetString(bytes.ToArray());}
            }
        }
        static void Send(ClientWebSocket ws,object obj){var buf=Encoding.UTF8.GetBytes(Json.Serialize(obj));using(var timeout=new CancellationTokenSource(3000))ws.SendAsync(new ArraySegment<byte>(buf),WebSocketMessageType.Text,true,timeout.Token).GetAwaiter().GetResult();}
        public static int Main(string[] args){
            try{using(var remote=new VmRemote()){
                var mixer=new LocalMixer(remote);
                if(args.Length==1&&args[0]=="--probe"){
                    // Diagnostic is read-only: do not launch the mixer, assign devices, or change parameters.
                    Console.OutputEncoding=new UTF8Encoding(false);mixer.Refresh();Console.WriteLine(Json.Serialize(new {edition=mixer.Edition,strips=mixer.Strips,buses=mixer.Buses,input0Gain=mixer.Gain(false,0),input0Mute=mixer.Mute(false,0),output0Gain=mixer.Gain(true,0),output0Mute=mixer.Mute(true,0),inputDevices=mixer.Devices(false,0).Length,outputDevices=mixer.Devices(true,0).Length}));return 0;
                }
                var flags=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);for(int i=0;i+1<args.Length;i+=2)flags[args[i].TrimStart('-')]=args[i+1];
                string portText,uuid,register;int port;if(!flags.TryGetValue("port",out portText)||!Int32.TryParse(portText,out port)||port<1||port>65535||!flags.TryGetValue("pluginUUID",out uuid)||!flags.TryGetValue("registerEvent",out register)){
                    Console.Error.WriteLine("Start from OpenDeck, or pass --probe for read-only diagnostics.");return 2;}
                using(var ws=new ClientWebSocket()){
                    ws.Options.Proxy=null;using(var timeout=new CancellationTokenSource(5000))ws.ConnectAsync(new Uri("ws://127.0.0.1:"+port),timeout.Token).GetAwaiter().GetResult();
                    Send(ws,new {@event=register,uuid=uuid});var engine=new Actions(mixer,o=>Send(ws,o),new SystemVolume());var burst=new DialBurst(engine.Dispatch);
                    var receive=ReadMessage(ws);var clock=System.Diagnostics.Stopwatch.StartNew();long next=clock.ElapsedMilliseconds+400;
                    while(ws.State==WebSocketState.Open){
                        int wait=(int)Math.Max(0,Math.Min(next,burst.Due)-clock.ElapsedMilliseconds);
                        if(receive.Wait(wait)){string text=receive.GetAwaiter().GetResult();if(text==null)break;receive=ReadMessage(ws);Map msg=Json.DeserializeObject(text) as Map;if(msg!=null)burst.Add(msg,clock.ElapsedMilliseconds);}
                        if(clock.ElapsedMilliseconds>=burst.Due)burst.Flush();
                        if(clock.ElapsedMilliseconds>=next){burst.Flush();engine.Tick();next=clock.ElapsedMilliseconds+500;}
                    }
                    if(ws.State==WebSocketState.CloseReceived)using(var timeout=new CancellationTokenSource(1500))ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"bye",timeout.Token).GetAwaiter().GetResult();
                }
            }return 0;}catch(Exception e){Console.Error.WriteLine("VoicemeeterDeck: "+e.GetBaseException().Message);return 1;}
        }
    }
}
