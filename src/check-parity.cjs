'use strict';
const fs = require('node:fs');
const path = require('node:path');
const {execFileSync} = require('node:child_process');
const {isDeepStrictEqual} = require('node:util');
const {zstdCompressSync} = require('node:zlib');

if (!zstdCompressSync)
  throw Error('Use Node with native Zstandard support on Windows.');
const src = __dirname;
const widget = path.join(src,'widget');
const id = 'abcdef01-0000-4000-8000-000000000001';
const other = 'abcdef01-0000-4000-8000-000000000002';
const epoch = Date.parse('2026-01-02T00:00:00Z');
const date = ms => new Date(epoch + ms).toISOString();
const entry = (ms, type, payload) => ({timestamp: date(ms), type, payload});
const meta = (ms=0, extra={}) => entry(ms, 'session_meta', {id, ...extra});
const event = (ms, type, turn_id='a', more={}) => entry(ms, 'event_msg', {type, turn_id, ...more});
const start = (ms=0, turn='a') => event(ms, 'task_started', turn);
const finish = (ms, turn='a', more) => event(ms, 'task_complete', turn, more);
const usage = (total_tokens, output_tokens=10) => ({input_tokens:total_tokens-output_tokens, output_tokens, total_tokens});
const old = (ms, total, turn='a', last, key) => event(ms, 'token_count', turn, {
  response_id:key, info:{total_token_usage:total, last_token_usage:last}
});
const call = (ms, key, cost, turn_id='a', extra={}) => entry(ms, 'token_usage_record', {
  thread_id:id, turn_id, response_id:key, usage:cost, ...extra
});
const text = (ms, key, from, end, tokens, turn='a') => event(ms, 'item_completed', turn, {
  thread_id:id, item:{type:'AgentMessage', id:key}, started_at_ms:epoch+from,
  completed_at_ms:end==null ? null : epoch+end, content_token_count:tokens
});
const tool = (ms, extra={}) => entry(ms, 'response_item', {type:'function_call_output', ...extra});
const file = (events, opts={}) => ({events, ...opts});
const archive = (events, opts={}) => file(events, {zst:true, ...opts});
const cases = [];
function check(name, files, expected, options={}) {
  cases.push({name, files, expected, ...options});
}

const a=usage(110), b=usage(220,20), ab=usage(330,30), output=usage(160,60);
const first=old(1000,a), second=old(2000,ab);
const c1=call(1000,'r1',a), c2=call(2000,'r2',b);
const regular={total:330,turn:330,rows:[110,220],calls:0,elapsed:2000};
check('03-merged', [file([start(),first,second])], regular);
check('03-split', [file([start(),first]),file([second])], regular);
check('03-reordered-overlap', [file([second,first]),archive([start(),first])], regular);
check('03-copy-last', [file([old(1000,usage(100)),old(2000,usage(200,20))]),archive([old(2000,usage(200,20))])],
  {total:200,rows:[100,100],calls:0});
check('03-explicit-reset', [file([first,old(2000,{total_tokens:0}),old(3000,a)])],
  {total:220,turn:220,rows:[110,110],calls:0});
check('03-unclassified', [file([first,old(2000,{total_tokens:330})])],
  {total:330,rows:[110,220],unclassified:220,calls:0});
for(const [order, pair] of [['modern-first',[c1,old(1000,a,'a',a)]],['legacy-first',[old(1000,a,'a',a),c1]]]) {
  check('03-mixed-'+order, [file([start(),pair[0]]),archive([pair[1]])],
    {total:110,turn:110,rows:[110],calls:1,speed:[10,1000]});
}
check('03-shared-response', [file([start(),old(1000,a,'a',a,'r2')]),archive([call(1200,'r2',a)])],
  {total:110,rows:[110],calls:1,speed:[10,1200]});
check('03-distinct-turns', [file([start(),first,finish(1200),start(2000,'b'),call(3000,'r2',a,'b')])],
  {total:220,turn:110,rows:[110,110],calls:1,elapsed:2200});
check('03-partial-overlap', [file([start(),c1,c2]),archive([c2,old(2000,ab)])],
  {total:330,turn:330,rows:[110,220],calls:2,speed:[30,2000]});
check('03-legacy-then-modern', [file([start(),first,call(2000,'r2',b,'a',{thread_token_usage:ab})])],
  {total:330,turn:330,rows:[110,220],calls:1});
