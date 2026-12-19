"""LLM transport package for the book pipeline.

``book.py`` is the orchestrator: it builds one :class:`ChatContext` per command
and passes it to the engine modules. Only :mod:`chatmodel.anychat` performs HTTP.
"""

from .anychat import (
    DEFAULT_BASE_URL,
    DEFAULT_MODEL,
    DEFAULT_TIMEOUT,
    SUPPORTED_PROVIDERS,
    ChatConfigError,
    ChatModelError,
    ChatResponseError,
    ChatTimeout,
    ChatUnavailable,
    Conversation,
    ChatContext,
    Options,
    chat,
    generate,
    is_available,
    payload_chat,
    payload_generate,
    resolve_base_url,
    resolve_default_model,
    resolve_provider,
    resolve_timeout,
)

__all__ = [
    "DEFAULT_BASE_URL",
    "DEFAULT_MODEL",
    "DEFAULT_TIMEOUT",
    "SUPPORTED_PROVIDERS",
    "ChatConfigError",
    "ChatModelError",
    "ChatResponseError",
    "ChatTimeout",
    "ChatUnavailable",
    "Conversation",
    "ChatContext",
    "Options",
    "chat",
    "generate",
    "is_available",
    "payload_chat",
    "payload_generate",
    "resolve_base_url",
    "resolve_default_model",
    "resolve_provider",
    "resolve_timeout",
]
