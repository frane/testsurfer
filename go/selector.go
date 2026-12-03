package testsurfer

// Playwright's string selector syntax, compiled to locator steps: >>
// chains, the css=, text=, xpath=, id=, data-testid=, role=, nth= and
// visible= engines, and * capture parts. CSS goes to the engine whole:
// it handles Playwright's pseudo-classes.

import (
	"fmt"
	"strconv"
	"strings"
	"unicode"
)

// selectorSteps compiles a selector. One that does not parse becomes a
// step that fails when the locator is used, as in Playwright.
func selectorSteps(selector string) chain {
	c, err := parseSteps(selector)
	if err != nil {
		return chain{stepOf(invalidQuery(selector, err.Error()))}
	}
	return c
}

type partKind int

const (
	partQuery partKind = iota
	partNth
	partVisible
)

type part struct {
	kind    partKind
	query   *query
	nth     int
	visible bool
	capture bool
}

func parseSteps(selector string) (chain, error) {
	var parts []part
	for _, p := range splitTop(selector, ">>") {
		pt, err := onePart(p)
		if err != nil {
			return nil, err
		}
		parts = append(parts, pt)
	}
	at := -1
	for i, p := range parts {
		if p.capture {
			at = i
			break
		}
	}
	if at >= 0 && at+1 < len(parts) {
		// A capture: keep the marked part's matches that contain the rest.
		head, err := stepsOf(parts[:at+1])
		if err != nil {
			return nil, err
		}
		rest, err := stepsOf(parts[at+1:])
		if err != nil {
			return nil, err
		}
		tail := &head[len(head)-1]
		tail.filters = append(tail.filters, filter{has: rest})
		tail.capture = true
		return head, nil
	}
	return stepsOf(parts)
}

func stepsOf(parts []part) (chain, error) {
	var steps chain
	for _, p := range parts {
		switch p.kind {
		case partNth:
			if len(steps) == 0 {
				return nil, fmt.Errorf("\"nth=\" cannot start a selector")
			}
			i := p.nth
			steps[len(steps)-1].index = &i
		case partVisible:
			if len(steps) == 0 {
				return nil, fmt.Errorf("\"visible=\" cannot start a selector")
			}
			v := p.visible
			steps[len(steps)-1].filters = append(steps[len(steps)-1].filters, filter{visible: &v})
		default:
			steps = append(steps, stepOf(p.query))
		}
	}
	if len(steps) == 0 {
		return nil, fmt.Errorf("empty selector")
	}
	return steps, nil
}

// splitTop splits on a top-level separator, ignoring it inside quotes,
// brackets and parentheses.
func splitTop(s, sep string) []string {
	chars := []rune(s)
	sepr := []rune(sep)
	var out []string
	depth, start := 0, 0
	var quoteCh rune
	for i := 0; i < len(chars); {
		c := chars[i]
		if quoteCh != 0 {
			if c == '\\' {
				i++
			} else if c == quoteCh {
				quoteCh = 0
			}
			i++
			continue
		}
		// A quote opens a string only where one can start: a part's
		// start, or after =, ( or ,. Elsewhere it is a literal.
		before := strings.TrimRightFunc(string(chars[start:i]), unicode.IsSpace)
		opens := before == "" || strings.HasSuffix(before, "=") || strings.HasSuffix(before, "(") || strings.HasSuffix(before, ",")
		switch {
		case (c == '"' || c == '\'' || c == '`') && opens:
			quoteCh = c
		case c == '(' || c == '[':
			depth++
		case c == ')' || c == ']':
			depth--
		case depth == 0 && hasRunePrefix(chars[i:], sepr):
			out = append(out, string(chars[start:i]))
			start = i + len(sepr)
			i += len(sepr)
			continue
		}
		i++
	}
	return append(out, string(chars[start:]))
}

func hasRunePrefix(s, prefix []rune) bool {
	if len(s) < len(prefix) {
		return false
	}
	for i := range prefix {
		if s[i] != prefix[i] {
			return false
		}
	}
	return true
}

