# frozen_string_literal: true

require "base64"
require "fileutils"
require "json"
require "tmpdir"

module Testsurfer
  # Accessibility snapshots, rendered and matched by the daemon (`vs_aria`).
  module Aria
    module_function

    # One `vs_aria` call: the page, or the element `scope` finds (strict).
    # Returns { found:, matched:, text: }.
    def call(page, scope: nil, template: nil, timeout: 0)
      id = page.ensure_open
      req = Wire::Request.new("vs_aria").arg(id).flag_value("session", page.session_id).flag_value("timeout", timeout.to_i)
      if scope
        r = scope.request("refs", {})
        req.flag_value("locate", JSON.generate({ "steps" => r[:steps], "op" => "refs", "args" => {} }))
      end
      req.flag_value("expect", Base64.strict_encode64(template)) if template
      body = page.wire.call(req).body
      field = ->(k) { (l = body.find { |x| x.start_with?("#{k} ") }) && l[(k.length + 1)..] }
      text = field.("text")
      text = text ? Base64.decode64(text.strip).force_encoding(Encoding::UTF_8) : ""
      m = field.("match")
      { found: field.("found") == "1", matched: m.nil? ? nil : m == "1", text: text }
    end
  end

  class Page
    # The whole page's accessibility tree as template text (see `to_match_aria_snapshot`).
    def aria_snapshot(**)
      Aria.call(self)[:text]
    end
  end

  class Locator
    # The element's accessibility subtree as template text, ready to
    # paste into `to_match_aria_snapshot` and trim.
    def aria_snapshot(**)
      got = Aria.call(page, scope: self)
      raise TimeoutError, "locator.ariaSnapshot: #{inspect} not found" unless got[:found]

      got[:text]
    end

    # The most readable locator that finds the same single element: by
    # test id, then by role and name, then by text; this one otherwise.
    def normalize
      attr = page.test_id_attribute
      id = begin
        get_attribute(attr)
      rescue Error
        nil
      end
      if id
        l = page.get_by_test_id(id)
        return l if unique?(l)
      end
      role, name = begin
        [wait_one("locator.normalize", "role", {}, nil), wait_one("locator.normalize", "name", {}, nil)]
      rescue Error
        ["", ""]
      end
      if !role.to_s.empty? && !name.to_s.empty? && role != "text"
        l = page.get_by_role(role, name: name, exact: true)
        return l if unique?(l)
      end
      text = begin
        text_content.to_s.strip
      rescue Error
        ""
      end
      unless text.empty?
        l = page.get_by_text(text, exact: true)
        return l if unique?(l)
      end
      self
    end

    # Drop files and strings on the element as a native drag from another
    # application: files: (paths or { name:, mime_type:, buffer: }), data:
    # (MIME type => string).
    def drop(files: [], data: {})
      b = bounding_box || raise(TimeoutError, "locator.drop: #{inspect} is not rendered")
      x = b["x"] + b["width"] / 2.0
      y = b["y"] + b["height"] / 2.0
      dir = nil
      paths = InputFiles.list(files).map do |f|
        next f.to_s unless InputFiles.buffer?(f)

        h = f.transform_keys(&:to_sym)
        dir ||= Dir.mktmpdir("testsurfer-drop-")
        p = File.join(dir, h[:name].to_s)
        File.binwrite(p, h[:buffer].to_s)
        p
      end
      payload = { "files" => paths, "data" => data.map { |k, v| [k.to_s, v.to_s] } }
      id = page.ensure_open
      req = Wire::Request.new("vs_drop").arg(id).arg(Testsurfer.fmt_num(x)).arg(Testsurfer.fmt_num(y))
                         .arg(Base64.strict_encode64(JSON.generate(payload))).flag_value("session", page.session_id)
      begin
        got = page.wire.call(req)
      ensure
        FileUtils.rm_rf(dir) if dir
      end
      raise UsageError, "locator.drop: the page did not accept the drop" unless got.body.first == "accepted"

      nil
    end

    # A PNG of the element, scrolled into view first. With `path`, also written there.
    def screenshot(path: nil, timeout: nil)
      scroll_into_view_if_needed(timeout: timeout)
      b = bounding_box(timeout: timeout) || raise(TimeoutError, "locator.screenshot: #{inspect} is not rendered")
      page.screenshot(path: path, clip: b)
    end

    private

    def unique?(l)
      l.count == 1
    rescue Error
      false
    end
  end

  # A file the page saved (Playwright's Download). A headless web view
  # has nowhere to put it, so the daemon captures each one and reports it
  # on the stream; `path` fetches the bytes to disk on first use.
  class Download
    attr_reader :page, :url, :suggested_filename, :mime, :size, :failure

    def initialize(page:, id:, filename:, size:, mime:, url:, error:)
      @page = page
      @id = id
      @suggested_filename = filename
      @size = size
      @mime = mime
      @url = url
      @failure = error
      @saved = nil
      @lock = Mutex.new
    end

    def inspect
      "#<Testsurfer::Download #{suggested_filename.inspect}>"
    end

    # Where the file is on disk, fetching it on first call.
    def path
      @lock.synchronize do
        return @saved if @saved
        raise UsageError, "download.path: #{@failure}" if @failure

        dir = File.join(Dir.tmpdir, "testsurfer-dl-#{Process.pid}-#{@id}")
        FileUtils.mkdir_p(dir)
        name = @suggested_filename.to_s.empty? ? "download-#{@id}" : @suggested_filename
        dest = File.join(dir, name)
        id = page.ensure_open
        req = Wire::Request.new("vs_download").arg(id).flag_value("session", page.session_id)
                           .flag_value("id", @id).flag_value("dest", dest)
        body = page.wire.call(req).body
        l = body.find { |x| x.start_with?("path\t") }
        @saved = l ? l.delete_prefix("path\t") : dest
      end
    end

    # Copy the file to `to`.
    def save_as(to)
      from = path
      FileUtils.mkdir_p(File.dirname(to.to_s))
      FileUtils.cp(from, to.to_s)
      nil
    end

    # Remove the fetched file.
    def delete
      p = @lock.synchronize { @saved }
      FileUtils.rm_f(p) if p
      nil
    end
  end

  # A page's recorded video; its file is there once the page closes.
  class Video
    def initialize
      @slot = Slot.new
    end

    def finish(path)
      @slot.set(path)
    end

    # The video's path, once the page has closed and the file is written.
    def path(timeout: nil)
      ok, v = @slot.wait(timeout && timeout / 1000.0)
      raise TimeoutError, "video.path: the recording has not ended" unless ok
      raise UsageError, "video: the recording ended without a file" if v.nil?

      v
    end

    # Copy the video to `to`.
    def save_as(to)
      from = path
      FileUtils.mkdir_p(File.dirname(to.to_s))
      FileUtils.cp(from, to.to_s)
      nil
    end
  end

  # Ends what started it when disposed.
  class Disposable
    def initialize(&finish)
      @finish = finish
    end

    def dispose
      @finish.call
    end
  end

  class Page
    RECORD_FPS = "25"
    @video_seq = 0
    @video_lock = Mutex.new

    def self.next_video
      @video_lock.synchronize { @video_seq += 1 }
    end

    def record_start_on(id, width)
      req = Wire::Request.new("vs_record").arg("start").arg(id).flag_value("session", session_id)
                         .flag_value("fps", RECORD_FPS).flag_value("format", "webm")
      req.flag_value("width", width) if width
      wire.call(req)
    end

    # Start recording a page that just opened into the context's video directory.
    def begin_video(id, opts)
      start = @state_lock.synchronize do
        next false if @recorder

        @recorder = [opts[:dir], Video.new]
        true
      end
      record_start_on(id, opts[:width]) if start
    end

    # Stop recording; the file the daemon wrote.
    def record_stop(id)
      body = wire.call(Wire::Request.new("vs_record").arg("stop").arg(id).flag_value("session", session_id)).body
      l = body.find { |x| x.start_with?("path\t") }
      l&.delete_prefix("path\t")
    rescue Error
      nil
    end

    # Finish the video before the page's web view goes.
    def finish_video(id)
      rec = @state_lock.synchronize { @recorder }
      return if rec.nil?

      dir, video = rec
      recorded = record_stop(id)
      return video.finish(nil) if recorded.nil?

      FileUtils.mkdir_p(dir)
      ext = File.extname(recorded).delete_prefix(".")
      ext = "webm" if ext.empty?
      to = File.join(dir, "#{Process.pid}-#{Page.next_video}.#{ext}")
      begin
        File.rename(recorded, to)
      rescue SystemCallError
        FileUtils.cp(recorded, to)
      end
      video.finish(to)
    end

    # The page's video, when its context records them.
    def video
      @state_lock.synchronize { @recorder&.last }
    end

    # Screencast frames, video and annotations for this page.
    def screencast
      @screencast ||= Screencast.new(self)
    end
  end

  # A page's screencast (Playwright's `page.screencast`).
  class Screencast
    LAYER = <<~JS
      (() => {
        let l = document.getElementById('__ts_overlays');
        if (!l) {
          l = document.createElement('div');
          l.id = '__ts_overlays';
          l.style.cssText = 'position:fixed;inset:0;pointer-events:none;z-index:2147483647;';
          (document.body || document.documentElement).appendChild(l);
        }
        return l;
      })()
    JS

    def initialize(page)
      @page = page
      @running = false
      @path = nil
      @seq = 0
      @lock = Mutex.new
      @thread = nil
    end

    # Start sending frames to the block (each a { data:, timestamp: }
    # hash, about every 100 ms) and/or recording a video to `path`.
    # Returns a Disposable that stops it.
    def start(path: nil, width: nil, &on_frame)
      @lock.synchronize { @running = true }
      if path
        @lock.synchronize { @path = path.to_s }
        id = @page.ensure_open
        @page.record_start_on(id, width)
      end
      if on_frame
        # The first frame before start returns: on a busy machine a short
        # screencast could otherwise end before the loop's first capture.
        frame(on_frame)
        @thread = Thread.new do
          while @lock.synchronize { @running }
            frame(on_frame)
            sleep 0.1
          end
        end
      end
      Disposable.new { stop }
    end

    # Stop frames and the recording, copying the video to its path.
    def stop
      @lock.synchronize { @running = false }
      @thread&.join(2)
      to = @lock.synchronize { p = @path; @path = nil; p }
      if to
        id = @page.ensure_open
        recorded = @page.record_stop(id)
        if recorded
          FileUtils.mkdir_p(File.dirname(to))
          FileUtils.cp(recorded, to)
        end
      end
      nil
    end

    # A full-page title card for `duration` ms (2000 by default).
    def show_chapter(title, description: nil, duration: 2000)
      desc = description ? "<div style=\"font:400 18px system-ui;margin-top:8px\">#{Screencast.escape_html(description)}</div>" : ""
      html = "<div style=\"position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;" \
             "justify-content:center;background:rgba(0,0,0,.6);color:#fff;font:600 32px system-ui\">" \
             "#{Screencast.escape_html(title)}#{desc}</div>"
      overlay(html, duration, "inset:0;")
      sleep(duration / 1000.0)
      nil
    end

    # Show `html` over the page until disposed.
    def show_overlay(html)
      id = overlay(html, 0, "top:0;left:0;")
      Disposable.new do
        @page.evaluate("(id) => { const n = document.getElementById(id); if (n) n.remove(); return null; }", arg: id)
        nil
      end
    end

    def self.escape_html(s)
      s.to_s.gsub("&", "&amp;").gsub("<", "&lt;").gsub(">", "&gt;").gsub('"', "&quot;")
    end

    private

    def frame(on_frame)
      data = @page.screenshot
      on_frame.call({ data: data, timestamp: (Time.now.to_f * 1000).to_i })
    rescue Error
      nil
    end

    def overlay(html, duration, place)
      id = "__ts_overlay_#{@lock.synchronize { @seq += 1 }}"
      script = <<~JS
        ([id, html, duration, where]) => {
          const l = #{LAYER.strip};
          const d = document.createElement('div');
          d.id = id;
          d.style.cssText = 'position:absolute;' + where;
          d.innerHTML = html;
          l.appendChild(d);
          if (duration > 0) setTimeout(() => d.remove(), duration);
          return null;
        }
      JS
      @page.evaluate(script, arg: [id, html, duration.to_i, place])
      id
    end
  end

  # A context's tracing (Playwright's `context.tracing`), recorded by the
  # daemon (`vs_trace`): actions, screenshots after them, and the network.
  class Tracing
    def initialize(ctx)
      @ctx = ctx
    end

    # screenshots: a screenshot after each action; snapshots: the DOM
    # before and after each action, for the viewer to replay.
    def start(screenshots: false, snapshots: false, title: nil, name: nil, sources: nil) # rubocop:disable Lint/UnusedMethodArgument
      req = Wire::Request.new("vs_trace").arg("start")
      req.flag("screenshots") if screenshots
      req.flag("snapshots") if snapshots
      req.flag_value("title", title) if title
      call(req)
    end

    # Write the trace zip (open it with `npx playwright show-trace`) and stop.
    def stop(path: nil)
      call(Wire::Request.new("vs_trace").arg("stop").arg(path.to_s))
    end

    # Write the trace so far to `path` and go on with a new chunk.
    def stop_chunk(path: nil)
      call(Wire::Request.new("vs_trace").arg("chunk").arg(path.to_s))
    end

    # Nest the calls until `group_end` under `name`.
    def group(name, **)
      call(Wire::Request.new("vs_trace").arg("group").arg(name))
    end

    def group_end
      call(Wire::Request.new("vs_trace").arg("group-end"))
    end

    private

    def call(req)
      @ctx.wire.call(req.flag_value("session", @ctx.session_id))
      nil
    end
  end
end
