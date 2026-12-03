# frozen_string_literal: true

module Testsurfer
  # Playwright's string selector syntax, compiled to locator steps:
  # `>>` chains, the `css=`, `text=`, `xpath=`, `id=`, `data-testid=`,
  # `role=`, `nth=` and `visible=` engines, and `*` capture parts. CSS
  # goes to the engine whole: it handles Playwright's pseudo-classes.
  module Selector
    ROLE_ATTRS = %w[checked disabled expanded include-hidden level name pressed selected].freeze
    ROLE_SUPPORT = {
      "checked" => %w[checkbox menuitemcheckbox option radio switch menuitemradio treeitem],
      "pressed" => %w[button],
      "selected" => %w[row gridcell tab option columnheader rowheader treeitem],
      "level" => %w[heading listitem row treeitem]
    }.freeze

    class ParseError < StandardError; end

    module_function

    # A selector string as chain steps. A selector that does not parse
    # becomes a step that fails when the locator is used, as in Playwright.
    def steps(selector)
      parse_steps(selector)
    rescue ParseError => e
      Chain.of(Query.new(:invalid, selector: selector, message: e.message))
    end

    def parse_steps(selector)
      parts = split_top(selector, ">>").map { |p| one_part(p) }
      at = parts.index { |(_, c)| c }
      if at && at + 1 < parts.length
        # A capture: keep the marked part's matches that contain the rest.
        head = steps_of(parts[0..at])
        rest = steps_of(parts[(at + 1)..])
        tail = head.steps.last
        tail.filters << Filter.new(has: rest)
        tail.capture = true
        head
      else
        steps_of(parts)
      end
    end

    def steps_of(parts)
      steps = []
      parts.each do |(kind, value), _|
        case kind
        when :nth
          raise ParseError, '"nth=" cannot start a selector' if steps.empty?

          steps.last.index = value
        when :visible
          raise ParseError, '"visible=" cannot start a selector' if steps.empty?

          steps.last.filters << Filter.new(visible: value)
        else
          steps << Step.new(value)
        end
      end
      raise ParseError, "empty selector" if steps.empty?

      Chain.new(steps)
    end

    # Split on a top-level separator, ignoring it inside quotes, brackets and parentheses.
    def split_top(s, sep)
      chars = s.chars
      sepc = sep.chars
      out = []
      depth = 0
      quote = nil
      start = 0
      i = 0
      while i < chars.length
        c = chars[i]
        if quote
          if c == "\\"
            i += 1
          elsif c == quote
            quote = nil
          end
          i += 1
          next
        end
        # A quote opens a string only where one can start: a part's
        # start, or after `=`, `(` or `,`. Elsewhere it is a literal.
        before = chars[start...i].join.rstrip
        opens = before.empty? || before.end_with?("=", "(", ",")
        if ['"', "'", "`"].include?(c) && opens
          quote = c
        elsif c == "(" || c == "["
          depth += 1
        elsif c == ")" || c == "]"
          depth -= 1
        elsif depth.zero? && chars[i, sepc.length] == sepc
          out << chars[start...i].join
          start = i + sepc.length
          i += sepc.length
          next
        end
        i += 1
      end
      out << chars[start..].join
      out
    end

    # A quoted body: [value, quoted, trailing flag "i"/"s" or nil].
    def unquote(v)
      t = v.strip
      q = t[0]
      return [t, false, nil] unless ['"', "'", "`"].include?(q)

      body = t[1..].chars
      if body.length >= 2 && %w[i s].include?(body[-1]) && body[-2] == q
        stop = body.length - 2
        flag = body[-1]
      elsif !body.empty? && body[-1] == q
        stop = body.length - 1
        flag = nil
      else
        return [t, false, nil]
      end
      value = +""
      it = body[0...stop].each
      loop do
        c = it.next
        if c == "\\"
          begin
            value << it.next
          rescue StopIteration
            break
          end
        else
          value << c
        end
      end
      [value, true, flag]
    end

    # `/source/flags` as a pattern.
    def parse_regex(v)
      t = v.strip
      return nil unless t.start_with?("/")

      rest = t[1..]
      e = rest.rindex("/")
      return nil if e.nil?

      flags = rest[(e + 1)..]
      return nil unless flags.match?(/\A[a-z]*\z/)

      JSRegex.new(rest[0...e], flags)
    end

    def text_part(body)
      if (re = parse_regex(body))
        return Query.new(:text, text: re, exact: false, light: false, legacy: false)
      end
      # Only a quote right at the start makes a quoted body.
      unless body.start_with?('"', "'", "`")
        return Query.new(:text, text: body.strip, exact: false, light: false, legacy: false)
      end

      value, quoted, flag = unquote(body)
      # "quoted" matches the element's own text, case-sensitively; a trailing i relaxes that.
      Query.new(:text, text: value, exact: quoted && flag != "i", light: false, legacy: true)
    end

    # One `[key op value flag]` of a role selector: [key, op, raw, flag, rest] or nil.
    def role_attr(s)
      return nil unless s.start_with?("[")

      inner = s[1..]
      key_end = inner.length
      inner.each_char.with_index do |c, i|
        if c == "]" || c == "=" || "*~^$|".include?(c)
          key_end = i
          break
        end
      end
      key = inner[0...key_end].gsub(/\s/, "")
      rest = inner[key_end..].lstrip
      return [key, nil, nil, nil, rest[1..]] if rest.start_with?("]")

      op = ["*=", "~=", "^=", "$=", "|=", "="].find { |o| rest.start_with?(o) }
      return nil if op.nil?

      rest = rest[op.length..].lstrip
      first = rest[0]
      return nil if first.nil?

      if ['"', "'", "/"].include?(first)
        esc = false
        stop = nil
        rest.each_char.with_index do |c, i|
          next if i.zero?

          if esc
            esc = false
          elsif c == "\\"
            esc = true
          elsif c == first
            stop = i
            break
          end
        end
        return nil if stop.nil?

        stop += 1
        stop += rest[stop..][/\A[a-z]*/].length if first == "/"
        raw = rest[0...stop]
        after = rest[stop..]
      else
        len = rest.index(/[\]\s]/) || rest.length
        raw = rest[0...len]
        after = rest[len..]
      end
      after = after.lstrip
      flag = nil
      if after.start_with?("i", "s")
        flag = after[0]
        after = after[1..].lstrip
      end
      return nil unless after.start_with?("]")

      [key, op, raw, flag, after[1..]]
    end

    # `role=button[name="OK"i][pressed]`, with Playwright's attribute grammar and errors.
    def role_part(body)
      src = body.strip
      role_len = src.index(/[^a-zA-Z]/) || src.length
      role = src[0...role_len].downcase
      raise ParseError, "Error: Role must not be empty" if role.empty?

      options = ByRole.new
      rest = src[role_len..].strip
      until rest.empty?
        a = role_attr(rest)
        raise ParseError, "Error: Unexpected token while parsing role selector \"role=#{src}\"" if a.nil?

        key, op, raw, flag, after = a
        rest = after.strip
        unless ROLE_ATTRS.include?(key)
          raise ParseError, "Error: Unknown attribute \"#{key}\", must be one of #{ROLE_ATTRS.map { |x| "\"#{x}\"" }.join(', ')}."
        end
        if (roles = ROLE_SUPPORT[key]) && !roles.include?(role)
          raise ParseError, "Error: \"#{key}\" attribute is only supported for roles: #{roles.map { |x| "\"#{x}\"" }.join(', ')}"
        end

        quoted = !raw.nil? && raw.start_with?('"', "'")
        value = raw.nil? ? nil : (quoted ? unquote(raw)[0] : raw)
        # As testsurfer for Node: `=` everywhere, and `*=` on `name`.
        if op && op != "=" && !(key == "name" && op == "*=")
          raise ParseError, "Error: cannot use #{op} in attribute with non-string matching value"
        end

        case key
        when "name"
          raise ParseError, 'Error: "name" attribute must have a value' if value.nil?

          re = quoted ? nil : parse_regex(raw)
          if re
            options.name = re
          elsif op == "*="
            options.name = value
          else
            options.name = value
            if flag == "s"
              options.exact = true
            else
              options.name_full = true
            end
          end
        when "level"
          n = !quoted && value&.match?(/\A\d+\z/) ? value.to_i : nil
          raise ParseError, 'Error: "level" attribute must be compared to a number' if n.nil?

          options.level = n
        else
          tri = %w[checked pressed].include?(key)
          v = if value.nil? then true
              elsif value == "true" && !quoted then true
              elsif value == "false" && !quoted then false
              elsif value == "mixed" && tri then "mixed"
              elsif tri then raise ParseError, "Error: \"#{key}\" must be one of true, false, \"mixed\""
              else raise ParseError, "Error: \"#{key}\" must be one of true, false"
              end
          b = v == true
          case key
          when "checked" then options.checked = v
          when "pressed" then options.pressed = v
          when "disabled" then options.disabled = b
          when "expanded" then options.expanded = b
          when "selected" then options.selected = b
          else options.include_hidden = b
          end
        end
      end
      Query.new(:role, role: role, options: options)
    end

    # One part of a chain as [[kind, value], capture].
    def one_part(raw)
      part = raw.strip
      # `*css=div >> span`: the result is the marked part, among those the rest matches inside.
      return [base_part(part[1..]), true] if part.start_with?("*") && engine_name(part[1..])

      [base_part(part), false]
    end

    # `name=` at the start of a part: [engine name, body after `=`] or nil.
    def engine_name(part)
      return nil unless part.match?(/\A[a-zA-Z_]/)

      len = part.index(/[^a-zA-Z0-9_\-:]/) || part.length
      name = part[0...len]
      after = part[len..].lstrip
      return nil unless after.start_with?("=")

      body = after[1..]
      ns = name.split(":", 2)
      valid = ns.length == 1 || ns[1] == "light"
      valid ? [name, body] : nil
    end

    def base_part(part)
      if (en = engine_name(part))
        name, body = en
        case name
        when "css" then return [:query, Query.new(:css, selector: body.strip, light: false)]
        when "css:light" then return [:query, Query.new(:css, selector: body.strip, light: true)]
        when "text" then return [:query, text_part(body)]
        when "text:light"
          q = text_part(body)
          return [:query, Query.new(:text, text: q[:text], exact: q[:exact], light: true, legacy: q[:legacy])]
        when "xpath" then return [:query, Query.new(:xpath, xpath: body.strip)]
        when "id", "data-testid", "data-test-id", "data-test"
          return [:query, Query.new(:attr, method: "locator", attr: name, value: unquote(body)[0], exact: true)]
        when "role" then return [:query, role_part(body)]
        when "nth"
          raise ParseError, "Error: bad nth= index #{body.inspect}" unless body.strip.match?(/\A-?\d+\z/)

          return [:nth, body.strip.to_i]
        when "visible" then return [:visible, body.strip != "false"]
        else raise ParseError, "Unknown engine \"#{name}\" while parsing selector #{part}"
        end
      end
      return [:query, Query.new(:xpath, xpath: part)] if part.start_with?("//", "..", "(//")
      # A quoted string alone is a text selector.
      return [:query, text_part(part)] if part.start_with?('"', "'", "`") && unquote(part)[1]

      [:query, Query.new(:css, selector: part, light: false)]
    end
  end
end
