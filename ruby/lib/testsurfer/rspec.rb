# frozen_string_literal: true

require "testsurfer"

module Testsurfer
  # RSpec matchers for the web-first assertions:
  #
  #   require "testsurfer/rspec"
  #   RSpec.configure { |c| c.include Testsurfer::RSpec::Matchers }
  #
  #   expect(page.get_by_role("heading")).to have_text("Dashboard")
  #   expect(page.locator(".spinner")).not_to be_visible
  #   expect(page).to have_url(/dashboard/)
  #
  # Each matcher is `to_<name>` of Testsurfer.expect: `have_text`,
  # `be_visible`, `have_count`, ... with the same arguments and `timeout:`.
  # On anything but a Locator or a Page, `be_*` and `have_*` matchers
  # fall back to RSpec's own predicate matchers.
  module RSpec
    NAMES = %w[
      be_attached be_checked be_disabled be_editable be_empty be_enabled be_focused be_hidden be_in_viewport
      be_unchecked be_visible contain_class contain_text have_accessible_description have_accessible_name
      have_attribute have_class have_count have_css have_id have_js_property have_role have_screenshot
      have_text have_title have_url have_value have_values match_aria_snapshot
    ].freeze

    # One web-first matcher.
    class Matcher
      def initialize(name, args, kwargs)
        @name = name
        @args = args
        @kwargs = kwargs
        @message = nil
      end

      def matches?(actual)
        return fallback.matches?(actual) if foreign?(actual)

        run(actual, "to_#{@name}")
      end

      def does_not_match?(actual)
        if foreign?(actual)
          f = fallback
          return f.respond_to?(:does_not_match?) ? f.does_not_match?(actual) : !f.matches?(actual)
        end

        run(actual, "not_to_#{@name}")
      end

      def failure_message
        @fallback ? @fallback.failure_message : @message
      end

      def failure_message_when_negated
        @fallback ? @fallback.failure_message_when_negated : @message
      end

      def description
        "#{@name.tr('_', ' ')}#{@args.empty? ? '' : " #{@args.map(&:inspect).join(', ')}"}"
      end

      def supports_block_expectations?
        false
      end

      private

      def foreign?(actual)
        !actual.is_a?(Locator) && !actual.is_a?(Page)
      end

      def run(actual, method)
        Testsurfer.expect(actual).public_send(method, *@args, **@kwargs)
        true
      rescue AssertionError => e
        @message = e.message
        false
      end

      def fallback
        @fallback ||= if @name.start_with?("be_")
                        ::RSpec::Matchers::BuiltIn::BePredicate.new(@name.to_sym, *@args, **@kwargs)
                      elsif @name.start_with?("have_")
                        ::RSpec::Matchers::BuiltIn::Has.new(@name.to_sym, *@args, **@kwargs)
                      else
                        raise UsageError, "#{@name} needs a Testsurfer::Locator or Testsurfer::Page"
                      end
      end
    end

    module Matchers
      NAMES.each do |n|
        define_method(n) { |*args, **kwargs| Matcher.new(n, args, kwargs) }
      end
    end
  end
end
