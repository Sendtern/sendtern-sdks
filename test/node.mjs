import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { Sendtern, SendternError } from '@sendtern/sdk';

const require = createRequire(import.meta.url);
assert.equal(require('@sendtern/sdk').Sendtern, Sendtern);
const { SENDTERN_API_KEY, SENDTERN_BASE_URL: baseUrl } = process.env;
const client = new Sendtern(SENDTERN_API_KEY, { baseUrl });
const mail = { from: 'sandbox@sendtern.test', to: 'demo@example.test', subject: 'nodejs', text: 'Hello, 🌍' };
const options = { idempotencyKey: 'sdk-nodejs-send' };
const first = await client.emails.send(mail, options);
assert.ok(first.id);
assert.deepEqual(await client.emails.send(mail, options), first);
const lookup = await client.emails.get(first.id);
assert.equal(lookup.subject, mail.subject);
assert.equal(lookup.last_event, 'queued');
assert.equal((await client.emails.sendBatch([mail, mail], { idempotencyKey: 'sdk-nodejs-batch' })).data.length, 2);
const mixed = [mail, { ...mail, to: 'invalid' }];
await assert.rejects(client.emails.sendBatch(mixed, { idempotencyKey: 'sdk-nodejs-strict' }),
  (error) => error instanceof SendternError && error.status === 422);
const partialOptions = { idempotencyKey: 'sdk-nodejs-permissive', batchValidation: 'permissive' };
const partial = await client.emails.sendBatch(mixed, partialOptions);
assert.equal(partial.data.length, 1);
assert.deepEqual(partial.errors.map(({ index }) => index), [1]);
assert.deepEqual(await client.emails.sendBatch(mixed, partialOptions), partial);
assert.ok((await client.emails.capture(mail, { idempotencyKey: 'sdk-nodejs-capture' })).id);
await assert.rejects(client.emails.send({ ...mail, subject: 'changed' }, options),
  (error) => error instanceof SendternError && error.status === 409 && Boolean(error.code));

const page = await client.emails.list({ limit: 1, q: 'nodejs' });
assert.equal(page.data.length, 1);
assert.equal(page.data[0].subject, 'nodejs');
assert.ok(page.has_more);
assert.notEqual((await client.emails.list({ after: page.data[0].id, limit: 1, q: 'nodejs' })).data[0].id, page.data[0].id);
const fixtureId = process.env.SENDTERN_SDK_CAPTURE_ID;
if (fixtureId) {
  const path = '/test/emails/' + fixtureId;
  assert.equal((await client.request('GET', path)).id, fixtureId);
  assert.deepEqual([...await client.download(path + '/attachments/0')], [0, 255, 10, 13]);
  assert.match(Buffer.from(await client.download(path + '/raw')).toString(), /Subject: SDK binary fixture/);
  const draft = await client.request('POST', '/templates', { body: { name: 'SDK draft', subject: 'Original', html: '<p>Hi</p>' } });
  const template = '/templates/' + draft.id;
  assert.equal((await client.request('PATCH', template, { body: { subject: 'Changed', expected_updated_at: draft.updated_at } })).subject, 'Changed');
  assert.equal((await client.request('POST', template + '/publish')).status, 'published');
  assert.ok((await client.request('GET', '/templates')).some(({ id }) => id === draft.id));
  assert.equal(await client.request('DELETE', template), null);
  assert.throws(() => client.request('GET', '//example.test/emails'), /native Sendtern/);
  assert.throws(() => client.download('/emails/%2e%2e/internal'), /native Sendtern/);
  await assert.rejects(client.download(path + '/attachments/99'), (error) => error instanceof SendternError && error.status === 404);
}
