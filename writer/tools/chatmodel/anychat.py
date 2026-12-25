"""One LLM transport for the whole book pipeline.

Every model call in the repository goes through this module. It owns HTTP,
payload shape, retries, back-off and error mapping -- and nothing else: no
prompts, no output parsing, no knowledge of books, chapters or styles.

Routing policy (which provider, which model, when a session is reset) belongs
to ``book.py``, the orchestrator. It builds one :class:`ChatContext` per command
and passes it to the engine modules, which never construct one from a URL.

Provider policy
---------------
``LLM_PROVIDER`` (default ``ollama``) selects the backend. Only ``ollama`` is
implemented; any other value fails loudly at context-build time instead of
silently falling back. See ``.env`` for the documented knobs.
"""

from __future__ import annotations

import json
import os
import sys
import time
import urllib.error
import urllib.request
from dataclasses import dataclass, field, replace
from pathlib import Path
from typing import Any, Mapping, Sequence

# ---------------------------------------------------------------------------
# Defaults
# ---------------------------------------------------------------------------

DEFAULT_PROVIDER = "ollama"
SUPPORTED_PROVIDERS = ("ollama",)

# 127.0.0.1 (IPv4) is deliberate: on some machines "localhost" resolves to ::1
# first and reaches a *different* Ollama server that may not host the book's
# model.
DEFAULT_BASE_URL = "http://127.0.0.1:11434"
DEFAULT_MODEL = "gemma4:latest"
DEFAULT_TIMEOUT = 900.0

GENERATE_PATH = "/api/generate"
CHAT_PATH = "/api/chat"
TAGS_PATH = "/api/tags"


# ---------------------------------------------------------------------------
# Errors
# ---------------------------------------------------------------------------


class ChatModelError(RuntimeError):
    """Base class for every failure raised by this module.

    Subclasses ``RuntimeError`` so existing ``except RuntimeError`` handlers
    keep working unchanged.
    """


class ChatConfigError(ChatModelError):
    """The provider, base URL or model is unusable."""


class ChatUnavailable(ChatModelError):
    """The model server could not be reached."""


class ChatTimeout(ChatModelError):
    """The model server did not answer within the timeout."""


class ChatResponseError(ChatModelError, ValueError):
    """The server answered, but not with usable content.

    Also subclasses ``ValueError`` because callers historically raised and
    caught ``ValueError`` for a malformed API response.
    """


# ---------------------------------------------------------------------------
# Request options
# ---------------------------------------------------------------------------


@dataclass(frozen=True)
class Options:
    """One request's sampling and transport settings.

    ``None`` means "do not send this key", which keeps each call site's payload
    exactly as it was before this module existed (not every endpoint accepted
    every knob).
    """

    model: str = DEFAULT_MODEL
    temperature: float = 0.7
    top_p: float = 0.9
    top_k: int | None = None
    repeat_penalty: float | None = None
    num_ctx: int | None = None
    seed: int | None = None
    json_format: bool = False
    keep_alive: str | None = None
    think: bool = False
    stream: bool = False
    timeout: float = DEFAULT_TIMEOUT
    retries: int = 0
    retry_delay: float = 0.0

    def with_model(self, model: str) -> "Options":
        """Return a copy that targets *model*."""
        return replace(self, model=model)


def _sampling(options: Options) -> dict[str, Any]:
    """Build the ``options`` block, omitting unset keys."""
    block: dict[str, Any] = {
        "temperature": options.temperature,
        "top_p": options.top_p,
    }
    if options.top_k is not None:
        block["top_k"] = options.top_k
    if options.repeat_penalty is not None:
        block["repeat_penalty"] = options.repeat_penalty
    if options.num_ctx is not None:
        block["num_ctx"] = options.num_ctx
    if options.seed is not None:
        block["seed"] = options.seed
    return block


def _headers(think: bool, stream: bool, keep_alive: str | None,
             json_format: bool) -> dict[str, Any]:
    """Return the optional top-level payload keys shared by both endpoints."""
    fields: dict[str, Any] = {"stream": stream, "think": think}
    if json_format:
        fields["format"] = "json"
    if keep_alive is not None:
        fields["keep_alive"] = keep_alive
    return fields


