"""Request and response shapes for Sendtern's email API."""

from typing import Literal, Optional, TypedDict, Union

Recipients = Union[str, list[str]]
BatchValidation = Literal["strict", "permissive"]
EmailStatus = Literal[
    "queued", "sending", "captured", "sent", "delayed",
    "delivered", "bounced", "complained", "failed", "skipped", "uncertain",
]


class EmailTag(TypedDict):
    name: str
    value: str


class _AttachmentOptions(TypedDict, total=False):
    content_type: str
    content_id: str


class EmailAttachment(_AttachmentOptions):
    filename: str
    content: str


class _TemplateOptions(TypedDict, total=False):
    variables: dict[str, Union[str, int, float]]


class EmailTemplate(_TemplateOptions):
    id: str


class _MessageOptions(TypedDict, total=False):
    cc: Recipients
    bcc: Recipients
    reply_to: Recipients
    html: str
    text: str
    tags: list[EmailTag]


_OptionalSender = TypedDict("_OptionalSender", {"from": str}, total=False)
_Sender = TypedDict("_Sender", {"from": str})


class _NativeMessageOptions(_MessageOptions, _OptionalSender, total=False):
    subject: str
    template: EmailTemplate


class EmailMessage(_NativeMessageOptions):
    to: Recipients


class BatchEmailMessage(EmailMessage, total=False):
    headers: dict[str, str]


class _CaptureOptions(_MessageOptions, total=False):
    headers: dict[str, str]
    attachments: list[EmailAttachment]


class CaptureEmailMessage(_CaptureOptions, _Sender):
    to: Recipients
    subject: str


class EmailId(TypedDict):
    id: str


class BatchError(TypedDict):
    index: int
    message: str


class _BatchResultOptions(TypedDict, total=False):
    errors: list[BatchError]


class BatchResult(_BatchResultOptions):
    data: list[EmailId]


class EmailEvent(TypedDict):
    kind: str
    created_at: str
    detail: Optional[str]


class EmailSummary(EmailId, _Sender):
    object: Literal["email"]
    to: list[str]
    cc: list[str]
    bcc: list[str]
    reply_to: list[str]
    subject: str
    created_at: str
    updated_at: str
    last_event: EmailStatus
    mode: Literal["sandbox", "live"]
    tags: list[EmailTag]


class Email(EmailSummary):
    text: Optional[str]
    html: Optional[str]
    error: Optional[str]
    events: list[EmailEvent]


class EmailList(TypedDict):
    object: Literal["list"]
    data: list[EmailSummary]
    has_more: bool
