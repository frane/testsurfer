package dev.testsurfer.options;

/** One option for {@code selectOption}: by value, label or index. */
public class SelectOption {
  public String value;
  public String label;
  public Integer index;

  public SelectOption setValue(String value) {
    this.value = value;
    return this;
  }

  public SelectOption setLabel(String label) {
    this.label = label;
    return this;
  }

  public SelectOption setIndex(int index) {
    this.index = index;
    return this;
  }
}
