# frozen_string_literal: true

require "capybara"
require "date"
require "json"

module Testsurfer
  module Capybara
    # Capybara's key names as the page's key names.
    module Keys
      NAMES = {
        cancel: "Cancel", help: "Help", backspace: "Backspace", tab: "Tab", clear: "Clear", return: "Enter",
        enter: "Enter", shift: "Shift", control: "Control", ctrl: "Control", alt: "Alt", pause: "Pause",
        escape: "Escape", space: " ", page_up: "PageUp", page_down: "PageDown", end: "End", home: "Home",
        left: "ArrowLeft", up: "ArrowUp", right: "ArrowRight", down: "ArrowDown", insert: "Insert",
        delete: "Delete", semicolon: ";", equals: "=", numpad0: "0", numpad1: "1", numpad2: "2", numpad3: "3",
        numpad4: "4", numpad5: "5", numpad6: "6", numpad7: "7", numpad8: "8", numpad9: "9", multiply: "*",
        add: "+", separator: ",", subtract: "-", decimal: ".", divide: "/", f1: "F1", f2: "F2", f3: "F3",
        f4: "F4", f5: "F5", f6: "F6", f7: "F7", f8: "F8", f9: "F9", f10: "F10", f11: "F11", f12: "F12",
        meta: "Meta", command: "Meta", left_shift: "Shift", left_control: "Control", left_alt: "Alt"
      }.freeze
      MODIFIERS = %w[Shift Control Alt Meta].freeze

      module_function

      def name(k)
        NAMES.fetch(k.to_sym) { raise ArgumentError, "unknown key #{k.inspect}" }
      end

      # Press `keys` on the focused element: strings are typed, symbols
      # pressed, and an array holds its leading modifiers for the rest.
      def send_keys(page, keys, held = [])
        keys.each do |k|
          case k
          when String
            if held.empty?
              page.type_trusted(k)
            else
              k.each_char { |c| page.keyboard.press((held + [c]).join("+")) }
            end
          when Symbol
            n = name(k)
            if MODIFIERS.include?(n) && held.empty?
              # A lone modifier stays down for the keys after it, as WebDriver does.
              held = held + [n]
            else
              page.keyboard.press((held + [n]).join("+"))
            end
          when Array
            mods = k.take_while { |x| x.is_a?(Symbol) && MODIFIERS.include?(name(x)) }.map { |x| name(x) }
            send_keys(page, k.drop(mods.length), held + mods)
          else raise ArgumentError, "unknown key #{k.inspect}"
          end
        end
        nil
      end
    end

    # One element Capybara found: a handle the page holds, valid while its document lives.
    class Node < ::Capybara::Driver::Node
      CAPYBARA_DIR = File.dirname($LOADED_FEATURES.find { |f| f.end_with?("/capybara.rb") } || "")
      IS_DISPLAYED = File.read(File.join(CAPYBARA_DIR, "capybara", "selenium", "atoms", "isDisplayed.min.js")).strip
      GET_ATTRIBUTE = File.read(File.join(CAPYBARA_DIR, "capybara", "selenium", "atoms", "getAttribute.min.js")).strip

      def doc
        native[0]
      end

      def handle
        native[1]
      end

      def page
        driver.page
      end

      # Raise StaleElementError when the element is gone.
      def check!
        call("() => true")
        nil
      end

      # `fn(el, ...args)` in the page; its value, with elements as nodes.
      def call(fn, *args)
        enc = JSON.generate(Serialize.encode(driver.script_args(args)))
        r = page.engine_call("(function(){if(E.doc!==#{JSON.generate(doc)})return {stale:1};var el=E.h(#{handle});" \
                             "if(!el||!el.isConnected)return {stale:1};var v=(#{fn}).apply(null,[el].concat(E.des(#{enc})));" \
                             "return (v&&typeof v.then==='function')?v.then(function(x){return {v:#{Driver::WRAP}(x,0)};}):{v:#{Driver::WRAP}(v,0)};})()")
        raise StaleElementError, "The element is no longer attached to the DOM" if r.nil? || r["stale"]

        driver.wrap_result(r["v"])
      rescue Testsurfer::ContextDestroyedError
        raise StaleElementError, "The element's document is gone"
      end

      # The element as a locator, for actions with actionability waits.
      def locator
        check!
        Locator.new(page, Chain.new([Step.new(Query.new(:handle, id: handle))]))
      end

      def all_text
        t = call("(el) => el.textContent") || ""
        t.gsub(/[​‎‏]/, "").gsub(/[ \n\f\t\v  ]+/, " ")
         .gsub(/\A[[:space:]&&[^ ]]+/, "").gsub(/[[:space:]&&[^ ]]+\z/, "").tr(" ", " ")
      end

      VISIBLE_TEXT = <<~JS
        (el) => {
          const shown = (#{IS_DISPLAYED});
          if (el.nodeType === 11) {
            // A shadow root has no innerText: the text of its shown children, on one line.
            return Array.from(el.childNodes).map((c) => c.nodeType === 3 ? c.data : (c.nodeType === 1 && shown(c) ? c.textContent : ''))
              .join('').replace(/[ \\t\\n\\r\\f]+/g, ' ').trim();
          }
          if (!shown(el)) return '';
          const t = el.innerText;
          return t == null ? '' : String(t);
        }
      JS

      # Whitespace WebDriver's visible text drops: all of it but the no-break space.
      SPACE = /[[:space:]​&&[^ \n]]+/

      # The element's text as WebDriver shows it: lines trimmed, spaces
      # collapsed, no-break spaces kept as spaces.
      def visible_text
        t = call(VISIBLE_TEXT).to_s
        lines = t.split("\n").map { |l| l.gsub(SPACE, " ").gsub(/\A[[:space:]&&[^ ]]+|[[:space:]&&[^ ]]+\z/, "") }
        lines.reject(&:empty?).join("\n").tr(" ", " ")
      end

      def [](name)
        call("(el, n) => (#{GET_ATTRIBUTE})(el, n)", name.to_s)
      end

      def value
        call(<<~JS)
          (el) => {
            if (el.tagName === 'SELECT' && el.multiple)
              return Array.from(el.querySelectorAll('option')).filter((o) => o.selected).map((o) => o.value || o.text);
            return el.value === undefined ? null : el.value;
          }
        JS
      end

      def style(styles)
        call("(el, s) => { const c = getComputedStyle(el); const o = {}; for (const k of s) o[k] = c.getPropertyValue(k) || c[k]; return o; }",
             styles.map(&:to_s))
      end

      def set(value, **options)
        if value.is_a?(Array) && !multiple?
          raise ArgumentError, "Value cannot be an Array when 'multiple' attribute is not present. Not a #{value.class}"
        end

        tag, type = call("(el) => [el.tagName.toLowerCase(), (el.type || '').toLowerCase()]")
        case tag
        when "input"
          case type
          when "radio" then click
          when "checkbox" then click if value ^ checked?
          when "file" then set_files(value)
          when "date" then set_date(value, options)
          when "time" then set_time(value, options)
          when "datetime-local" then set_datetime_local(value, options)
          when "color", "range" then update_value_js(value)
          else set_text(value, **options)
          end
        when "textarea" then set_text(value, **options)
        else set_content_editable(value)
        end
      end

      # Choose an option, as a user picking it from the list does: input and change on its select.
      def select_option
        return if disabled?

        call(<<~JS)
          (el) => {
            if (el.selected) return;
            const s = el.closest('select');
            el.selected = true;
            if (s) {
              s.dispatchEvent(new Event('input', { bubbles: true, composed: true }));
              s.dispatchEvent(new Event('change', { bubbles: true }));
            }
          }
        JS
      end

      def unselect_option
        unless call("(el) => { const s = el.closest('select'); return !!(s && s.multiple); }")
          raise ::Capybara::UnselectNotAllowed, "Cannot unselect option from single select box."
        end

        call(<<~JS)
          (el) => {
            if (!el.selected) return;
            const s = el.closest('select');
            el.selected = false;
            s.dispatchEvent(new Event('input', { bubbles: true, composed: true }));
            s.dispatchEvent(new Event('change', { bubbles: true }));
          }
        JS
      end

      def click(keys = [], **options)
        act { locator.click(**click_options(keys, options)) }
        nil
      end

      def right_click(keys = [], **options)
        act { locator.click(**click_options(keys, options), button: "right") }
        nil
      end

      def double_click(keys = [], **options)
        act { locator.click(**click_options(keys, options), click_count: 2) }
        nil
      end

      def send_keys(*args)
        focused = call("(el) => { const r = el.getRootNode(); return (r.activeElement || document.activeElement) === el; }")
        act { locator.focus(timeout: driver.node_timeout) } unless focused
        Keys.send_keys(page, args)
      end

      def hover
        act { locator.hover(timeout: driver.node_timeout) }
        nil
      end

      def drag_to(element, **_options)
        target = element.is_a?(::Capybara::Node::Element) ? element.base : element
        # A native drag is one gesture, so both ends must be in view at
        # once: scroll to show them both, and when they lie further apart
        # than the viewport is tall, make it taller for the drag.
        span = call(<<~JS, target)
          (el, other) => {
            const w = el.ownerDocument.defaultView;
            const a = el.getBoundingClientRect(), b = other.getBoundingClientRect();
            const top = Math.min(a.top, b.top) + w.scrollY, bottom = Math.max(a.bottom, b.bottom) + w.scrollY;
            const left = Math.min(a.left, b.left) + w.scrollX;
            const need = bottom - top + 40;
            w.scrollTo(Math.max(0, left - 20), Math.max(0, top - Math.max(20, (w.innerHeight - need) / 2)));
            return [need, w.innerHeight, w === window.top];
          }
        JS
        old = page.viewport_size
        grow = span[2] && old && span[0] > span[1]
        page.set_viewport_size(width: old[:width], height: [span[0].ceil, 4000].min) if grow
        begin
          call("(el, other) => { const r = el.getBoundingClientRect(); const w = el.ownerDocument.defaultView; " \
               "const t = Math.min(r.top, other.getBoundingClientRect().top); if (t < 0 || t > w.innerHeight) w.scrollBy(0, t - 20); }", target)
          act { locator.drag_to(target.locator) }
        ensure
          page.set_viewport_size(width: old[:width], height: old[:height]) if grow
        end
        nil
      end

      # Drop files (paths) or strings (or { mime => string } hashes) on the element.
      def drop(*args)
        files = []
        data = {}
        args.each do |a|
          case a
          when String, Pathname then File.exist?(a.to_s) ? files << a.to_s : data["text/plain"] = a
          when Hash then a.each { |k, v| data[k.to_s] = v.to_s }
          end
        end
        locator.drop(files: files, data: data)
      end

      def scroll_by(x, y)
        call("(el, x, y) => { el.scrollBy(x, y); }", x, y)
        self
      end

      def scroll_to(element, alignment, position = nil)
        if element.is_a?(::Capybara::Node::Element) || element.is_a?(Node)
          other = element.is_a?(Node) ? element : element.base
          call(SCROLL_ELEMENT, other, alignment.to_s)
        elsif position
          call("(el, x, y) => { el.scrollTo(x, y); }", position[0], position[1])
        else
          call("(el, a) => { el.scrollTo(0, a === 'top' ? 0 : a === 'bottom' ? el.scrollHeight : (el.scrollHeight - el.clientHeight) / 2); }",
               alignment.to_s)
        end
        self
      end

      SCROLL_ELEMENT = <<~JS
        (el, target, align) => {
          const block = { top: 'start', bottom: 'end', center: 'center' }[align] || 'start';
          target.scrollIntoView({ behavior: 'instant', block, inline: 'nearest' });
        }
      JS

      def tag_name
        @tag_name ||= call("(el) => el.nodeType === 11 ? 'ShadowRoot' : el.tagName.toLowerCase()")
      end

      def visible?
        call("(el) => (#{IS_DISPLAYED})(el)") ? true : false
      end

      def obscured?(x: nil, y: nil)
        call(<<~JS, x, y)
          (el, x, y) => {
            let r = el.getBoundingClientRect();
            if (x == null) x = r.width / 2;
            if (y == null) y = r.height / 2;
            let px = r.left + x, py = r.top + y;
            let doc = el.ownerDocument, win = doc.defaultView;
            for (;;) {
              if (px < 0 || py < 0 || px >= win.innerWidth || py >= win.innerHeight) return true;
              const hit = doc.elementFromPoint(px, py);
              if (!hit || !(el === hit || el.contains(hit))) return true;
              const fe = win.frameElement;
              if (!fe) return false;
              const fr = fe.getBoundingClientRect();
              px += fr.left + fe.clientLeft;
              py += fr.top + fe.clientTop;
              el = fe;
              doc = fe.ownerDocument;
              win = doc.defaultView;
            }
          }
        JS
      end

      def checked?
        call("(el) => !!el.checked")
      end

      def selected?
        call("(el) => !!(el.selected || el.checked)")
      end

      def disabled?
        call(<<~JS)
          (el) => {
            const fieldset = (n) => {
              for (let f = n.closest('fieldset'); f; f = f.parentElement && f.parentElement.closest('fieldset')) {
                if (f.disabled) {
                  const legend = f.querySelector(':scope > legend');
                  if (!(legend && legend.contains(n))) return true;
                }
              }
              return false;
            };
            if (el.tagName === 'OPTION') {
              const s = el.closest('select');
              return el.disabled || !!(el.closest('optgroup') && el.closest('optgroup').disabled) || !!(s && (s.disabled || fieldset(s)));
            }
            if (el.tagName === 'OPTGROUP') return el.disabled || !!(el.closest('select') && el.closest('select').disabled);
            if (/^(BUTTON|INPUT|SELECT|TEXTAREA|FIELDSET)$/.test(el.tagName)) return !!el.disabled || fieldset(el);
            return false;
          }
        JS
      end

      def readonly?
        call("(el) => !!el.readOnly")
      end

      def multiple?
        call("(el) => !!el.multiple")
      end

      def content_editable?
        call("(el) => !!el.isContentEditable")
      end

      Rect = Struct.new(:x, :y, :width, :height)

      def rect
        r = call("(el) => { const b = el.getBoundingClientRect(); return [b.x, b.y, b.width, b.height]; }")
        Rect.new(*r)
      end

      def path
        call(<<~JS)
          (el) => {
            if (el.getRootNode && el.getRootNode() instanceof ShadowRoot) return "(: Shadow DOM element - no XPath :)";
            const xml = el.ownerDocument;
            let xpath = '';
            while (el !== xml.documentElement) {
              let pos = 0;
              for (let s = el; s; s = s.previousSibling) if (s.nodeType === 1 && s.nodeName === el.nodeName) pos += 1;
              if (el.namespaceURI != xml.documentElement.namespaceURI) {
                xpath = "*[local-name()='" + el.nodeName + "' and namespace-uri()='" + (el.namespaceURI === null ? '' : el.namespaceURI) + "'][" + pos + ']' + '/' + xpath;
              } else {
                xpath = el.nodeName.toUpperCase() + '[' + pos + ']/' + xpath;
              }
              el = el.parentNode;
            }
            xpath = '/' + xml.documentElement.nodeName.toUpperCase() + '/' + xpath;
            return xpath.replace(/\\/$/, '');
          }
        JS
      end

      def trigger(event)
        call("(el, t) => { el.dispatchEvent(new Event(t, { bubbles: true, cancelable: true })); }", event.to_s)
      end

      def shadow_root
        root = call("(el) => el.shadowRoot")
        root.is_a?(Node) ? root : nil
      end

      def shadow_root?
        call("(el) => el.nodeType === 11")
      end

      def find_xpath(query, **_options)
        driver.find_in(self, Query.new(:xpath, xpath: Driver.drop_empty_predicates(query)))
      end

      def find_css(query, **_options)
        driver.find_in(self, Query.new(:css, selector: query, light: true))
      end

      def ==(other)
        return false unless other.is_a?(Node)
        return true if other.native == native

        other.doc == doc && call("(el, o) => el === o", other)
      rescue StaleElementError
        false
      end

      def inspect
        %(#<#{self.class} tag="#{tag_name}" path="#{path}">)
      rescue StandardError
        %(#<#{self.class} handle=#{handle}>)
      end

      private

      # An action: a timeout while waiting for actionability is a retryable error to Capybara.
      def act
        yield
      rescue Testsurfer::TimeoutError => e
        raise NotInteractableError, e.message
      end

      MODIFIER_NAMES = { shift: "Shift", control: "Control", ctrl: "Control", alt: "Alt", meta: "Meta", command: "Meta" }.freeze

      def click_options(keys, options)
        o = { timeout: driver.node_timeout }
        o[:modifiers] = keys.map { |k| MODIFIER_NAMES.fetch(k.to_sym) { raise ArgumentError, "unknown modifier #{k}" } } unless keys.empty?
        x = options[:x]
        y = options[:y]
        if x && y
          if (options[:offset] || (session_w3c? ? :center : :top_left)) == :center
            r = rect
            x += r.width / 2.0
            y += r.height / 2.0
          end
          o[:position] = { x: x, y: y }
          # A point may lie outside the element, on whatever is there, as WebDriver's actions allow.
          o[:force] = true
        end
        o
      end

      def session_w3c?
        driver.session_options.w3c_click_offset
      end

      def set_files(value)
        paths = value.to_s.empty? ? [] : Array(value).map { |p| File.expand_path(p.to_s) }
        act { locator.set_input_files(paths, timeout: driver.node_timeout) }
      end

      def set_text(value, clear: nil, rapid: nil, **_unused) # rubocop:disable Lint/UnusedMethodArgument
        value = value.to_s
        return if readonly?

        if value.empty? && clear.nil?
          act { locator.fill("", timeout: driver.node_timeout) }
        elsif clear == :backspace
          backspaces = [:backspace] * self.value.to_s.length
          send_keys(:end, *backspaces, value)
        elsif clear.is_a?(Array)
          send_keys(*clear, value)
        else
          act { locator.focus(timeout: driver.node_timeout) }
          unless clear == :none
            call("(el) => { try { el.select(); } catch (e) {} if (el.selectionStart !== el.selectionEnd || !el.value) return; " \
                 "el.value = ''; }")
          end
          type_text(value.gsub("\r\n", "\n"), rapid)
        end
      end

      # Type `value`; a long one (or with `rapid: true`) is inserted but
      # for its last character, which is typed, as Capybara's Selenium
      # driver inserts the middle of a long text.
      def type_text(value, rapid)
        unless value.length >= 2 && (rapid == true || (value.length > 30 && rapid != false))
          page.type_trusted(value)
          return
        end
        # One native typing call costs about as much for one key as for
        # many, so the text goes in first and the last key is typed.
        call(<<~JS, value[0...-1])
          (el, t) => {
            if (typeof el.setRangeText === 'function') {
              el.setRangeText(t, el.selectionStart, el.selectionEnd, 'end');
            } else {
              el.value += t;
            }
            el.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: t }));
          }
        JS
        page.type_trusted(value[-1])
      end

      def update_value_js(value)
        call(<<~JS, value.to_s)
          (el, v) => {
            if (el.readOnly) return;
            if (document.activeElement !== el) el.focus();
            if (el.value != v) {
              el.value = v;
              el.dispatchEvent(new InputEvent('input'));
              el.dispatchEvent(new Event('change', { bubbles: true }));
            }
          }
        JS
      end

      def set_date(value, options)
        return set_text(value, **options) unless value.respond_to?(:to_date) && !value.is_a?(String)

        update_value_js(value.to_date.iso8601)
      end

      def set_time(value, options)
        return set_text(value, **options) unless value.respond_to?(:to_time) && !value.is_a?(String)

        update_value_js(value.to_time.strftime("%H:%M"))
      end

      def set_datetime_local(value, options)
        return set_text(value, **options) unless value.respond_to?(:to_time) && !value.is_a?(String)

        update_value_js(value.to_time.strftime("%Y-%m-%dT%H:%M"))
      end

      def set_content_editable(value)
        click
        editable = call(<<~JS)
          (el) => {
            if (!el.isContentEditable) return false;
            const range = document.createRange();
            const sel = window.getSelection();
            el.focus();
            range.selectNodeContents(el);
            sel.removeAllRanges();
            sel.addRange(range);
            return true;
          }
        JS
        page.type_trusted(value.to_s) if editable
      end
    end
  end
end
