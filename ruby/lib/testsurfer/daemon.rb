# frozen_string_literal: true

require "digest"
require "fileutils"
require "open3"
require "rbconfig"
require "tmpdir"

module Testsurfer
  # Finding, fetching and starting the vibesurfer daemon.
  #
  # testsurfer drives a local vibesurfer daemon. It uses, in order: the
  # binary `TESTSURFER_VS` names, `vs` on the PATH, or the release this
  # gem pins, cached under `~/.vibesurfer/bin/<version>` (where the other
  # ports cache it too) and downloaded there on first use, with its
  # checksum verified. `vs status` starts the daemon when none runs.
  module Daemon
    REPO = "frane/vibesurfer"

    # The first `vs status` may start a cold daemon and its web engine.
    START_TIMEOUT = 180

    module_function

    # The command to run vs: the program and any leading arguments.
    def vs_command
      if (v = ENV["TESTSURFER_VS"]) && !v.strip.empty?
        return v.split
      end
      if (on_path = which("vs"))
        return [on_path]
      end

      cached = File.join(cache_dir, bin_name)
      download(cached) unless File.exist?(cached)
      [cached]
    end

    # `vs <args>`, its stdout stripped.
    def output(cmd, *args)
      out = err = nil
      status = nil
      Open3.popen3(*cmd, *args) do |stdin, stdout, stderr, wait|
        stdin.close
        o = Thread.new { stdout.read }
        e = Thread.new { stderr.read }
        unless wait.join(START_TIMEOUT)
          Process.kill("KILL", wait.pid) rescue nil # rubocop:disable Style/RescueModifier
          raise ConnectionError, "`#{(cmd + args).join(' ')}` did not finish within #{START_TIMEOUT}s"
        end
        out = o.value.to_s
        err = e.value.to_s
        status = wait.value
      end
      unless status.success?
        raise ConnectionError, "`#{(cmd + args).join(' ')}` failed (#{status}): #{out.strip}#{err.strip}"
      end

      out.strip
    rescue SystemCallError => e
      raise ConnectionError, "running #{cmd.first}: #{e.message}"
    end

    def bin_name
      Gem.win_platform? ? "vs.exe" : "vs"
    end

    def home
      var = Gem.win_platform? ? "USERPROFILE" : "HOME"
      h = ENV[var]
      raise ConnectionError, "$#{var} is not set" if h.nil? || h.empty?

      h
    end

    def cache_dir
      File.join(home, ".vibesurfer", "bin", PINNED_VIBESURFER)
    end

    # `name` on the PATH, as the shell would find it.
    def which(name)
      exe = Gem.win_platform? ? "#{name}.exe" : name
      ENV.fetch("PATH", "").split(File::PATH_SEPARATOR).each do |dir|
        p = File.join(dir, exe)
        return p if File.file?(p)
      end
      nil
    end

    # The release asset for this platform: [target triple, archive extension].
    def target
      os = RbConfig::CONFIG["host_os"]
      cpu = RbConfig::CONFIG["host_cpu"]
      arm = cpu.match?(/arm64|aarch64/)
      x86 = cpu.match?(/x86_64|x64|amd64/)
      return ["aarch64-apple-darwin", "tar.gz"] if os.match?(/darwin/) && arm
      return ["x86_64-apple-darwin", "tar.gz"] if os.match?(/darwin/) && x86
      return ["x86_64-unknown-linux-gnu", "tar.gz"] if os.match?(/linux/) && x86
      return ["x86_64-pc-windows-msvc", "zip"] if os.match?(/mswin|mingw|cygwin/) && x86

      raise ConnectionError,
            "no prebuilt vibesurfer binary for #{os}/#{cpu}; install it with `cargo install vibesurfer` and put `vs` on the PATH"
    end

    # The release archive's name for a triple and extension.
    def asset_name(triple, ext)
      "vs-v#{PINNED_VIBESURFER}-#{triple}.#{ext}"
    end

    # Fetch the pinned release into `dest`, checking it against the
    # release's checksums.txt. Uses the system's curl and tar, which
    # macOS, Linux and Windows 10+ all ship.
    def download(dest)
      triple, ext = target
      tag = "v#{PINNED_VIBESURFER}"
      asset = asset_name(triple, ext)
      base = "https://github.com/#{REPO}/releases/download/#{tag}"
      warn "testsurfer: fetching vibesurfer #{PINNED_VIBESURFER} (#{asset}, first run)"
      Dir.mktmpdir("testsurfer-vs-") do |tmp|
        archive = File.join(tmp, asset)
        sums = File.join(tmp, "checksums.txt")
        curl("#{base}/#{asset}", archive)
        curl("#{base}/checksums.txt", sums)
        want = checksum_for(File.read(sums), asset)
        raise ConnectionError, "#{asset} is not listed in the release's checksums.txt" if want.nil?

        got = Digest::SHA256.file(archive).hexdigest
        raise ConnectionError, "checksum mismatch for #{asset}: got #{got}, want #{want}" if got != want

        tar = if Gem.win_platform?
                File.join(ENV.fetch("SystemRoot", "C:\\Windows"), "System32", "tar.exe")
              else
                "tar"
              end
        ok = system(tar, "-xf", archive, "-C", tmp)
        raise ConnectionError, "unpacking #{asset} failed" unless ok

        FileUtils.mkdir_p(File.dirname(dest))
        FileUtils.cp(File.join(tmp, bin_name), dest)
        File.chmod(0o755, dest) unless Gem.win_platform?
      end
    end

    def curl(url, to)
      ok = system("curl", "-fsSL", "--retry", "3", "-o", to, url)
      if ok.nil?
        raise ConnectionError,
              "running curl to fetch vibesurfer failed; install vibesurfer yourself (`cargo install vibesurfer`) and put `vs` on the PATH"
      end
      raise ConnectionError, "fetching #{url} failed" unless ok
    end

    # The checksum checksums.txt lists for `asset` (`<sha256>  <asset>` lines).
    def checksum_for(sums, asset)
      sums.each_line do |l|
        sum, name = l.split
        return sum.downcase if name == asset && sum&.length == 64
      end
      nil
    end

    # The daemon's address, starting the daemon if none answers there.
    def address
      addr = Wire.default_address
      return addr if addr && Wire::Pool.reachable?(addr)

      vs = vs_command
      # `vs status` starts a daemon when none runs; `vs socket` names its address.
      output(vs, "status")
      addr = Wire.default_address
      return addr if addr

      output(vs, "socket").lines.last.to_s.strip
    end
  end
end
