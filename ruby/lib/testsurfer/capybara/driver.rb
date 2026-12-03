# frozen_string_literal: true

require "capybara"
require "testsurfer"

module Testsurfer
  # A Capybara driver on testsurfer: Rails system tests and Capybara
  # specs drive the OS web view through vibesurfer.
  #
  #   require "testsurfer/capybara"
  #   Capybara.default_driver = :testsurfer      # or, in Rails:
  #   driven_by :testsurfer                      # ApplicationSystemTestCase
  module Capybara
    # A node whose element is gone (its document changed or it was removed).
    class StaleElementError < Testsurfer::Error
      def kind = :stale
    end

    # An action whose element did not become actionable in time; Capybara retries it.
    class NotInteractableError < Testsurfer::Error
      def kind = :not_interactable
    end

    # The window a call names is closed.
    class NoSuchWindowError < Testsurfer::Error
      def kind = :no_such_window
    end

    class Driver < ::Capybara::Driver::Base
      # A pending accept_modal or dismiss_modal.
      Expectation = Struct.new(:accept, :text, :with, :slot)

      attr_reader :app, :options

      # Options: launch options for the browser (base_url:, timeout:,
      # viewport: { width:, height: }, input_mode:, ...) and context:
      # (BrowserContext options, such as locale: or color_scheme:).
      def initialize(app, context: {}, **launch)
        super()
        @app = app
        @launch = { viewport: { width: 1280, height: 720 } }.merge(launch)
        @context_options = context
        @options = launch
        @browser = nil
        @context = nil
        @page = nil
        @frames = [] # handle ids of the iframes switched into, outermost first
        @handles = {}
        @handle_seq = 0
        @expectations = []
        @modal_lock = Monitor.new
      end

      def needs_server?
        true
      end

      def wait?
        true
      end

      def browser
        @browser ||= Testsurfer::Browser.launch(**@launch)
      end

      # The page Capybara is on.
      def page
        start unless @page
        raise NoSuchWindowError, "the current window is closed" if @page.closed?

        @page
      end

      def visit(url)
        @frames.clear
        page.goto(url)
        nil
      end

      # Reload (a POST is sent again) and wait for the new document.
      def refresh
        @frames.clear
        before = page.engine_call("E.doc")
        # WebKit reloads a POST result with a GET; send the POST again, as other browsers do.
        last = last_response&.request
        repost = last && last.method == "POST" && last.post_data_buffer
        if repost
          headers = last.headers.select { |k, _| k == "content-type" }
          page.route(last.url, times: 1) { |r| r.continue(method: "POST", post_data: repost, headers: r.request.headers.merge(headers)) }
        end
        page.evaluate("(setTimeout(function(){location.reload();},0), null)")
        deadline = Testsurfer.now + page.timeouts.navigation / 1000.0
        loop do
          begin
            break if page.engine_call("E.doc") != before && page.evaluate("document.readyState") == "complete"
          rescue Testsurfer::ContextDestroyedError
            nil
          end
          raise Testsurfer::TimeoutError, "refresh: the page did not load again" if Testsurfer.now >= deadline

          sleep 0.02
        end
        nil
      ensure
        page.unroute(last.url) if repost
      end

      def current_url
        page.evaluate("location.href")
      end

      # The top-level document's title.
      def title
        page.evaluate("document.title")
      end

      def frame_title
        frame_eval("document.title")
      end

      def frame_url
        frame_eval("location.href")
      end

      def html
        frame_eval("(function(){var d=document.doctype;return (d?'<!DOCTYPE '+d.name+'>':'')+document.documentElement.outerHTML;})()")
      end

      def go_back
        page.go_back
      end

      def go_forward
        page.go_forward
      end

      def find_xpath(query, **_options)
        find_in(nil, Query.new(:xpath, xpath: Driver.drop_empty_predicates(query)))
      end

      # Capybara writes `[]` for a Symbol text filter; Chrome's XPath takes
      # an empty predicate as true, WebKit's refuses it. Drop them outside strings.
      def self.drop_empty_predicates(xpath)
        out = +""
        quote = nil
        i = 0
        while i < xpath.length
          c = xpath[i]
          if quote
            quote = nil if c == quote
          elsif c == "'" || c == '"'
            quote = c
          elsif c == "[" && xpath[i + 1] == "]"
            i += 2
            next
          end
          out << c
          i += 1
        end
        out
      end

      def find_css(query, **_options)
        find_in(nil, Query.new(:css, selector: query, light: true))
      end

      # Run `script` as a function body with `args` as `arguments`.
      def execute_script(script, *args)
        run_script(script, args, returns: false)
        nil
      end

      # The value of the expression `script`, with `args` as `arguments`.
      def evaluate_script(script, *args)
        run_script("return #{script.strip.sub(/;+\z/, '')}", args, returns: true)
      end

      # Run `script` with a callback as its last argument; its value is what the callback gets.
      def evaluate_async_script(script, *args)
        wait_ms = (session_options.default_max_wait_time * 1000).to_i
        run_script(script, args, returns: true, async: wait_ms)
      end

      def save_screenshot(path, **options)
        page.screenshot(path: path.to_s, full_page: options[:full] || options[:full_page] || false)
      end

      # The headers of the last main-document response, when the context reports one.
      def response_headers
        Headers.new(last_response&.headers || {})
      end

      # Response headers by any case of their name.
      class Headers < Hash
        def initialize(h)
          super()
          h.each { |k, v| self[k.downcase] = v }
        end

        def [](k)
          super(k.to_s.downcase)
        end

        def fetch(k, *rest, &blk)
          super(k.to_s.downcase, *rest, &blk)
        end

        def key?(k)
          super(k.to_s.downcase)
        end
      end

      def status_code
        last_response&.status
      end

      # Keys to the focused element (see Node#send_keys for the key names).
      def send_keys(*keys)
        Keys.send_keys(page, keys)
      end

      def active_element
        nodes = wrap_result(frame_eval_raw("(function(){var a=document.activeElement;return a?#{WRAP}(a):null;})()"))
        nodes
      end

      def switch_to_frame(frame)
        case frame
        when :top then @frames.clear
        when :parent then @frames.pop
        else
          node = frame.is_a?(::Capybara::Node::Element) ? frame.base : frame
          node.check!
          @frames.push(node.handle)
        end
        nil
      end

      # --- windows ------------------------------------------------------

      def current_window_handle
        handle_of(page)
      end

      def window_handles
        start unless @page
        @context.pages.reject(&:closed?).map { |p| handle_of(p) }
      end

      def open_new_window(_kind = :tab)
        p = @context.new_page
        p.ensure_open
        watch_dialogs(p)
        handle_of(p)
      end

      def switch_to_window(handle)
        p = page_for(handle)
        raise NoSuchWindowError, "no window with handle #{handle}" unless p

        @page = p
        @frames.clear
        settle(p)
        nil
      end

      # A popup is reported as it opens, on its first blank document: wait
      # for the document it was opened with, so scripts run in that one.
      def settle(p)
        want_blank = p.url.start_with?("about:")
        deadline = Testsurfer.now + p.timeouts.navigation / 1000.0
        while Testsurfer.now < deadline
          begin
            href, state = p.evaluate("[location.href, document.readyState]")
            return if state == "complete" && (want_blank || !href.start_with?("about:"))
          rescue Testsurfer::Error
            return if p.closed?
          end
          sleep 0.02
        end
      end

      def close_window(handle)
        p = page_for(handle)
        raise NoSuchWindowError, "no window with handle #{handle}" unless p

        p.close
        nil
      end

      def window_size(handle)
        within_window(handle) { |p| p.evaluate("[window.outerWidth || window.innerWidth, window.outerHeight || window.innerHeight]") }
      end

      def resize_window_to(handle, width, height)
        within_window(handle) { |p| p.set_viewport_size(width: width, height: height) }
        nil
      end

      def maximize_window(handle)
        within_window(handle) do |p|
          w, h = p.evaluate("[screen.availWidth, screen.availHeight]")
          p.set_viewport_size(width: w, height: h)
        end
        nil
      end

      def fullscreen_window(handle)
        within_window(handle) do |p|
          w, h = p.evaluate("[screen.width, screen.height]")
          p.set_viewport_size(width: w, height: h)
        end
        nil
      end

      def no_such_window_error
        NoSuchWindowError
      end

      # --- modals -------------------------------------------------------

      def accept_modal(_type, **options, &blk)
        expect_modal(true, options, &blk)
      end

      def dismiss_modal(_type, **options, &blk)
        expect_modal(false, options, &blk)
      end

      def invalid_element_errors
        [StaleElementError, NotInteractableError, Testsurfer::ContextDestroyedError]
      end

      # A fresh context: no cookies, storage or windows from the test before.
      def reset!
        @frames.clear
        @handles.clear
        @modal_lock.synchronize { @expectations.clear }
        old = @context
        @context = nil
        @page = nil
        begin
          old&.close
        rescue Testsurfer::Error
          nil
        end
        nil
      end

      # Close the browser (Capybara calls this at exit).
      def quit
        reset!
        @browser&.close
        @browser = nil
      end

      # --- internals the nodes use --------------------------------------

      WRAP = "(function w(v,d){if(v&&typeof v==='object'){if(v.nodeType===1||v.nodeType===11)" \
             "return {__ts_el:E.adoptValue(v).id,doc:E.doc};if(d>32)return null;if(Array.isArray(v))" \
             "return v.map(function(x){return w(x,d+1);});if(Object.getPrototypeOf(v)===Object.prototype){var o={};" \
             "for(var k in v)o[k]=w(v[k],d+1);return o;}}return v;})"

      ADOPT_ALL = "(els) => { const E = window.__tse; return { doc: E.doc, ids: els.map((e) => E.adoptValue(e).id) }; }"

      # Nodes for the elements `query` finds in the current frame, or inside `node`.
      def find_in(node, query)
        steps = if node
                  node.check!
                  [Step.new(Query.new(:handle, id: node.handle))]
                else
                  frame_steps
                end
        chain = Chain.new(steps + [Step.new(query)])
        req = { steps: chain.wire_checked, op: "evalAll", args: { "arg" => nil }, many: true, first: false }
        r = page.locate(req, func: ADOPT_ALL)["v"] || {}
        (r["ids"] || []).map { |id| Node.new(self, [r["doc"], id]) }
      rescue Testsurfer::JavaScriptError => e
        raise ::Capybara::ElementNotFound, e.message if e.message.include?("is not a valid")

        raise
      end

      # The steps into the current frame.
      def frame_steps
        return [] if @frames.empty?

        [Step.new(Query.new(:handle, id: @frames.last)), Step.new(Query.new(:frame))]
      end

      # Turn `{__ts_el:, doc:}` in a script's result into nodes.
      def wrap_result(v)
        case v
        when Array then v.map { |x| wrap_result(x) }
        when Hash
          return Node.new(self, [v["doc"], v["__ts_el"]]) if v.key?("__ts_el")

          v.transform_values { |x| wrap_result(x) }
        else v
        end
      end

      # `args` for the page: nodes as their elements.
      def script_args(args)
        args.map do |a|
          case a
          when ::Capybara::Node::Element then script_args([a.base]).first
          when Node then { Serialize::RAW_KEY => { "$t" => "h", "v" => a.handle } }
          when Array then script_args(a)
          when Hash then a.transform_values { |x| script_args([x]).first }
          else a
          end
        end
      end

      # A value from the page in the current frame (`expr` is an expression).
      def frame_eval(expr)
        wrap_result(frame_eval_raw("#{WRAP}(#{expr},0)"))
      end

      def frame_eval_raw(expr)
        return page.engine_call(expr) if @frames.empty?

        page.engine_call("(function(){var w=E.h(#{@frames.last}).contentWindow;return w.eval(#{Serialize.js_string("(#{expr})")});})()")
      rescue Testsurfer::JavaScriptError => e
        raise unless e.message.include?("contentWindow")

        raise StaleElementError, "the frame is gone"
      end

      # The current frame's window, as a JavaScript expression.
      def frame_window
        @frames.empty? ? "window" : "E.h(#{@frames.last}).contentWindow"
      end

      def node_timeout
        [(session_options.default_max_wait_time * 1000).to_i, 1000].max
      end

      private

      def start
        @context = browser.new_context(**@context_options)
        # A headless view has no window frame: its outer size is its viewport.
        @context.add_init_script("for (const [o, i] of [['outerWidth', 'innerWidth'], ['outerHeight', 'innerHeight']]) " \
                                 "Object.defineProperty(window, o, { get() { return window[i]; }, configurable: true });")
        @page = @context.new_page
        @page.ensure_open
        watch_dialogs(@page)
        @context.on("page") { |p| watch_dialogs(p) }
      end

      def last_response
        id = page.page_id
        id && @context.hub.get_last_nav(id)
      end

      def handle_of(p)
        @handles[p] ||= "ts-window-#{@handle_seq += 1}"
      end

      def page_for(handle)
        start unless @page
        @context.pages.find { |p| handle_of(p) == handle && !p.closed? }
      end

      def within_window(handle)
        p = page_for(handle)
        raise NoSuchWindowError, "no window with handle #{handle}" unless p

        yield p
      end

      def run_script(script, args, returns:, async: nil)
        enc = JSON.generate(Serialize.encode(script_args(args)))
        fn = "new (#{frame_window}).Function(#{Serialize.js_string(script)})"
        body = if async
                 "new Promise(function(ok,fail){var a=E.des(#{enc});a.push(ok);" \
                   "setTimeout(function(){fail(new Error('timeout: the async script did not call back within #{async}ms'))},#{async});" \
                   "#{fn}.apply(null,a);}).then(function(v){return #{WRAP}(v,0);})"
               else
                 "(function(){var v=#{fn}.apply(null,E.des(#{enc}));" \
                   "return (v&&typeof v.then==='function')?v.then(function(x){return #{WRAP}(x,0);}):#{WRAP}(v,0);})()"
               end
        v = page.engine_call(body)
        returns ? wrap_result(v) : nil
      end

      # Answer the page's dialogs as the modal calls say, and keep its downloads in the save path.
      def watch_dialogs(p)
        p.on("dialog") { |d| on_dialog(d) }
        p.on("download") do |d|
          dir = session_options.save_path || Dir.pwd
          Testsurfer.spawn { d.save_as(File.join(dir, d.suggested_filename.to_s.empty? ? "download" : d.suggested_filename)) }
        end
      end

      # A dialog: answered by the innermost pending expectation whose text
      # it matches; with none pending, dismissed.
      def on_dialog(dialog)
        pick = nil
        failed = nil
        @modal_lock.synchronize do
          open = @expectations.reverse.reject { |e| e.slot.set? }
          pick = open.find { |e| e.text.nil? || dialog.message.match?(e.text) }
          failed = open.first if pick.nil?
        end
        if pick
          pick.accept ? dialog.accept(pick.with) : dialog.dismiss
          pick.slot.set(dialog.message)
        else
          dialog.dismiss
          failed&.slot&.fail(::Capybara::ModalNotFound.new(
                               "Unable to find modal dialog with #{failed.text.source} - found '#{dialog.message}' instead."
                             ))
        end
      end

      def expect_modal(accept, options)
        text = options[:text]
        text = Regexp.new(Regexp.escape(text.to_s)) unless text.nil? || text.is_a?(Regexp)
        e = Expectation.new(accept, text, options[:with], Slot.new)
        @modal_lock.synchronize { @expectations << e }
        begin
          yield if block_given?
          wait = options.fetch(:wait, session_options.default_max_wait_time) || 0
          ok, message = e.slot.wait(wait)
          raise ::Capybara::ModalNotFound, "Unable to find modal dialog#{" with #{options[:text]}" if options[:text]}" unless ok

          message
        ensure
          @modal_lock.synchronize { @expectations.delete(e) }
        end
      end
    end
  end
end
