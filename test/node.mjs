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
