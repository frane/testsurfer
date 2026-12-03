package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.ErrorKind;
import dev.testsurfer.Locator;
import dev.testsurfer.Page;
import dev.testsurfer.TestsurferException;
import dev.testsurfer.options.AriaRole;
import java.util.regex.Pattern;
import org.junit.jupiter.api.Test;

/** lab/tests/locators.spec.ts */
class LocatorsTest {
  private static Page.GetByRoleOptions role(String n) {
    return new Page.GetByRoleOptions().setName(n);
  }

  @Test
  void getByRoleWithNameExactAndSubstring() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/role-name.html");
      assertThat(page.getByRole(AriaRole.BUTTON, role("Save"))).hasCount(2);
      assertThat(page.getByRole(AriaRole.BUTTON, role("Save").setExact(true))).hasText("Save");
      assertThat(page.getByRole(AriaRole.LINK, role("Save link"))).isVisible();
      assertThat(page.getByRole(AriaRole.HEADING, role("Settings").setLevel(2))).isVisible();
    }
  }

  @Test
  void getByLabelForWrappingAriaLabelledby() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/label-for.html");
      assertThat(page.getByLabel("Email")).hasAttribute("id", "e");
      assertThat(page.getByLabel("Name")).hasAttribute("id", "n");
      assertThat(page.getByLabel("Phone")).hasAttribute("id", "p");
    }
  }

  @Test
  void ariaLabelNames() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/aria-label.html");
      assertThat(page.getByRole(AriaRole.BUTTON, role("Close dialog"))).hasText("×");
      assertThat(page.getByLabel("Search the site")).isVisible();
    }
  }

  @Test
  void getByPlaceholder() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/placeholder.html");
      page.getByPlaceholder("Your email").fill("a@b.co");
      assertThat(page.getByPlaceholder("Your email")).hasValue("a@b.co");
      assertThat(page.getByPlaceholder("Comment")).isEditable();
    }
  }

  @Test
  void getByAltTextAndGetByTitle() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/alt-title.html");
      assertThat(page.getByAltText("Company logo")).isAttached();
      assertThat(page.getByTitle("Due date")).hasText("Fri");
    }
  }

  @Test
  void getByTestIdScopesAChain() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/test-id.html");
      assertThat(page.getByTestId("cart").getByRole(AriaRole.BUTTON, role("Remove"))).hasCount(1);
    }
  }

  @Test
  void getByTextSubstringExactRegexp() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/text.html");
      assertThat(page.getByText("hello world")).hasCount(2);
      assertThat(page.getByText("Hello World", new Page.GetByTextOptions().setExact(true))).hasCount(1);
      assertThat(page.getByText(Pattern.compile("total: \\d+ items", Pattern.CASE_INSENSITIVE))).isVisible();
    }
  }

  @Test
  void cssPiercesOpenShadowRoots() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/css-shadow.html");
      assertThat(page.locator("button.inner")).hasText("Inside shadow");
      assertThat(page.locator(".deep")).hasText("Deep text");
      assertThat(page.getByRole(AriaRole.BUTTON, role("Inside shadow"))).isVisible();
    }
  }

  @Test
  void xpath() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/xpath.html");
      assertThat(page.locator("xpath=//li[@class=\"pick\"]")).hasText("two");
      assertThat(page.locator("//li")).hasCount(3);
    }
  }

  @Test
  void firstLastNth() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/nth.html");
      Locator items = page.getByRole(AriaRole.LISTITEM);
      assertThat(items.first()).hasText("a");
      assertThat(items.last()).hasText("d");
      assertThat(items.nth(2)).hasText("c");
    }
  }

  @Test
  void filterByTextByChildVisible() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/filter.html");
      Locator rows = page.getByRole(AriaRole.LISTITEM);
      assertThat(rows.filter(new Locator.FilterOptions().setHasText("Banana")).getByRole(AriaRole.BUTTON)).hasText("Buy");
      Locator soldOut = page.getByRole(AriaRole.BUTTON, role("Sold out"));
      assertThat(rows.filter(new Locator.FilterOptions().setHas(soldOut))).containsText("Cherry");
      assertThat(rows.filter(new Locator.FilterOptions().setHasNotText("Apple"))).hasCount(2);
    }
  }

  @Test
  void andOr() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/and-or.html");
      assertThat(page.getByRole(AriaRole.BUTTON).and(page.locator(".primary"))).hasText("Go");
      assertThat(page.getByRole(AriaRole.BUTTON, role("Go too")).or(page.getByRole(AriaRole.LINK))).hasCount(2);
    }
  }

  @Test
  void strictModeReportsEveryMatch() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/strict.html");
      TestsurferException err =
          assertThrows(TestsurferException.class, () -> page.getByRole(AriaRole.BUTTON, role("Delete")).click(new Locator.ClickOptions().setTimeout(1000)));
      assertEquals(ErrorKind.STRICT_MODE, err.kind());
      assertTrue(err.getMessage().contains("strict mode violation"), err.getMessage());
    }
  }

  @Test
  void hiddenElementsAreSkippedByRoleCountedByCss() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/locators/hidden.html");
      assertThat(page.getByRole(AriaRole.BUTTON)).hasCount(1);
      assertThat(page.locator("button")).hasCount(3);
      assertThat(page.locator("button:visible")).hasText("Visible");
    }
  }
}
