# frozen_string_literal: true

require "capybara"
require "testsurfer"
require_relative "capybara/driver"
require_relative "capybara/node"

# `:testsurfer`: the OS web view through vibesurfer. Options for your own
# registration are those of Testsurfer::Capybara::Driver.new.
Capybara.register_driver(:testsurfer) do |app|
  Testsurfer::Capybara::Driver.new(app)
end
