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
    callsHint:'응답 ID를 기준으로 중복을 제거한 유효한 모델 호출 횟수입니다. 속도 데이터가 없는 호출도 포함합니다.'
  }
};
function selectedLocale(){
  try{
    const code=fs.readFileSync(path.join(__dirname,'language.txt'),'utf8').trim();
    if(Object.hasOwn(labels,code))return code;
  }catch{}
  const locale=Intl.DateTimeFormat().resolvedOptions().locale;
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
    return render(tmpl('panel'),{...tr,uid,scope,showTiming,durationHint,firstHint,textHint,firstLabel:thread?tr.firstAvg:tr.firstOne,token:tr.token(t),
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
  return {name:'token-usage-glass-'+locale+'-'+uid+'.html',html};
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
  const out=renderCard(snap,id,options,selectedLocale()),dest=path.join(dir,out.name);
  try{fs.writeFileSync(dest,out.html,{flag:'wx',encoding:'utf8'})}
  catch(e){if(e.code!=='EEXIST'||!fs.lstatSync(dest).isFile()||fs.readFileSync(dest,'utf8')!==out.html)throw e}
  const ref=JSON.stringify({path:dest.replaceAll('\\','/')});
  console.log('\ue200visualize\ue202'+ref+'\ue201');
}
if(require.main===module){try{main()}catch(e){console.error('Token widget unavailable: '+(e.code||'snapshot error'));process.exitCode=1}}
module.exports={scan,view};