const resume1=call(1000,'resume1',usage(120,20));
const resume2=call(2000,'resume2',usage(210));
const continued={total:330,turn:330,rows:[120,210],calls:2,speed:[30,2000],elapsed:2000};
check('04-older-file-touched', [file([start(),resume1],{newer:true}),archive([resume2])], continued, {cli:true});
check('04-native-snapshot', [archive([start(),resume1]),file([call(2000,'resume2',usage(210),'a',{thread_token_usage:ab})])],
  continued);
const fork=meta(5000,{forked_from_id:other});
const inherited=old(1500,usage(900,90),'parent');
const child=call(6000,'child',usage(120,20),'child');
const forkExpected={total:120,turn:120,rows:[120],calls:1,speed:[20,1000],elapsed:1000};
check('04-inherited-anonymous', [file([inherited,start(5000,'child'),child],{header:fork})], forkExpected);
check('04-inherited-counter', [archive([inherited],{header:fork}),file([start(5000,'child'),old(6000,usage(1020,110),'child')])],
  {total:120,turn:120,rows:[120],calls:0,elapsed:1000});
check('04-inherited-tagged', [archive([call(1000,'parent',usage(900,90),'parent',{thread_id:other,thread_token_usage:usage(900,90)})],{header:fork}),
  file([start(5000,'child'),old(6000,usage(1020,110),'child')])],{total:120,turn:120,rows:[120],calls:0,elapsed:1000});
check('04-inherited-parent-only', [file([inherited],{header:fork})], {total:0});
check('08-late-text', [file([start(),text(3000,'m',1000,3000,30),call(4000,'r1',output),tool(14000),call(15000,'r2',output),
  finish(16000,'a',{duration_ms:15500,time_to_first_token_ms:450}),start(1000000,'b'),
  text(1001000,'old',1000200,1001000,500,'a'),call(1001000,'r3',output,'b'),text(1003000,'m',1002000,1003000,60,'b')])],
  {total:480,turn:160,calls:3,elapsed:18500,first:450,turnFirst:2000,text:[90,3000],speed:[180,6000]});
check('08-repaired-item', [file([start(),c1,text(2000,'m',1250,null,30),text(2200,'m',1250,2200,30),text(8000,'m',1250,8000,999)])],
  {total:110,elapsed:2200,turnFirst:1250,text:[30,950]});
check('08-open-first-estimate', [file([start(),c1,text(2000,'incomplete',1200,null,30),text(3000,'m',2200,3000,60)])],
  {total:110,elapsed:3000,turnFirst:2200,text:[60,800]});
check('08-duplicate-completion', [file([start(),c1,finish(2000,'a',{duration_ms:1900,time_to_first_token_ms:400}),
  finish(8000,'a',{duration_ms:7800,time_to_first_token_ms:1500}),event(9000,'turn_aborted')])],
  {total:110,elapsed:1900,first:400,turnFirst:400,text:[0,0]});
check('09-same-ms-turn', [file([start(),call(2000,'r1',output),finish(2000),start(2000,'b'),call(3000,'r2',output,'b')])],
  {total:320,turn:160,elapsed:3000,speed:[120,3000],calls:2});
const timed=call(1000,'r1',output), next=call(31000,'r2',output), last=call(33000,'r3',output);
check('09-tool-before-call', [file([start(),timed,tool(31000),next,last])],
  {total:480,calls:3,speed:[120,3000],elapsed:33000});
check('09-tool-after-call', [file([start(),timed,next,tool(31000),last])],
  {total:480,calls:3,speed:[180,33000],elapsed:33000});
check('09-tool-last', [file([start(),timed,tool(42000)])], {total:160,calls:1,speed:[60,1000],elapsed:42000});
check('09-five-minute-limit', [file([start(),call(300000,'r1',output),call(600001,'r2',output),call(601001,'r3',output)])],
  {total:480,calls:3,speed:[120,301000],elapsed:601001});
check('19-archive-tail', [archive([start(),timed,tool(5000,{output:'x'.repeat(1700000)})],{noLF:true}),file([call(6000,'r2',output)])],
  {total:320,calls:2,rows:[160,160],gaps:[1000,1000],elapsed:6000,speed:[120,2000]}, {cli:true});
check('19-uuid-case', [file([start(),call(1000,'r1',a,'a',{thread_id:id.toUpperCase()})],{header:meta(0,{id:id.toUpperCase()})}),archive([c2])],
  {total:330,turn:330,calls:2,rows:[110,220],speed:[30,2000]}, {cli:true});

