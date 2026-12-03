# frozen_string_literal: true

require "fileutils"
require "zlib"

module Testsurfer
  # Enough PNG to compare screenshots: 8- and 16-bit gray, gray+alpha,
  # RGB, RGBA and palette images, non-interlaced, read as RGBA; written as RGBA.
  module PNG
    MAGIC = "\x89PNG\r\n\x1a\n".b
    Image = Struct.new(:width, :height, :rgba)

    module_function

    def decode(bytes)
      bytes = bytes.b
      raise UsageError, "snapshot: not a PNG" unless bytes.start_with?(MAGIC)

      pos = 8
      ihdr = nil
      palette = nil
      trns = nil
      idat = +"".b
      while pos + 8 <= bytes.bytesize
        len = bytes[pos, 4].unpack1("N")
        type = bytes[pos + 4, 4]
        data = bytes[pos + 8, len]
        pos += 12 + len
        case type
        when "IHDR" then ihdr = data.unpack("NNCCCCC")
        when "PLTE" then palette = data.bytes.each_slice(3).to_a
        when "tRNS" then trns = data.bytes
        when "IDAT" then idat << data
        when "IEND" then break
        end
      end
      raise UsageError, "snapshot: not a PNG: no header" if ihdr.nil?

      w, h, depth, color, _comp, _filter, interlace = ihdr
      raise UsageError, "snapshot: interlaced PNGs are not supported" unless interlace.zero?

      channels = { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4 }.fetch(color) { raise UsageError, "snapshot: PNG color type #{color}" }
      bits = depth * channels
      bpp = [(bits + 7) / 8, 1].max
      stride = (w * bits + 7) / 8
      raw = Zlib::Inflate.inflate(idat)
      prev = Array.new(stride, 0)
      rgba = String.new(capacity: w * h * 4, encoding: Encoding::BINARY)
      h.times do |y|
        off = y * (stride + 1)
        ftype = raw.getbyte(off)
        line = raw.byteslice(off + 1, stride).bytes
        unfilter(ftype, line, prev, bpp)
        prev = line
        rgba << row_rgba(line, w, depth, color, palette, trns)
      end
      Image.new(w, h, rgba)
    end

    def unfilter(ftype, line, prev, bpp)
      n = line.length
      case ftype
      when 0 then nil
      when 1 then (bpp...n).each { |i| line[i] = (line[i] + line[i - bpp]) & 0xff }
      when 2 then n.times { |i| line[i] = (line[i] + prev[i]) & 0xff }
      when 3
        n.times { |i| line[i] = (line[i] + (((i >= bpp ? line[i - bpp] : 0) + prev[i]) >> 1)) & 0xff }
      when 4
        n.times do |i|
          a = i >= bpp ? line[i - bpp] : 0
          b = prev[i]
          c = i >= bpp ? prev[i - bpp] : 0
          p = a + b - c
          pa = (p - a).abs
          pb = (p - b).abs
          pc = (p - c).abs
          pred = pa <= pb && pa <= pc ? a : (pb <= pc ? b : c)
          line[i] = (line[i] + pred) & 0xff
        end
      else raise UsageError, "snapshot: bad PNG filter #{ftype}"
      end
    end

    def row_rgba(line, w, depth, color, palette, trns)
      if depth == 8
        case color
        when 6 then return line.pack("C*")
        when 2 then return line.each_slice(3).flat_map { |r, g, b| [r, g, b, 255] }.pack("C*")
        when 0 then return line.flat_map { |g| [g, g, g, 255] }.pack("C*")
        when 4 then return line.each_slice(2).flat_map { |g, a| [g, g, g, a] }.pack("C*")
        end
      end
      if depth == 16
        hi = line.each_slice(2).map(&:first)
        return row_rgba(hi, w, 8, color, palette, trns)
      end
      # Sub-byte depths and palettes: one sample per pixel.
      samples = []
      line.each { |byte| (8 / depth).times { |k| samples << ((byte >> (8 - depth * (k + 1))) & ((1 << depth) - 1)) } }
      samples = samples.first(w)
      if color == 3
        samples.flat_map { |i| r, g, b = palette[i] || [0, 0, 0]; [r, g, b, trns && i < trns.length ? trns[i] : 255] }.pack("C*")
      else
        scale = 255 / ((1 << depth) - 1)
        samples.flat_map { |g| v = g * scale; [v, v, v, 255] }.pack("C*")
      end
    end

    def chunk(type, data)
      [data.bytesize].pack("N") + type + data + [Zlib.crc32(type + data)].pack("N")
    end

    def encode(img)
      raw = String.new(capacity: (img.width * 4 + 1) * img.height, encoding: Encoding::BINARY)
      img.height.times { |y| raw << "\x00".b << img.rgba.byteslice(y * img.width * 4, img.width * 4) }
      MAGIC + chunk("IHDR", [img.width, img.height, 8, 6, 0, 0, 0].pack("NNCCCCC")) +
        chunk("IDAT", Zlib::Deflate.deflate(raw)) + chunk("IEND", "".b)
    end
  end

  # Screenshot and snapshot assertions (Playwright's toHaveScreenshot
  # and toMatchSnapshot), compared as testsurfer for Node compares them:
  # a pixel counts as changed when one of its channels differs by more
  # than `threshold` (0 to 1, default 0.2), and the test fails when more
  # pixels changed than `max_diff_pixels` (or the `max_diff_pixel_ratio`
  # share) allows.
  #
  # Baselines live in `spec/snapshots/` (or TESTSURFER_SNAPSHOT_DIR),
  # named `<name>-<platform>.png`. A missing baseline is written and the
  # test fails, as in Playwright; TESTSURFER_UPDATE_SNAPSHOTS=1 rewrites
  # them all. A failed comparison leaves `<name>-actual.png` and
  # `<name>-diff.png` in TESTSURFER_OUTPUT_DIR (default `tmp/testsurfer-results`).
  module Snapshot
    SETTLE = 0.1

    module_function

    def platform
      case RbConfig::CONFIG["host_os"]
      when /darwin/ then "darwin"
      when /mswin|mingw|cygwin/ then "win32"
      when /linux/ then "linux"
      else RbConfig::CONFIG["host_os"]
      end
    end

    def safe(name)
      s = name.to_s.gsub(/[^A-Za-z0-9._-]/, "-").gsub(/\A-+|-+\z/, "")
      s.empty? ? "screenshot" : s[0, 100]
    end

    def snapshot_dir
      ENV["TESTSURFER_SNAPSHOT_DIR"] || File.join(Dir.pwd, "spec", "snapshots")
    end

    def output_dir
      ENV["TESTSURFER_OUTPUT_DIR"] || File.join(Dir.pwd, "tmp", "testsurfer-results")
    end

    # Where the baseline for `name` lives.
    def snapshot_path(name)
      ext = File.extname(name.to_s)
      stem = File.basename(name.to_s, ext)
      ext = ".png" if ext.empty?
      File.join(snapshot_dir, "#{safe(stem)}-#{platform}#{ext}")
    end

    def update_all?
      %w[1 all].include?(ENV["TESTSURFER_UPDATE_SNAPSHOTS"])
    end

    def write(path, bytes)
      FileUtils.mkdir_p(File.dirname(path))
      File.binwrite(path, bytes)
    end

    # Changed pixels between two same-size images, and the diff image:
    # red where pixels differ, the expected image faded elsewhere.
    def diff(expected, actual, threshold)
      limit = threshold * 255.0
      changed = 0
      a = expected.rgba.bytes
      b = actual.rgba.bytes
      out = String.new(capacity: a.length, encoding: Encoding::BINARY)
      (a.length / 4).times do |i|
        o = i * 4
        max = [(a[o] - b[o]).abs, (a[o + 1] - b[o + 1]).abs, (a[o + 2] - b[o + 2]).abs, (a[o + 3] - b[o + 3]).abs].max
        if max > limit
          changed += 1
          out << [255, 0, 0, 255].pack("C4")
        else
          gray = (a[o] + a[o + 1] + a[o + 2]) / 3.0
          f = (255.0 - (255.0 - gray) * 0.3).to_i
          out << [f, f, f, 255].pack("C4")
        end
      end
      [changed, PNG::Image.new(expected.width, expected.height, out)]
    end

    # [:match] | [:differs, changed, allowed, diff_image] | [:size, [ew, eh], [aw, ah]]
    def compare(expected, actual_png, o)
      actual = PNG.decode(actual_png)
      if [actual.width, actual.height] != [expected.width, expected.height]
        return [:size, [expected.width, expected.height], [actual.width, actual.height]]
      end

      total = expected.width * expected.height
      by_ratio = ((o[:max_diff_pixel_ratio] || 0.0) * total).floor
      allowed = [o[:max_diff_pixels] || 0, by_ratio].max
      changed, image = diff(expected, actual, o[:threshold] || 0.2)
      changed <= allowed ? [:match] : [:differs, changed, allowed, image]
    end

    def mismatch(what, baseline, name, actual_png, found)
      out = output_dir
      stem = File.basename(name.to_s, File.extname(name.to_s))
      actual_file = File.join(out, "#{safe(stem)}-actual.png")
      begin
        write(actual_file, actual_png)
      rescue SystemCallError
        nil
      end
      detail = case found[0]
               when :differs
                 diff_file = File.join(out, "#{safe(stem)}-diff.png")
                 begin
                   write(diff_file, PNG.encode(found[3]))
                 rescue SystemCallError
                   nil
                 end
                 "#{found[1]} pixels differ (allowed #{found[2]}); diff: #{diff_file}"
               when :size
                 "expected an image #{found[1][0]}px by #{found[1][1]}px, received #{found[2][0]}px by #{found[2][1]}px"
               else ""
               end
      AssertionError.new("#{what}: #{stem} does not match #{baseline}: #{detail}; actual: #{actual_file}")
    end

    # A missing baseline (or one being updated): write `bytes`. Raises
    # the error that fails the test, unless updating.
    def record_baseline(what, path, bytes)
      write(path, bytes)
      return nil if update_all?

      raise AssertionError, "#{what}: no baseline; wrote #{path}. Check it in and run again."
    end

    # `toMatchSnapshot` for bytes: a PNG compares as an image, anything
    # else byte for byte. A missing baseline is written and fails.
    def match_snapshot(value, name, **options)
      value = value.b
      path = snapshot_path(name)
      return record_baseline("toMatchSnapshot", path, value) if update_all? || !File.exist?(path)

      want = File.binread(path)
      if value.start_with?(PNG::MAGIC[0, 4]) && want.start_with?(PNG::MAGIC[0, 4])
        found = compare(PNG.decode(want), value, options)
        raise mismatch("toMatchSnapshot", path, name, value, found) unless found[0] == :match

        return nil
      end
      raise AssertionError, "toMatchSnapshot: #{path} differs from the received value." unless value == want

      nil
    end

    # `toHaveScreenshot`: capture until it matches the baseline or `budget`
    # (ms) runs out. A missing baseline is taken once two captures in a
    # row are identical (animations settled), written, and fails the test.
    def assert_screenshot(target, name, options, budget, &capture)
      path = snapshot_path(name)
      deadline = Testsurfer.now + budget / 1000.0
      if update_all? || !File.exist?(path)
        prev = capture.call
        while Testsurfer.now < deadline
          sleep SETTLE
          nxt = capture.call
          break if nxt == prev

          prev = nxt
        end
        return record_baseline("#{target} toHaveScreenshot", path, prev)
      end
      expected = PNG.decode(File.binread(path))
      loop do
        shot = capture.call
        found = compare(expected, shot, options)
        return nil if found[0] == :match
        raise mismatch("#{target} toHaveScreenshot", path, name, shot, found) if Testsurfer.now >= deadline

        sleep SETTLE
      end
    end
  end

  # `toMatchSnapshot` for bytes; see Snapshot.
  def self.match_snapshot(value, name, **options)
    Snapshot.match_snapshot(value, name, **options)
  end
end
