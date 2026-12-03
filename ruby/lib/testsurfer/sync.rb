# frozen_string_literal: true

module Testsurfer
  # A value one thread sets once and others wait for, with a timeout.
  class Slot
    def initialize
      @lock = Mutex.new
      @cond = ConditionVariable.new
      @set = false
      @value = nil
      @error = nil
    end

    def set(value)
      @lock.synchronize do
        return false if @set

        @set = true
        @value = value
        @cond.broadcast
      end
      true
    end

    def fail(error)
      @lock.synchronize do
        return false if @set

        @set = true
        @error = error
        @cond.broadcast
      end
      true
    end

    def set?
      @lock.synchronize { @set }
    end

    # The value, waiting at most `timeout` seconds (nil: no limit).
    # Returns [true, value] or [false, nil] on timeout.
    def wait(timeout = nil)
      deadline = timeout && (Testsurfer.now + timeout)
      @lock.synchronize do
        until @set
          left = deadline && (deadline - Testsurfer.now)
          return [false, nil] if left && left <= 0

          @cond.wait(@lock, left)
        end
        raise @error if @error

        [true, @value]
      end
    end

    def value
      @lock.synchronize { @value }
    end
  end

  # Monotonic seconds.
  def self.now
    Process.clock_gettime(Process::CLOCK_MONOTONIC)
  end

  # Run the block in a thread that reports, not raises, what fails in it.
  def self.spawn(&blk)
    Thread.new do
      blk.call
    rescue StandardError => e
      warn "testsurfer: #{e.class}: #{e.message}" if ENV["TESTSURFER_DEBUG"]
    end
  end
end