check('03-no-thread-but-meta', [file([start(),call(1000,'r1',a,'a',{thread_id:undefined})])],
  {total:110,turn:110,calls:1,rows:[110],speed:[10,1000]});
check('03-distinct-response-on-tick', [file([start(),c1,old(1000,b,'a',a,'r-other')])],
  {total:220,turn:220,calls:1,rows:[110,110],speed:[10,1000]});
check('03-distinct-turn-on-tick', [file([start(),first,finish(1000),start(1000,'b'),call(1000,'r2',a,'b')])],
  {total:220,turn:110,calls:1,rows:[110,110],speed:[0,0]});
check('03-explicit-reset-on-tick', [file([first,old(1000,{total_tokens:0}),first])],
  {total:220,turn:220,calls:0,rows:[110,110]});
check('03-legacy-explicit-last', [file([start(),old(1000,a,'a',a),old(2000,ab,'a',b)])],
  {total:330,turn:330,calls:0,rows:[110,220]});
check('03-overlap-seed', [file([start(),c1,c2]),archive([old(1000,a,'a',a,'r1'),old(3000,usage(440,40))])],
  {total:440,turn:440,calls:2,rows:[110,220,110]});
check('04-fork-payload-start', [file([inherited,start(5000,'child'),child],{header:meta(7000,{forked_from_id:other,timestamp:date(5000)})})], forkExpected);
check('04-fork-reset', [file([inherited,start(5000,'child'),call(6000,'child',usage(120,20),'child',{thread_token_usage:usage(120,20)})],{header:fork})],
  forkExpected);
check('04-unrelated-inheritance', [file([inherited,call(2000,'alien',usage(700,70),'parent',{thread_id:'alien',thread_token_usage:usage(700,70)}),
  start(5000,'child'),old(6000,usage(1020,110),'child')],{header:fork})], {total:120,turn:120,calls:0,rows:[120]});
check('04-fork-anonymous-modern', [file([call(1000,'old',usage(900,90),'parent',{thread_id:undefined,thread_token_usage:usage(900,90)}),
  start(5000,'child'),old(6000,usage(1020,110),'child')],{header:fork})], {total:120,turn:120,calls:0,rows:[120]});
check('08-late-valid', [file([start(),c1,text(7000,'m',1500,2200,60)])],
  {total:110,elapsed:2200,turnFirst:1500,text:[60,700]});
check('08-closed-zero-ttft', [file([start(),c1,finish(2000,'a',{time_to_first_token_ms:0}),finish(3000,'a',{time_to_first_token_ms:400})])],
  {total:110,elapsed:2000,first:0,turnFirst:0});
check('09-split-tool-first', [file([start(),timed,tool(31000)]),archive([next,last])],
  {total:480,calls:3,speed:[120,3000],elapsed:33000},{cli:true});
check('09-parallel', [file([start(),timed,start(3000,'b'),call(4000,'b1',output,'b'),call(5000,'a2',output,'a'),
  finish(6000,'a',{duration_ms:6000,time_to_first_token_ms:150}),call(7000,'b2',output,'b')])],
  {total:640,turn:320,calls:4,rows:[160,160,160,160],elapsed:10000,first:150});
check('09-foreign-tool', [file([start(),timed,tool(31000,{thread_id:other}),last])],
  {total:320,calls:2,speed:[120,33000],elapsed:33000});
check('19-foreign-tool-after-output', [file([start(),timed,tool(31000,{output:'x'.repeat(250),thread_id:other}),last])],
  {total:320,calls:2,speed:[120,33000],elapsed:33000});
check('19-uuid-turn', [file([start(0,other),call(1000,'r1',a,other.toUpperCase())])],
  {total:110,turn:110,calls:1,rows:[110],speed:[10,1000],elapsed:1000});
check('19-uuid-response', [file([start(),call(1000,other,a),call(1500,other.toUpperCase(),a)])],
  {total:110,turn:110,calls:1,rows:[110],speed:[10,1000],elapsed:1000});
