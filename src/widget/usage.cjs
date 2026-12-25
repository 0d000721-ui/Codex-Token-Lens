'use strict';
// Per-thread snapshot for local Codex Desktop. No network or third-party modules.
const fs = require('node:fs'), path = require('node:path'), os = require('node:os');
const {createHash} = require('node:crypto');
const uuid = /^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/i;
function files(dir,depth,match) {
  const list=[];
  if(depth<0)return list;
  let entries;
  try{entries=fs.readdirSync(dir,{withFileTypes:true})}catch{return list}
  for(const e of entries){
    if(e.isSymbolicLink())continue;
    const f=path.join(dir,e.name);
    if(match(e))list.push(f);
    else if(e.isDirectory()&&depth>0)list.push(...files(f,depth-1,match));
  }
  return list;
}
function newest(names){
  return names.map(f=>[f,fs.statSync(f).mtimeMs]).sort((a,b)=>b[1]-a[1])[0]?.[0];
}
function fields(x){
  if(!x)return null;
  const a=[x.input_tokens,x.cached_input_tokens??null,x.output_tokens,x.reasoning_output_tokens??null,x.total_tokens??(x.input_tokens+x.output_tokens)];
  if(![a[0],a[2],a[4]].every(Number.isSafeInteger)||a.some(n=>n!==null&&(!Number.isSafeInteger(n)||n<0))||a[1]>a[0]||a[3]>a[2])return null;
  return a;
}
function zero(){return [0,0,0,0,0]}
function add(a,b){return a.map((v,i)=>v==null||b[i]==null?null:v+b[i])}
function diff(a,b){return a.map((v,i)=>v==null||b[i]==null?null:v-b[i])}
// Use just the envelope of a tool result. The body can contain megabytes of data.
function toolReturn(head){
  if(!/"type"\s*:\s*"response_item"/.test(head)||
     !/"type"\s*:\s*"(?:custom_tool_call_output|function_call_output|local_shell_call_output|tool_search_output)"/.test(head))return null;
  return {type:'tool_returned',timestamp:head.match(/"timestamp"\s*:\s*"([^"]+)"/)?.[1],
    thread:head.match(/"thread_id"\s*:\s*"([^"]+)"/)?.[1],turn:head.match(/"turn_id"\s*:\s*"([^"]+)"/)?.[1]};
}
function lines(buf,fn){
  let off=0;
  while(off<buf.length){
    const e=buf.indexOf(10,off),end=e<0?buf.length:e;
    const head=buf.toString('utf8',off,Math.min(end,off+256));
    const result=toolReturn(head);
    if(result)fn(result);
    else if(end-off<1024*1024 && /"type"\s*:\s*"(token_usage_record|turn_context|task_started|task_complete|turn_aborted|task_aborted|token_count|item_completed)"/.test(head)){
      if(end-off>16384&&head.includes('"item_completed"')&&
         !/"type"\s*:\s*"AgentMessage"/.test(buf.toString('utf8',off,off+512))){off=end+1;continue}
      let r;try{r=JSON.parse(buf.toString('utf8',off,end))}catch{}
      if(r&&r.payload)fn(r);
    }
    off=end+1;
  }
}
function stream(fd,len,fn){
  let partial=Buffer.alloc(0),discard=false;
  for(let pos=0;pos<len;){
    let chunk=Buffer.allocUnsafe(Math.min(256*1024,len-pos));
    const n=fs.readSync(fd,chunk,0,chunk.length,pos);if(!n)break;
    pos+=n;chunk=chunk.subarray(0,n);
    if(discard){let e=chunk.indexOf(10);if(e<0)continue;chunk=chunk.subarray(e+1);discard=false}
    if(partial.length)chunk=Buffer.concat([partial,chunk]);
    let end=chunk.lastIndexOf(10)+1;
    lines(chunk.subarray(0,end),fn);partial=chunk.subarray(end);
    if(partial.length>1024*1024){lines(partial,fn);partial=Buffer.alloc(0);discard=true}
  }
  lines(partial,fn);
}
// Gaps between a tool return and the next response can span a suspended session.
const maxSampleMinutes=5;
const validId=value=>typeof value==='string'&&value.length<=256&&/^\S+$/.test(value);
const positive=value=>Number.isSafeInteger(value)&&value>0;
function scan(f,id){
  const fd=fs.openSync(f,'r');
  try{
    const turns=new Map(),responses=new Set(),items=new Set();
    const speed=()=>({tokens:0,ms:0,calls:0});
    const threadSpeed=speed();
    let current='',active='',from=NaN,latest=null,stamp='';
    let total=null,turn=zero(),at='',last,byRecord=zero(),turnRecords=zero(),recordAt='';
    function select(tid,timestamp){
      if(current!==tid){
        current=tid;stamp=timestamp;turn=zero();turnRecords=zero();
        if(active!==tid)active='';
      }
      if(!turns.has(tid))turns.set(tid,{speed:speed(),calls:0,textTokens:0,textMs:0});
      return turns.get(tid);
    }
    function advance(t,time){
      if(time>t.start&&(!t.at||time>Date.parse(t.at)))t.at=new Date(time).toISOString();
    }
    function collect(r){
      const p=r.payload,time=Date.parse(r.timestamp);
      if(r.type==='tool_returned'){
        if((r.thread&&r.thread!==id)||(r.turn&&r.turn!==active))return;
        if(active&&Number.isFinite(time))from=Math.max(from,time);
        return;
      }
      if(p.thread_id!=null&&p.thread_id!==id)return;
      const tid=p.turn_id,type=r.type==='event_msg'?p.type:'';
      if(r.type==='turn_context'||type==='task_started'){
        if(!validId(tid))return;
        const t=select(tid,r.timestamp);
        if(type==='task_started'&&t.start==null&&Number.isFinite(time)){
          active=tid;t.start=from=time;
        }
        return;
      }
      if(type==='task_complete'||type==='turn_aborted'||type==='task_aborted'){
        if(!validId(tid)||tid!==current)return;
        const t=turns.get(tid);
        if(t.closed)return;
        active='';t.closed=true;
        t.duration=positive(p.duration_ms)?p.duration_ms:time-t.start;
        if(Number.isSafeInteger(p.time_to_first_token_ms)&&p.time_to_first_token_ms>=0)t.first=p.time_to_first_token_ms;
        if(Number.isFinite(time))t.at=r.timestamp;
        return;
      }
      if(type==='item_completed'){
        const item=p.item;
        if(!active||tid!==active||p.thread_id!==id||item?.type!=='AgentMessage'||!validId(item.id)||items.has(item.id))return;
        items.add(item.id);
        const t=turns.get(tid),start=p.started_at_ms,end=p.completed_at_ms;
        advance(t,time);
        if(t.estimate===undefined)t.estimate=positive(start)&&start>t.start&&start<=time?start-t.start:null;
        if(!positive(start)||start<t.start)return;
        if(positive(end)&&end>start&&positive(p.content_token_count)){
          t.textTokens+=p.content_token_count;t.textMs+=end-start;
        }
        return;
      }
      if(r.type==='token_usage_record'){
        if(p.thread_id!==id||(tid!=null&&!validId(tid))||(active&&tid!=null&&tid!==active))return;
        const one=fields(p.usage),sum=fields(p.thread_token_usage),part=fields(p.turn_token_usage);
        if(!one&&!(sum&&part))return;
        if(p.response_id!=null){
          if(!validId(p.response_id)||responses.has(p.response_id))return;
          responses.add(p.response_id);
        }
        const t=select(tid??current,r.timestamp);
        if(sum&&part)latest={total:sum,turn:part,at:r.timestamp,turnId:current};
        else if(latest&&one)latest={
          total:sum||add(latest.total,one),
          turn:part||(current===latest.turnId?add(latest.turn,one):one),
          at:r.timestamp,turnId:current
        };
        if(active&&tid===active)advance(t,time);
        t.hasUsage=true;
        if(!one)return;
        byRecord=add(byRecord,one);turnRecords=add(turnRecords,one);recordAt=r.timestamp;
        if(tid&&p.response_id)t.calls++;
        if(!active||active!==tid||!Number.isFinite(time))return;
        const ms=time-from,tokens=one[2];
        from=Math.max(time,from);
        if(!(ms>0)||ms>maxSampleMinutes*60000||!tokens)return;
        for(const v of [threadSpeed,t.speed]){v.tokens+=tokens;v.ms+=ms;v.calls++}
        return;
      }
      if(type!=='token_count'||!p.info||(current&&tid!=null&&tid!==current))return;
      const agg=fields(p.info.total_token_usage);
      if(last&&agg&&agg[4]===last[4])return;
      const one=fields(p.info.last_token_usage)||(agg&&(last&&agg[4]>last[4]?diff(agg,last):agg));
      if(!one)return;
      if(agg)last=agg;
      total=agg||add(total||zero(),one);turn=add(turn,one);at=r.timestamp;
      if(active){turns.get(active).hasUsage=true;advance(turns.get(active),time)}
    }
    // A single bounded pass keeps timing, deduplication and token snapshots in sync.
    stream(fd,fs.fstatSync(fd).size,collect);
    if(!latest){
      if(byRecord[4]>(total?.[4]||0))latest={total:byRecord,turn:turnRecords[4]?turnRecords:null,at:recordAt};
      else if(total)latest={total,turn:turn[4]?turn:null,at};
      else return null;
    }else if(current!==latest.turnId){latest.turn=null;latest.at=stamp}
    const thread={durationMs:0,firstMs:0,firstCount:0,textTokens:0,textMs:0,calls:0};
    let thisTurn;
    for(const [tid,t] of turns){
      const duration=t.closed?t.duration:Date.parse(t.at)-t.start;
      if(t.hasUsage){
        if(positive(duration))thread.durationMs+=duration;
        if(t.first!=null){thread.firstMs+=t.first;thread.firstCount++}
        thread.textTokens+=t.textTokens;thread.textMs+=t.textMs;thread.calls+=t.calls;
      }
      if(tid===current){
        const estimate=!t.closed&&tid===active&&t.estimate;
        thisTurn={durationMs:positive(duration)?duration:null,firstMs:t.first??(estimate||null),
          estimated:!!estimate,textTokens:t.textTokens,textMs:t.textMs,calls:t.calls};
        if(current&&Date.parse(stamp)>Date.parse(latest.at))latest.at=stamp;
        if(Date.parse(t.at)>Date.parse(latest.at))latest.at=t.at;
      }
    }
    thread.firstMs=thread.firstCount?thread.firstMs/thread.firstCount:null;
    return {...latest,turnId:current,speed:{thread:threadSpeed,turn:turns.get(current)?.speed},timing:{thread,turn:thisTurn}};
  }finally{fs.closeSync(fd)}
}
function cardOptions(raw){
  const c=raw&&typeof raw==='object'&&!Array.isArray(raw)?raw:{};
  const colors={blue:'#6a9bcc',orange:'#d97757',green:'#788c5d'};
  return {
    enabled:c.Enabled!==false,scope:c.Scope==='turn'?'turn':'thread',compact:c.Compact===true,
    showTiming:c.ShowTiming!==false,showTPS:c.ShowTPS!==false,showCache:c.ShowCache!==false,showReason:c.ShowReason!==false,showTime:c.ShowTime!==false,
    accent:typeof c.Accent==='string'&&Object.hasOwn(colors,c.Accent)?colors[c.Accent]:colors.blue
  };
}
function view(snap,id,card){
  return renderCard(snap,id,cardOptions(card));
}
function renderCard(snap,id,options){
  const {scope:selected,compact,showTiming,showTPS,showCache,showReason,showTime,accent}=options;
  const uid=createHash('sha256').update(JSON.stringify(['card3',id,snap,options])).digest('hex').slice(0,14);
  const render=(src,obj)=>src.replace(/\{\{#(\w+)\}\}([\s\S]*?)\{\{\/\1\}\}/g,(_,key,body)=>obj[key]?render(body,obj):'')
    .replace(/\{\{(\w+)\}\}/g,(_,key)=>String(obj[key]));
  const tmpl=name=>fs.readFileSync(path.join(__dirname,name+'.html'),'utf8').trim();
  const fmt=n=>n==null?'—':n.toLocaleString('en-US');
  function elapsed(ms){
    if(!(ms>0))return '—';
    if(ms<1000)return Math.max(1,Math.round(ms))+' ms';
    if(ms<59995)return (ms/1000).toFixed(2)+' 秒';
    const seconds=Math.round(ms/1000),minutes=Math.floor(seconds/60);
    return minutes<60?minutes+'分'+seconds%60+'秒':Math.floor(minutes/60)+'时'+minutes%60+'分';
  }
  const panel=(a,scope)=>{
    let [i,c,o,r,t]=a||[];
    const pct=i&&c!=null?c*100/i:null;
    const speed=a&&snap.speed?.[scope];
    const tps=speed?.ms?'≈'+(1000*speed.tokens/speed.ms).toFixed(1):'—';
    const speedHint=speed?.ms
      ? '本机 '+fmt(speed.calls)+' 次调用，输出 '+fmt(speed.tokens)+' 个 Token（含推理）÷ '+(speed.ms/1000).toFixed(3)+' 秒。含首字等待和网络延迟，排除可识别的工具等待和超过 '+maxSampleMinutes+' 分钟的单次区间。'
      : '暂无可用计时。缺少起止时间或单次区间超过 '+maxSampleMinutes+' 分钟时跳过该次调用。';
    const timing=snap.timing?.[scope],thread=scope==='thread';
    const durationHint=thread?'各轮用时之和，包含工具等待，不计轮次间隔。':'从本轮开始到结束或最近一次有效记录，包含工具等待。';
    const firstHint=thread
      ? '仅统计原生首 Token 用时，取 '+fmt(timing?.firstCount??0)+' 轮的平均值。'
      : timing?.estimated?'进行中，按首条助手正文的开始时间估算，不含推理或工具消息。':'本轮结束时记录的原生首 Token 用时。';
    const textHint=timing?.textMs
      ? '已完成的助手正文 '+fmt(timing.textTokens)+' 个 Token ÷ '+(timing.textMs/1000).toFixed(3)+' 秒，不含推理和工具调用。'
      : '缺少同时具备正文 Token 数和有效起止时间的助手消息。';
    return render(tmpl('panel'),{uid,scope,showTiming,durationHint,firstHint,textHint,firstLabel:thread?'平均首 Token':'首 Token',
      duration:elapsed(timing?.durationMs),first:timing?.firstMs===0?'0 ms':(timing?.estimated?'≈':'')+elapsed(timing?.firstMs),
      textTPS:timing?.textMs?(1000*timing.textTokens/timing.textMs).toFixed(1):'—',calls:fmt(timing?.calls||null),tps,speedHint,showTPS,showCache,showReason,details:!compact,rates:showTPS||showCache,hidden:scope!==selected?'hidden':'',total:fmt(t),input:fmt(i),output:fmt(o),reason:fmt(r),
      cached:fmt(c),uncached:fmt(c==null?null:i-c),rate:pct==null?'—':pct.toFixed(2)+'%',width:pct??0});
  };
  const d=new Date(snap.at),pad=n=>String(n).padStart(2,'0');
  const time=Number.isNaN(d.getTime())?'—':[d.getHours(),d.getMinutes(),d.getSeconds()].map(pad).join(':');
  const html=render(tmpl('widget'),{uid,time,accent,layout:compact?'tl-compact':'tl-full',showTime:showTime&&!compact,
    timingColumns:showTPS?4:3,columns:2+2*Number(showCache)+Number(showReason),threadSelected:selected==='thread',turnSelected:selected==='turn',
    thread:panel(snap.total,'thread'),turn:panel(snap.turn,'turn')});
  if(/undefined|NaN|\{\{/.test(html))throw Error('Incomplete snapshot');
  return {name:'token-usage-glass-'+uid+'.html',html};
}
function main(){
  const id=process.env.CODEX_THREAD_ID;
  if(!uuid.test(id||'')||(process.env.CODEX_SESSION_ID&&process.env.CODEX_SESSION_ID!==id))return;
  let card;
  try{
    card=JSON.parse(fs.readFileSync(path.join(__dirname,'install-state.json'),'utf8').replace(/^\uFEFF/,''))?.Card;
  }catch{}
  const options=cardOptions(card);
  if(!options.enabled)return;
  const home=process.env.CODEX_HOME||path.join(os.homedir(),'.codex');
  const dirs=files(path.join(home,'visualizations'),3,e=>e.isDirectory()&&e.name===id);
  const dir=dirs.sort().at(-1);if(!dir)return;
  const name=new RegExp('[-]'+id+'(?:_[0-9a-f-]{36})?\\.jsonl$','i');
  const f=newest(files(path.join(home,'sessions'),3,e=>e.isFile()&&name.test(e.name)));
  if(!f)return;
  const snap=scan(f,id);if(!snap)return;
  const out=renderCard(snap,id,options),dest=path.join(dir,out.name);
  try{fs.writeFileSync(dest,out.html,{flag:'wx',encoding:'utf8'})}
  catch(e){if(e.code!=='EEXIST'||!fs.lstatSync(dest).isFile()||fs.readFileSync(dest,'utf8')!==out.html)throw e}
  const ref=JSON.stringify({path:dest.replaceAll('\\','/')});
  console.log('\ue200visualize\ue202'+ref+'\ue201');
}
if(require.main===module){try{main()}catch(e){console.error('Token widget unavailable: '+(e.code||'snapshot error'));process.exitCode=1}}
module.exports={scan,view};
