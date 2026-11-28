'use strict';

const assert = require('node:assert/strict');
const { once } = require('node:events');
const { createServer } = require('node:http');
const { test } = require('node:test');
const { Sendtern, SendternError } = require('@sendtern/sdk');

const message = { from: 'sender@example.test', to: 'user@example.test', subject: 'Hello', text: 'Hello, 🌍' };

test('exports the same client and error through CommonJS and ES modules', async () => {
  const esm = await import('@sendtern/sdk');
  assert.equal(esm.Sendtern, Sendtern);
  assert.equal(esm.SendternError, SendternError);
});

test('sends native requests and preserves HTTP errors', async (t) => {
  const requests = [];
  const server = createServer(async (req, res) => {
    const chunks = [];
    for await (const chunk of req) chunks.push(chunk);
    const body = Buffer.concat(chunks).toString();
    requests.push({ path: req.url, method: req.method, headers: req.headers, body: body ? JSON.parse(body) : undefined });

    res.setHeader('Content-Type', 'application/json');
    switch (req.url) {
      case '/api/emails/batch':
        return res.end(JSON.stringify({
          data: [{ id: 'ok' }],
          ...(req.headers['x-batch-validation'] === 'permissive' && { errors: [{ index: 1, message: 'Invalid email' }] }),
        }));
      case '/api/emails/ok':
        return res.end(JSON.stringify({ id: 'ok', last_event: 'captured', events: [{ kind: 'queued', detail: null }] }));
      case '/api/emails/limit':
        res.writeHead(429, { 'Retry-After': '10' });
        return res.end(JSON.stringify({ name: 'rate_limit', message: 'Retry later' }));
      case '/api/emails/malformed':
        res.writeHead(502);
        return res.end('Bad Gateway');
      case '/api/emails/redirect':
        res.writeHead(307, { Location: '/destination' });
        return res.end();
      default:
        return res.end(JSON.stringify({ id: 'ok' }));
    }
  }).listen(0, '127.0.0.1');
  t.after(() => new Promise((resolve) => {
    server.close(resolve);
    server.closeAllConnections?.();
  }));
  await once(server, 'listening');
  const baseUrl = `http://127.0.0.1:${server.address().port}/api/`;
  const client = new Sendtern(' test-key\n', { baseUrl });

  assert.deepEqual(await client.emails.send(message, { idempotencyKey: 'send-1' }), { id: 'ok' });
  assert.deepEqual(await client.emails.sendBatch([message, message], {
    idempotencyKey: 'batch-1', batchValidation: 'permissive',
  }), { data: [{ id: 'ok' }], errors: [{ index: 1, message: 'Invalid email' }] });
  assert.equal((await client.emails.get('ok')).last_event, 'captured');
  const capture = { ...message, headers: { 'X-Reference': 'capture' }, attachments: [{ filename: 'test.txt', content: 'SGk=' }] };
  assert.deepEqual(await client.emails.capture(capture), { id: 'ok' });

  assert.equal(requests[0].path, '/api/emails');
  assert.equal(requests[0].method, 'POST');
  assert.equal(requests[0].headers.authorization, 'Bearer test-key');
  assert.equal(requests[0].headers['content-type'], 'application/json');
  assert.equal(requests[0].headers['idempotency-key'], 'send-1');
  assert.deepEqual(requests[0].body, message);
  assert.equal(requests[1].headers['idempotency-key'], 'batch-1');
  assert.equal(requests[1].headers['x-batch-validation'], 'permissive');
  assert.equal(requests[2].method, 'GET');
  assert.equal(requests[2].headers['content-type'], undefined);
  assert.equal(requests[3].path, '/api/test/emails');
  assert.deepEqual(requests[3].body, capture);

  assert.deepEqual(await client.emails.sendBatch([message]), { data: [{ id: 'ok' }] });
  assert.equal(requests[4].headers['x-batch-validation'], undefined);

  await assert.rejects(client.emails.get('limit'), (error) =>
    error instanceof SendternError && error.status === 429 && error.code === 'rate_limit' &&
    error.retryAfter === '10' && error.body.message === 'Retry later');
  await assert.rejects(client.emails.get('malformed'), (error) =>
    error instanceof SendternError && error.status === 502 && error.code === undefined);
  await assert.rejects(client.emails.get('redirect'), (error) =>
    error instanceof SendternError && error.status === 307);
  assert.equal(requests.some(({ path }) => path === '/destination'), false);

  const count = requests.length;
  await assert.rejects(client.emails.send(message, { idempotencyKey: '' }), /idempotencyKey/);
  await assert.rejects(client.emails.sendBatch([message], { batchValidation: '' }), /batchValidation/);
  assert.throws(() => client.emails.get('ok\n'), /Invalid email ID/);
  assert.equal(requests.length, count);
});

test('validates configuration before making a request', () => {
  for (const baseUrl of ['https:example.test', 'https://@example.test', 'https://example.test?', 'https://example.test/#']) {
    assert.throws(() => new Sendtern('key', { baseUrl }), TypeError);
  }
  assert.throws(() => new Sendtern('key\r\nextra'), TypeError);
  assert.throws(() => new Sendtern('key', { timeoutMs: 0 }), RangeError);
  assert.throws(() => new Sendtern('key', { timeoutMs: 2 ** 31 }), RangeError);
});