for(const offset of [-1,0,1]){
  for(const includeTurn of [false,true]){
    const key='03-mirrored-'+(offset<0?'early':offset>0?'late':'same')+(includeTurn?'-with-turn':'');
    const prior=call(1000,'r1',a,'a',{thread_token_usage:a,turn_token_usage:includeTurn?a:undefined});
    const modern=call(2000,'r2',b,'a',{thread_token_usage:ab,turn_token_usage:includeTurn?ab:undefined});
    const expected={total:330,turn:330,rows:[110,220],calls:2,elapsed:2000,speed:[30,2000]};
    for(const [mode,last,response] of [['last',b],['only-sum'],['keyed',b,'r2']]){
      check(key+'-'+mode,[file([start(),prior,modern]),archive([old(2000+offset,ab,'a',last,response)])],expected);
    }
  }
}
check('08-first-complete', [file([start(),c1,text(1500,'m',1100,null,90),text(2200,'m',1300,2200,30),text(5000,'m',2500,5000,100)])],
  {total:110,turn:110,elapsed:2200,text:[30,900],turnFirst:1300});
check('08-first-fallback', [file([start(),c1,text(1500,'m',1100,null,90)])],
  {total:110,turn:110,elapsed:1000,text:[0,0],turnFirst:1100});
check('03-append', [file([start(),first],{append:[second]})], regular);
check('03-real-counters', [file([start(),call(1000,'r1',{...a,cached_input_tokens:50,reasoning_output_tokens:4}),
  call(2000,'r2',{...b,cached_input_tokens:140,reasoning_output_tokens:10})])],
  {total:330,turn:330,rows:[110,220],calls:2,fields:[300,190,30,14],speed:[30,2000]});
const prior=call(900,'seed',a,'a',{thread_token_usage:a});
check('03-adjacent-distinct-inferred', [file([start(),prior,c1,old(1001,ab,'a',a)])],
  {total:330,turn:330,calls:2,rows:[110,110,110]});
check('03-adjacent-distinct-explicit', [file([start(),prior,call(1000,'r2',a,'a',{thread_token_usage:b}),old(1001,ab,'a',a)])],
  {total:330,turn:330,calls:2,rows:[110,110,110]});
check('03-adjacent-duplicate', [file([start(),prior,c1,old(1001,b,'a',a)])],
  {total:220,turn:220,calls:2,rows:[110,110]});
check('03-context-no-turn', [file([start(),prior,c1,old(1001,b,null,a)])],
  {total:220,turn:220,calls:2,rows:[110,110]});
check('03-distinct-after-clear', [file([start(),c1,old(1000,{total_tokens:0}),old(1000,a,'a',a)])],
  {total:220,turn:220,calls:1,rows:[110,110]});
check('03-prior-cumulative-then-last-only', [file([start(),prior,old(2000,undefined,'a',b),old(3000,usage(440,40))])],
  {total:440,turn:440,calls:1,rows:[110,220,110]});
check('04-late-parent-record', [file([inherited,start(5000,'child'),child,call(8000,'bad',a,'parent',{thread_id:other})],{header:fork})], forkExpected);
check('09-late-duplicate-response', [file([start(),timed,call(30000,'r1',output),last])],
  {total:320,calls:2,speed:[120,33000],elapsed:33000});
check('09-tool-between-boundaries', [file([start(),timed,tool(31000,{turn_id:'b'}),last])],
  {total:320,calls:2,speed:[120,33000],elapsed:33000});
for(const size of [220,1200,2500000]){
 check('19-partial-archive-'+size,[archive([start(),timed,tool(5000,{output:'x'.repeat(size)})],{noLF:true,cut:1}),file([call(6000,'r2',output)])],
    {total:320,calls:2,rows:[160,160],gaps:[1000,5000],elapsed:6000,speed:[120,6000]},{cli:true});
 check('19-full-archive-'+size,[archive([start(),timed,tool(5000,{output:'x'.repeat(size)})],{noLF:true}),file([call(6000,'r2',output)])],
    {total:320,calls:2,rows:[160,160],gaps:[1000,1000],elapsed:6000,speed:[120,2000]},{cli:true});
}
for(let variant=0;variant<8;variant++){
  let total=0,subtotal=0,out=0,calls=0;
  const expectedRows=[],live=[start()],history=[];
  for(let i=1;i<=60;i++){
    const ms=i*1000;
    if(i===30&&variant%2){
      history.push(old(ms-200,{total_tokens:0}));
      subtotal=0;out=0;
    }
    const cost=usage((variant&2)?110:110+((17*i+variant)%11)*10,(variant&2)?10:10+i%5);
    expectedRows.push(cost.total_tokens);
    total+=cost.total_tokens;subtotal+=cost.total_tokens;out+=cost.output_tokens;
    const counter=usage(subtotal,out);
    const mode=(i+variant)%6, key='id-'+i;
    const modern=call(ms,key,cost,'a',{thread_token_usage:mode===1?undefined:counter});
    const legacy=old(ms+(mode>2?(i+variant)%3-1:0),counter,'a',mode===2||mode===4?undefined:cost,mode===5?key:undefined);
    if(mode!==0&&mode!==2){
      live.push(modern);calls++;
      if(i%5===0)history.push(modern);
    }
    if(mode!==1){
      history.push(legacy);
      if(i%4===0)live.push(legacy);
    }
  }
  if(variant&4){history.reverse();live.reverse()}
  check('03-long-stream-'+variant,[file(live),archive(history)],{total,turn:total,rows:expectedRows,calls});
}
const mirror=(ms,one,sum)=>entry(ms,'event_msg',{type:'token_count',info:{total_token_usage:usage(sum,sum/11),last_token_usage:one?usage(one,one/11):{total_tokens:0}}});
const bill=(ms,one,sum)=>call(ms,'native-'+ms,usage(one,one/11),'a',{thread_token_usage:usage(sum,sum/11)});
check('03-late-old', [file([start(),bill(1000,110,110),bill(2000,220,330),mirror(4500,110,110),mirror(4800,220,330),bill(5000,330,660),mirror(145000,330,660)])],
 {total:660,turn:660,rows:[110,220,330],calls:3});
