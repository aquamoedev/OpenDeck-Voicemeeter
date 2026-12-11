'use strict';
// Node 18+, no dependencies. Mock OpenDeck transport; never sends a mixer write.
const http = require('http'), crypto = require('crypto'), path = require('path'), assert = require('assert');
const {spawn} = require('child_process');
const server = http.createServer(); let child, socket, stage = 0, pending = Buffer.alloc(0);
const timer = setTimeout(()=>finish(new Error('Timed out at stage '+stage)),12000);
function finish(err){clearTimeout(timer);if(socket)socket.destroy();server.close();if(child && child.exitCode===null)child.kill();if(err){console.error(err);process.exitCode=1;}}
function send(op, data){const body=Buffer.from(data);assert(body.length<126);socket.write(Buffer.concat([Buffer.from([128|op,body.length]),body]));}
server.on('upgrade',(req,s)=>{socket=s;
 const accept=crypto.createHash('sha1').update(req.headers['sec-websocket-key']+'258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64');
 s.write('HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Accept: '+accept+'\r\n\r\n');
 s.on('data',data=>{try{pending=Buffer.concat([pending,data]);while(pending.length>=2){let n=pending[1]&127,h=2;if(n===126){if(pending.length<4)return;n=pending.readUInt16BE(2);h=4;}assert.notEqual(n,127);if(pending.length<h+4+n)return;assert(pending[1]&128);const mask=pending.subarray(h,h+4),body=Buffer.from(pending.subarray(h+4,h+4+n)),op=pending[0]&15;pending=pending.subarray(h+4+n);for(let i=0;i<n;++i)body[i]^=mask[i%4];if(op===8){assert.equal(stage,2);s.end();return;}if(op!==1)continue;const msg=JSON.parse(body);
 if(stage===0){assert.deepStrictEqual(msg,{event:'registerPlugin',uuid:'com.local.voicemeeter.sdPlugin'});stage++;send(1,JSON.stringify({event:'sendToPlugin',action:'com.local.voicemeeter.gain',context:'pi',payload:{request:'status'}}));}
 else {assert.equal(msg.event,'sendToPropertyInspector');assert.equal(msg.context,'pi');assert.equal(msg.payload.request,'status');assert(msg.payload.edition||msg.payload.error);assert.match(msg.payload.dialStats,/右 0 格，左 0 格；收到 0 包，成功 0 批/);stage++;send(8,Buffer.from([3,232]));}
 }}catch(e){finish(e);}});
});
server.on('error',finish);server.listen(0,'127.0.0.1',()=>{child=spawn(path.join(__dirname,'../dist/VoicemeeterDeck.exe'),['-port',String(server.address().port),'-pluginUUID','com.local.voicemeeter.sdPlugin','-registerEvent','registerPlugin','-info','{}'],{stdio:'inherit'});child.on('error',finish);child.on('exit',code=>{if(code===0&&stage===2){clearTimeout(timer);server.close();console.log('PASS executable: register, inspector status, clean shutdown');}else finish(new Error('Plugin exit '+code+' at stage '+stage));});});
