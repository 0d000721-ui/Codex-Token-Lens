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
function fields(x){
  if(!x)return null;
  if(x.input_tokens==null&&x.output_tokens==null&&Number.isSafeInteger(x.total_tokens)&&x.total_tokens>=0)return [null,null,null,null,x.total_tokens];
  const a=[x.input_tokens,x.cached_input_tokens??null,x.output_tokens,x.reasoning_output_tokens??null,x.total_tokens??(x.input_tokens+x.output_tokens)];
  if(![a[0],a[2],a[4]].every(Number.isSafeInteger)||a.some(n=>n!==null&&(!Number.isSafeInteger(n)||n<0))||a[1]>a[0]||a[3]>a[2])return null;
  return a;
}
function zero(){return [0,0,0,0,0]}
function add(a,b){return a.map((v,i)=>v==null||b[i]==null?null:v+b[i])}
function diff(a,b){
  const d=a.map((v,i)=>v==null||b[i]==null?null:v-b[i]);
  if(d.some(v=>v<0)||d[1]>d[0]||d[3]>d[2])return [null,null,null,null,d[4]];
  return d;
}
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
    const head=buf.toString('utf8',off,Math.min(end,off+1024));
    const result=toolReturn(head);
    if(result){
      if(e<0){const tail=toolTail(head);tail.read(buf.subarray(off));if(tail.finish())fn(result)}
      else fn(result);
    }
    else if(end-off<1024*1024 && /"type"\s*:\s*"(session_meta|token_usage_record|turn_context|task_started|task_complete|turn_aborted|task_aborted|token_count|item_completed)"/.test(head)){
      if(end-off>16384&&head.includes('"item_completed"')&&
         !/"type"\s*:\s*"AgentMessage"/.test(buf.toString('utf8',off,off+512))){off=end+1;continue}
      let r;try{r=JSON.parse(buf.toString('utf8',off,end))}catch{}
      if(r&&r.payload)fn(r);
    }
    off=end+1;
  }
}
function toolTail(head){
  const result=toolReturn(head);
  if(!result)return null;
  let quoted=false,escaped=false,depth=0;
  return {
    read(bytes){
      for(const byte of bytes){
        if(escaped)escaped=false;
        else if(quoted&&byte===92)escaped=true;
        else if(byte===34)quoted=!quoted;
        else if(!quoted&&byte===123)depth++;
        else if(!quoted&&byte===125)depth--;
      }
    },
    finish(){return !quoted&&depth===0?result:null}
  };
}
function lineReader(fn){
  let partial=Buffer.alloc(0),discard=false,tail;
  return chunk=>{
    if(!chunk){
      if(discard){const item=tail?.finish();if(item)fn(item)}
      else lines(partial,fn);
      return;
    }
    if(discard){
      const e=chunk.indexOf(10);
      tail?.read(e<0?chunk:chunk.subarray(0,e));
      if(e<0)return;
      const item=tail?.finish();
      if(item)fn(item);
      chunk=chunk.subarray(e+1);discard=false;tail=null;
    }
    if(partial.length)chunk=Buffer.concat([partial,chunk]);
    const end=chunk.lastIndexOf(10)+1;
    lines(chunk.subarray(0,end),fn);partial=chunk.subarray(end);
    if(partial.length>1024*1024){
      tail=toolTail(partial.toString('utf8',0,1024));
      tail?.read(partial);
      partial=Buffer.alloc(0);discard=true;
    }
  };
}
function stream(fd,len,fn){
  const feed=lineReader(fn);
  for(let pos=0;pos<len;){
    const chunk=Buffer.allocUnsafe(Math.min(256*1024,len-pos));
    const n=fs.readSync(fd,chunk,0,chunk.length,pos);if(!n)break;
    pos+=n;feed(chunk.subarray(0,n));
  }
  feed();
}
async function archive(file,collect){
  const {pipeline}=require('node:stream/promises');
  const {createZstdDecompress}=require('node:zlib');
  const feed=lineReader(collect);
  await pipeline(fs.createReadStream(file),createZstdDecompress({chunkSize:256*1024}),async source=>{
    for await(const chunk of source)feed(chunk);
    feed();
  });
}
// Gaps between a tool return and the next response can span a suspended session.
const maxSampleMinutes=5;
const validId=value=>typeof value==='string'&&value.length<=256&&/^\S+$/.test(value);
const positive=value=>Number.isSafeInteger(value)&&value>0;
const normalized=value=>typeof value==='string'&&uuid.test(value)?value.toLowerCase():value;
function readPart(file,id,streamArchive=false){
  const events=[];
  let meta;
  function collect(r){
    const p=r.payload,time=Date.parse(r.timestamp);
    if(r.type==='session_meta'){
      if(!meta)meta={id:normalized(p.id),fork:normalized(p.forked_from_id||p.parent_thread_id),start:Date.parse(p.timestamp)||time};
      return;
    }
    if(!Number.isFinite(time))return;
    const thread=normalized(p?.thread_id??r.thread),turn=normalized(p?.turn_id??r.turn);
    if(thread!=null&&thread!==id){
      if(thread===meta?.fork&&time<meta.start){
        const sum=fields(r.type==='token_usage_record'?p.thread_token_usage:p?.info?.total_token_usage);
        if(sum)events.push({type:'inherited',time,sum});
      }
      return;
    }
    if(turn!=null&&!validId(turn))return;
    const type=r.type==='event_msg'?p.type:r.type;
    const e={type,time,turn};
    if(type==='token_usage_record'||type==='token_count'){
      const record=type==='token_usage_record';
      if(record&&thread==null&&!meta)return;
      e.one=fields(record?p.usage:p.info?.last_token_usage);
      e.sum=fields(record?p.thread_token_usage:p.info?.total_token_usage);
      e.part=record?fields(p.turn_token_usage):null;
      e.key=normalized(p.response_id??p.info?.response_id);
      if((!e.one&&!e.sum)||(e.key!=null&&!validId(e.key)))return;
    }else if(type==='item_completed'){
      if(p.item?.type!=='AgentMessage'||!validId(p.item.id))return;
      if(thread==null&&!meta)return;
      Object.assign(e,{key:normalized(p.item.id),start:p.started_at_ms,end:p.completed_at_ms,tokens:p.content_token_count});
    }else if(type==='task_complete'||type==='turn_aborted'||type==='task_aborted'){
      e.duration=p.duration_ms;e.first=p.time_to_first_token_ms;
    }else if(type!=='task_started'&&type!=='turn_context'&&type!=='tool_returned')return;
    events.push(e);
  }
  function finish(){
    if(meta&&(meta.id!==id||meta.fork&&!Number.isFinite(meta.start)))return null;
    return {events,meta};
  }
  if(/\.zst$/i.test(file)){
    const {zstdDecompressSync}=require('node:zlib');
    if(!zstdDecompressSync)return null;
    if(streamArchive)return archive(file,collect).then(finish);
    lines(zstdDecompressSync(fs.readFileSync(file)),collect);
  }else{
    const fd=fs.openSync(file,'r');
    try{stream(fd,fs.fstatSync(fd).size,collect)}finally{fs.closeSync(fd)}
  }
  return finish();
}
function sameUsage(a,b){
  return a&&b&&a[4]===b[4]&&[0,2].every(i=>a[i]==null||b[i]==null||a[i]===b[i]);
}
// Legacy and native copies can land one millisecond apart in different files.
function counterpart(ticks,e,cost,projected=false){
  for(const ms of [e.time,e.time-1,e.time+1]){
    const match=ticks.get(ms)?.find(r=>!r.paired&&r.turn===e.turn&&r.segment===e.segment&&
      !(r.key&&e.key&&r.key!==e.key)&&(!e.sum||(r.sum?sameUsage(r.sum,e.sum):projected&&!r.applied))&&
      (cost?sameUsage(r.one,cost):sameUsage(r.sum,e.sum)));
    if(match)return match;
  }
}
function merge(parts){
  const events=parts.flatMap(part=>part.events).sort((a,b)=>a.time-b.time);
  const fork=parts.reduce((cut,p)=>p.meta?.fork?Math.min(cut,p.meta.start):cut,Infinity);
  const seen=new Set(),responses=new Map(),ticks=new Map(),counters=new Map(),rows=[];
  let current='',inherited=null,segment=0;
  for(const e of events){
    if(fork!==Infinity&&e.time<fork){
      if(e.sum)inherited=e.sum;
      continue;
    }
    if(e.type==='inherited')continue;
    if(e.type==='task_started'||e.type==='turn_context'){
      if(e.turn)current=e.turn;
    }
    if(e.one||e.sum){
      e.inferred=e.turn==null;
      e.turn??=current;
      if(e.sum?.[4]===0){segment++;rows.push(e);continue}
      e.segment=segment;
      const key=JSON.stringify([e.type,e.key??[segment,e.time,e.turn,e.one,e.sum,e.part]]);
      if(seen.has(key))continue;
      seen.add(key);
      if(e.type==='token_usage_record'){
        if(e.key)responses.set(e.key,e);
        if(e.sum){
          if(!counters.has(e.sum[4]))counters.set(e.sum[4],[]);
          counters.get(e.sum[4]).push(e);
        }
        if(!ticks.has(e.time))ticks.set(e.time,[]);
        ticks.get(e.time).push(e);
      }
    }
    rows.push(e);
  }
  for(const e of rows){
    if(e.type!=='token_count'||e.sum?.[4]===0)continue;
    // A legacy snapshot can arrive several calls or turns after its response.
    const mirror=e.sum&&counters.get(e.sum[4])?.find(r=>r.segment===e.segment&&
      (e.inferred||r.inferred||r.turn===e.turn)&&!(r.key&&e.key&&r.key!==e.key)&&
      sameUsage(r.sum,e.sum)&&(!e.one?.[4]||sameUsage(r.one,e.one)));
    const match=responses.get(e.key)||mirror||counterpart(ticks,e,e.one);
    if(match){
      match.paired=true;match.sum??=e.sum;e.skip=true;
    }
  }
  return {rows,inherited,ticks};
}
function scan(f,id){
  const names=Array.isArray(f)?f:[f];
  return snapshot(names.map(file=>readPart(file,normalized(id))).filter(Boolean));
}
function snapshot(parts){
  const {rows,inherited,ticks}=merge(parts);
  const turns=new Map(),speed=()=>({tokens:0,ms:0,calls:0});
  const threadSpeed=speed();
  let current='',active='',from=NaN,at=0;
  let total=zero(),carried=zero(),baseline=inherited||zero(),cursor=baseline,nativeTotal=0;
  function select(tid,time){
    if(current!==tid){
      current=tid;at=time;
      if(active!==tid)active='';
    }
    if(!turns.has(tid))turns.set(tid,{usage:zero(),speed:speed(),calls:0,textTokens:0,textMs:0,items:new Set()});
    return turns.get(tid);
  }
  for(const e of rows){
    const {time,type}=e;
    if(e.skip)continue;
    if(type==='tool_returned'){
      if(!active||e.turn&&e.turn!==active)continue;
      from=time;at=time;turns.get(active).last=time;
      continue;
    }
    if(type==='task_started'||type==='turn_context'){
      if(!e.turn||turns.get(e.turn)?.closed)continue;
      const t=select(e.turn,time);
      if(type==='task_started'&&t.start==null){
        active=current;t.start=from=time;
      }
      continue;
    }
    if(type==='task_complete'||type==='turn_aborted'||type==='task_aborted'){
      const tid=e.turn??active,t=turns.get(tid);
      if(!t||t.closed)continue;
      if(tid===active)active='';
      t.closed=true;
      t.duration=positive(e.duration)?e.duration:time-t.start;
      if(Number.isSafeInteger(e.first)&&e.first>=0)t.first=e.first;
      at=time;
      continue;
    }
    if(type==='item_completed'){
      if(!active||e.turn!==active)continue;
      const t=turns.get(active);
      if(t.items.has(e.key)||!positive(e.start)||e.start<t.start||e.start>time)continue;
      t.fallback??=e.start-t.start;
      if(!positive(e.end)||e.end<=e.start||e.end>time||!positive(e.tokens))continue;
      t.estimate??=e.start-t.start;
      t.items.add(e.key);
      t.textTokens+=e.tokens;t.textMs+=e.end-e.start;
      t.last=Math.max(t.last||0,e.end);at=Math.max(at,e.end);
      continue;
    }
    const {one,sum,part}=e,tid=e.turn||current,record=type==='token_usage_record';
    // An older legacy counter cannot reset an authoritative native snapshot.
    if(!record&&sum?.[4]&&sum[4]<=nativeTotal)continue;
    // A fork can either continue the inherited counter or start a fresh one.
    if(sum&&(!sum[4]||sum[4]<(nativeTotal||cursor[4])||baseline[4]&&one&&sum[4]===one[4])){
      carried=total;baseline=cursor=zero();nativeTotal=0;
      if(!sum[4])continue;
    }
    const delta=sum?diff(sum,cursor):one;
    if(!record&&delta[4]===0)continue;
    if(!record&&sum){
      const copy=counterpart(ticks,e,one||delta,true);
      if(copy){copy.paired=true;copy.sum??=sum;continue}
    }
    const t=turns.get(tid)||select(tid,time);
    e.applied=true;
    if(record&&sum)nativeTotal=sum[4];
    cursor=sum||add(cursor,one);
    total=add(carried,diff(cursor,baseline));
    t.usage=part||add(t.usage,one||delta);
    t.hasUsage=true;t.last=at=time;
    if(!record||!one)continue;
    if(tid&&e.key)t.calls++;
    if(!active||active!==e.turn)continue;
    const ms=time-from,tokens=one[2];
    from=time;
    if(!(ms>0)||ms>maxSampleMinutes*60000||!tokens)continue;
    for(const v of [threadSpeed,t.speed]){v.tokens+=tokens;v.ms+=ms;v.calls++}
  }
  if(!total[4])return null;
  const thread={durationMs:0,firstMs:0,firstCount:0,textTokens:0,textMs:0,calls:0};
  let thisTurn;
  for(const [tid,t] of turns){
    const duration=t.closed?t.duration:t.last-t.start;
    if(t.hasUsage){
      if(positive(duration))thread.durationMs+=duration;
      if(t.first!=null){thread.firstMs+=t.first;thread.firstCount++}
      thread.textTokens+=t.textTokens;thread.textMs+=t.textMs;thread.calls+=t.calls;
    }
    if(tid===current){
      const estimate=!t.closed&&tid===active?t.estimate??t.fallback:null;
      thisTurn={durationMs:positive(duration)?duration:null,firstMs:t.first??estimate??null,
        estimated:estimate!=null,textTokens:t.textTokens,textMs:t.textMs,calls:t.calls};
    }
  }
  thread.firstMs=thread.firstCount?thread.firstMs/thread.firstCount:null;
  const turn=turns.get(current).usage;
  return {total,turn:turn[4]?turn:null,at:new Date(at).toISOString(),turnId:current,
    speed:{thread:threadSpeed,turn:turns.get(current)?.speed},timing:{thread,turn:thisTurn}};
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
const labels={
  'zh-CN':{
    range:'用量范围',threadLabel:'对话累计',turnLabel:'本轮',asOf:t=>'截至 '+t,token:()=>'Token',
    avg:'平均输出',hitRate:'缓存命中率',inputLabel:'输入',hit:'命中',miss:'未命中',outputLabel:'输出',reasonLabel:'其中推理',
    spent:'耗时',firstAvg:'平均首 Token',firstOne:'首 Token',textRate:'正文 TPS',callLabel:'调用次数',
    units:['时','分','秒',' ms'],
    speed:(n,t,s)=>'本机 '+n+' 次调用，输出 '+t+' 个 Token（含推理）÷ '+s+' 秒。含首字等待和网络延迟，排除可识别的工具等待和超过 '+maxSampleMinutes+' 分钟的单次区间。',
    noSpeed:'暂无可用计时。缺少起止时间或单次区间超过 '+maxSampleMinutes+' 分钟时跳过该次调用。',
    durationAll:'各轮用时之和，包含工具等待，不计轮次间隔。',
    durationOne:'从本轮开始到结束或最近一次有效记录，包含工具等待。',
    firstAll:n=>'仅统计原生首 Token 用时，取 '+n+' 轮的平均值。',
    estimate:'进行中，按首条助手正文的开始时间估算，不含推理或工具消息。',
    firstFinal:'本轮结束时记录的原生首 Token 用时。',
    text:(t,s)=>'已完成的助手正文 '+t+' 个 Token ÷ '+s+' 秒，不含推理和工具调用。',
    noText:'缺少同时具备正文 Token 数和有效起止时间的助手消息。',
    totalHint:"对话累计包含本地记录中可确认的历史用量。分叉前的已知用量会扣除。调用次数和耗时仅统计有明细的部分。",turnHint:"本轮累计优先使用日志中的本轮计数。",
    callsHint:'按响应 ID 去重的有效模型调用次数，包含没有速度数据的调用。'
  },
  'zh-TW':{
    range:'用量範圍',threadLabel:'對話累計',turnLabel:'本輪',asOf:t=>'截至 '+t,token:()=>'Token',
    avg:'平均輸出',hitRate:'快取命中率',inputLabel:'輸入',hit:'命中',miss:'未命中',outputLabel:'輸出',reasonLabel:'其中推理',
    spent:'耗時',firstAvg:'平均首 Token',firstOne:'首 Token',textRate:'正文 TPS',callLabel:'呼叫次數',
    units:['時','分','秒',' 毫秒'],
    speed:(n,t,s)=>'本機 '+n+' 次呼叫，輸出 '+t+' 個 Token（含推理）÷ '+s+' 秒。含首字等待和網路延遲，排除可辨識的工具等待和超過 '+maxSampleMinutes+' 分鐘的單次區間。',
    noSpeed:'暫無可用計時。起訖時間不完整或單次區間超過 '+maxSampleMinutes+' 分鐘時略過該次呼叫。',
    durationAll:'各輪耗時總和，包含工具等待，不計輪次間隔。',
    durationOne:'從本輪開始到結束或最近一次有效紀錄，包含工具等待。',
    firstAll:n=>'只統計原生首 Token 耗時，取 '+n+' 輪的平均值。',
    estimate:'進行中，依第一則助手正文的開始時間估算，不含推理或工具訊息。',
    firstFinal:'本輪結束時記錄的原生首 Token 耗時。',
    text:(t,s)=>'已完成的助手正文 '+t+' 個 Token ÷ '+s+' 秒，不含推理和工具呼叫。',
    noText:'沒有同時具備正文 Token 數與有效起訖時間的助手訊息。',
    totalHint:"對話累計包含本機記錄中可確認的歷史用量。分支前的已知用量會扣除。呼叫次數與耗時只統計有明細的部分。",turnHint:"本回合優先使用記錄中的回合累計。",
    callsHint:'依回應 ID 去除重複的模型呼叫，包含沒有速度資料的有效呼叫。'
  },
  en:{
    range:'Usage scope',threadLabel:'Chat total',turnLabel:'This turn',asOf:t=>'As of '+t,token:n=>n===1?'token':'tokens',
    avg:'Avg. output',hitRate:'Cache hit rate',inputLabel:'Input',hit:'Hits',miss:'Misses',outputLabel:'Output',reasonLabel:'Reasoning',
    spent:'Elapsed',firstAvg:'Avg. first token',firstOne:'First token',textRate:'Text TPS',callLabel:'Calls',
    units:['h ','m ','s',' ms'],
    speed:(n,t,s)=>'Local calls: '+n+'. Output tokens (including reasoning): '+t+' ÷ '+s+' s. Includes first-token wait and network latency. Excludes known tool waits and intervals over '+maxSampleMinutes+' minutes.',
    noSpeed:'No timing data. Calls with missing timestamps or intervals over '+maxSampleMinutes+' minutes are skipped.',
    durationAll:'Total time across turns, including tool waits and excluding gaps between turns.',
    durationOne:'From the start of this turn to its end or the latest valid record, including tool waits.',
    firstAll:n=>'Mean time to first token across turns with a native measurement ('+n+').',
    estimate:'In progress. Estimated from the start of the first assistant text, excluding reasoning and tool messages.',
    firstFinal:'Time to first token recorded at the end of this turn.',
    text:(t,s)=>'Completed assistant text: '+t+(t==='1'?' token':' tokens')+' ÷ '+s+' s, excluding reasoning and tool calls.',
    noText:'No assistant message has both a text token count and valid start and end times.',
    totalHint:"Chat totals include earlier usage reported by local counters, minus known usage before a fork. Calls and timing require individual records.",turnHint:"This turn uses the turn counter when available.",
    callsHint:'Valid model calls counted once per response ID, including calls without speed data.'
  },
  ja:{
    range:'集計範囲',threadLabel:'会話の合計',turnLabel:'今回',asOf:t=>t+' 時点',token:()=>'トークン',
    avg:'平均出力',hitRate:'キャッシュヒット率',inputLabel:'入力',hit:'ヒット',miss:'ミス',outputLabel:'出力',reasonLabel:'うち推論',
    spent:'経過時間',firstAvg:'初回応答の平均',firstOne:'初回応答',textRate:'本文 TPS',callLabel:'呼び出し回数',
    units:['時間','分','秒',' ミリ秒'],
    speed:(n,t,s)=>'この端末での呼び出し '+n+' 回。出力 '+t+' トークン（推論を含む）÷ '+s+' 秒。最初のトークンの待ち時間と通信遅延を含み、識別できたツールの待ち時間と '+maxSampleMinutes+' 分を超える区間は除外します。',
    noSpeed:'計測データがありません。開始・終了時刻が不明な場合や '+maxSampleMinutes+' 分を超える区間は除外します。',
    durationAll:'各ターンの所要時間の合計。ツールの待ち時間を含み、ターン間の空き時間は除外します。',
    durationOne:'今回のターンの開始から終了または最新の有効な記録まで。ツールの待ち時間を含みます。',
    firstAll:n=>'最初のトークンまでの時間が直接記録された '+n+' ターンの平均です。',
    estimate:'進行中のため、最初のアシスタント本文の開始時刻から推定しています。推論やツールのメッセージは除外します。',
    firstFinal:'ターン終了時に記録された最初のトークンまでの時間です。',
    text:(t,s)=>'生成済みのアシスタント本文 '+t+' トークン ÷ '+s+' 秒。推論とツール呼び出しは除外します。',
    noText:'本文のトークン数と有効な開始・終了時刻がそろったアシスタントメッセージがありません。',
    totalHint:"会話の合計には記録された過去の使用量も含み、分岐前の既知の使用量を差し引きます。呼び出し回数と時間は明細がある分のみ集計します。",turnHint:"今回の使用量は、記録があればターンの累計を優先します。",
    callsHint:'応答 ID ごとに重複を除いた有効なモデル呼び出し回数。速度データのない呼び出しも含みます。'
  },
  ko:{
    range:'사용량 범위',threadLabel:'대화 누적',turnLabel:'이번 턴',asOf:t=>t+' 기준',token:()=>'토큰',
    avg:'평균 출력',hitRate:'캐시 적중률',inputLabel:'입력',hit:'적중',miss:'미적중',outputLabel:'출력',reasonLabel:'추론 토큰',
    spent:'소요 시간',firstAvg:'평균 첫 토큰',firstOne:'첫 토큰',textRate:'본문 TPS',callLabel:'호출 횟수',
    units:['시간 ','분 ','초',' 밀리초'],
    speed:(n,t,s)=>'이 기기에서 '+n+'회 호출. 출력 토큰 '+t+'개(추론 포함) ÷ '+s+'초. 첫 토큰 대기 시간과 네트워크 지연을 포함하며, 확인 가능한 도구 대기 시간과 '+maxSampleMinutes+'분을 초과하는 구간은 제외합니다.',
    noSpeed:'사용 가능한 시간 데이터가 없습니다. 시작 또는 종료 시각이 없거나 '+maxSampleMinutes+'분을 초과한 호출은 제외합니다.',
    durationAll:'각 턴의 소요 시간 합계입니다. 도구 대기 시간은 포함하고 턴 사이의 공백은 제외합니다.',
    durationOne:'이번 턴 시작부터 종료 또는 최근 유효한 기록까지의 시간입니다. 도구 대기 시간도 포함합니다.',
    firstAll:n=>'첫 토큰 대기 시간이 직접 기록된 '+n+'개 턴의 평균입니다.',
    estimate:'진행 중입니다. 첫 번째 어시스턴트 본문 시작 시각으로 추정하며 추론과 도구 메시지는 제외합니다.',
    firstFinal:'이번 턴 종료 시 기록된 첫 토큰 대기 시간입니다.',
    text:(t,s)=>'완료된 어시스턴트 본문 토큰 '+t+'개 ÷ '+s+'초. 추론과 도구 호출은 제외합니다.',
    noText:'본문 토큰 수와 유효한 시작 및 종료 시각이 모두 있는 어시스턴트 메시지가 없습니다.',
    totalHint:"대화 합계에는 로컬 기록으로 확인된 이전 사용량이 포함되며 분기 이전의 확인된 사용량은 제외됩니다. 호출 수와 시간은 상세 기록이 있는 경우만 집계합니다.",turnHint:"이번 턴의 누적 사용량이 기록되어 있으면 그 값을 우선 사용합니다.",
    callsHint:'응답 ID를 기준으로 중복을 제거한 유효한 모델 호출 횟수입니다. 속도 데이터가 없는 호출도 포함합니다.'
  }
};
function selectedLocale(){
  try{
    const file=path.join(__dirname,'language.txt');
    const info=fs.statSync(file,{throwIfNoEntry:false});
    if(!info&&fs.statSync(path.join(__dirname,'install-state.json'),{throwIfNoEntry:false})?.isFile())return 'zh-CN';
    if(info?.isFile()&&info.size<=64){
      const bytes=fs.readFileSync(file);
      const bom=bytes.length>=2?bytes.readUInt16BE(0):0;
      const encoding=bom===0xfffe?'utf-16le':bom===0xfeff?'utf-16be':'utf-8';
      const code=new TextDecoder(encoding,{fatal:true}).decode(bytes).replace(/^\p{White_Space}+|\p{White_Space}+$/gu,'');
      if(bytes.length<=64&&Object.hasOwn(labels,code))return code;
    }
  }catch{}
  const locale=Intl.DateTimeFormat().resolvedOptions().locale.replaceAll('_','-');
  if(/^zh(?:-|$)/i.test(locale))return /-(TW|HK|MO|Hant)(?:-|$)/i.test(locale)?'zh-TW':'zh-CN';
  return /^ja(?:-|$)/i.test(locale)?'ja':/^ko(?:-|$)/i.test(locale)?'ko':'en';
}
function view(snap,id,card,locale='zh-CN'){
  return renderCard(snap,id,cardOptions(card),typeof locale==='string'&&Object.hasOwn(labels,locale)?locale:'zh-CN');
}
function renderCard(snap,id,options,locale){
  const tr=labels[locale];
  const [hour,minute,second,millisecond]=tr.units;
  const {scope:selected,compact,showTiming,showTPS,showCache,showReason,showTime,accent}=options;
  const uid=createHash('sha256').update(JSON.stringify(['card5',id,snap,options,locale])).digest('hex').slice(0,14);
  const render=(src,obj)=>src.replace(/\{\{#(\w+)\}\}([\s\S]*?)\{\{\/\1\}\}/g,(_,key,body)=>obj[key]?render(body,obj):'')
    .replace(/\{\{(\w+)\}\}/g,(_,key)=>key==='thread'||key==='turn'?obj[key]:String(obj[key])
      .replaceAll('&','&amp;').replaceAll('"','&quot;').replaceAll('<','&lt;').replaceAll('>','&gt;'));
  const tmpl=name=>fs.readFileSync(path.join(__dirname,name+'.html'),'utf8').trim();
  const fmt=n=>n==null?'—':n.toLocaleString(locale);
  function elapsed(ms){
    if(!(ms>0))return '—';
    if(ms<1000)return Math.max(1,Math.round(ms))+millisecond;
    if(ms<59995)return (ms/1000).toFixed(2)+' '+second;
    const seconds=Math.round(ms/1000),minutes=Math.floor(seconds/60);
    return minutes<60?minutes+minute+seconds%60+second:Math.floor(minutes/60)+hour+minutes%60+minute.trim();
  }
  const panel=(a,scope)=>{
    let [i,c,o,r,t]=a||[];
    const pct=i&&c!=null?c*100/i:null;
    const speed=a&&snap.speed?.[scope];
    const tps=speed?.ms?'≈'+(1000*speed.tokens/speed.ms).toFixed(1):'—';
    const speedHint=speed?.ms?tr.speed(fmt(speed.calls),fmt(speed.tokens),(speed.ms/1000).toFixed(3)):tr.noSpeed;
    const timing=snap.timing?.[scope],thread=scope==='thread';
    const durationHint=thread?tr.durationAll:tr.durationOne;
    const firstHint=thread?tr.firstAll(fmt(timing?.firstCount??0)):timing?.estimated?tr.estimate:tr.firstFinal;
    const textHint=timing?.textMs?tr.text(fmt(timing.textTokens),(timing.textMs/1000).toFixed(3)):tr.noText;
    return render(tmpl('panel'),{...tr,uid,scope,totalInfo:thread?tr.totalHint:tr.turnHint,showTiming,durationHint,firstHint,textHint,firstLabel:thread?tr.firstAvg:tr.firstOne,token:tr.token(t),
      duration:elapsed(timing?.durationMs),first:timing?.firstMs===0?'0'+millisecond:(timing?.estimated?'≈':'')+elapsed(timing?.firstMs),
      textTPS:timing?.textMs?(1000*timing.textTokens/timing.textMs).toFixed(1):'—',calls:fmt(timing?.calls||null),tps,speedHint,showTPS,showCache,showReason,details:!compact,rates:showTPS||showCache,hidden:scope!==selected?'hidden':'',total:fmt(t),input:fmt(i),output:fmt(o),reason:fmt(r),
      cached:fmt(c),uncached:fmt(c==null?null:i-c),rate:pct==null?'—':pct.toFixed(2)+'%',width:pct??0});
  };
  const d=new Date(snap.at);
  const time=Number.isNaN(d.getTime())?'—':d.toLocaleTimeString(locale,{hour:'2-digit',minute:'2-digit',second:'2-digit'});
  const html=render(tmpl('widget'),{...tr,uid,locale,time:tr.asOf(time),accent,layout:compact?'tl-compact':'tl-full',showTime:showTime&&!compact,
    timingColumns:showTPS?4:3,columns:2+2*Number(showCache)+Number(showReason),threadSelected:selected==='thread',turnSelected:selected==='turn',
    thread:panel(snap.total,'thread'),turn:panel(snap.turn,'turn')});
  if(/undefined|NaN|\{\{/.test(html))throw Error('Incomplete snapshot');
  const digest=createHash('sha256').update(html).digest('hex').slice(0,20);
  return {name:'token-usage-glass-'+locale.toLowerCase()+'-'+digest+'.html',html};
}
async function main(){
  const id=normalized(process.env.CODEX_THREAD_ID);
  if(!uuid.test(id||'')||(process.env.CODEX_SESSION_ID&&normalized(process.env.CODEX_SESSION_ID)!==id))return;
  let card;
  try{
    card=JSON.parse(fs.readFileSync(path.join(__dirname,'install-state.json'),'utf8').replace(/^\uFEFF/,''))?.Card;
  }catch{}
  const options=cardOptions(card);
  if(!options.enabled)return;
  const home=process.env.CODEX_HOME||path.join(os.homedir(),'.codex');
  const dirs=files(path.join(home,'visualizations'),3,e=>e.isDirectory()&&normalized(e.name)===id);
  const dir=dirs.sort().at(-1);if(!dir)return;
  const name=new RegExp('^rollout-(?:\\d{4}-\\d{2}-\\d{2}T\\d{2}-\\d{2}-\\d{2}(?:\\.\\d+)?-)?'+id+'(?:_'+uuid.source.slice(1,-1)+')?\\.jsonl(?:\\.zst)?$','i');
  const logs=['sessions','archived_sessions'].flatMap(root=>files(path.join(home,root),3,e=>e.isFile()&&name.test(e.name)));
  const order=file=>path.basename(file).toLowerCase();
  logs.sort((a,b)=>order(a)<order(b)?-1:order(a)>order(b)?1:0);
  const parts=[];
  for(const file of logs){
    try{
      const part=await readPart(file,id,true);
      if(part)parts.push(part);
    }catch(error){
      if(!['ENOENT','EACCES','EPERM','EBUSY'].includes(error.code)&&!/^ZSTD_|^Z_/.test(error.code))throw error;
    }
  }
  const snap=snapshot(parts);if(!snap)return;
  const out=renderCard(snap,id,options,selectedLocale()),dest=path.join(dir,out.name);
  try{fs.writeFileSync(dest,out.html,{flag:'wx',encoding:'utf8'})}
  catch(e){if(e.code!=='EEXIST'||!fs.lstatSync(dest).isFile()||fs.readFileSync(dest,'utf8')!==out.html)throw e}
  const ref=JSON.stringify({path:dest.replaceAll('\\','/')});
  console.log('\ue200visualize\ue202'+ref+'\ue201');
}
if(require.main===module)main().catch(e=>{console.error('Token widget unavailable: '+(e.code||'snapshot error'));process.exitCode=1});
module.exports={scan,view};
