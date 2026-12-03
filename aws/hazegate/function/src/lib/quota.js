'use strict';

const { createHmac, randomUUID } = require('node:crypto');
const { setTimeout: delay } = require('node:timers/promises');

const SHORT_MS = 3 * 60_000;
const LONG_MS = 3 * 60 * 60_000;

function measure(loads, now) {
  function window(period) {
    const active = loads.filter(time => time > now - period);
    return { used: active.length, nextMs: active.length ? Math.min(period, active[0] + period - now) : 0 };
  }
  return { short: window(SHORT_MS), long: window(LONG_MS) };
}

function waitMs(quota) {
  return Math.max(quota.short.used >= 10 ? quota.short.nextMs : 0, quota.long.used >= 80 ? quota.long.nextMs : 0);
}

// API Gateway authenticates no individual PhantomHaze account. Use its trusted connection address
// (never a client-supplied forwarding header). Store timestamps and opaque redirect proofs only.
function pageQuota(store, address, secret, clock = Date.now) {
  if (!address || !secret) throw new Error('Missing gateway quota identity.');
  const hash = value => createHmac('sha256', secret).update(value).digest('hex');
  const key = hash('client\n' + address);
  function proof(token, method, target) {
    const url = new URL(target);
    url.hash = '';
    return hash([token, method, url.href].join('\n'));
  }

  async function update(change) {
    for (let attempt = 0; attempt < 20; attempt++) {
      const record = await store.read(key);
      const now = clock();
      const loads = (record?.loads ?? []).filter(time => time > now - LONG_MS);
      const redirects = (record?.redirects ?? []).filter(item => item.until > now);
      const result = change(loads, redirects, now);
      if (!result.write) return result;
      if (await store.replace(key, record?.revision, loads, redirects, Math.ceil((now + LONG_MS) / 1000))) return result;
      await delay(Math.random() * 12);
    }
    throw new Error('Could not reserve a HazeGate page load.');
  }

  return {
    async status() {
      const record = await store.read(key);
      return measure(record?.loads ?? [], clock());
    },

    async reserve(target, method, continuation) {
      const id = typeof continuation === 'string' && continuation.length === 36 ? proof(continuation, method, target) : null;
      return update((loads, redirects, now) => {
        const index = id ? redirects.findIndex(item => item.id === id) : -1;
        let depth = 0;
        if (index >= 0) {
          depth = redirects.splice(index, 1)[0].depth;
        } else {
          const quota = measure(loads, now);
          if (waitMs(quota)) return { allowed: false, quota };
          loads.push(now);
          loads.sort((a, b) => a - b);
        }
        return { write: true, allowed: true, depth, usage: () => measure(loads, clock()) };
      });
    },

    async redirect(target, method, depth) {
      if (depth > 10) return undefined;
      const token = randomUUID();
      const id = proof(token, method, target);
      await update((_loads, redirects, now) => {
        redirects.push({ id, depth, until: now + 120_000 });
        return { write: true };
      });
      return token;
    },
  };
}

let db;
function dynamoStore() {
  const table = process.env.HAZEGATE_QUOTA_TABLE;
  if (!table) throw new Error('Missing HazeGate quota table.');
  // The SAM stack uses the DynamoDB client included in the Node.js Lambda runtime.
  const { DynamoDBClient, GetItemCommand, PutItemCommand } = require('@aws-sdk/client-dynamodb');
  db ??= new DynamoDBClient({});
  return {
    async read(key) {
      const { Item } = await db.send(new GetItemCommand({
        TableName: table, Key: { client: { S: key } }, ConsistentRead: true,
      }));
      return Item ? { revision: Item.revision.S, ...JSON.parse(Item.usage.S) } : null;
    },
    async replace(key, revision, loads, redirects, expires) {
      try {
        await db.send(new PutItemCommand({
          TableName: table,
          Item: { client: { S: key }, revision: { S: randomUUID() }, usage: { S: JSON.stringify({ loads, redirects }) }, expires: { N: String(expires) } },
          ConditionExpression: revision ? '#field = :previous' : 'attribute_not_exists(#field)',
          ExpressionAttributeNames: { '#field': revision ? 'revision' : 'client' },
          ...(revision ? { ExpressionAttributeValues: { ':previous': { S: revision } } } : {}),
        }));
        return true;
      } catch (error) {
        if (error.name === 'ConditionalCheckFailedException') return false;
        throw error;
      }
    },
  };
}

module.exports = { pageQuota, dynamoStore, measure, waitMs };