// unquote reads a quoted body: value, whether it was quoted, and a
// trailing i or s flag (0 for none).
func unquote(v string) (string, bool, rune) {
	t := strings.TrimSpace(v)
	cs := []rune(t)
	if len(cs) == 0 || (cs[0] != '"' && cs[0] != '\'' && cs[0] != '`') {
		return t, false, 0
	}
	q := cs[0]
	body := cs[1:]
	var end int
	var flag rune
	switch {
	case len(body) >= 2 && (body[len(body)-1] == 'i' || body[len(body)-1] == 's') && body[len(body)-2] == q:
		end, flag = len(body)-2, body[len(body)-1]
	case len(body) >= 1 && body[len(body)-1] == q:
		end = len(body) - 1
	default:
		return t, false, 0
	}
	var b strings.Builder
	for i := 0; i < end; i++ {
		if body[i] == '\\' {
			if i+1 < end {
				i++
				b.WriteRune(body[i])
			}
			continue
		}
		b.WriteRune(body[i])
	}
	return b.String(), true, flag
}

// parseRegex reads /source/flags as a pattern.
func parseRegex(v string) (TextMatch, bool) {
	t := strings.TrimSpace(v)
	rest, ok := strings.CutPrefix(t, "/")
	if !ok {
		return TextMatch{}, false
	}
	end := strings.LastIndex(rest, "/")
	if end < 0 {
		return TextMatch{}, false
	}
	flags := rest[end+1:]
	for _, c := range flags {
		if c < 'a' || c > 'z' {
			return TextMatch{}, false
		}
	}
	return ReFlags(rest[:end], flags), true
}

func textPart(body string) *query {
	if re, ok := parseRegex(body); ok {
		return &query{kind: qText, text: re}
	}
	// Only a quote right at the start makes a quoted body.
	if !strings.HasPrefix(body, `"`) && !strings.HasPrefix(body, "'") && !strings.HasPrefix(body, "`") {
		return &query{kind: qText, text: Text(strings.TrimSpace(body))}
	}
	value, quoted, flag := unquote(body)
	// "quoted" matches the element's own text, case-sensitively; a trailing i relaxes that.
	return &query{kind: qText, text: Text(value), exact: quoted && flag != 'i', legacy: true}
}

var roleAttrs = []string{"checked", "disabled", "expanded", "include-hidden", "level", "name", "pressed", "selected"}

func roleSupport(key string) []string {
	switch key {
	case "checked":
		return []string{"checkbox", "menuitemcheckbox", "option", "radio", "switch", "menuitemradio", "treeitem"}
	case "pressed":
		return []string{"button"}
	case "selected":
		return []string{"row", "gridcell", "tab", "option", "columnheader", "rowheader", "treeitem"}
	case "level":
		return []string{"heading", "listitem", "row", "treeitem"}
	}
	return nil
}

func contains(list []string, s string) bool {
	for _, x := range list {
		if x == s {
			return true
		}
	}
	return false
}

// roleAttr is one [key op value flag] of a role selector, and the rest after it.
type roleAttr struct {
	key    string
	op     string // "" for none
	raw    string
	hasRaw bool
	flag   rune
	rest   string
}

