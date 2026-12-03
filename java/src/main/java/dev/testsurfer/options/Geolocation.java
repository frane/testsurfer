package dev.testsurfer.options;

/** A position {@code navigator.geolocation} reports. */
public class Geolocation {
  public double latitude;
  public double longitude;
  public Double accuracy;

  public Geolocation(double latitude, double longitude) {
    this.latitude = latitude;
    this.longitude = longitude;
  }

  public Geolocation setAccuracy(double accuracy) {
    this.accuracy = accuracy;
    return this;
  }
}
