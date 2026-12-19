"""Tests for the shared LLM transport in tools/chatmodel/anychat.py."""

from __future__ import annotations

import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

from chatmodel import anychat  # noqa: E402


def test_generate_payload_omits_unset_keys():
    options = anychat.Options(model="m", temperature=0.2, top_p=0.9)

    payload = anychat.payload_generate("hi", system="sys", options=options)

    assert payload["model"] == "m"
    assert payload["prompt"] == "hi"
    assert payload["system"] == "sys"
    assert payload["stream"] is False
    assert payload["think"] is False
    assert payload["options"] == {"temperature": 0.2, "top_p": 0.9}
    # These were never sent by book.py's generate payload.
    assert "format" not in payload
    assert "keep_alive" not in payload


def test_generate_payload_includes_optional_sampling_keys():
    options = anychat.Options(
        model="m", temperature=0.95, top_p=0.95, top_k=60,
        repeat_penalty=1.12, num_ctx=64000, seed=7, json_format=True,
    )

    payload = anychat.payload_generate("hi", options=options)

    assert payload["format"] == "json"
    assert payload["options"] == {
        "temperature": 0.95,
        "top_p": 0.95,
        "top_k": 60,
        "repeat_penalty": 1.12,
        "num_ctx": 64000,
        "seed": 7,
    }


def test_chat_payload_carries_messages_and_keep_alive():
    options = anychat.Options(model="m", temperature=0.7, top_p=0.9,
                              num_ctx=64000, keep_alive="30m")

    payload = anychat.payload_chat(
        [{"role": "user", "content": "hello"}], options=options
    )

    assert payload["messages"] == [{"role": "user", "content": "hello"}]
    assert payload["keep_alive"] == "30m"
    assert payload["options"]["num_ctx"] == 64000
    assert "system" not in payload


def test_chat_falls_back_to_generate_style_response(monkeypatch):
    calls = []

    def fake_post(url, payload, options):
        calls.append(url)
        return {"response": "fallback text"}

    monkeypatch.setattr(anychat, "_post", fake_post)

    assert anychat.chat([{"role": "user", "content": "x"}]) == "fallback text"
    assert calls[0].endswith("/api/chat")


def test_chat_prefers_message_content(monkeypatch):
    monkeypatch.setattr(
        anychat, "_post",
        lambda url, payload, options: {"message": {"content": " primary "},
                                       "response": "ignored"},
    )

    assert anychat.chat([{"role": "user", "content": "x"}]) == "primary"


def test_retries_only_connection_level_failures(monkeypatch):
    attempts = []
    sleeps = []

    def failing_request(url, payload, timeout):
        attempts.append(url)
        raise anychat.ChatUnavailable("down")

    monkeypatch.setattr(anychat, "_request", failing_request)
    monkeypatch.setattr(anychat.time, "sleep", sleeps.append)

    options = anychat.Options(model="m", retries=2, retry_delay=5.0)
    with pytest.raises(anychat.ChatUnavailable):
        anychat.generate("hi", options=options)

    assert len(attempts) == 3
    assert sleeps == [5.0, 10.0]


def test_response_errors_are_not_retried(monkeypatch):
    attempts = []

    def failing_request(url, payload, timeout):
        attempts.append(url)
        raise anychat.ChatResponseError("bad body")

    monkeypatch.setattr(anychat, "_request", failing_request)

    options = anychat.Options(model="m", retries=3, retry_delay=5.0)
    with pytest.raises(anychat.ChatResponseError):
        anychat.generate("hi", options=options)

    assert len(attempts) == 1


def test_response_error_is_also_a_value_error():
    assert issubclass(anychat.ChatResponseError, ValueError)
    assert issubclass(anychat.ChatModelError, RuntimeError)


def test_unsupported_provider_fails_loudly(monkeypatch):
    monkeypatch.setenv("LLM_PROVIDER", "openai")

    with pytest.raises(anychat.ChatConfigError, match="Unsupported LLM provider"):
        anychat.ChatContext.from_env()


def test_context_uses_env_values(monkeypatch):
    monkeypatch.setenv("LLM_PROVIDER", "ollama")
    monkeypatch.setenv("OLLAMA_BASE_URL", "http://example.test:1234/")
    monkeypatch.setenv("OLLAMA_MODEL", "from-env")
    monkeypatch.setenv("OLLAMA_TIMEOUT", "45")

    context = anychat.ChatContext.from_env()

    assert context.provider == "ollama"
    assert context.base_url == "http://example.test:1234"
    assert context.model == "from-env"
    assert context.defaults.timeout == 45.0


def test_context_prefers_book_model_over_env(monkeypatch):
    monkeypatch.setenv("OLLAMA_MODEL", "from-env")
    monkeypatch.setattr(anychat, "_read_plan",
                        lambda bookname: {"model": "from-book", "provider": "ollama"})

    context = anychat.ChatContext.for_book("demo")

    assert context.model == "from-book"


def test_context_falls_back_to_env_without_a_plan(monkeypatch):
    monkeypatch.setenv("OLLAMA_MODEL", "from-env")
    monkeypatch.setattr(anychat, "_read_plan", lambda bookname: {})

    assert anychat.ChatContext.for_book("missing").model == "from-env"


def test_book_provider_mismatch_fails_loudly(monkeypatch):
    monkeypatch.setenv("LLM_PROVIDER", "ollama")
    monkeypatch.setattr(anychat, "_read_plan",
                        lambda bookname: {"provider": "anthropic"})

    with pytest.raises(anychat.ChatConfigError, match="declares provider"):
        anychat.ChatContext.for_book("demo")


def test_bind_model_retargets_defaults():
    context = anychat.ChatContext.from_env(model="first")

    context.bind_model("second")

    assert context.model == "second"
    assert context.defaults.model == "second"


def test_conversation_sends_system_once_and_trims_history(monkeypatch):
    seen = []

    def fake_chat(messages, *, base_url, options):
        seen.append([m["role"] for m in messages])
        return f"reply{len(seen)}"

    monkeypatch.setattr(anychat, "chat", fake_chat)
    conversation = anychat.Conversation("system", anychat.Options(model="m"), max_pairs=1)

    conversation.send("one")
    conversation.send("two")
    conversation.send("three")

    assert seen[0] == ["system", "user"]
    assert seen[1] == ["system", "user", "assistant", "user"]
    # max_pairs=1 keeps only the newest exchange.
    assert seen[2] == ["system", "user", "assistant", "user"]
    assert conversation.messages[0]["role"] == "system"


def test_is_available_is_false_when_server_is_down(monkeypatch):
    def boom(url, timeout):
        raise OSError("no server")

    monkeypatch.setattr(anychat.urllib.request, "urlopen", boom)

    assert anychat.is_available(base_url="http://127.0.0.1:1") is False
