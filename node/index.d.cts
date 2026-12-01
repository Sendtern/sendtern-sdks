export type Recipients = string | string[];

export interface EmailTag {
  name: string;
  value: string;
}

export interface EmailAttachment {
  filename: string;
  /** Inline base64 content. */
  content: string;
  content_type?: string;
  content_id?: string;
}

export interface EmailMessage {
  from?: string;
  to: Recipients;
  subject?: string;
  text?: string;
  html?: string;
  cc?: Recipients;
  bcc?: Recipients;
  reply_to?: Recipients;
  tags?: EmailTag[];
  template?: { id: string; variables?: Record<string, string | number> };
}

export interface BatchEmailMessage extends EmailMessage {
  headers?: Record<string, string>;
}

export interface CaptureEmailMessage extends EmailMessage {
  headers?: Record<string, string>;
  attachments?: readonly EmailAttachment[];
}

export interface SendternOptions {
  baseUrl?: string;
  timeoutMs?: number;
}

export interface RequestOptions {
  idempotencyKey?: string;
}

export interface BatchOptions extends RequestOptions {
  batchValidation?: 'strict' | 'permissive';
}

export interface EmailId {
  id: string;
}

export interface BatchResult {
  data: EmailId[];
  errors?: Array<{ index: number; message: string }>;
}

export type EmailStatus =
  | 'queued' | 'sending' | 'captured' | 'sent' | 'delayed'
  | 'delivered' | 'bounced' | 'complained' | 'failed' | 'skipped' | 'uncertain';

export interface EmailSummary extends EmailId {
  object: 'email';
  from: string;
  to: string[];
  cc: string[];
  bcc: string[];
  reply_to: string[];
  subject: string;
  created_at: string;
  updated_at: string;
  last_event: EmailStatus;
  mode: 'sandbox' | 'live';
  tags: EmailTag[];
}

export interface Email extends EmailSummary {
  text: string | null;
  html: string | null;
  error: string | null;
  events: Array<{ kind: string; created_at: string; detail: string | null }>;
}

export interface EmailListOptions {
  limit?: number;
  after?: string;
  q?: string;
  status?: EmailStatus;
}

export interface EmailList {
  object: 'list';
  data: EmailSummary[];
  has_more: boolean;
}

export type ApiMethod = 'GET' | 'POST' | 'PATCH' | 'DELETE';
export type Json = null | boolean | number | string | Json[] | { [key: string]: Json };

export class SendternError extends Error {
  constructor(status: number, body: unknown, retryAfter?: string | null);
  readonly status: number;
  readonly code?: string;
  readonly retryAfter: string | null;
  readonly body: unknown;
}

export class Sendtern {
  constructor(apiKey: string, options?: SendternOptions);
  /** Calls a native JSON endpoint. HTTP 204 returns null. */
  request<T = Json>(method: ApiMethod, path: string, options?: RequestOptions & { body?: unknown }): Promise<T>;
  /** Downloads a binary endpoint and returns the original bytes. */
  download(path: string): Promise<Uint8Array>;
  readonly emails: {
    list(options?: EmailListOptions): Promise<EmailList>;
    send(message: EmailMessage, options?: RequestOptions): Promise<EmailId>;
    sendBatch(messages: readonly BatchEmailMessage[], options?: BatchOptions): Promise<BatchResult>;
    get(id: string): Promise<Email>;
    capture(message: CaptureEmailMessage, options?: RequestOptions): Promise<EmailId>;
  };
}
