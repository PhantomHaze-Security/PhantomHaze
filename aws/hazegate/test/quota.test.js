'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { pageQuota, waitMs } = require('../function/src/lib/quota');

function memoryStore() {
  const records = new Map();
  let sequence = 0;
  return {
    read: async key => structuredClone(records.get(key)),
    replace: async (key, revision, loads, redirects) => {
      if (records.get(key)?.revision !== revision) return false;
      records.set(key, { loads, redirects, revision: String(++sequence) });
      return true;
    },
  };
}

test('concurrent Lambda instances share capacity, with independent quotas for other clients', async () => {
  const store = memoryStore();
  const reserve = ip => pageQuota(store, ip, 'secret').reserve('https://example.com/', 'GET');
  const results = await Promise.all(Array.from({ length: 18 }, () => reserve('one')));
  assert.equal(results.filter(result => result.allowed).length, 10);
  assert.equal((await reserve('two')).usage().long.used, 1);
});

test('both rolling limits open at their exact boundary and a denial never consumes a slot', async () => {
  let now = 100;
  const limiter = pageQuota(memoryStore(), 'one', 'secret', () => now);
  const load = () => limiter.reserve('https://example.com/', 'GET');
  for (let batch = 0; batch < 8; batch++) {
    for (let n = 0; n < 10; n++) assert.ok((await load()).allowed);
    if (batch < 7) now += 180000;
  }
  const bothFull = (await load()).quota;
  assert.equal(bothFull.short.used, 10);
  assert.equal(bothFull.long.used, 80);
  assert.equal(waitMs(bothFull), 10800000 - 7 * 180000);
  now += 180000;
  const longFull = (await load()).quota;
  assert.equal(longFull.short.used, 0);
  assert.equal(longFull.long.used, 80);
  now = 10800099;
  assert.equal(waitMs((await load()).quota), 1);
  now++;
  assert.equal((await load()).usage().long.used, 71);
});
