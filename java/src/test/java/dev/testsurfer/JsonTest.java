package dev.testsurfer;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;

import java.util.Arrays;
import java.util.List;
import java.util.Map;
import org.junit.jupiter.api.Test;

class JsonTest {
  @Test
  void valuesRoundTrip() {
    String text = "{\"a\":[1,2.5,\"x\\n\\\"y\\\"\",true,false,null],\"b\":{\"c\":-3}}";
    Object v = Json.parse(text);
    assertEquals(text, Json.stringify(v));
    assertEquals(Map.of("c", -3), ((Map<?, ?>) v).get("b"));
  }

  @Test
  void numbersComeBackAsIntLongOrDouble() {
    assertEquals(7, Json.parse("7"));
    assertEquals(5_000_000_000L, Json.parse("5000000000"));
    assertEquals(1.5, Json.parse("1.5"));
    assertEquals(1e3, Json.parse("1e3"));
    assertNull(Json.parse("null"));
  }

  @Test
  void escapesAndUnicode() {
    assertEquals("é ", Json.parse("\"\\u00e9\\u2028\""));
    assertEquals("\"\\u2028\\u0001\"", Json.quote(" \u0001"));
  }

  @Test
  void doublesWriteAsJavaScriptWritesThem() {
    assertEquals("[1,0.1,-0,52.52]", Json.stringify(Arrays.asList(1.0, 0.1, -0.0, 52.52)));
    assertEquals("null", Json.stringify(Double.NaN));
    assertEquals("[1,2]", Json.stringify(new int[] {1, 2}));
  }

  @Test
  void badJsonIsRefused() {
    assertThrows(IllegalArgumentException.class, () -> Json.parse("{\"a\":}"));
    assertThrows(IllegalArgumentException.class, () -> Json.parse("[1,2"));
    assertThrows(IllegalArgumentException.class, () -> Json.parse("1 2"));
  }

  @Test
  void prettyIndentsByTwo() {
    assertEquals("{\n  \"a\": [\n    1\n  ]\n}", Json.pretty(Map.of("a", List.of(1))));
  }
}
