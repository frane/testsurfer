"""The errors every call raises. Messages read like Playwright's for the
same failure, so a failure looks the same here as in Node or Rust."""

from __future__ import annotations

from typing import List, Optional

# What went wrong, for tests that expect a particular failure.
TIMEOUT = "timeout"
STRICT_MODE = "strict_mode"
ASSERTION = "assertion"
PAGE = "page"
CONTEXT_DESTROYED = "context_destroyed"
DAEMON = "daemon"
CONNECTION = "connection"
USAGE = "usage"


class Error(Exception):
    """A failed call. `kind` names the failure (see the module constants);
    `message` is the text Playwright would print."""

    def __init__(self, message: str, kind: str = USAGE) -> None:
        super().__init__(message)
        self.message = message
        self.kind = kind

    def __str__(self) -> str:
        return self.message

    @property
    def name(self) -> str:
        return type(self).__name__

    @property
    def daemon_code(self) -> Optional[str]:
        """The daemon's error code, for a `daemon` error."""
        if self.kind != DAEMON:
            return None
        prefix = "vibesurfer error: "
        if not self.message.startswith(prefix):
            return None
        return self.message[len(prefix):].split(" ")[0]


class TimeoutError(Error):  # noqa: A001 - Playwright's name
    """An action, wait or event ran out of time."""

    def __init__(self, message: str) -> None:
        super().__init__(message, TIMEOUT)


class ExpectError(Error, AssertionError):
    """A web-first assertion did not hold before its timeout."""

    def __init__(self, message: str) -> None:
        Error.__init__(self, message, ASSERTION)


def make(kind: str, message: str) -> Error:
    if kind == TIMEOUT:
        return TimeoutError(message)
    if kind == ASSERTION:
        return ExpectError(message)
    return Error(message, kind)


def daemon(code: str, args: List[str]) -> Error:
    """An error envelope from the daemon: `! CODE args...`."""
    message = f"vibesurfer error: {code}" if not args else f"vibesurfer error: {code} {' '.join(args)}"
    return Error(message, DAEMON)


def connection(message: str) -> Error:
    return Error(message, CONNECTION)


def usage(message: str) -> Error:
    return Error(message, USAGE)