func parseRoleAttr(s string) (roleAttr, bool) {
	inner, ok := strings.CutPrefix(s, "[")
	if !ok {
		return roleAttr{}, false
	}
	// The value may be quoted or a /regex/, which can hold ].
	keyEnd := len(inner)
	for i, c := range inner {
		if c == ']' || c == '=' || strings.ContainsRune("*~^$|", c) {
			keyEnd = i
			break
		}
	}
	key := strings.Map(func(r rune) rune {
		if unicode.IsSpace(r) {
			return -1
		}
		return r
	}, inner[:keyEnd])
	rest := strings.TrimLeftFunc(inner[keyEnd:], unicode.IsSpace)
	if r, ok := strings.CutPrefix(rest, "]"); ok {
		return roleAttr{key: key, rest: r}, true
	}
	op := ""
	for _, o := range []string{"*=", "~=", "^=", "$=", "|=", "="} {
		if strings.HasPrefix(rest, o) {
			op = o
			break
		}
	}
	if op == "" {
		return roleAttr{}, false
	}
	rest = strings.TrimLeftFunc(rest[len(op):], unicode.IsSpace)
	if rest == "" {
		return roleAttr{}, false
	}
	var raw, after string
	first := rest[0]
	if first == '"' || first == '\'' || first == '/' {
		esc := false
		end := -1
		for i := 1; i < len(rest); i++ {
			c := rest[i]
			if esc {
				esc = false
			} else if c == '\\' {
				esc = true
			} else if c == first {
				end = i
				break
			}
		}
		if end < 0 {
			return roleAttr{}, false
		}
		stop := end + 1
		if first == '/' {
			for stop < len(rest) && rest[stop] >= 'a' && rest[stop] <= 'z' {
				stop++
			}
		}
		raw, after = rest[:stop], rest[stop:]
	} else {
		n := strings.IndexFunc(rest, func(r rune) bool { return r == ']' || unicode.IsSpace(r) })
		if n < 0 {
			n = len(rest)
		}
		raw, after = rest[:n], rest[n:]
	}
	after = strings.TrimLeftFunc(after, unicode.IsSpace)
	var flag rune
	if after != "" && (after[0] == 'i' || after[0] == 's') {
		flag = rune(after[0])
		after = strings.TrimLeftFunc(after[1:], unicode.IsSpace)
	}
	r, ok := strings.CutPrefix(after, "]")
	if !ok {
		return roleAttr{}, false
	}
	return roleAttr{key: key, op: op, raw: raw, hasRaw: true, flag: flag, rest: r}, true
}

func quotedList(list []string) string {
	out := make([]string, len(list))
	for i, x := range list {
		out[i] = `"` + x + `"`
	}
	return strings.Join(out, ", ")
}

// rolePart reads role=button[name="OK"i][pressed], with Playwright's
// attribute grammar and errors.
func rolePart(body string) (*query, error) {
	src := strings.TrimSpace(body)
	roleLen := strings.IndexFunc(src, func(r rune) bool { return !(r < 128 && unicode.IsLetter(r)) })
	if roleLen < 0 {
		roleLen = len(src)
	}
	role := strings.ToLower(src[:roleLen])
	if role == "" {
		return nil, fmt.Errorf("Error: Role must not be empty")
	}
	var opts roleOpts
	rest := strings.TrimSpace(src[roleLen:])
	for rest != "" {
		a, ok := parseRoleAttr(rest)
		if !ok {
			return nil, fmt.Errorf("Error: Unexpected token while parsing role selector \"role=%s\"", src)
		}
		rest = strings.TrimSpace(a.rest)
		if !contains(roleAttrs, a.key) {
			return nil, fmt.Errorf("Error: Unknown attribute \"%s\", must be one of %s.", a.key, quotedList(roleAttrs))
		}
		if roles := roleSupport(a.key); roles != nil && !contains(roles, role) {
			return nil, fmt.Errorf("Error: \"%s\" attribute is only supported for roles: %s", a.key, quotedList(roles))
		}
		quoted := a.hasRaw && (strings.HasPrefix(a.raw, `"`) || strings.HasPrefix(a.raw, "'"))
		value, hasValue := a.raw, a.hasRaw
		if quoted {
			value, _, _ = unquote(a.raw)
		}
		// As testsurfer for Node: = everywhere, and *= on name.
		if a.op != "" && a.op != "=" && !(a.key == "name" && a.op == "*=") {
			return nil, fmt.Errorf("Error: cannot use %s in attribute with non-string matching value", a.op)
		}
		switch a.key {
		case "name":
			if !hasValue {
				return nil, fmt.Errorf("Error: \"name\" attribute must have a value")
			}
			var re TextMatch
			isRe := false
			if !quoted {
				re, isRe = parseRegex(a.raw)
			}
			switch {
			case isRe:
				opts.name = &re
			case a.op == "*=":
				t := Text(value)
				opts.name = &t
			default:
				t := Text(value)
				opts.name = &t
				if a.flag == 's' {
					opts.Exact = Bool(true)
				} else {
					opts.nameFull = true
				}
			}
		case "level":
			n, err := strconv.Atoi(value)
			if quoted || !hasValue || err != nil || n < 0 {
				return nil, fmt.Errorf("Error: \"level\" attribute must be compared to a number")
			}
			opts.Level = Int(n)
		default:
			tri := a.key == "checked" || a.key == "pressed"
			var v Tristate
			switch {
			case !hasValue:
				v = TristateTrue
			case value == "true" && !quoted:
				v = TristateTrue
			case value == "false" && !quoted:
				v = TristateFalse
			case value == "mixed" && tri:
				v = TristateMixed
			case tri:
				return nil, fmt.Errorf("Error: \"%s\" must be one of true, false, \"mixed\"", a.key)
			default:
				return nil, fmt.Errorf("Error: \"%s\" must be one of true, false", a.key)
			}
			b := v == TristateTrue
			switch a.key {
			case "checked":
				opts.Checked = &v
			case "pressed":
				opts.Pressed = &v
			case "disabled":
				opts.Disabled = &b
			case "expanded":
				opts.Expanded = &b
			case "selected":
				opts.Selected = &b
			default:
				opts.IncludeHidden = &b
			}
		}
	}
	return &query{kind: qRole, role: role, opts: opts}, nil
}

