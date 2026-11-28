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
  | 'delivered' | 'bounced' | 'failed' | 'skipped' | 'uncertain';

export interface Email extends EmailId {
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
  text: string | null;
  html: string | null;
  error: string | null;
  events: Array<{ kind: string; created_at: string; detail: string | null }>;
}

export class SendternError extends Error {
  constructor(status: number, body: unknown, retryAfter?: string | null);
  readonly status: number;
  readonly code?: string;
  readonly retryAfter: string | null;
  readonly body: unknown;
}

export class Sendtern {
  constructor(apiKey: string, options?: SendternOptions);
  readonly emails: {
    send(message: EmailMessage, options?: RequestOptions): Promise<EmailId>;
    sendBatch(messages: readonly BatchEmailMessage[], options?: BatchOptions): Promise<BatchResult>;
    get(id: string): Promise<Email>;
    capture(message: CaptureEmailMessage, options?: RequestOptions): Promise<EmailId>;
  };
}
