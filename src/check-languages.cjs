'use strict';
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const test = require('node:test');
const codes = ['zh-CN', 'zh-TW', 'en', 'ja', 'ko'];
const read = name => fs.readFileSync(path.join(__dirname, name), 'utf8');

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