// onePart reads one part of a chain, and whether it is the capture (*) part.
func onePart(raw string) (part, error) {
	p := strings.TrimSpace(raw)
	// *css=div >> span: the result is the marked part, among those the rest matches inside.
	if rest, ok := strings.CutPrefix(p, "*"); ok {
		if _, _, ok := engineName(rest); ok {
			pt, err := basePart(rest)
			pt.capture = true
			return pt, err
		}
	}
	return basePart(p)
}

// engineName reads name= at the start of a part: the engine name and the body after =.
func engineName(p string) (string, string, bool) {
	if p == "" {
		return "", "", false
	}
	first := rune(p[0])
	if !(first < 128 && (unicode.IsLetter(first) || first == '_')) {
		return "", "", false
	}
	n := strings.IndexFunc(p, func(r rune) bool {
		return !(r < 128 && (unicode.IsLetter(r) || unicode.IsDigit(r)) || r == '_' || r == '-' || r == ':')
	})
	if n < 0 {
		n = len(p)
	}
	name := p[:n]
	after := strings.TrimLeftFunc(p[n:], unicode.IsSpace)
	body, ok := strings.CutPrefix(after, "=")
	if !ok {
		return "", "", false
	}
	if _, suffix, has := strings.Cut(name, ":"); has && suffix != "light" {
		return "", "", false
	}
	return name, body, true
}

func basePart(p string) (part, error) {
	if name, body, ok := engineName(p); ok {
		q := func(x *query) (part, error) { return part{kind: partQuery, query: x}, nil }
		switch name {
		case "css":
			return q(&query{kind: qCSS, sel: strings.TrimSpace(body)})
		case "css:light":
			return q(&query{kind: qCSS, sel: strings.TrimSpace(body), light: true})
		case "text":
			return q(textPart(body))
		case "text:light":
			t := textPart(body)
			t.light = true
			return q(t)
		case "xpath":
			return q(&query{kind: qXPath, sel: strings.TrimSpace(body)})
		case "id", "data-testid", "data-test-id", "data-test":
			v, _, _ := unquote(body)
			return q(&query{kind: qAttr, method: "locator", attr: name, text: Text(v), exact: true})
		case "role":
			r, err := rolePart(body)
			if err != nil {
				return part{}, err
			}
			return q(r)
		case "nth":
			n, err := strconv.Atoi(strings.TrimSpace(body))
			if err != nil {
				return part{}, fmt.Errorf("Error: bad nth= index %q", body)
			}
			return part{kind: partNth, nth: n}, nil
		case "visible":
			return part{kind: partVisible, visible: strings.TrimSpace(body) != "false"}, nil
		}
		return part{}, fmt.Errorf("Unknown engine \"%s\" while parsing selector %s", name, p)
	}
	if strings.HasPrefix(p, "//") || strings.HasPrefix(p, "..") || strings.HasPrefix(p, "(//") {
		return part{kind: partQuery, query: &query{kind: qXPath, sel: p}}, nil
	}
	// A quoted string alone is a text selector.
	if strings.HasPrefix(p, `"`) || strings.HasPrefix(p, "'") || strings.HasPrefix(p, "`") {
		if _, quoted, _ := unquote(p); quoted {
			return part{kind: partQuery, query: textPart(p)}, nil
		}
	}
	return part{kind: partQuery, query: &query{kind: qCSS, sel: p}}, nil
}
