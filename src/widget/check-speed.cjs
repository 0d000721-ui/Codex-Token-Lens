const {test}=require('node:test'), assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),os=require('node:os');
const meter=require(process.env.WIDGET_MODULE||'./usage.cjs');
const id="test",date=sec=>new Date(1780000000000+sec*1000).toISOString();
const event=(sec,p,type='event_msg')=>JSON.stringify({timestamp:date(sec),type,payload:p});
const start=(s,t)=>event(s,{type:'task_started',turn_id:t});
const usage=n=>({input_tokens:1000,cached_input_tokens:875,output_tokens:n,reasoning_output_tokens:10,total_tokens:1000+n});
const resp=(s,t,n,sum,key=t+s,thread=id)=>event(s,{thread_id:thread,turn_id:t,response_id:key,usage:usage(n),thread_token_usage:usage(sum),turn_token_usage:usage(n)},'token_usage_record');
const tool=(s,size=3)=>event(s,{type:'custom_tool_call_output',output:'x'.repeat(size)},'response_item');
function fixture(rows,options,locale){
 const tmp=fs.mkdtempSync(path.join(os.tmpdir(),'tps-cases-')),file=path.join(tmp,'fixture.jsonl');
 try{
  fs.writeFileSync(file,rows.join('\n')+'\n');
  const snap=meter.scan(file,id),{html}=meter.view(snap,id,options,locale);
  assert.doesNotMatch(html,/undefined|NaN|Infinity|\{\{/);
  assert.match(html,/87\.50%/);
  return html;
 }finally{fs.unlinkSync(file);fs.rmdirSync(tmp)}
}
function render(rows){
  const html=fixture(rows);
  const readings=[...html.matchAll(/class="tl-value">([^<]+)<\/span>\s*<span class="tl-label">TPS/g)].map(m=>m[1]);
  return readings.map(v=>v.replace(/^[≈~]\s*/,''));
}
test('weighted output TPS excludes tool waits and gaps between turns',()=>{
 const rows=[start(0,'a'),resp(2,'a',40,40),tool(42),resp(45,'a',120,160),event(46,{type:'task_complete',turn_id:'a'}),start(5000,'b'),resp(5001,'b',80,240)];
 assert.deepEqual(render(rows),['40.0','80.0']);
});
test('deduplicates response IDs and ignores unrelated responses',()=>{
 assert.deepEqual(render([start(0,'a'),resp(2,'a',50,50,'q'),resp(3,'a',50,50,'q'),resp(4,'a',900,950,'k','other'),resp(5,'a',100,150)]),['30.0','30.0']);
});
test('an unmeasured turn must not display stale TPS',()=>{
 assert.deepEqual(render([start(1,'a'),resp(4,'a',100,100),start(60,'b')]),['33.3','—']);
});
test('missing start, reversed or zero-length intervals yield placeholders',()=>{
 for(const x of [[],[start(4,'a')],[start(5,'a')]])assert.deepEqual(render([...x,resp(4,'a',100,100)]),['—','—']);
});
test('a long tool result spanning multiple read blocks still excludes its wait',()=>{
 assert.deepEqual(render([start(0,'a'),resp(2,'a',40,40),tool(99,1700000),resp(102,'a',100,140)]),['28.0','28.0']);
});
test('legacy total and partial writes preserve counts without invented rates',()=>{
 assert.deepEqual(render([start(0,'a'),event(2,{type:'token_count',info:{total_token_usage:usage(50),last_token_usage:usage(50)}}),'{"type":"token_usage_record"']),['—','—']);
});
test('skip hours-long pauses with their tokens but retain neighboring samples',()=>{
 assert.deepEqual(render([start(0,'a'),resp(3,'a',60,60),resp(21312,'a',1507,1567),resp(21315,'a',90,1657)]),['25.0','25.0']);
 assert.deepEqual(render([start(0,'a'),resp(301,'a',300,300)]),['—','—']);
});
const snapshot={at:date(4),turnId:'b',total:[1000,875,100,10,1100],turn:[100,50,50,20,150]};
const card=options=>meter.view(snapshot,id,options);
test('default selection, compact turn and per-snapshot filenames',()=>{
 const full=card(),small=card({Scope:'turn',Compact:true,Accent:'orange'});
 assert.match(full.html,/-thread" aria-selected="true"/);
 assert.match(full.html,/#6a9bcc/);
 assert.match(full.html,/截至 .*[\s\S]*其中推理/);
 assert.match(small.html,/-turn" aria-selected="true"/);
 assert.match(small.html,/-thread" hidden>/);
 assert.match(small.html,/-turn" >[\s\S]*?>150</);
 assert.match(small.html,/#d97757/);
 assert.match(small.html,/1,100[\s\S]+TPS[\s\S]+87\.50%/);
 assert.doesNotMatch(small.html,/<dl|class="tl-track"|截至/);
 assert.notEqual(full.name,small.name);
 assert.notEqual(full.name,card({Accent:'green'}).name);
});
test('scope tabs have no inset underline and cache bars keep the accent',()=>{
 const full=card().html,compact=card({Scope:'turn',Compact:true}).html;
 const preview=fs.readFileSync(path.join(__dirname,'../installer/manage.html'),'utf8');
 for(const [name,html] of Object.entries({full,compact,preview})){
  assert.doesNotMatch(html,/(?:aria-(?:selected|pressed)="?true|\.nav-link\.active)[^{]*\{[^}]*\binset\s+0(?:px)?\s+-[\d.]+px/i,name);
 }
 assert.match(full,/\.tl-fill\s*\{[^}]*background:[^}]*var\(--sky\)/);
 assert.match(preview,/#fill\s*\{[^}]*background:[^}]*var\(--tone\)/);
 for(const [scope,pressed] of [['thread','true'],['turn','false']]){
  const button=preview.match(new RegExp('<button[^>]* id="'+scope+'"[^>]*>'))?.[0];
  assert.ok(button?.includes('aria-pressed="'+pressed+'"'),scope);
 }
});
test('optional metrics disappear independently in both panels',()=>{
 for(const [option,pattern] of Object.entries({ShowTime:/截至/,ShowCache:/命中|class="tl-track"|87\.50%|875/,ShowTPS:/TPS|平均输出|助手正文 .*个 Token/,ShowTiming:/耗时|首 Token|正文 TPS|调用次数/,ShowReason:/其中推理/})){
  const result=card({[option]:false,Accent:'green'});
  assert.doesNotMatch(result.html,pattern);
  assert.match(result.html,/#788c5d/);
  if(option==='ShowTPS')assert.match(result.html,/耗时[\s\S]+首 Token[\s\S]+调用次数/);
  assert.match(result.html,/>输入<[\s\S]+>输出</);
  assert.match(result.html,option==='ShowCache'?/TPS/:/87\.50%/);
 }
});
test('unsupported types and CSS or markup injection fall back to defaults',()=>{
 const bad='"></style><script>alert(1)</script>';
 for(const Accent of [bad,'constructor','__proto__',['orange'],{}]){
  assert.deepEqual(card({Accent,Scope:bad,ShowCache:0,ShowTPS:'false',Compact:1,Enabled:'false',Blur:bad,Radius:bad}),card());
 }
});
test('CLI reads sibling Card on every invocation and disabled mode emits nothing',()=>{
 const root=fs.mkdtempSync(path.join(os.tmpdir(),'widget-state-'));
 const thread='00000000-0000-4000-8000-000000000001';
 const dir=path.join(root,'visualizations',thread),state=path.join(root,'install-state.json');
 const env={...process.env,CODEX_HOME:root,CODEX_THREAD_ID:thread,CODEX_SESSION_ID:thread};
 const language=path.join(root,'language.txt');
 const run=(system='zh-CN')=>{
  const mock='Intl.DateTimeFormat.prototype.resolvedOptions=()=>({locale:'+JSON.stringify(system)+'})';
  return require('node:child_process').execFileSync(process.execPath,
   ['--import=data:text/javascript,'+encodeURIComponent(mock),path.join(root,'usage.cjs')],{env,encoding:'utf8',windowsHide:true});
 };
 try{
  const src=path.dirname(require.resolve(process.env.WIDGET_MODULE||'./usage.cjs'));
  for(const file of ['usage.cjs','panel.html','widget.html'])fs.copyFileSync(path.join(src,file),path.join(root,file));
  fs.mkdirSync(dir,{recursive:true});
  fs.mkdirSync(path.join(root,'sessions'));
  fs.writeFileSync(path.join(root,'sessions','rollout-'+thread+'.jsonl'),resp(2,'a',50,50,'a',thread));
  fs.writeFileSync(state,'\ufeff{"Card":{"Enabled":false}}');
  assert.equal(run(),'');
  assert.deepEqual(fs.readdirSync(dir),[]);
  fs.writeFileSync(state,'{');
  const ref=run();
  assert.match(ref,/visualize.*token-usage-glass-/);
  fs.writeFileSync(state,'{"Card":{"ShowCache":false}}');
  const next=run();
  assert.notEqual(next,ref);
  assert.equal(run(),next);
  const file=fs.readdirSync(dir).find(name=>next.includes(name));
  assert.doesNotMatch(fs.readFileSync(path.join(dir,file),'utf8'),/命中/);
  assert.match(run('ko-KR'),/glass-zh-cn-/);
  fs.writeFileSync(language,'\ufeffja','utf16le');
  assert.match(run('ko-KR'),/glass-ja-/);
  fs.writeFileSync(language,Buffer.from('\ufeffko','utf16le').swap16());
  assert.match(run('ja-JP'),/glass-ko-/);
  fs.writeFileSync(language,' '.repeat(65)+'en');
  assert.match(run('ko-KR'),/glass-ko-/);
  fs.writeFileSync(language,'auto');
  for(const [system,expected] of [['zh-Hant','zh-TW'],['zh-HK','zh-TW'],['zh-MO','zh-TW'],['zh-TW','zh-TW'],
    ['zh-SG','zh-CN'],['ja-JP','ja'],['ko-KR','ko'],['de-DE','en']]){
   assert.ok(run(system).includes('glass-'+expected.toLowerCase()+'-'),system);
  }
  for(const code of ['zh-CN','zh-TW','en','ja','ko']){
   fs.writeFileSync(language,'\ufeff'+code+'\r\n');
   const reference=run(code==='ja'?'en':'ja');
   const ref=reference.trim().match(/^\ue200visualize\ue202(\{.+\})\ue201$/);
   assert.ok(ref,reference);
   const name=path.basename(JSON.parse(ref[1]).path);
   assert.match(name,/^[a-z0-9]+(?:-[a-z0-9]+)*\.html$/);
   assert.ok(name.startsWith('token-usage-glass-'+code.toLowerCase()+'-'));
   assert.ok(fs.readFileSync(path.join(dir,name),'utf8').includes('lang="'+code+'"'));
  }
  fs.writeFileSync(language,'"><script>alert(1)</script>');
  assert.equal(run(),next);
 }finally{fs.rmSync(root,{recursive:true,force:true})}
});

const message=(t,key,s,e,n,changes={})=>event(e,{type:'item_completed',thread_id:id,turn_id:t,
 item:{type:'AgentMessage',id:key,text:'private message'},started_at_ms:Date.parse(date(s)),completed_at_ms:Date.parse(date(e)),content_token_count:n,...changes});
function details(rows,options){
 const html=fixture(rows,options);
 assert.doesNotMatch(html,/private message/);
 return [...html.matchAll(/<dl class="tl-stats tl-timing">([\s\S]*?)<\/dl>/g)].map(m=>[...m[1].matchAll(/<dd>([^<]+)<\/dd>/g)].map(v=>v[1]));
}
test('native timing, active estimates and weighted text rates remain distinct in both tabs',()=>{
 const a=message('a','first',1,3,30);
 const rows=[start(0,'a'),a,a,resp(4,'a',50,50),tool(14),resp(15,'a',60,110),
  event(16,{type:'task_complete',turn_id:'a',duration_ms:15500,time_to_first_token_ms:450}),
  start(1000,'b'),message('b','foreign',1000.1,1001,900,{thread_id:'other'}),
  message('b','r',1000.1,1001,999,{item:{type:'Reasoning',id:'r'}}),message('a','old',1000.2,1001,500),
  resp(1001,'b',80,190),message('b','second',1002,1003,60)];
 assert.deepEqual(details(rows),[['18.50 秒','450 ms','30.0','3'],['3.00 秒','≈2.00 秒','60.0','1']]);
 assert.match(fixture(rows,{Scope:'turn'}),/-thread" hidden>[\s\S]+-turn" >[\s\S]+估算/);
 rows.push(event(1005,{type:'task_complete',turn_id:'b',duration_ms:4800,time_to_first_token_ms:850}));
 assert.deepEqual(details(rows),[['20.30 秒','650 ms','30.0','3'],['4.80 秒','850 ms','60.0','1']]);
 assert.deepEqual(details(rows,{ShowTPS:false}),[['20.30 秒','650 ms','3'],['4.80 秒','850 ms','1']]);
 for(const opts of [{Compact:true},{ShowTiming:false}])assert.deepEqual(details(rows,opts),[]);
});
test('aborts close elapsed time, missing native timings and new turns keep placeholders',()=>{
 const rows=[start(1,'a'),resp(3,'a',40,40,'q'),resp(4,'a',40,40,'q'),message('a','zero',4,4,60),
  message('a','empty',4,5,0),event(7,{type:'turn_aborted',turn_id:'a'})];
 assert.deepEqual(details(rows),[['6.00 秒','—','—','1'],['6.00 秒','—','—','1']]);
 rows.push(start(99,'b'));
 assert.deepEqual(details(rows),[['6.00 秒','—','—','1'],['—','—','—','—']]);
});
test('legacy counts and calls without a usable speed interval',()=>{
 const count=event(4,{type:'token_count',info:{total_token_usage:usage(50)}});
 assert.deepEqual(details([start(1,'a'),count]),[['3.00 秒','—','—','—'],['3.00 秒','—','—','—']]);
 assert.deepEqual(details([resp(1,'a',50,50)]),[['—','—','—','1'],['—','—','—','1']]);
});

test('record-only clients retain raw token totals even without turn IDs',()=>{
 const raw=event(2,{thread_id:id,response_id:'r',usage:usage(80)},'token_usage_record');
 const rows=[raw,raw];
 assert.match(fixture(rows),/class="tl-total">1,080</);
 assert.deepEqual(render(rows),['—','—']);
});
test('do not mix tool timings, miss an abort, or drop responses after a snapshot',()=>{
 const next=event(4,{turn_id:'a',thread_id:id,response_id:'second',usage:usage(80)},'token_usage_record');
 const rows=[start(1,'a'),resp(2,'a',40,40),
  event(3,{type:'function_call_output',thread_id:'other',turn_id:'a'},'response_item'),
  event(3.5,{type:'custom_tool_call_output',thread_id:id,turn_id:'b'},'response_item'),
  next,next,event(7,{type:'task_aborted',turn_id:'a',duration_ms:6000})];
 assert.deepEqual(render(rows),['40.0','40.0']);
 assert.equal(details(rows)[1][0],'6.00 秒');
 assert.equal(fixture(rows).match(/class="tl-total">2,120</g)?.length,2);
});
test('invalid, duplicate and unrelated events do not inflate timing',()=>{
 const rows=[start(1,'a'),resp(2,'a',40,40),message('a','n',3,4,30),
  message('a','n',4,9,999),message('a','',3,8,60),event(10,{type:'task_complete',turn_id:'b',duration_ms:9000}),
  event(11,{type:'task_complete',turn_id:'a',thread_id:'other',time_to_first_token_ms:9000}),
  message('a','tool',5,13,200,{item:{type:'ToolCall',id:'tool',text:'x'.repeat(100000)}})];
 assert.deepEqual(details(rows),[['3.00 秒','—','30.0','1'],['3.00 秒','≈2.00 秒','30.0','1']]);
});

test('localized tabs, cache descriptions, timing hints, counts and compact cards',()=>{
 const rows=[start(0,'a'),resp(1,'a',45,45),event(2,{type:'task_complete',turn_id:'a',duration_ms:3600000,time_to_first_token_ms:123}),
  start(10,'b'),message('b','m',10.5,11.5,30),resp(12,'b',60,105)];
 for(const [locale,range,all,one,rate,duration,first,output,text,estimate,empty] of [
  ['zh-CN','用量范围','对话累计','本轮','缓存命中率','1时0分','123 ms','本机 2 次调用','正文 30 个 Token','估算','暂无可用计时'],
  ['zh-TW','用量範圍','對話累計','本輪','快取命中率','1時0分','123 毫秒','本機 2 次呼叫','正文 30 個 Token','估算','暫無可用計時'],
  ['en','Usage scope','Chat total','This turn','Cache hit rate','1h 0m','123 ms','Local calls: 2','text: 30 tokens','Estimated','No timing data'],
  ['ja','集計範囲','会話の合計','今回','キャッシュヒット率','1時間0分','123 ミリ秒','呼び出し 2 回','本文 30 トークン','推定','計測データがありません'],
  ['ko','사용량 범위','대화 누적','이번 턴','캐시 적중률','1시간 0분','123 밀리초','기기에서 2회','본문 토큰 30개','추정','사용 가능한 시간 데이터가 없습니다']
 ]){
  const full=fixture(rows,{},locale);
  for(const str of ['lang="'+locale+'"','aria-label="'+range+'"','>'+all+'</button>','>'+one+'</button>',
    'aria-label="'+rate+' 87.50%"',duration,first,output,text,estimate,'≈35.0','>30.0<','1,105',
    new Date(date(12)).toLocaleTimeString(locale,{hour:'2-digit',minute:'2-digit',second:'2-digit'})]){
   assert.ok(full.includes(str),locale+' missing '+str);
  }
  assert.doesNotMatch(full,/private message/);
  const small=meter.view(snapshot,id,{Compact:true,Scope:'turn'},locale).html;
  assert.ok(small.includes(empty));
  assert.match(small,/-turn" aria-selected="true"/);
  assert.doesNotMatch(small,/<dl|class="tl-time"|class="tl-track"/);
 }
});
test('locale and interpolated values cannot introduce markup or paths',()=>{
 for(const code of ['../en','constructor','__proto__','"><script>alert(1)</script>',['en'],{}]){
  assert.deepEqual(meter.view(snapshot,id,{},code),card());
 }
 const bad='"><script>alert(1)</script>';
 const {html}=meter.view({...snapshot,turn:[100,50,50,20,bad]},id,{},'en');
 assert.doesNotMatch(html,/<script>/);
 assert.match(html,/&lt;script&gt;/);
});

const oldCount=(s,t,sum,last)=>event(s,{type:'token_count',turn_id:t,info:{total_token_usage:sum,last_token_usage:last}});
const rawCall=(s,t,key,n,extra={})=>event(s,{thread_id:id,turn_id:t,response_id:key,usage:n,...extra},'token_usage_record');
const units=n=>({input_tokens:100*n,output_tokens:10*n,total_tokens:110*n});
function scanParts(...parts){
 const root=fs.mkdtempSync(path.join(os.tmpdir(),'widget-parts-'));
 try{
  const names=parts.map((rows,i)=>{
   const file=path.join(root,i+'.jsonl');
   fs.writeFileSync(file,rows.join('\n'));return file;
  });
  return meter.scan(names.length===1?names[0]:names,id);
 }finally{fs.rmSync(root,{recursive:true,force:true})}
}
test('merge raw events before deltas, ignore copied counters, and retain reset boundaries',()=>{
 const a=oldCount(1,'a',units(1)),b=oldCount(2,'a',units(3));
 const split=scanParts([b],[a,b]);
 assert.deepEqual(split,scanParts([a,b]));
 assert.equal(split.total[4],330);
 assert.equal(scanParts([a,oldCount(2,'a',{total_tokens:0}),oldCount(3,'b',units(1))]).total[4],220);
 assert.equal(scanParts([b,oldCount(3,'b',{total_tokens:110})]).total[4],440);
 assert.equal(scanParts([a,oldCount(2,'b',{total_tokens:330})]).turn[4],220);
});
test('legacy copies are paired by time and turn while native snapshots preserve unobserved history',()=>{
 const a=rawCall(1,'a','one',units(1)),legacy=oldCount(1,'a',units(1),units(1));
 for(const parts of [[[a],[legacy]],[[legacy],[a]]]){
  const snap=scanParts(...parts);
  assert.equal(snap.total[4],110);
  assert.equal(snap.timing.thread.calls,1);
 }
 assert.equal(scanParts([legacy,rawCall(2,'b','two',units(1))]).total[4],220);
 const recent=rawCall(1,'a','first',units(1),{thread_token_usage:units(8),turn_token_usage:units(2)});
 const snap=scanParts([recent,rawCall(2,'a','next',units(1))]);
 assert.deepEqual([snap.total[4],snap.turn[4],snap.timing.thread.calls],[990,330,2]);
});
test('wrong metadata and inherited turns cannot appear in the child',()=>{
 const meta=event(5,{id,forked_from_id:'parent'},'session_meta');
 const before=[meta,start(0,'parent'),oldCount(1,'parent',units(1))];
 assert.equal(scanParts(before),null);
 assert.equal(scanParts([event(5,{id:'other'},'session_meta'),oldCount(6,'b',units(9))]),null);
 assert.equal(scanParts(before,[oldCount(6,'b',units(3))]).total[4],220);
 const tagged=rawCall(1,'parent','inherited',units(1),{thread_id:'parent',thread_token_usage:units(1)});
 assert.equal(scanParts([meta,tagged],[oldCount(6,'b',units(3))]).total[4],220);
 assert.equal(scanParts([...before,rawCall(6,'b','own',units(2))]).total[4],220);
});
test('same-ms transitions, cross-file tool waits and ongoing elapsed use the right boundaries',()=>{
 const a=rawCall(1,'a','first',units(4)),b=rawCall(31,'a','second',units(4));
 const first=[start(0,'a'),a,tool(31,1700000)];
 const second=[b,rawCall(33,'a','third',units(8)),event(33,{type:'task_complete',turn_id:'a'}),start(33,'b'),rawCall(34,'b','fourth',units(4)),tool(75)];
 const snap=scanParts(first,second);
 assert.deepEqual(snap.speed.thread,{tokens:160,ms:4000,calls:3});
 assert.equal(snap.timing.turn.durationMs,42000);
 assert.equal(snap.at,date(75));
});
test('only first valid text sample per turn is counted, even after an incomplete copy',()=>{
 const rows=[start(0,'a'),resp(1,'a',40,40),message('a','shared',1,2,30,{completed_at_ms:null}),
  message('a','shared',1,2,30),event(3,{type:'task_complete',turn_id:'a',time_to_first_token_ms:320}),
  event(4,{type:'task_complete',turn_id:'a',time_to_first_token_ms:800}),start(5,'b'),resp(6,'b',40,80),
  message('a','late',5,6,900),message('b','shared',6,8,60)];
 const snap=scanParts(rows);
 assert.deepEqual([snap.timing.thread.textTokens,snap.timing.thread.textMs,snap.timing.thread.firstMs],[90,3000,320]);
});
test('a cumulative-only copy after a previous call is matched in either file order',()=>{
 const earlier=rawCall(1,'a','first',units(1)),later=rawCall(2,'a','second',units(2)),counter=oldCount(2,'a',units(3));
 for(const pair of [[later,counter],[counter,later]]){
  const result=scanParts([earlier,pair[0]],[pair[1]]);
  assert.deepEqual([result.total[4],result.turn[4],result.timing.thread.calls],[330,330,2]);
 }
 const updated=scanParts([oldCount(1,'a',{total_tokens:110}),oldCount(2,'a',units(3))]);
 assert.deepEqual(updated.total,[300,null,30,null,330]);
});
test('CLI resolves canonical names, compressed continuations, GUID case and immutable output',()=>{
 const root=fs.mkdtempSync(path.join(os.tmpdir(),'widget-cli-'));
 const thread='abcd1234-0000-4000-8000-aaaaaaaaaaaa',other='12345678-0000-4000-8000-bbbbbbbbbbbb';
 const dir=path.join(root,'visualizations',thread),sessions=path.join(root,'sessions'),archive=path.join(root,'archived_sessions');
 const name='rollout-2026-01-01T00-00-00-'+thread;
 const meta=event(0,{id:thread.toUpperCase()},'session_meta');
 const call=(time,key,n)=>rawCall(time,'a',key,units(n),{thread_id:thread.toUpperCase()});
 const run=(TZ='UTC',args=[])=>{
  const env={...process.env,CODEX_HOME:root,CODEX_THREAD_ID:thread.toUpperCase(),CODEX_SESSION_ID:thread,TZ};
  const ref=require('node:child_process').execFileSync(process.execPath,[...args,path.join(root,'usage.cjs')],{env,encoding:'utf8',windowsHide:true});
  const output=fs.readdirSync(dir).find(f=>ref.includes(f));
  assert.ok(output?.startsWith('token-usage-glass-en-'));
  return {file:output,html:fs.readFileSync(path.join(dir,output),'utf8')};
 };
 try{
  const src=path.dirname(require.resolve(process.env.WIDGET_MODULE||'./usage.cjs'));
  for(const file of ['usage.cjs','panel.html','widget.html'])fs.copyFileSync(path.join(src,file),path.join(root,file));
  for(const folder of [dir,sessions,archive])fs.mkdirSync(folder,{recursive:true});
  fs.writeFileSync(path.join(root,'language.txt'),'en');
  fs.writeFileSync(path.join(sessions,name+'.jsonl'),[meta,start(0,'a'),call(1,'first',1),tool(31)].join('\n'));
  fs.writeFileSync(path.join(sessions,'backup-'+thread+'.jsonl'),call(50,'backup',99));
  fs.writeFileSync(path.join(sessions,name+'_'+'-'.repeat(36)+'.jsonl'),call(51,'loose',99));
  fs.writeFileSync(path.join(sessions,name+'_'+thread+'.jsonl'),[event(0,{id:other},'session_meta'),call(52,'foreign',99)].join('\n'));
  const {zstdCompressSync}=require('node:zlib'),data=[meta,call(1,'first',1),call(31,'second',2),call(32,'third',3),tool(42,1700000)].join('\n');
  fs.writeFileSync(path.join(archive,name+'_'+other+'.jsonl'+(zstdCompressSync?'.zst':'')),zstdCompressSync?zstdCompressSync(data):data);
  const original=run();
  assert.match(original.html,/class="tl-total">660</);
  assert.match(original.html,/≈20\.0/);
  assert.match(original.html,/42\.00 s/);
  assert.equal(run().file,original.file);
  assert.notEqual(run('Asia/Shanghai').file,original.file);
  fs.appendFileSync(path.join(root,'panel.html'),'\n<!-- revision -->');
  assert.notEqual(run().file,original.file);
  assert.equal(fs.readFileSync(path.join(dir,original.file),'utf8'),original.html);
  if(zstdCompressSync){
   const stub="const z=require('node:zlib');z.zstdDecompressSync=z.createZstdDecompress=undefined";
   fs.writeFileSync(path.join(root,'older-node.cjs'),stub);
   assert.match(run('UTC',['--require',path.join(root,'older-node.cjs')]).html,/class="tl-total">110</);
  }
 }finally{fs.rmSync(root,{recursive:true,force:true})}
});
test('a valid message start estimates first token independently of the text interval',()=>{
 const rows=[start(1,'a'),resp(2,'a',40,40),message('a','shared',1,3,30,{completed_at_ms:null})];
 const estimate=scanParts(rows).timing.turn;
 assert.deepEqual([estimate.estimated,estimate.firstMs,estimate.textMs,estimate.durationMs],[true,0,0,1000]);
 const complete=scanParts([...rows,message('a','shared',1,3,30)]).timing.turn;
 assert.deepEqual([complete.firstMs,complete.textTokens,complete.textMs],[0,30,2000]);
 const repaired=scanParts([...rows,message('a','shared',1.3,3,30)]).timing.turn;
 assert.deepEqual([repaired.firstMs,repaired.textTokens,repaired.textMs],[300,30,1700]);
});
test('metadata identifies anonymous calls, including only the inherited counter before a fork',()=>{
 const anonymous=rawCall(1,'a','first',units(1),{thread_id:undefined,thread_token_usage:units(1)});
 assert.equal(scanParts([anonymous]),null);
 const own=scanParts([event(0,{id},'session_meta'),start(0,'a'),anonymous]);
 assert.deepEqual([own.total[4],own.timing.thread.calls,own.speed.thread.ms],[110,1,1000]);
 const fork=event(2,{id,forked_from_id:'parent'},'session_meta');
 const child=scanParts([fork,anonymous,start(2,'b'),oldCount(3,'b',units(3))]);
 assert.deepEqual([child.total[4],child.turn[4],child.timing.thread.calls],[220,220,0]);
});
test('explicit reset separates otherwise identical records on the same millisecond',()=>{
 const first=oldCount(1,'a',units(1)),reset=oldCount(1,'a',{total_tokens:0});
 const snap=scanParts([first,first,reset,first,first]);
 assert.deepEqual([snap.total[4],snap.turn[4]],[220,220]);
});
test('interleaved calls retain per-turn amounts, elapsed and native completion',()=>{
 const rows=[start(0,'a'),rawCall(1,'a','a1',units(1)),start(3,'b'),rawCall(4,'b','b1',units(1)),
  rawCall(5,'a','a2',units(1)),event(6,{type:'task_complete',turn_id:'a',time_to_first_token_ms:150}),rawCall(7,'b','b2',units(1))];
 const snap=scanParts(rows);
 assert.deepEqual([snap.total[4],snap.turn[4],snap.turnId,snap.timing.thread.calls],[440,220,'b',4]);
 assert.deepEqual([snap.timing.thread.durationMs,snap.timing.thread.firstMs,snap.timing.turn.durationMs],[10000,150,4000]);
});
test('legacy mirrors one millisecond apart preserve native calls without a turn snapshot',()=>{
 const calls=[start(0,'a'),rawCall(1,'a','a1',units(1),{thread_token_usage:units(1)}),
  rawCall(2,'a','a2',units(2),{thread_token_usage:units(3)})];
 for(const time of [1.999,2,2.001])for(const last of [units(2),undefined]){
  const snap=scanParts(calls,[oldCount(time,'a',units(3),last)]);
  assert.deepEqual([snap.total[4],snap.turn[4],snap.timing.thread.calls,snap.speed.thread.ms],[330,330,2,2000]);
 }
 const different=scanParts(calls,[oldCount(2.001,'a',units(5),units(2))]);
 assert.deepEqual([different.total[4],different.turn[4]],[550,550]);
});
test('late mirrors and stale legacy counters never restart an authoritative native total',()=>{
 const bill=(s,n,sum)=>rawCall(s,'a','native-'+s,units(n),{thread_token_usage:units(sum)});
 const first=bill(1,1,1),second=bill(2,2,3),third=bill(3,3,6),last=bill(5,4,10);
 const delayed=scanParts([start(0,'a'),first,second,third],[oldCount(4.5,null,units(1),units(1)),
  oldCount(4.8,null,units(3),units(2)),oldCount(143,null,units(6),units(3))]);
 assert.deepEqual([delayed.total[4],delayed.turn[4],delayed.timing.thread.calls,delayed.timing.thread.durationMs],[660,660,3,3000]);
 for(const value of [0,55]){
  const stale=scanParts([first,oldCount(1.45,null,units(1),units(1)),second,oldCount(2.3,null,units(1),{total_tokens:value}),
   third,oldCount(4,null,units(4),units(3)),last,oldCount(5.1,null,units(8),units(4))]);
  assert.deepEqual([stale.total[4],stale.turn[4],stale.timing.thread.calls],[1100,1100,4]);
 }
 const distinct=scanParts([first,oldCount(2.3,null,units(2),units(1)),bill(3,3,5)]);
 assert.deepEqual([distinct.total[4],distinct.turn[4],distinct.timing.thread.calls],[550,550,2]);
});
test('a projected total distinguishes consecutive equal costs from copies',()=>{
 const prior=rawCall(.9,'a','seed',units(1),{thread_token_usage:units(1)}),next=rawCall(1,'a','next',units(1));
 for(const n of [2,3]){
  const snap=scanParts([start(0,'a'),prior,next,oldCount(1.001,'a',units(n),units(1))]);
  assert.deepEqual([snap.total[4],snap.turn[4],snap.timing.thread.calls],[110*n,110*n,2]);
 }
});
test('only a complete tool result advances the last line without a newline',()=>{
 for(const length of [50,1700000]){
  const row=event(5,{type:'function_call_output',output:'x'.repeat(length)+'}}'},'response_item');
  const sample=result=>scanParts([start(0,'a'),resp(1,'a',50,50),result],[resp(6,'a',100,150)]).speed.thread.ms;
  assert.equal(sample(row.slice(0,-3)),6000);
  assert.equal(sample(row),2000);
 }
});
