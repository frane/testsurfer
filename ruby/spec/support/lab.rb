# frozen_string_literal: true

require "tmpdir"
require_relative "server"

# Shared setup for the lab cases: the fixture server, and a fresh
# browser, context and page per test, as Playwright's test runner gives each.
class Lab
  attr_reader :browser, :context, :page

  def initialize(**context_options)
    @browser = Testsurfer.launch(base_url: LabServer.origin)
    @context = @browser.new_context(**context_options)
    @page = @context.new_page
  end

  # Close the context and the browser's session.
  def close
    @context.close
  rescue Testsurfer::Error
    nil
  ensure
    @browser.close
  end
end

module LabHelpers
  # This test's lab; options only on the first call, as Playwright's `test.use`.
  def lab(**context_options)
    @lab ||= Lab.new(**context_options)
  end

  def page
    lab.page
  end

  def origin
    LabServer.origin
  end

  # A file in a fresh temporary directory.
  def temp_file(name, contents)
    dir = File.join(Dir.tmpdir, "lab-#{Process.pid}-#{name.tr('.', '-')}")
    FileUtils.mkdir_p(dir)
    path = File.join(dir, name)
    File.binwrite(path, contents)
    path
  end

  def temp_dir(name)
    d = File.join(Dir.tmpdir, "#{name}-#{Process.pid}-#{(Time.now.to_f * 1e9).to_i}")
    FileUtils.mkdir_p(d)
    d
  end
end

RSpec.configure do |c|
  c.include LabHelpers
  c.after { @lab&.close }
end
