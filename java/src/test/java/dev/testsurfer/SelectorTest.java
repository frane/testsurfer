package dev.testsurfer;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.List;
import java.util.Map;
import java.util.regex.Pattern;
import org.junit.jupiter.api.Test;

class SelectorTest {
  private static String describe(String s) {
    return Selector.steps(s).describe();
  }

  private static String invalid(String s) {
    Chain c = Selector.steps(s);
    assertEquals(Query.Kind.INVALID, c.steps.get(0).query.kind);
    return c.steps.get(0).query.message;
  }

  @Test
  void enginesAndChains() {
    assertEquals("locator('#a').locator('.b')", describe("#a >> .b"));
    assertEquals("getByText('Sign in')", describe("text=Sign in"));
    assertEquals("getByText('Sign in', { exact: true })", describe("text=\"Sign in\""));
    assertEquals("getByText('Sign in')", describe("'Sign in'i"));
    assertEquals("getByText(/sign in/i)", describe("text=/sign in/i"));
    assertEquals("locator('xpath=//div[@id=\\'x\\']')", describe("//div[@id='x']"));
    assertEquals("locator('data-testid=save')", describe("data-testid=save"));
    assertEquals("locator('li').nth(1)", describe("li >> nth=1"));
    assertEquals("locator('button').filter({ visible: true })", describe("button >> visible=true"));
  }

  @Test
  void separatorsInsideQuotesAndBracketsDoNotSplit() {
    assertEquals(List.of("a[title=\"x >> y\"] ", " b"), Selector.splitTop("a[title=\"x >> y\"] >> b", ">>"));
    assertEquals(List.of("text=/let's/ ", " span"), Selector.splitTop("text=/let's/ >> span", ">>"));
  }

  @Test
  void roleSelectorsTakePlaywrightAttributes() {
    assertEquals("getByRole('button', { name: 'OK' })", describe("role=button[name=\"OK\"i]"));
    assertEquals("getByRole('button', { name: 'OK', exact: true })", describe("role=button[name=\"OK\"s]"));
    assertEquals("getByRole('checkbox', { checked: 'mixed' })", describe("role=checkbox[checked=mixed]"));
    assertEquals("getByRole('heading', { level: 2 })", describe("role=heading[level=2]"));
    assertEquals("getByRole('button', { name: /o+k/ })", describe("role=button[name=/o+k/]"));
    assertTrue(invalid("role=button[checked]").contains("only supported for roles"));
    assertTrue(invalid("role=button[foo=1]").contains("Unknown attribute \"foo\""));
    // *= is the one other operator name takes; ^= is refused, as in Node.
    assertEquals("getByRole('button', { name: 'O' })", describe("role=button[name*=\"O\"]"));
    assertTrue(invalid("role=button[name^=\"O\"]").contains("cannot use ^="));
  }

  @Test
  void aCaptureKeepsTheMarkedPart() {
    Chain c = Selector.steps("*css=article >> text=Read");
    assertEquals(1, c.steps.size());
    assertTrue(c.steps.get(0).capture);
    assertNotNull(c.steps.get(0).filters.get(0).has);
  }

  @Test
  void anUnknownEngineFailsWhenUsed() {
    Chain c = Selector.steps("nope=x");
    Chain.WireError e = assertThrows(Chain.WireError.class, c::wireChecked);
    assertEquals("Error: Unknown engine \"nope\" while parsing selector nope=x", e.getMessage());
  }

  @Test
  void chainsReadAsPlaywrightPrintsThem() {
    RoleSpec go = new RoleSpec();
    go.name = TextMatch.text("Go");
    Chain c = Chain.of(Query.role("button", go)).then(new Step(Query.css("span", false)));
    c.steps.get(1).index = 0L;
    assertEquals("getByRole('button', { name: 'Go' }).locator('span').first()", c.describe());
    Chain t = Chain.of(Query.text(TextMatch.of(Pattern.compile("a'b", Pattern.CASE_INSENSITIVE)), false, false, false));
    assertEquals("getByText(/a'b/i)", t.describe());
    assertEquals("'it\\'s'", Chain.quote("it's"));
  }

  @Test
  void theWireFormIsWhatTheEngineReads() {
    Chain c = Chain.of(Query.css("#b", false));
    assertEquals("[{\"q\":{\"k\":\"css\",\"sel\":\"#b\",\"light\":false},\"f\":[],\"i\":null}]", Json.stringify(c.wire()));
    RoleSpec r = new RoleSpec();
    r.name = TextMatch.text("OK");
    r.nameFull = true;
    assertEquals(Map.of("name", Map.of("s", "OK", "full", true)), r.wire());
    Chain bad = Chain.of(Query.invalid("x", "nope"));
    assertEquals("Error: nope", assertThrows(Chain.WireError.class, bad::wireChecked).getMessage());
  }

  @Test
  void anIndexAfterAnIndexNeedsASelfStep() {
    Chain c = Chain.of(Query.css("li", false));
    c.steps.get(0).index = 1L;
    Chain again = c.withLast(s -> s.index = 0L);
    assertEquals(2, again.steps.size());
    assertEquals("locator('li').nth(1).first()", again.describe());
    // The original chain is untouched.
    assertEquals(1, c.steps.size());
  }

  @Test
  void patternsCarryTheirFlags() {
    TextMatch t = TextMatch.of(Pattern.compile("a.b", Pattern.CASE_INSENSITIVE | Pattern.DOTALL | Pattern.MULTILINE));
    assertEquals("sim", t.flags);
    assertEquals(Map.of("re", List.of("a.b", "sim")), t.wirePlain());
    assertEquals(Map.of("s", "x", "exact", true), TextMatch.text("x").wire(true));
  }
}
