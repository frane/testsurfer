# frozen_string_literal: true

module Testsurfer
  # The keyboard of a page. Keys go to the focused element.
  class Keyboard
    def initialize(page)
      @page = page
    end

    # Press a key or chord on the focused element: `Enter`, `Shift+Tab`, `ControlOrMeta+a`.
    def press(key, delay: nil) # rubocop:disable Lint/UnusedMethodArgument
      @page.engine_call("E.key(#{Serialize.js_string(key)})")
      nil
    end

    def down(key)
      @page.engine_call("E.key(#{Serialize.js_string(key)},'down')")
      nil
    end

    def up(key)
      @page.engine_call("E.key(#{Serialize.js_string(key)},'up')")
      nil
    end

    # Type `text` with trusted per-character key events.
    def type(text, delay: nil) # rubocop:disable Lint/UnusedMethodArgument
      @page.type_trusted(text.to_s)
    end
    alias type_text type

    # Insert `text` as an input event, without key events.
    def insert_text(text)
      @page.engine_call("E.insertText(#{Serialize.js_string(text)})")
      nil
    end
  end

  # The mouse of a page. Coordinates are CSS pixels in the viewport.
  # Pointer input is native and trusted (vibesurfer's cursor primitives).
  class Mouse
    def initialize(page)
      @page = page
    end

    # Move the pointer. While a button is down, the move is part of the
    # drag `up` makes; `steps` has no effect (vibesurfer draws a path).
    def move(x, y, steps: nil) # rubocop:disable Lint/UnusedMethodArgument
      @page.update_pointer { |p| p[:at] = [x.to_f, y.to_f] }
      return nil if @page.pointer[:pressed_at]

      @page.mouse_move(x.to_f, y.to_f)
    end
    alias move_to move

    # Click at (x, y). button: "left" | "right" | "middle", click_count:.
    def click(x, y, button: "left", click_count: 1, delay: nil) # rubocop:disable Lint/UnusedMethodArgument
      @page.update_pointer { |p| p[:at] = [x.to_f, y.to_f] }
      @page.click_at(x.to_f, y.to_f, button.to_s, click_count)
    end

    def dblclick(x, y, button: "left")
      click(x, y, button: button, click_count: 2)
    end

    # Press the button where the pointer is.
    def down(button: "left", click_count: 1) # rubocop:disable Lint/UnusedMethodArgument
      @page.update_pointer { |p| p[:pressed_at] = p[:at] }
      nil
    end

    # Release it: a click where it was pressed, or a drag to where the pointer is now.
    def up(button: "left", click_count: 1) # rubocop:disable Lint/UnusedMethodArgument
      s = @page.pointer
      @page.update_pointer { |p| p[:pressed_at] = nil }
      from = s[:pressed_at]
      return nil if from.nil?

      if from == s[:at]
        @page.click_at(s[:at][0], s[:at][1], "left", 1)
      else
        @page.mouse_drag(from, s[:at])
      end
    end

    # Scroll by (delta_x, delta_y) where the pointer is, with native wheel input.
    def wheel(delta_x, delta_y)
      x, y = @page.pointer[:at]
      id = @page.ensure_open
      req =Wire::Request.new("vs_wheel").arg(id).arg(Testsurfer.fmt_num(x)).arg(Testsurfer.fmt_num(y))
                         .arg(Testsurfer.fmt_num(delta_x.to_f)).arg(Testsurfer.fmt_num(delta_y.to_f))
                         .flag("css").flag_value("session", @page.session_id).flag_value("mode", @page.input_mode)
      @page.wire.call(req)
      # Let the page see the scroll before the next call reads it.
      begin
        @page.evaluate("() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(() => done(0))))")
      rescue Error
        nil
      end
      nil
    end
  end

  class Page
    # The page's keyboard.
    def keyboard
      Keyboard.new(self)
    end

    # The page's mouse.
    def mouse
      Mouse.new(self)
    end

    # Move the pointer to (x, y) in CSS pixels with trusted input.
    def mouse_move(x, y)
      id = ensure_open
      req = Wire::Request.new("vs_move_to").arg(id).arg(Testsurfer.fmt_coord(x)).arg(Testsurfer.fmt_coord(y))
                         .flag("css").flag_value("session", session_id).flag_value("mode", input_mode)
      wire.call(req)
      nil
    end

    # Press at `from`, move along a path, release at `to`.
    def mouse_drag(from, to)
      id = ensure_open
      t = token
      req = Wire::Request.new("vs_drag").arg(id)
                         .arg(Testsurfer.fmt_coord(from[0])).arg(Testsurfer.fmt_coord(from[1]))
                         .arg(Testsurfer.fmt_coord(to[0])).arg(Testsurfer.fmt_coord(to[1]))
                         .flag("css").flag_value("session", session_id)
                         .flag_value("token", t.empty? ? "0" : t).flag_value("mode", input_mode)
      resp = wire.call(req)
      set_token(resp.token)
      nil
    end

    # Type `text` into the focused element with trusted key events.
    def type_trusted(text)
      id = ensure_open
      req = Wire::Request.new("vs_type").arg(id).arg(text).flag_value("session", session_id).flag_value("mode", input_mode)
      wire.call(req)
      nil
    end

    # A trusted native click at (x, y) in CSS pixels.
    def click_at(x, y, button = "left", count = 1)
      id = ensure_open
      t = token
      req = Wire::Request.new("vs_click_at").arg(id).arg(Testsurfer.fmt_coord(x)).arg(Testsurfer.fmt_coord(y))
                         .flag("css").flag_value("session", session_id)
                         .flag_value("token", t.empty? ? "0" : t).flag_value("mode", input_mode)
      req.flag_value("button", button) if %w[right middle].include?(button.to_s)
      req.flag_value("count", [count, 3].min) if count > 1
      resp = wire.call(req)
      set_token(resp.token)
      nil
    end
  end
end
