package testsurfer

import (
	"errors"
	"fmt"
	"strings"
)

// ErrorKind says what went wrong, for tests that expect a particular failure.
type ErrorKind int

const (
	// KindTimeout: an action or wait ran out of time.
	KindTimeout ErrorKind = iota + 1
	// KindStrictMode: a one-element operation matched more than one element.
	KindStrictMode
	// KindAssertion: a web-first assertion did not hold before its timeout.
	KindAssertion
	// KindPage: code in the page threw.
	KindPage
	// KindContextDestroyed: the page navigated away while the call ran.
	KindContextDestroyed
	// KindDaemon: vibesurfer answered with an error envelope.
	KindDaemon
	// KindConnection: the daemon could not be found, started or reached.
	KindConnection
	// KindUsage: the call was used wrongly (bad arguments, a closed page).
	KindUsage
)

// Error is the error every call returns. Its message reads like
// Playwright's for the same failure.
type Error struct {
	Kind    ErrorKind
	Message string
}

func (e *Error) Error() string { return e.Message }

// DaemonCode is vibesurfer's error code for a KindDaemon error.
func (e *Error) DaemonCode() string {
	if e.Kind != KindDaemon {
		return ""
	}
	rest := strings.TrimPrefix(e.Message, "vibesurfer error: ")
	code, _, _ := strings.Cut(rest, " ")
	return code
}

// ErrTimeout matches any timeout error with errors.Is.
var ErrTimeout = &Error{Kind: KindTimeout}

// Is lets errors.Is(err, testsurfer.ErrTimeout) match by kind.
func (e *Error) Is(target error) bool {
	var t *Error
	if errors.As(target, &t) && t.Message == "" {
		return t.Kind == e.Kind
	}
	return false
}

func newError(kind ErrorKind, format string, a ...any) *Error {
	return &Error{Kind: kind, Message: fmt.Sprintf(format, a...)}
}

func daemonError(code string, args []string) *Error {
	msg := "vibesurfer error: " + code
	if len(args) > 0 {
		msg += " " + strings.Join(args, " ")
	}
	return &Error{Kind: KindDaemon, Message: msg}
}

// IsKind reports whether err is a testsurfer error of kind k.
func IsKind(err error, k ErrorKind) bool {
	var e *Error
	return errors.As(err, &e) && e.Kind == k
}
