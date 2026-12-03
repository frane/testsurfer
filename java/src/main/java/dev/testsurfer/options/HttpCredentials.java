package dev.testsurfer.options;

/** Credentials for HTTP authentication, sent to {@code origin} (every origin when null). */
public class HttpCredentials {
  public String username;
  public String password;
  public String origin;

  public HttpCredentials(String username, String password) {
    this.username = username;
    this.password = password;
  }

  public HttpCredentials setOrigin(String origin) {
    this.origin = origin;
    return this;
  }
}
