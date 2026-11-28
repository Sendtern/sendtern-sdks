'use strict';

const defaultBaseUrl = 'https://sendtern.com';
const maxTimeoutMs = 2_147_483_647;

function normalizeBaseUrl(baseUrl) {
  if (typeof baseUrl !== 'string' || !/^https?:\/\/[^/]/i.test(baseUrl) ||
      /[\s\\?#]/u.test(baseUrl) || baseUrl.split('/')[2].includes('@')) {
    throw new TypeError('Sendtern base URL must be an absolute HTTP or HTTPS URL without credentials, query, or fragment');
  }
  return new URL(baseUrl).href.replace(/\/+$/, '');
}

class SendternError extends Error {
  constructor(status, body, retryAfter = null) {
    const message = [body?.message, body?.error?.message].find((value) => typeof value === 'string' && value);
    super(message || `Sendtern request failed (HTTP ${status})`);
    this.name = 'SendternError';
    this.status = status;
    this.code = [body?.name, body?.error?.code].find((value) => typeof value === 'string' && value);
    this.retryAfter = retryAfter;
    this.body = body;
  }
}

class Sendtern {
  constructor(apiKey, { baseUrl = defaultBaseUrl, timeoutMs = 10000 } = {}) {
    const key = typeof apiKey === 'string' ? apiKey.trim() : '';
    if (!key || /[^!-~]/.test(key)) throw new TypeError('A valid Sendtern API key is required');
    if (!Number.isInteger(timeoutMs) || timeoutMs < 1 || timeoutMs > maxTimeoutMs) {
      throw new RangeError(`timeoutMs must be an integer between 1 and ${maxTimeoutMs}`);
    }
    const base = normalizeBaseUrl(baseUrl);

    async function request(method, path, payload, { idempotencyKey, batchValidation } = {}) {
      const headers = { Authorization: `Bearer ${key}`, Accept: 'application/json' };
      if (idempotencyKey !== undefined) {
        if (typeof idempotencyKey !== 'string' || !idempotencyKey || idempotencyKey.length > 256 ||
            /[^\x20-\x7e\x80-\xff]/.test(idempotencyKey) || idempotencyKey !== idempotencyKey.trim()) {
          throw new TypeError('idempotencyKey must contain 1 to 256 HTTP header characters without surrounding whitespace');
        }
        headers['Idempotency-Key'] = idempotencyKey;
      }
      if (batchValidation !== undefined) {
        if (batchValidation !== 'strict' && batchValidation !== 'permissive') {
          throw new TypeError('batchValidation must be strict or permissive');
        }
        headers['X-Batch-Validation'] = batchValidation;
      }
      let body;
      if (method === 'POST') {
        body = JSON.stringify(payload);
        if (body === undefined) throw new TypeError('A JSON request body is required');
        headers['Content-Type'] = 'application/json';
      }
      const response = await fetch(base + path, {
        method, redirect: 'manual', signal: AbortSignal.timeout(timeoutMs), headers, body,
      });
      if (response.ok) return response.json();

      let errorBody;
      try {
        errorBody = await response.json();
      } catch (error) {
        if (!(error instanceof SyntaxError)) throw error;
      }
      throw new SendternError(response.status, errorBody, response.headers.get('retry-after'));
    }

    this.emails = {
      send: (message, options) => request('POST', '/emails', message, { idempotencyKey: options?.idempotencyKey }),
      sendBatch: (messages, options) => request('POST', '/emails/batch', messages, options ?? undefined),
      get: (id) => {
        if (typeof id !== 'string' || !id || /[^A-Za-z0-9_-]/.test(id)) throw new TypeError('Invalid email ID');
        return request('GET', '/emails/' + id);
      },
      capture: (message, options) => request('POST', '/test/emails', message, { idempotencyKey: options?.idempotencyKey }),
    };
  }
}

module.exports = { Sendtern, SendternError };
