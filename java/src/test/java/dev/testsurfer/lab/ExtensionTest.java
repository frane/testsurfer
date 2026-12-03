package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static org.junit.jupiter.api.Assertions.assertSame;

import dev.testsurfer.Browser;
import dev.testsurfer.BrowserContext;
import dev.testsurfer.Page;
import dev.testsurfer.junit.TestsurferOptions;
import dev.testsurfer.junit.UseTestsurfer;
import dev.testsurfer.options.AriaRole;
import org.junit.jupiter.api.Test;

/** The JUnit 5 extension: a page per test, injected, with the fixture server as base URL. */
@UseTestsurfer(ExtensionTest.LabOptions.class)
class ExtensionTest {
  public static class LabOptions extends TestsurferOptions {
    @Override
    public Browser.LaunchOptions launchOptions() {
      return new Browser.LaunchOptions().setBaseURL(FixtureServer.origin());
    }
  }

  @Test
  void aPageIsInjected(Page page) {
    page.navigate("/actions/click.html");
    page.locator("#b").click();
    assertThat(page.locator("#b")).hasText("1");
  }

  @Test
  void theContextAndPageBelongTogether(BrowserContext context, Page page) {
    assertSame(context, page.context());
    page.navigate("/page/storage.html");
    // A new context per test: nothing from another test's storage.
    assertThat(page.locator("#o")).hasText("empty");
    page.getByRole(AriaRole.BUTTON, new Page.GetByRoleOptions().setName("Save")).click();
  }

  @Test
  void eachTestGetsAFreshContext(Page page) {
    page.navigate("/page/storage.html");
    assertThat(page.locator("#o")).hasText("empty");
  }
}
