'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');
const html = fs.readFileSync(path.join(__dirname, 'index.html'), 'utf8');
const script = new vm.Script(html.match(/<script>([\s\S]*?)<\/script>/)[1], {filename:'index.html'});
const at = +new Date(2026, 11, 25, 12, 30, 10);
const group = (id, model) => ({
  id, n:'Test ' + id,
  rows:[210,220,230].map(ms => [at+ms,model,70,6,5,1,75,0,'T',10,false]),
  turns:[['T', at, at+300, 300, 10, false, 'complete', 10, 250]]
});
const a = group('echo','gpt-5'), b = group('bravo','gpt-4');

function dashboard() {
  const nodes = new Map(), messages = [];
  function el(id) {
    if (!nodes.has(id)) nodes.set(id, {
      value:'', textContent:'', style:{}, dataset:{}, parentElement:{}, options:[{}],
      clientWidth:740, clientHeight:300, classList:{toggle(){}},
      replaceChildren(...opts){this.options=opts; this.value=opts[0].value},
      matches(){return false}, querySelectorAll(){return []}, setAttribute(){}, addEventListener(){}
    });
    return nodes.get(id);
  }
  let receive, now = at;
  const webview = {
    addEventListener(_,fn){receive = data => fn({data})},
    postMessage(msg){messages.push(msg)}
  };
  script.runInNewContext({
    document:{getElementById:el, querySelector:el, querySelectorAll(){return []}, documentElement:{}, body:el('body')},
    window:{chrome:{webview}, addEventListener(){}, scrollTo(){}, getSelection(){return ''}},
    Date:class extends Date {static now(){return now}},
    Option:class {constructor(text,value){this.text=text; this.value=value}},
    ResizeObserver:class {observe(){}}, requestAnimationFrame:fn=>fn()
  });
  const click = (id,v) => el(id).onclick({target:{closest:()=>({dataset:{v,idx:v}})}});
  const feed = (...groups) => receive({kind:'data', files:groups.length, errors:0, bad:0, z:0, groups});
  const search = q => {el('query').value=q; el('query').oninput()};
  const model = m => {el('model').value=m; el('model').onchange()};
  function blocked() {
    assert.equal(el('export').disabled, true);
    const before = messages.length;
    click('export');
    assert.equal(messages.length, before);
  }
  function csv() {
    assert.equal(el('export').disabled, false);
    messages.length=0;
    click('export');
    assert.equal(messages.length,1);
    assert.match(messages[0], /^csv\|.*\r\n/s);
    const cell = /"((?:[^"]|"")*)"(,|\r\n)/gy, rows = [];
    let row=[], pos=4;
    while (pos < messages[0].length) {
      cell.lastIndex=pos;
      const match=cell.exec(messages[0]);
      assert.ok(match);
      pos=cell.lastIndex;
      row.push(match[1].replaceAll('""','"'));
      if (match[2]!==',') {rows.push(row); row=[]}
    }
    for (const r of rows) assert.equal(r.length,rows[0].length);
    assert.equal(new Set(rows[0]).size,rows[0].length);
    return rows;
  }
  receive({kind:'language',locale:'en',language:'en'});
  feed(a,b);
  return {el, receive, feed, click, search, model, blocked, csv, setTime(t){now=t}};
}

test('session and model filters survive missing data until explicitly cleared', () => {
  const {el,feed,click,search,model,blocked,csv}=dashboard();
  search('echo'); click('tbody',0);
  const ids=()=>csv().slice(1).map(r=>r[2]);
  assert.deepEqual(ids(),['echo','echo','echo']);
  feed(b);
  assert.equal(el('focused').hidden,false);
  assert.match(el('picked').textContent,/No current matches.*Test echo/);
  blocked();
  feed(a,b);
  assert.deepEqual(ids(),['echo','echo','echo']);
  feed(b); click('unfocus');
  assert.deepEqual(ids(),['bravo']);
  feed(a,b); model('gpt-5'); feed(b);
  assert.equal(el('model').value,'gpt-5');
  assert.ok(el('model').options.some(o=>o.value==='gpt-5' && /No current matches/.test(o.text)));
  blocked();
  feed(a,b);
  assert.deepEqual(ids(),['echo']);
  feed(b); model('');
  assert.deepEqual(ids(),['bravo']);
});

