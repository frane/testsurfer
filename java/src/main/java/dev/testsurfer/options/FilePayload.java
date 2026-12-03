package dev.testsurfer.options;

/** A file for {@code setInputFiles} and {@code drop}, given by name, MIME type and bytes. */
public class FilePayload {
  public final String name;
  public final String mimeType;
  public final byte[] buffer;

  public FilePayload(String name, String mimeType, byte[] buffer) {
    this.name = name;
    this.mimeType = mimeType;
    this.buffer = buffer;
  }
}
