package dev.testsurfer.lab;

import dev.testsurfer.Browser;
import dev.testsurfer.BrowserContext;
import dev.testsurfer.Page;
import java.io.IOException;
import java.io.UncheckedIOException;
import java.nio.file.Files;
import java.nio.file.Path;

/** One lab case's browser, context and page, as Playwright's test runner gives each test. */
final class Lab implements AutoCloseable {
  final Browser browser;
  final BrowserContext context;
  final Page page;

  private Lab(Browser browser, BrowserContext context, Page page) {
    this.browser = browser;
    this.context = context;
    this.page = page;
  }

  /** A browser with the fixture server as base URL, an isolated context, and a page in it. */
  static Lab open() {
    return open(new Browser.NewContextOptions());
  }

  /** {@code open()} with context options, as Playwright's {@code test.use}. */
  static Lab open(Browser.NewContextOptions options) {
    Browser browser = Browser.launch(new Browser.LaunchOptions().setBaseURL(FixtureServer.origin()));
    BrowserContext context = browser.newContext(options);
    return new Lab(browser, context, context.newPage());
  }

  @Override
  public void close() {
    try {
      context.close();
    } finally {
      browser.close();
    }
  }

  /** A file in a fresh temporary directory. */
  static Path tempFile(String name, byte[] contents) {
    try {
      Path dir = Files.createTempDirectory("lab-" + name.replace('.', '-'));
      Path p = dir.resolve(name);
      Files.write(p, contents);
      return p;
    } catch (IOException e) {
      throw new UncheckedIOException(e);
    }
  }

  /** A fresh temporary directory. */
  static Path tempDir(String name) {
    try {
      return Files.createTempDirectory(name + "-");
    } catch (IOException e) {
      throw new UncheckedIOException(e);
    }
  }
}
