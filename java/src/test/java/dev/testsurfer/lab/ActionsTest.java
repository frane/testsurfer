package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;

import dev.testsurfer.Locator;
import dev.testsurfer.Page;
import dev.testsurfer.options.AriaRole;
import dev.testsurfer.options.FilePayload;
import dev.testsurfer.options.KeyboardModifier;
import dev.testsurfer.options.MouseButton;
import dev.testsurfer.options.SelectOption;
import java.nio.charset.StandardCharsets;
import java.nio.file.Path;
import java.util.List;
import org.junit.jupiter.api.Test;

/** lab/tests/actions.spec.ts */
class ActionsTest {
  private static Page.GetByRoleOptions name(String n) {
    return new Page.GetByRoleOptions().setName(n);
  }

  @Test
  void clickIsATrustedEvent() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/click.html");
      page.locator("#b").click();
      page.locator("#b").click();
      assertThat(page.locator("#b")).hasText("2");
      assertThat(page.locator("#trust")).hasText("trusted");
    }
  }

  @Test
  void dblclick() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/dblclick.html");
      page.locator("#d").dblclick();
      assertThat(page.locator("#d")).hasText("double");
    }
  }

  @Test
  void rightClickOpensAContextMenuHandler() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/right-click.html");
      page.locator("#t").click(new Locator.ClickOptions().setButton(MouseButton.RIGHT));
      assertThat(page.locator("#t")).hasText("menu 2");
    }
  }

  @Test
  void clickWithModifiers() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/modifiers.html");
      page.locator("#a").click(new Locator.ClickOptions().setModifiers(List.of(KeyboardModifier.SHIFT, KeyboardModifier.ALT)));
      assertThat(page.locator("#o")).hasText("shift+alt");
    }
  }

  @Test
  void hoverRevealsACssHoverMenu() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/hover-menu.html");
      Locator signOut = page.getByRole(AriaRole.LINK, name("Sign out"));
      assertThat(signOut).isHidden();
      page.getByText("Account").hover();
      assertThat(signOut).isVisible();
    }
  }

  @Test
  void fillFiresInputEvents() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/fill.html");
      page.locator("#i").fill("hello");
      page.locator("#t").fill("line one\nline two");
      assertThat(page.locator("#out")).hasText("input:hello");
      assertThat(page.locator("#t")).hasValue("line one\nline two");
    }
  }

  @Test
  void fillAndTypeIntoContenteditable() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/contenteditable.html");
      page.getByLabel("Editor").fill("Rich ");
      page.getByLabel("Editor").pressSequentially("text");
      assertThat(page.getByLabel("Editor")).hasText("Rich text");
    }
  }

  @Test
  void enterSubmitsAForm() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/press-enter.html");
      page.getByLabel("Query").fill("lab");
      page.getByLabel("Query").press("Enter");
      assertThat(page.locator("#o")).hasText("submitted lab");
    }
  }

  @Test
  void checkUncheckRadioSwitch() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/check.html");
      page.getByLabel("Agree").check();
      assertThat(page.getByLabel("Agree")).isChecked();
      page.getByLabel("Agree").uncheck();
      assertThat(page.getByLabel("Agree")).not().isChecked();
      page.getByRole(AriaRole.RADIO, name("Large")).check();
      assertThat(page.getByRole(AriaRole.RADIO, name("Small"))).not().isChecked();
      page.getByRole(AriaRole.SWITCH, name("Dark mode")).setChecked(true);
      assertThat(page.getByRole(AriaRole.SWITCH)).isChecked();
    }
  }

  @Test
  void selectOptionByLabelValueSeveral() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/select.html");
      page.getByLabel("Color").selectOption("Blue");
      assertThat(page.getByLabel("Color")).hasValue("Blue");
      page.getByLabel("Color").selectOption(new SelectOption().setValue("g"));
      assertThat(page.getByLabel("Color")).hasValue("g");
      page.getByLabel("Tags").selectOption(new String[] {"a", "c"});
      assertThat(page.getByLabel("Tags")).hasValues(new String[] {"a", "c"});
    }
  }

  @Test
  void setInputFilesFromDiskAndFromABuffer() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/upload.html");
      Path file = Lab.tempFile("note.txt", "hello".getBytes(StandardCharsets.UTF_8));
      page.getByLabel("Files").setInputFiles(file);
      assertThat(page.locator("#o")).hasText("note.txt:5");
      page.getByLabel("Files")
          .setInputFiles(
              new FilePayload[] {
                new FilePayload("a.json", "application/json", "{\"a\":1}".getBytes(StandardCharsets.UTF_8)),
                new FilePayload("b.txt", "text/plain", "hi".getBytes(StandardCharsets.UTF_8))
              });
      assertThat(page.locator("#o")).hasText("a.json:7,b.txt:2");
    }
  }

  @Test
  void dragToFiresTheHtml5DragEvents() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/drag.html");
      page.getByText("second").dragTo(page.locator("#drop"));
      assertThat(page.locator("#drop")).hasText("dropped y");
    }
  }

  @Test
  void clickWaitsUntilAnOverlayIsGone() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/covered.html");
      page.getByRole(AriaRole.BUTTON, name("Under")).click();
      assertThat(page.getByRole(AriaRole.BUTTON)).hasText("clicked");
    }
  }

  @Test
  void clickScrollsInsideAScrollContainer() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/scroll-container.html");
      page.getByRole(AriaRole.BUTTON, name("Far away")).click();
      assertThat(page.getByRole(AriaRole.BUTTON)).hasText("reached");
    }
  }

  @Test
  void focusAndBlur() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/focus-blur.html");
      page.getByLabel("A").focus();
      assertThat(page.locator("#o")).hasText("a focused");
      assertThat(page.getByLabel("A")).isFocused();
      page.getByLabel("A").blur();
      assertThat(page.locator("#o")).hasText("a blurred");
    }
  }

  @Test
  void clickWaitsForADisabledButtonToEnable() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/actions/disabled-waits.html");
      page.getByRole(AriaRole.BUTTON, name("Go")).click();
      assertThat(page.getByRole(AriaRole.BUTTON)).hasText("ran");
    }
  }
}