test('combined filters remain independent across language changes and empty scans', () => {
  const {el,receive,feed,click,search,model,blocked,csv}=dashboard();
  click('tabs','model'); search('gpt-5'); click('tbody',0); click('tbody',0);
  feed(); receive({kind:'language',locale:'ja',language:'ja'});
  assert.equal(el('model').value,'gpt-5');
  assert.match(el('picked').textContent,/該当なし/);
  blocked();
  const c=group('charlie','gpt-5');
  feed(b,c); blocked();
  feed(a,b,c);
  assert.deepEqual(csv().slice(1).map(r=>r[2]),['echo','echo','echo']);
  feed(b,c); click('unfocus');
  assert.deepEqual(csv().slice(1).map(r=>r[2]),['charlie']);
  model(''); assert.equal(csv().length,3);
});

test('all languages and tabs export unambiguous columns and call timestamps', () => {
  const {receive,click,csv,search}=dashboard();
  for (const locale of ['zh-CN','zh-TW','en','ja','ko']) {
    receive({kind:'language',locale,language:locale});
    for (const tab of ['session','day','turns','calls','model']) {
      click('tabs',tab);
      if (tab==='calls') search('echo');
      const [header,...rows]=csv();
      assert.ok(header.every(s=>s && s!=='undefined'));
      if (tab==='model') {
        assert.equal(header.length,15);
        assert.deepEqual(rows.map(r=>r[3]).sort(),['gpt-4','gpt-5']);
      }
      if (tab==='calls') assert.deepEqual(rows.map(r=>r[15].slice(-4)),['.230','.220','.210']);
    }
  }
});

test('search and export use only the fields advertised by each tab', () => {
  const {click,search,csv,blocked}=dashboard();
  click('tabs','model'); search('5');
  assert.deepEqual(csv().slice(1).map(r=>r[3]),['gpt-5']);
  search('call'); blocked();
  click('tabs','day'); search('calls'); blocked();
  search('2026-12-25'); assert.equal(csv().length,2);
  for (const tab of ['session','turns','calls']) {
    click('tabs',tab); search('2026'); blocked();
    search('bravo'); assert.ok(csv().slice(1).every(r=>r[2]==='bravo'));
  }
});

test('All includes logs ahead of the local clock, then clears empty data', () => {
  const {el,receive,setTime,click,feed,csv,blocked}=dashboard();
  click('period','all'); setTime(at-86400000); receive({kind:'tick'});
  assert.equal(el('total').textContent,'450');
  assert.equal(csv()[1][1],'2026-12-25');
  assert.ok(!el('graph').innerHTML.includes('NaN'));
  const prior=group('prior','gpt-4');
  for (const row of prior.rows) row[0]-=2*86400000;
  feed(a,prior);
  assert.deepEqual(csv()[1].slice(0,2),['2026-12-23','2026-12-25']);
  assert.equal(el('total').textContent,'450');
  feed(); blocked();
  assert.equal(el('total').textContent,'0');
  assert.ok(!el('tbody').innerHTML.includes('echo'));
});

test('failure marks the last successful sync; a tick restores real warnings only', () => {
  const {el,receive,setTime,feed,click}=dashboard();
  receive({kind:'data',groups:[a],files:2,errors:1,bad:0,z:0});
  const warning=el('notice').textContent;
  setTime(at+10000); receive({kind:'mini',value:true});
  receive({kind:'error',message:'read problem'});
  assert.equal(el('body').dataset.sync,'error');
  assert.match(el('miniStatus').textContent,/failed.*12:30:10/i);
  assert.equal(el('smTotal').textContent,'225');
  receive({kind:'mini',value:false});
  click('period','all');
  assert.match(el('notice').textContent,/read problem/);
  assert.match(el('notice').textContent,/12:30:10/);
  receive({kind:'tick'});
  assert.equal(el('body').dataset.sync,'ok');
  assert.equal(el('miniStatus').textContent,'');
  assert.equal(el('notice').textContent,warning);
  assert.equal(el('notice').hidden,false);
  feed(a); receive({kind:'error',message:'read problem'}); receive({kind:'tick'});
  assert.equal(el('notice').hidden,true);
});
