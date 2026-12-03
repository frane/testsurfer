# frozen_string_literal: true

$LOAD_PATH.unshift(File.expand_path("../lib", __dir__))
require "testsurfer"
require "testsurfer/rspec"

RSpec.configure do |c|
  c.include Testsurfer::RSpec::Matchers
  c.expect_with(:rspec) { |e| e.syntax = :expect }
  c.disable_monkey_patching!
  c.order = :defined
end
