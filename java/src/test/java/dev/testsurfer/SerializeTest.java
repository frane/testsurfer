package dev.testsurfer;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;

import java.math.BigInteger;
import java.util.List;
import java.util.Map;
import java.util.regex.Pattern;
import org.junit.jupiter.api.Test;

class SerializeTest {
  @Test
  void objectsRoundTripThroughTheTaggedForm() {
    Object v = Map.of("a", List.of(1, "x", Map.of("b", "y")));
    Object tagged = Serialize.encode(v);
    assertEquals("o", Json.get(tagged, "$t"));
    assertEquals(v, Serialize.decode(tagged));
  }

  @Test
  void whatJsonCannotHoldComesBackClose() {
    assertNull(Serialize.decode(Json.obj("$t", "u")));
    assertNull(Serialize.decode(Json.obj("$t", "n", "v", "NaN")));
    assertEquals(-0.0, Serialize.decode(Json.obj("$t", "n", "v", "-0")));
    assertEquals("2026-01-02T03:04:05.000Z", Serialize.decode(Json.obj("$t", "d", "v", "2026-01-02T03:04:05.000Z")));
    assertEquals("/a+/gi", Serialize.decode(Json.obj("$t", "r", "v", List.of("a+", "gi"))));
    assertEquals(Map.of(), Serialize.decode(Json.obj("$t", "node", "v", "DIV")));
    assertEquals(Map.of("k", 1), Serialize.decode(Json.obj("$t", "map", "v", List.of(List.of("k", 1)))));
    assertEquals(List.of(List.of(1, "one")), Serialize.decode(Json.obj("$t", "map", "v", List.of(List.of(1, "one")))));
    assertEquals(List.of(1, 2), Serialize.decode(Json.obj("$t", "set", "v", List.of(1, 2))));
  }

  @Test
  void javaValuesTakeTheirJavaScriptForms() {
    assertEquals(Json.obj("$t", "b", "v", "41"), Serialize.encode(new BigInteger("41")));
    assertEquals(Json.obj("$t", "r", "v", List.of("x", "i")), Serialize.encode(Pattern.compile("x", Pattern.CASE_INSENSITIVE)));
    assertEquals(Json.obj("$t", "n", "v", "Infinity"), Serialize.encode(Double.POSITIVE_INFINITY));
    assertEquals(Json.obj("$t", "d", "v", "1970-01-01T00:00:00.000Z"), Js.dateMs(0).tagged);
    assertEquals(Json.obj("$t", "u"), Serialize.encode(Js.undefined()));
  }

  @Test
  void datesPrintAsJavaScriptDoes() {
    assertEquals("1970-01-01T00:00:00.000Z", Js.isoFromMs(0));
    assertEquals("2024-01-01T00:00:00.000Z", Js.isoFromMs(1_704_067_200_000L));
    assertEquals("1969-12-31T23:59:59.999Z", Js.isoFromMs(-1));
  }
}