check('03-stale-archive', [file([start(),bill(1000,110,110),mirror(1450,110,110),bill(2000,220,330),mirror(2300,0,110),bill(3000,330,660),mirror(4000,330,440),bill(5000,440,1100),mirror(5100,440,880)])],
 {total:1100,turn:1100,rows:[110,220,330,440],calls:4});
check('03-delayed-distinct', [file([start(),bill(1000,110,110),mirror(2300,110,220),bill(3000,330,550)])],
 {total:550,turn:550,rows:[110,110,330],calls:2});
check('03-stale-archive-with-cost', [file([start(),bill(1000,110,110),mirror(1450,110,110),bill(2000,220,330),mirror(2300,55,110),bill(3000,330,660),mirror(4000,330,440),bill(5000,440,1100),mirror(5100,440,880)])],
 {total:1100,turn:1100,rows:[110,220,330,440],calls:4});

const work=fs.mkdtempSync(path.join(require('node:os').tmpdir(),'lens-parity-'));
const probe=path.join(work,'ParityProbe.exe');
function run(binary, args, env={}) {
  return execFileSync(binary,args,{cwd:work,windowsHide:true,encoding:'utf8',
    env:{...process.env,TEMP:work,TMP:work,CODEX_HOME:work,CODEX_THREAD_ID:id,CODEX_SESSION_ID:id,...env}});
}
function fixture(test) {
  test.home=path.join(work,test.name);
  test.paths=test.files.map((f,i)=>{
    const dir=path.join(test.home,f.zst?'archived_sessions':'sessions');
    fs.mkdirSync(dir,{recursive:true});
    const name='rollout-2026-01-02T00-00-0'+i+'-'+id+'.jsonl'+(f.zst?'.zst':'');
    const dest=path.join(dir,name);
    let content=[f.header||meta(),...f.events].map(row=>JSON.stringify(row)).join('\n')+(f.noLF?'':'\n');
    if(f.cut)content=content.slice(0,-f.cut);
    fs.writeFileSync(dest,f.zst?zstdCompressSync(content):content);
    if(f.append)fs.writeFileSync(dest+'.append',f.append.map(row=>JSON.stringify(row)).join('\n')+'\n');
    const when=new Date(epoch+(f.newer?9000:i*1000));
    fs.utimesSync(dest,when,when);
    return dest;
  });
}
function board(db) {
  if(db.errors||db.bad)throw Error('Meter errors='+db.errors+' malformed='+db.bad);
  const groups=db.groups.filter(g=>g.id.toLowerCase()===id);
  if(!groups.length)return {total:0};
  if(groups.length!==1)throw Error('Meter split a single UUID into several groups');
  const {rows,turns}=groups[0];
  const turnId=rows.at(-1)[8];
  const used=turns.filter(t=>rows.some(r=>r[8]===t[0]));
  const completed=used.filter(t=>t[4]!=null&&!t[5]);
  const timed=rows.filter(r=>r[9]>0);
  const sum=(list,key)=>list.reduce((n,r)=>n+(r[key]||0),0);
  return {turnId,fields:[2,3,4,5].map(i=>sum(rows,i)),total:sum(rows,6),turn:sum(rows.filter(r=>r[8]===turnId),6),
    rows:rows.map(r=>r[6]),gaps:rows.map(r=>r[9]),unclassified:sum(rows,6)-sum(rows,2)-sum(rows,4),
    speed:[sum(timed,4),sum(timed,9)],text:[sum(used,7),sum(used,8)],elapsed:sum(used,3),
    first:completed.length?sum(completed,4)/completed.length:null,turnFirst:used.find(t=>t[0]===turnId)?.[4]??null};
}
function card(snapshot) {
  if(!snapshot)return {total:0};
  const {speed,timing}=snapshot,t=timing.thread;
  return {turnId:snapshot.turnId,fields:snapshot.total.slice(0,4),total:snapshot.total[4],turn:snapshot.turn?.[4]??0,calls:t.calls,elapsed:t.durationMs,
    first:t.firstMs,turnFirst:timing.turn.firstMs,speed:[speed.thread.tokens,speed.thread.ms],text:[t.textTokens,t.textMs]};
}
function cli(test, api, snap) {
  const viz=path.join(test.home,'visualizations',id);
  fs.mkdirSync(viz,{recursive:true});
  const sessions=path.join(test.home,'sessions');
  const backup=path.join(sessions,'backup-'+id+'.jsonl');
  fs.writeFileSync(path.join(sessions,'rollout-'+id+'_'+other+'.jsonl'),
    [meta(0,{id:other}),call(8000,'unrelated',usage(9999))].map(row=>JSON.stringify(row)).join('\n'));
  fs.writeFileSync(backup,JSON.stringify(call(9000,'backup',usage(9999))));
  const ref=run(process.execPath,['usage.cjs'],{CODEX_HOME:test.home,CODEX_THREAD_ID:id.toUpperCase()});
  const dest=fs.readdirSync(viz).find(f=>ref.includes(f));
  if(!dest||fs.readFileSync(path.join(viz,dest),'utf8')!==api.view(snap,id,{},'en').html)
    throw Error('CLI output missing or inconsistent with the selected thread');
}
try {
  fs.copyFileSync(path.join(src,'libzstd.dll'),path.join(work,'libzstd.dll'));
  for(const name of ['usage.cjs','panel.html','widget.html'])fs.copyFileSync(path.join(widget,name),path.join(work,name));
  fs.writeFileSync(path.join(work,'language.txt'),'en');
  const api=require(path.join(work,'usage.cjs'));
  run(path.join(process.env.WINDIR,'Microsoft.NET/Framework64/v4.0.30319/csc.exe'),[
    '/nologo','/platform:x64','/unsafe','/optimize+','/codepage:65001','/r:System.Web.Extensions.dll',
    '/out:'+probe,path.join(__dirname,'ParityProbe.cs'),path.join(src,'Meter.cs')]);
  cases.forEach(fixture);
  const output=run(probe,cases.map(t=>t.name)).trim().split(/\r?\n/).map(s=>JSON.parse(s));
  if(output.length!==cases.length)throw Error('Missing C# output');
  let failed=0;
  for(const [i,test] of cases.entries()){
    const errors=[];
    try {
      const snap=api.scan(test.paths.length===1?test.paths[0]:test.paths,id);
      const cs=board(output[i]),js=card(snap);
      for(const [key,want] of Object.entries(test.expected)){
        for(const [side,result] of [['C#',cs],['Node',js]]){
          if(side==='Node'&&['rows','gaps','unclassified'].includes(key)||side==='C#'&&key==='calls')continue;
          if(!isDeepStrictEqual(result[key],want))
            errors.push(side+' '+key+'='+JSON.stringify(result[key])+' expected '+JSON.stringify(want));
        }
      }
      for(const key of ['turnId','turn','elapsed','first','turnFirst','speed','text']){
        if(!(key in test.expected)&&!isDeepStrictEqual(cs[key],js[key]))
          errors.push(key+' C#='+JSON.stringify(cs[key])+' Node='+JSON.stringify(js[key]));
      }
      if(test.cli)cli(test,api,snap);
    } catch(error) { errors.push(error.message); }
    if(errors.length)failed++;
    console.log((errors.length?'FAIL ':'PASS ')+test.name+' '+errors.join(' | '));
  }
  console.log((cases.length-failed)+'/'+cases.length+' passed');
  if(failed)process.exitCode=1;
} finally {
  fs.rmSync(work,{recursive:true,force:true,maxRetries:3});
}
