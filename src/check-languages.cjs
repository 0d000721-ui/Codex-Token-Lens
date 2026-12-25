'use strict';
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const test = require('node:test');
const codes = ['zh-CN', 'zh-TW', 'en', 'ja', 'ko'];
const read = name => fs.readFileSync(path.join(__dirname, name), 'utf8');

test('every native message has translations for all four additional locales', () => {
  const labels = new Set();
  for (const line of read('NativeText.cs').split(/\r?\n/)) {
    if (!line.includes('new[]')) continue;
    const words = line.match(/"(?:[^"\\]|\\.)*"/g);
    assert.equal(words?.length, 5, line);
    assert.ok(words.every(s => s !== '""'));
    assert.ok(!labels.has(words[0]), words[0]);
    labels.add(words[0]);
  }
  for (const file of ['App.cs', 'installer/Manager.cs', 'installer/Setup.cs']) {
    for (const [, key] of read(file).matchAll(/LensLanguage\.T\(("(?:[^"\\]|\\.)*")\)/g)) {
      assert.ok(labels.has(key), file + ' ' + key);
    }
  }
});

for (const file of ['index.html', 'installer/manage.html']) {
  test(file + ' has five complete UI dictionaries with matching parameters', () => {
    const html = read(file);
    const source = html.match(/const locales=\[[^\n]+\];[\s\S]*?const messages=\{[\s\S]*?\n\};/);
    assert.ok(source);
    const {locales,messages} = JSON.parse(vm.runInNewContext(
      source[0] + '\nJSON.stringify({locales,messages})', {}, {timeout:1000}));
    assert.deepEqual(locales, codes);
    const parameters = s => [...s.matchAll(/\{\d+\}/g)].map(x => x[0]).sort();
    for (const [key,row] of Object.entries(messages)) {
      assert.equal(row.length, codes.length, key);
      row.forEach((value,i) => {
        assert.ok(typeof value === 'string' && value.trim().length, key + '/' + codes[i]);
        assert.deepEqual(parameters(value),parameters(row[0]),key + '/' + codes[i]);
      });
    }
    for (const [,key] of html.matchAll(/data-(?:text|aria|label|title)="([^"]+)"/g))
      assert.ok(Object.hasOwn(messages,key),key);
    for (const code of [...codes,'auto']) assert.ok(html.includes('value="'+code+'"'),code);
  });
}

test('all five README pages link to the other languages and ship their images', () => {
  const pages = codes.map(c => c === 'zh-CN' ? 'README.md' : 'README.'+c+'.md');
  for (const page of pages) {
    const markdown = read('../'+page);
    for (const peer of pages) if (peer !== page) assert.ok(markdown.includes(']('+peer+')'),page+' → '+peer);
    for (const [,url] of markdown.matchAll(/\]\(([^)]+)\)/g)) {
      if (/^(https?:|#)/.test(url)) continue;
      assert.ok(fs.existsSync(path.join(__dirname,'..',url.split('#')[0])), page+' → '+url);
    }
  }
});
test('card locale respects legacy installs, byte limits and BOM choices', t => {
  const home=fs.mkdtempSync(path.join(require('node:os').tmpdir(),'lens-language-'));
  t.after(()=>fs.rmSync(home,{recursive:true,force:true}));
  const thread='00000000-0000-4000-8000-000000000010';
  const dir=path.join(home,'tools','codex-token-widget');
  const language=path.join(dir,'language.txt');
  fs.mkdirSync(dir,{recursive:true});
  for(const file of ['usage.cjs','widget.html','panel.html'])
    fs.copyFileSync(path.join(__dirname,'widget',file),path.join(dir,file));
  fs.mkdirSync(path.join(home,'visualizations',thread),{recursive:true});
  fs.mkdirSync(path.join(home,'sessions'));
  const usage={input_tokens:100,output_tokens:50,total_tokens:150,cached_input_tokens:10,reasoning_output_tokens:5};
  const payload={thread_id:thread,turn_id:'a',response_id:'r',usage,thread_token_usage:usage,turn_token_usage:usage};
  fs.writeFileSync(path.join(home,'sessions','rollout-'+thread+'.jsonl'),
    JSON.stringify({timestamp:'2026-01-01T00:00:00Z',type:'token_usage_record',payload})+'\n');
  function check(value,expected,system='ko-KR'){
    if(value!==null)fs.writeFileSync(language,value);
    const mock='Intl.DateTimeFormat.prototype.resolvedOptions=()=>({locale:'+JSON.stringify(system)+'})';
    const out=require('node:child_process').execFileSync(process.execPath,
      ['--import=data:text/javascript,'+encodeURIComponent(mock),path.join(dir,'usage.cjs')],
      {env:{...process.env,CODEX_HOME:home,CODEX_THREAD_ID:thread,CODEX_SESSION_ID:thread},windowsHide:true,encoding:'utf8'});
    assert.ok(out.includes('glass-'+expected.toLowerCase()+'-'),out);
  }
  check(null,'ko');
  fs.writeFileSync(path.join(dir,'install-state.json'),'{"Version":1}');
  check(null,'zh-CN');
  check('\ufeffja\r\n','ja');
  check(Buffer.from('\ufeffja\r\n','utf16le'),'ja');
  check(Buffer.from('\ufeffzh-TW','utf16le').swap16(),'zh-TW');
  check(' '.repeat(62)+'en','en');
  check(' '.repeat(63)+'en','ko');
  check(Buffer.from('\ufeff'+' '.repeat(30)+'ja','utf16le'),'ko');
  check(Buffer.from([0xff,0xfe,106,0,97,0,0]),'ko');
  check('unknown','ko');
  check('auto','ko');
  check(null,'ja','ja-JP');
});
