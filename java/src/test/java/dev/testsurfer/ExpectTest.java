package dev.testsurfer;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.List;
import org.junit.jupiter.api.Test;

class ExpectTest {
  @Test
  void aTextFailureReadsAsPlaywrightPrintsIt() {
    Expect.Spec spec = new Expect.Spec("toHaveText", "expected", "\"Saved\"");
    String msg = Expect.render("locator", "locator('#s')", spec, false, 5000, Expect.Sample.of("\"Saving\""), null, null);
    assertEquals(
        "expect(locator).toHaveText(expected) failed\n\nLocator:  locator('#s')\nExpected: \"Saved\"\nReceived: \"Saving\"\nTimeout:  5000ms\n\n"
            + "Call log:\n  - Expect \"toHaveText\" with timeout 5000ms\n  - waiting for locator('#s')\n    - unexpected value \"Saving\"\n",
        msg);
  }

  @Test
  void aMissingElementSaysNotFound() {
    Expect.Spec spec = new Expect.Spec("toBeVisible", "", "visible");
    String msg = Expect.render("locator", "locator('#x')", spec, false, 100, new Expect.Sample(), null, null);
    assertTrue(msg.contains("Expected: visible\nTimeout: 100ms\nError: element(s) not found"), msg);
  }

  @Test
  void listDiffsMarkWhatDidNotMatch() {
    String d = Expect.arrayDiff(List.of(TextMatch.text("a"), TextMatch.text("b")), List.of("a", "c"), List.of(true, false));
    assertEquals("- Expected  - 1\n+ Received  + 1\n\n  Array [\n    \"a\",\n-   \"b\",\n+   \"c\",\n  ]", d);
  }

  @Test
  void errorsPrintAsOneErrorLine() {
    // As the Node client: only a message that starts with "Error: " is fatal.
    Object[] a = Expect.errorLine(new TestsurferException(ErrorKind.PAGE, "locator.x: Error: bad selector"));
    assertEquals("Error: bad selector", a[0]);
    assertEquals(false, a[1]);
    Object[] b = Expect.errorLine(new TestsurferException(ErrorKind.PAGE, "Error: bad selector"));
    assertEquals("Error: bad selector", b[0]);
    assertEquals(true, b[1]);
    Object[] c = Expect.errorLine(new TestsurferException(ErrorKind.CONTEXT_DESTROYED, "Execution context was destroyed"));
    assertEquals("Error: Execution context was destroyed", c[0]);
    assertEquals(false, c[1]);
  }

  @Test
  void whitespaceIsNormalizedAsPlaywrightDoes() {
    assertEquals("a b c", Expect.normalize("  a​ \n b \tc "));
  }

  @Test
  void pageTestsAreJavaScript() {
    assertEquals("(function(){var v=location.href;return [v, v === \"http://h/\"];})()", PageAssertions.pageTest("location.href", TextMatch.text("http://h/"), false));
  }
}