def payload_generate(prompt: str, *, system: str | None = None,
                     options: Options) -> dict[str, Any]:
    """Build a ``/api/generate`` payload."""
    payload: dict[str, Any] = {"model": options.model, "prompt": prompt}
    payload.update(_headers(options.think, options.stream, options.keep_alive,
                            options.json_format))
    if system is not None:
        payload["system"] = system
    payload["options"] = _sampling(options)
    return payload


def payload_chat(messages: Sequence[Mapping[str, str]], *,
                 options: Options) -> dict[str, Any]:
    """Build a ``/api/chat`` payload."""
    payload: dict[str, Any] = {
        "model": options.model,
        "messages": [dict(message) for message in messages],
    }
    payload.update(_headers(options.think, options.stream, options.keep_alive,
                            options.json_format))
    payload["options"] = _sampling(options)
    return payload


# ---------------------------------------------------------------------------
# Config resolution
# ---------------------------------------------------------------------------


def _env(name: str, default: str | None = None) -> str | None:
    """Read an environment value, treating blanks as unset."""
    value = os.environ.get(name)
    if value is None:
        return default
    value = value.strip()
    return value or default


def resolve_provider() -> str:
    """Return the configured provider name, validated against the supported set."""
    provider = (_env("LLM_PROVIDER", DEFAULT_PROVIDER) or DEFAULT_PROVIDER).lower()
    if provider not in SUPPORTED_PROVIDERS:
        raise ChatConfigError(
            f"Unsupported LLM provider {provider!r}. "
            f"Supported: {', '.join(SUPPORTED_PROVIDERS)}. "
            "Set LLM_PROVIDER in .env to one of them."
        )
    return provider


def resolve_base_url() -> str:
    """Return the model server base URL without a trailing slash."""
    base = _env("OLLAMA_BASE_URL", DEFAULT_BASE_URL) or DEFAULT_BASE_URL
    return base.rstrip("/")


def resolve_default_model() -> str:
    """Return the model name used when a book plan declares none."""
    return _env("OLLAMA_MODEL", DEFAULT_MODEL) or DEFAULT_MODEL


def resolve_timeout() -> float:
    """Return the request timeout in seconds."""
    raw = _env("OLLAMA_TIMEOUT")
    if raw is None:
        return DEFAULT_TIMEOUT
    try:
        value = float(raw)
    except ValueError as exc:
        raise ChatConfigError(f"OLLAMA_TIMEOUT must be numeric, got {raw!r}.") from exc
    if value <= 0:
        raise ChatConfigError("OLLAMA_TIMEOUT must be greater than zero.")
    return value


# ---------------------------------------------------------------------------
# Transport
# ---------------------------------------------------------------------------


def _request(url: str, payload: Mapping[str, Any], timeout: float) -> dict[str, Any]:
    """POST JSON and return the decoded response object."""
    body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    request = urllib.request.Request(
        url, data=body, headers={"Content-Type": "application/json"}
    )
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            raw = response.read().decode("utf-8")
    except urllib.error.HTTPError as exc:
        detail = ""
        try:
            detail = exc.read().decode("utf-8", "replace")[:300]
        except OSError:
            pass
        raise ChatResponseError(
            f"Model server returned HTTP {exc.code} for {url}. {detail}".strip()
        ) from exc
    except urllib.error.URLError as exc:
        reason = getattr(exc, "reason", exc)
        raise ChatUnavailable(
            f"Cannot reach the model server at {url}. Is Ollama running?\n"
            f"  Detail: {reason}"
        ) from exc
    except TimeoutError as exc:
        raise ChatTimeout(
            f"Model request timed out after {timeout:.0f}s. "
            "Reduce the workload or raise OLLAMA_TIMEOUT."
        ) from exc
    except OSError as exc:
        raise ChatUnavailable(f"Model connection failed: {exc}") from exc

    try:
        decoded = json.loads(raw)
    except json.JSONDecodeError as exc:
        raise ChatResponseError("Model server returned a non-JSON response.") from exc
    if not isinstance(decoded, dict):
        raise ChatResponseError("Model server returned a non-object response.")
    error = decoded.get("error")
    if error:
        raise ChatResponseError(str(error))
    return decoded


