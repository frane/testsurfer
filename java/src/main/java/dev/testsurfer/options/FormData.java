package dev.testsurfer.options;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;

/** Form fields for an API request, sent URL-encoded. */
public class FormData {
  public final List<Map.Entry<String, String>> fields = new ArrayList<>();

  public static FormData create() {
    return new FormData();
  }

  /** Set a field, replacing one of the same name. */
  public FormData set(String name, Object value) {
    fields.removeIf(e -> e.getKey().equals(name));
    fields.add(Map.entry(name, String.valueOf(value)));
    return this;
  }

  /** Add a field, keeping others of the same name. */
  public FormData append(String name, Object value) {
    fields.add(Map.entry(name, String.valueOf(value)));
    return this;
  }
}
