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

function validatePath(path) {
  if (typeof path !== 'string' || /[^\x21-\x7e]|[#\\]|%(?![a-f\d]{2})/i.test(path)) {
    throw new TypeError('Expected a native Sendtern API path with encoded query parameters');
  }
  const pathname = path.split('?')[0];
  if (!/^\/(?:emails|test\/emails|receiving\/emails|templates|suppressions|domains|api-keys|events)(?:\/|$)/.test(pathname) ||
      /\/\/|(?:^|\/)\.{1,2}(?:\/|$)|%(?:2e|2f|5c)/i.test(pathname)) {
    throw new TypeError('Expected a native Sendtern API path');
  }
}

async function responseBytes(response, limit = 8 * 1024 * 1024) {
  const reader = response.body?.getReader();
  if (!reader) return Buffer.alloc(0);
  const chunks = [];
  let length = 0;
  try {
    while (true) {
      const { done, value } = await reader.read();
      if (done) return Buffer.concat(chunks, length);
      length += value.byteLength;
      if (length > limit) {
        await reader.cancel().catch(() => {});
        throw new RangeError('Sendtern response exceeded the size limit');
      }
      chunks.push(value);
    }
  } finally {
    reader.releaseLock();
  }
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

    async function request(method, path, payload, { idempotencyKey, batchValidation } = {}, binary = false) {
      const headers = { Authorization: `Bearer ${key}`, Accept: binary ? 'application/octet-stream' : 'application/json' };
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
      if (method === 'POST' || method === 'PATCH') {
        body = JSON.stringify(payload);
        if (body === undefined) throw new TypeError('A JSON request body is required');
        headers['Content-Type'] = 'application/json';
      }
      const response = await fetch(base + path, {
        method, redirect: 'manual', signal: AbortSignal.timeout(timeoutMs), headers, body,
      });
      if (response.ok) {
        if (response.status === 204 && !binary) return null;
        const bytes = await responseBytes(response);
        return binary ? bytes : JSON.parse(bytes.toString('utf8'));
      }

      let errorBody;
      try {
        errorBody = JSON.parse((await responseBytes(response, 64 * 1024)).toString('utf8'));
      } catch (error) {
        if (!(error instanceof SyntaxError || error instanceof RangeError)) throw error;
      }
      throw new SendternError(response.status, errorBody, response.headers.get('retry-after'));
    }

    this.request = (method, path, { body, idempotencyKey } = {}) => {
      if (!['GET', 'POST', 'PATCH', 'DELETE'].includes(method)) throw new TypeError('Unsupported Sendtern HTTP method');
      validatePath(path);
      const writes = method === 'POST' || method === 'PATCH';
      if (body !== undefined && !writes) throw new TypeError('A request body requires POST or PATCH');
      return request(method, path, writes && body === undefined ? {} : body, { idempotencyKey });
    };

    this.download = (path) => {
      validatePath(path);
      return request('GET', path, undefined, undefined, true);
    };

    this.emails = {
      send: (message, options) => request('POST', '/emails', message, { idempotencyKey: options?.idempotencyKey }),
      sendBatch: (messages, options) => request('POST', '/emails/batch', messages, options ?? undefined),
      list: ({ limit, after, q, status } = {}) => {
        const query = new URLSearchParams();
        for (const [name, value] of Object.entries({ limit, after, q, status })) {
          if (value !== undefined) query.set(name, String(value));
        }
        const encoded = query.toString();
        return request('GET', '/emails' + (encoded ? '?' + encoded : ''));
      },
      get: (id) => {
        if (typeof id !== 'string' || !id || /[^A-Za-z0-9_-]/.test(id)) throw new TypeError('Invalid email ID');
        return request('GET', '/emails/' + id);
      },
      capture: (message, options) => request('POST', '/test/emails', message, { idempotencyKey: options?.idempotencyKey }),
    };
  }
}

module.exports = { Sendtern, SendternError };
