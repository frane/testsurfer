# frozen_string_literal: true

require "json"

module Testsurfer
  # A JavaScript regular expression: source and flags as the page reads
  # them. Pass one where a pattern must use JavaScript syntax; a Ruby
  # Regexp works too (its `i` and `m` flags become `i` and `s`).
  JSRegex = Struct.new(:source, :flags) do
    def initialize(source, flags = "")
      super(source.to_s, flags.to_s)
    end

    def to_s
      "/#{source}/#{flags}"
    end
  end

  # A JavaScript regular expression, for any argument that takes a
  # string or a pattern: `Testsurfer.re("^Sign (in|up)$", "i")`.
  def self.re(source, flags = "")
    JSRegex.new(source, flags)
  end

  # Text to match: a string, or a pattern (Regexp or JSRegex).
  module TextMatch
    module_function

    def js_flags(re)
      f = +""
      f << "i" if re.options.anybits?(Regexp::IGNORECASE)
      f << "s" if re.options.anybits?(Regexp::MULTILINE)
      f
    end

    def regex?(t)
      t.is_a?(Regexp) || t.is_a?(JSRegex)
    end

    # [source, flags] of a pattern.
    def parts(t)
      t.is_a?(Regexp) ? [t.source, js_flags(t)] : [t.source, t.flags]
    end

    def check!(t)
      return t if t.is_a?(String) || regex?(t)
      return t.to_s if t.is_a?(Symbol) || t.is_a?(Numeric)

      raise UsageError, "expected a String or a Regexp, got #{t.inspect}"
    end

    # As a literal in Playwright's notation: `'text'` or `/source/flags`.
    def literal(t)
      return Query.quote(t) unless regex?(t)

      s, f = parts(t)
      "/#{s}/#{f}"
    end

    # The engine's matcher form; `exact` applies to strings only.
    def wire(t, exact)
      return { "s" => t, "exact" => exact } unless regex?(t)

      { "re" => parts(t) }
    end

    # The assertion engine's form (no `exact`).
    def wire_plain(t)
      return { "s" => t } unless regex?(t)

      { "re" => parts(t) }
    end

    # How Playwright shows an expected value: JSON for strings, `/re/` for patterns.
    def show(t)
      regex?(t) ? literal(t) : JSON.generate(t)
    end

    # A Ruby Regexp for testing locally (URL matchers).
    def to_regexp(t)
      return t if t.is_a?(Regexp)

      opts = 0
      opts |= Regexp::IGNORECASE if t.flags.include?("i")
      opts |= Regexp::MULTILINE if t.flags.include?("s")
      Regexp.new(t.source, opts)
    end
  end

  # Options of `get_by_role`, as Playwright's `getByRole` takes them.
  class ByRole
    KEYS = %i[name exact checked disabled expanded include_hidden level pressed selected].freeze
    attr_accessor(*KEYS)
    # role= selector `[name="x"]`: whole string, case-insensitive.
    attr_accessor :name_full

    def initialize(**opts)
      opts.each do |k, v|
        raise UsageError, "get_by_role: unknown option #{k}" unless KEYS.include?(k)

        send("#{k}=", v)
      end
      @name = TextMatch.check!(@name) unless @name.nil?
      @name_full = false
    end

    def self.tri_text(v)
      v == "mixed" || v == :mixed ? "'mixed'" : v.to_s
    end

    def self.tri_json(v)
      v == "mixed" || v == :mixed ? "mixed" : v
    end

    # `, { name: 'x', exact: true }` as Playwright prints the options.
    def describe
      parts = []
      parts << "name: #{TextMatch.literal(name)}" unless name.nil?
      parts << "exact: #{exact}" unless exact.nil?
      parts << "checked: #{ByRole.tri_text(checked)}" unless checked.nil?
      parts << "disabled: #{disabled}" unless disabled.nil?
      parts << "expanded: #{expanded}" unless expanded.nil?
      parts << "includeHidden: #{include_hidden}" unless include_hidden.nil?
      parts << "level: #{level}" unless level.nil?
      parts << "pressed: #{ByRole.tri_text(pressed)}" unless pressed.nil?
      parts << "selected: #{selected}" unless selected.nil?
      parts.empty? ? "" : ", { #{parts.join(', ')} }"
    end

    def wire
      o = {}
      o["checked"] = ByRole.tri_json(checked) unless checked.nil?
      o["disabled"] = disabled unless disabled.nil?
      o["expanded"] = expanded unless expanded.nil?
      o["includeHidden"] = include_hidden unless include_hidden.nil?
      o["level"] = level unless level.nil?
      o["pressed"] = ByRole.tri_json(pressed) unless pressed.nil?
      o["selected"] = selected unless selected.nil?
      unless name.nil?
        o["name"] = if name.is_a?(String) && name_full
                      { "s" => name, "full" => true }
                    else
                      TextMatch.wire(name, exact || false)
                    end
      end
      o
    end
  end

  # Filters on a locator's matches: Playwright's `filter()` options.
  # `has` and `has_not` hold chains (from locators).
  class Filter
    attr_accessor :has_text, :has_not_text, :has, :has_not, :visible

    def initialize(has_text: nil, has_not_text: nil, has: nil, has_not: nil, visible: nil)
      @has_text = has_text.nil? ? nil : TextMatch.check!(has_text)
      @has_not_text = has_not_text.nil? ? nil : TextMatch.check!(has_not_text)
      @has = has.respond_to?(:chain) ? has.chain : has
      @has_not = has_not.respond_to?(:chain) ? has_not.chain : has_not
      @visible = visible
    end

    def describe
      parts = []
      parts << "hasText: #{TextMatch.literal(has_text)}" unless has_text.nil?
      parts << "hasNotText: #{TextMatch.literal(has_not_text)}" unless has_not_text.nil?
      parts << "has: #{has.describe}" unless has.nil?
      parts << "hasNot: #{has_not.describe}" unless has_not.nil?
      parts << "visible: #{visible}" unless visible.nil?
      "filter({ #{parts.join(', ')} })"
    end

    def wire
      o = {}
      o["hasText"] = TextMatch.wire(has_text, false) unless has_text.nil?
      o["hasNotText"] = TextMatch.wire(has_not_text, false) unless has_not_text.nil?
      o["has"] = has.wire unless has.nil?
      o["hasNot"] = has_not.wire unless has_not.nil?
      o["visible"] = visible unless visible.nil?
      o
    end
  end

  # One kind of query a step runs. `kind` is one of :role, :text,
  # :label, :css, :xpath, :attr, :and, :or, :frame, :self, :handle, :invalid.
  class Query
    attr_reader :kind, :o

    def initialize(kind, **o)
      @kind = kind
      @o = o
    end

    def [](k)
      @o[k]
    end

    # A string in Playwright's locator notation: single quotes, escaped.
    def self.quote(s)
      "'#{s.to_s.gsub("\\") { "\\\\" }.gsub("'") { "\\'" }}'"
    end

    def describe
      case kind
      when :role then "getByRole(#{Query.quote(o[:role])}#{o[:options].describe})"
      when :text then "getByText(#{TextMatch.literal(o[:text])}#{o[:exact] ? ', { exact: true }' : ''})"
      when :label then "getByLabel(#{TextMatch.literal(o[:text])}#{o[:exact] ? ', { exact: true }' : ''})"
      when :css then "locator(#{Query.quote(o[:selector])})"
      when :xpath then "locator(#{Query.quote("xpath=#{o[:xpath]}")})"
      when :attr
        if o[:method] == "locator"
          v = TextMatch.regex?(o[:value]) ? TextMatch.literal(o[:value]) : o[:value]
          "locator(#{Query.quote("#{o[:attr]}=#{v}")})"
        else
          ex = o[:exact] && o[:method] != "getByTestId" ? ", { exact: true }" : ""
          "#{o[:method]}(#{TextMatch.literal(o[:value])}#{ex})"
        end
      when :and then "#{o[:l].describe}.and(#{o[:r].describe})"
      when :or then "#{o[:l].describe}.or(#{o[:r].describe})"
      when :frame then "contentFrame()"
      when :self then ""
      when :invalid then o[:selector]
      when :handle then "ElementHandle"
      end
    end

    # The engine's wire form; an unparsable selector raises its message.
    def wire
      case kind
      when :role then { "k" => "role", "role" => o[:role], "o" => o[:options].wire }
      when :text
        { "k" => "text", "t" => TextMatch.wire(o[:text], o[:exact]), "light" => o[:light] || false, "legacy" => o[:legacy] || false }
      when :label then { "k" => "label", "t" => TextMatch.wire(o[:text], o[:exact]) }
      when :css then { "k" => "css", "sel" => o[:selector], "light" => o[:light] || false }
      when :xpath then { "k" => "xpath", "xp" => o[:xpath] }
      when :attr
        { "k" => "attr", "a" => o[:attr], "t" => TextMatch.wire(o[:value], o[:exact]),
          "testid" => o[:method] == "getByTestId" || o[:method] == "locator" }
      when :and then { "k" => "and", "l" => o[:l].wire_checked, "r" => o[:r].wire_checked }
      when :or then { "k" => "or", "l" => o[:l].wire_checked, "r" => o[:r].wire_checked }
      when :frame then { "k" => "frame" }
      when :self then { "k" => "self" }
      when :handle then { "k" => "handle", "id" => o[:id] }
      when :invalid then raise InvalidSelector, "Error: #{o[:message]}"
      end
    end

    # Raised by `wire` for a selector that did not parse.
    class InvalidSelector < StandardError; end
  end

  # One link of a chain: a query, its filters, and an optional index.
  class Step
    attr_accessor :query, :filters, :index, :capture

    def initialize(query, filters: [], index: nil, capture: false)
      @query = query
      @filters = filters
      @index = index
      @capture = capture
    end

    def dup_step
      Step.new(query, filters: filters.dup, index: index, capture: capture)
    end
  end

  # A locator's chain of steps.
  class Chain
    attr_reader :steps

    def initialize(steps = [])
      @steps = steps
    end

    def self.of(query)
      new([Step.new(query)])
    end

    # The chain in Playwright's notation, as messages print it:
    # `getByRole('button', { name: 'Go' }).first()`.
    def describe
      out = +""
      steps.each do |s|
        part = +s.query.describe
        s.filters.each { |f| part << "." << f.describe }
        case s.index
        when nil then nil
        when 0 then part << ".first()"
        when -1 then part << ".last()"
        else part << ".nth(#{s.index})"
        end
        if out.empty?
          out = part.sub(/\A\.+/, "")
        elsif part.start_with?(".")
          out << part
        else
          out << "." << part
        end
      end
      out
    end

    # The chain in the engine's wire form; an unparsable selector raises here.
    def wire_checked
      steps.each_with_index.map do |s, i|
        if s.capture && !s.index.nil?
          raise Query::InvalidSelector, "Error: Can't query n-th element in a request with the capture."
        end

        q = s.query.wire
        # A frame hop names its <iframe> locator in errors.
        q["d"] = Chain.new(steps[0...i]).describe if s.query.kind == :frame
        { "q" => q, "f" => s.filters.map(&:wire), "i" => s.index }
      end
    end

    # The wire form, for nested chains where an error surfaces later.
    def wire
      wire_checked
    rescue Query::InvalidSelector
      []
    end

    def then(step)
      Chain.new(steps.map(&:dup_step) + [step])
    end

    def then_all(more)
      Chain.new(steps.map(&:dup_step) + more.steps.map(&:dup_step))
    end

    # The same chain with the block applied to its last step (an index, a
    # filter), or a self step added when that step already has an index.
    def with_last
      s = steps.map(&:dup_step)
      s << Step.new(Query.new(:self)) if s.empty? || !s.last.index.nil?
      yield s.last
      Chain.new(s)
    end
  end
end
