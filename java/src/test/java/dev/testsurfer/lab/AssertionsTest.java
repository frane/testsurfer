package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static dev.testsurfer.PlaywrightAssertions.expectPoll;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.AssertionFailedError;
import dev.testsurfer.ErrorKind;
import dev.testsurfer.Locator;
import dev.testsurfer.LocatorAssertions;
import dev.testsurfer.Page;
import dev.testsurfer.options.AriaRole;
import dev.testsurfer.options.WaitForSelectorState;
import java.util.regex.Pattern;
import org.junit.jupiter.api.Test;

/** lab/tests/assertions.spec.ts */
class AssertionsTest {
  private static Page.GetByRoleOptions name(String n) {
    return new Page.GetByRoleOptions().setName(n);
  }

  @Test
  void valueEnabledEditableCheckedEmpty() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/assertions/state.html");
      assertThat(page.getByLabel("Value")).hasValue("preset");
      assertThat(page.getByRole(AriaRole.BUTTON, name("Off"))).isDisabled();
      assertThat(page.getByRole(AriaRole.BUTTON, name("On"))).isEnabled();
      assertThat(page.getByLabel("Read only")).not().isEditable();
      assertThat(page.getByLabel("Box")).isChecked();
      assertThat(page.locator("#e")).isEmpty();
    }
  }

  @Test
  void attributeClassCssIdJsProperty() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/assertions/state.html");
      Locator p = page.locator("#cls");
      assertThat(p).hasAttribute("data-x", "1");
      assertThat(p).hasClass(Pattern.compile("\\bb\\b"));
      assertThat(p).containsClass("c");
      assertThat(p).hasCSS("color", "rgb(255, 0, 0)");
      assertThat(p).hasId("cls");
      assertThat(page.getByLabel("Value")).hasJSProperty("value", "preset");
    }
  }

  @Test
  void toHaveTextWithArraysAndNormalizedWhitespace() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/assertions/text-list.html");
      Locator items = page.getByRole(AriaRole.LISTITEM);
      assertThat(items).hasText(new String[] {"One", "Two", "Three"});
      assertThat(items).containsText(new String[] {"Tw"});
      assertThat(page.locator("#ws")).hasText("spaced out text");
    }
  }

  @Test
  void pageTitleAndUrl() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/assertions/title-url.html");
      assertThat(page).hasTitle("Lab title");
      assertThat(page).hasURL(Pattern.compile("tab=2$"));
    }
  }

  @Test
  void toBeInViewport() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/assertions/viewport.html");
      assertThat(page.locator("#far")).not().isInViewport();
      page.locator("#far").scrollIntoViewIfNeeded();
      assertThat(page.locator("#far")).isInViewport();
    }
  }

  @Test
  void accessibleNameDescriptionRole() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/assertions/a11y.html");
      Locator button = page.getByRole(AriaRole.BUTTON);
      assertThat(button).hasAccessibleName("Pay");
      assertThat(button).hasAccessibleDescription("Charges your card");
      assertThat(page.locator("nav")).hasRole(AriaRole.NAVIGATION);
    }
  }

  @Test
  void toMatchAriaSnapshot() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/assertions/a11y.html");
      assertThat(page.locator("body"))
          .matchesAriaSnapshot(
              "\n"
                  + "      - button \"Pay\"\n"
                  + "      - navigation \"Main\":\n"
                  + "        - link \"Home\"\n"
                  + "    ");
    }
  }

  @Test
  void expectPollAndSoftAssertions() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/assertions/state.html");
      expectPoll(page::title).toEqual("state");
      // expect.soft(1 + 1).toBe(2): a plain value check in Java.
      assertEquals(2, 1 + 1);
    }
  }

  @Test
  void aFailedAssertionNamesTheLocatorAndTheValue() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/assertions/state.html");
      AssertionFailedError err =
          assertThrows(
              AssertionFailedError.class,
              () -> assertThat(page.getByLabel("Value")).hasValue("other", new LocatorAssertions.HasValueOptions().setTimeout(300)));
      assertEquals(ErrorKind.ASSERTION, err.kind());
      assertTrue(err.getMessage().contains("toHaveValue"), err.getMessage());
      assertTrue(err.getMessage().contains("preset"), err.getMessage());
    }
  }

  // --- dynamic pages ------------------------------------------------------

  @Test
  void anElementThatAppearsLater() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/dynamic/appears.html");
      page.getByRole(AriaRole.BUTTON, name("Late button")).click();
      assertThat(page.locator("#o")).hasText("loaded");
    }
  }

  @Test
  void clicksLandWhileTheElementIsReRendered() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/dynamic/rerender.html");
      page.getByRole(AriaRole.BUTTON, new Page.GetByRoleOptions().setName(Pattern.compile("Again"))).click();
      assertEquals(1, page.evaluate("window.hits"));
    }
  }

  @Test
  void aListThatGrows() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/dynamic/list-load.html");
      Locator items = page.getByRole(AriaRole.LISTITEM);
      assertThat(items).hasCount(5);
      page.getByRole(AriaRole.BUTTON, name("Load more")).click();
      assertThat(items).hasCount(10);
    }
  }

  @Test
  void debouncedSearchResults() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/dynamic/debounce.html");
      page.getByLabel("Search").pressSequentially("lab");
      assertThat(page.getByRole(AriaRole.LISTITEM)).hasText("result for lab");
    }
  }

  @Test
  void clientSideRouting() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/dynamic/spa.html");
      page.getByRole(AriaRole.LINK, name("About")).click();
      assertThat(page).hasURL(Pattern.compile("p=about"));
      assertThat(page.getByRole(AriaRole.MAIN)).hasText("About page");
    }
  }

  @Test
  void contentFromFetch() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/dynamic/fetch-render.html");
      page.getByRole(AriaRole.BUTTON, name("Fetch")).click();
      assertThat(page.getByRole(AriaRole.LISTITEM)).hasText(new String[] {"alpha", "bravo", "charlie"});
    }
  }

  @Test
  void waitForDetached() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/dynamic/detach.html");
      page.locator("#b").waitFor(new Locator.WaitForOptions().setState(WaitForSelectorState.DETACHED));
      assertThat(page.locator("#b")).hasCount(0);
    }
  }
}
