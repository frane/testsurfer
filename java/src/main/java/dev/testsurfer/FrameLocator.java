package dev.testsurfer;

import dev.testsurfer.options.AriaRole;
import java.util.regex.Pattern;

/** Locators inside the document of the iframe a locator matches (Playwright's {@code FrameLocator}). */
public final class FrameLocator {
  private final Locator frame;

  FrameLocator(Locator frame) {
    this.frame = frame;
  }

  /** The {@code <iframe>} locator itself. */
  public Locator owner() {
    return frame;
  }

  private Locator inside() {
    return frame.inside();
  }

  public FrameLocator first() {
    return new FrameLocator(frame.first());
  }

  public FrameLocator last() {
    return new FrameLocator(frame.last());
  }

  public FrameLocator nth(int index) {
    return new FrameLocator(frame.nth(index));
  }

  public Locator locator(String selector) {
    return inside().locator(selector);
  }

  public Locator locator(Locator inner) {
    return inside().locator(inner);
  }

  /** An iframe inside this one. */
  public FrameLocator frameLocator(String selector) {
    return new FrameLocator(inside().locator(selector));
  }

  public Locator getByRole(AriaRole role) {
    return inside().getByRole(role);
  }

  public Locator getByRole(AriaRole role, Page.GetByRoleOptions options) {
    return inside().getByRole(role, options);
  }

  public Locator getByText(String text) {
    return inside().getByText(text);
  }

  public Locator getByText(Pattern text) {
    return inside().getByText(text);
  }

  public Locator getByText(String text, Page.GetByTextOptions options) {
    return inside().getByText(text, options);
  }

  public Locator getByLabel(String text) {
    return inside().getByLabel(text);
  }

  public Locator getByLabel(Pattern text) {
    return inside().getByLabel(text);
  }

  public Locator getByPlaceholder(String text) {
    return inside().getByPlaceholder(text);
  }

  public Locator getByAltText(String text) {
    return inside().getByAltText(text);
  }

  public Locator getByTitle(String text) {
    return inside().getByTitle(text);
  }

  public Locator getByTestId(String testId) {
    return inside().getByTestId(testId);
  }

  public Locator getByTestId(Pattern testId) {
    return inside().getByTestId(testId);
  }

  @Override
  public String toString() {
    return frame + ".contentFrame()";
  }
}