def _post(url: str, payload: Mapping[str, Any], options: Options) -> dict[str, Any]:
    """POST with the caller's retry policy (``retries=0`` means one attempt)."""
    attempts = max(1, options.retries + 1)
    for attempt in range(1, attempts + 1):
        try:
            return _request(url, payload, options.timeout)
        except (ChatUnavailable, ChatTimeout):
            if attempt < attempts and options.retry_delay > 0:
                time.sleep(options.retry_delay * attempt)
                continue
            raise
    raise ChatModelError("Model request failed.")


def _text_from_generate(decoded: Mapping[str, Any]) -> str:
    text = decoded.get("response", "")
    return text if isinstance(text, str) else ""


def _text_from_chat(decoded: Mapping[str, Any]) -> str:
    message = decoded.get("message") or {}
    text = message.get("content", "") if isinstance(message, Mapping) else ""
    if not text:
        # Some servers answer /api/chat with the /api/generate shape.
        text = decoded.get("response", "")
    return text if isinstance(text, str) else ""


def generate(prompt: str, *, base_url: str = DEFAULT_BASE_URL,
             system: str | None = None, options: Options | None = None) -> str:
    """Send one completion request and return the model's text."""
    opts = options or Options()
    url = f"{base_url.rstrip('/')}{GENERATE_PATH}"
    decoded = _post(url, payload_generate(prompt, system=system, options=opts), opts)
    return _text_from_generate(decoded).strip()


def chat(messages: Sequence[Mapping[str, str]], *,
         base_url: str = DEFAULT_BASE_URL, options: Options | None = None) -> str:
    """Send one chat request and return the assistant's text."""
    opts = options or Options()
    url = f"{base_url.rstrip('/')}{CHAT_PATH}"
    decoded = _post(url, payload_chat(messages, options=opts), opts)
    return _text_from_chat(decoded).strip()


def is_available(*, base_url: str = DEFAULT_BASE_URL, timeout: float = 2.0) -> bool:
    """Return True when the server answers its model-list endpoint."""
    url = f"{base_url.rstrip('/')}{TAGS_PATH}"
    try:
        with urllib.request.urlopen(url, timeout=timeout) as response:
            return response.status == 200
    except (urllib.error.URLError, OSError, ValueError):
        return False


# ---------------------------------------------------------------------------
# Bounded conversation
# ---------------------------------------------------------------------------


class Conversation:
    """A message history with a system prompt and a rolling window.

    The window keeps the system message plus the last ``max_pairs``
    (user, assistant) exchanges, so a long chapter run does not grow the context
    without bound. It holds no book knowledge; the caller owns the prompts.
    """

    def __init__(self, system_prompt: str, options: Options, max_pairs: int = 2):
        self.system_prompt = system_prompt
        self.options = options
        self.max_pairs = max(0, max_pairs)
        self.messages: list[dict[str, str]] = []
        if system_prompt:
            self.messages.append({"role": "system", "content": system_prompt})

    def send(self, user_prompt: str, *, base_url: str = DEFAULT_BASE_URL) -> str:
        """Append one user turn, call the model, and record the reply."""
        self.messages.append({"role": "user", "content": user_prompt})
        reply = chat(self.messages, base_url=base_url, options=self.options)
        self.messages.append({"role": "assistant", "content": reply})
        self._trim()
        return reply

    def _trim(self) -> None:
        head = 1 if (self.messages and self.messages[0].get("role") == "system") else 0
        if self.max_pairs <= 0:
            body: list[dict[str, str]] = []
        else:
            body = self.messages[head:][-(self.max_pairs * 2):]
        self.messages = self.messages[:head] + body


# ---------------------------------------------------------------------------
# Command-scoped context
# ---------------------------------------------------------------------------


