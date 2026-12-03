# frozen_string_literal: true

# Capybara's own driver suite (Capybara::SpecHelper.run_specs), against
# the :testsurfer driver. Run it on its own: `bundle exec rspec spec/capybara`.
$LOAD_PATH.unshift(File.expand_path("../../lib", __dir__))
require "capybara/spec/spec_helper"
require "testsurfer/capybara"

RSpec.configure do |c|
  Capybara::SpecHelper.configure(c)
end

Capybara.register_driver(:testsurfer_spec) { |app| Testsurfer::Capybara::Driver.new(app) }

session = Capybara::Session.new(:testsurfer_spec, TestApp)

SKIP = [].freeze

Capybara::SpecHelper.run_specs(session, "testsurfer", capybara_skip: SKIP)
