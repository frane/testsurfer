package dev.testsurfer.options;

/** A page size in CSS pixels. */
public class ViewportSize {
  public int width;
  public int height;

  public ViewportSize(int width, int height) {
    this.width = width;
    this.height = height;
  }

  @Override
  public boolean equals(Object o) {
    return o instanceof ViewportSize && ((ViewportSize) o).width == width && ((ViewportSize) o).height == height;
  }

  @Override
  public int hashCode() {
    return width * 31 + height;
  }

  @Override
  public String toString() {
    return width + "x" + height;
  }
}