@dataclass
class ChatContext:
    """Everything an engine module needs to talk to the model.

    ``book.py`` builds exactly one per command, resets it at command start, and
    passes it to every engine. The engines never read environment variables or
    build a URL themselves.
    """

    provider: str = DEFAULT_PROVIDER
    base_url: str = DEFAULT_BASE_URL
    model: str = DEFAULT_MODEL
    defaults: Options = field(default_factory=Options)
    conversation: Conversation | None = None

    # -- construction -----------------------------------------------------

    @classmethod
    def from_env(cls, model: str | None = None) -> "ChatContext":
        """Build a context from environment settings and an optional model."""
        provider = resolve_provider()
        resolved_model = (model or resolve_default_model()).strip()
        if not resolved_model:
            raise ChatConfigError(
                "No model configured. Set OLLAMA_MODEL or book.json 'model'."
            )
        timeout = resolve_timeout()
        return cls(
            provider=provider,
            base_url=resolve_base_url(),
            model=resolved_model,
            defaults=Options(model=resolved_model, timeout=timeout),
        )

    @classmethod
    def for_book(cls, bookname: str) -> "ChatContext":
        """Build a context from the pipeline plan, falling back to the environment.

        A missing or unreadable ``book.json`` is not an error: ``init`` runs
        before a plan exists, so the environment defaults apply.
        """
        plan = _read_plan(bookname)
        provider = str(plan.get("provider") or "").strip() or None
        if provider is not None and provider.lower() not in SUPPORTED_PROVIDERS:
            raise ChatConfigError(
                f"Book {bookname!r} declares provider {provider!r}; "
                f"supported: {', '.join(SUPPORTED_PROVIDERS)}."
            )
        model = str(plan.get("model") or "").strip() or None
        context = cls.from_env(model=model)
        if provider:
            context.provider = provider.lower()
        return context

    # -- derived options --------------------------------------------------

    def options(self, **overrides: Any) -> Options:
        """Return this context's default options with per-call overrides."""
        return replace(self.defaults, **overrides) if overrides else self.defaults

    def bind_model(self, model: str | None) -> None:
        """Re-target this context (and its defaults) at *model*."""
        if not model or not model.strip():
            return
        model = model.strip()
        self.model = model
        self.defaults = self.defaults.with_model(model)

    # -- conversation -----------------------------------------------------

    def start_conversation(self, system_prompt: str, *, max_pairs: int = 2,
                           **overrides: Any) -> Conversation:
        """Begin a new bounded conversation with this context's options."""
        self.conversation = Conversation(
            system_prompt, self.options(**overrides), max_pairs=max_pairs
        )
        return self.conversation

    def reset_conversation(self) -> None:
        """Drop the conversation so the next write starts a fresh history."""
        self.conversation = None

    # -- calls ------------------------------------------------------------

    def generate(self, prompt: str, *, system: str | None = None,
                 options: Options | None = None) -> str:
        """One completion request through this context."""
        return generate(prompt, base_url=self.base_url,
                        system=system, options=options or self.defaults)

    def chat(self, messages: Sequence[Mapping[str, str]], *,
             options: Options | None = None) -> str:
        """One chat request through this context."""
        return chat(messages, base_url=self.base_url,
                    options=options or self.defaults)

    def available(self) -> bool:
        """True when the configured server answers."""
        return is_available(base_url=self.base_url)


def _read_plan(bookname: str) -> dict[str, Any]:
    """Read a pipeline plan, tolerating its absence or a malformed file.

    The plan lives in the configured workspace (``appconfig``), so a book keeps
    resolving after ``workspaceStartPath`` changes. Imported lazily because
    ``appconfig`` sits beside this package rather than inside it.
    """
    if not bookname or not str(bookname).strip():
        return {}
    tools_dir = Path(__file__).resolve().parent.parent
    if str(tools_dir) not in sys.path:
        sys.path.insert(0, str(tools_dir))
    import appconfig  # noqa: E402

    plan_file = appconfig.pipeline_dir(str(bookname).strip()) / "book.json"
    try:
        data = json.loads(plan_file.read_text(encoding="utf-8-sig"))
    except (OSError, json.JSONDecodeError, ValueError):
        return {}
    return data if isinstance(data, dict) else {}
