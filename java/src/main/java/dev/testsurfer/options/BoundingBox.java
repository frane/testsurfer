package dev.testsurfer.options;

/** A rectangle in CSS pixels, relative to the main frame's viewport. */
public class BoundingBox {
  public double x;
  public double y;
  public double width;
  public double height;

  public BoundingBox() {}

  public BoundingBox(double x, double y, double width, double height) {
    this.x = x;
    this.y = y;
    this.width = width;
    this.height = height;
  }

  @Override
  public String toString() {
    return "BoundingBox(" + x + ", " + y + ", " + width + "x" + height + ")";
  }
}
