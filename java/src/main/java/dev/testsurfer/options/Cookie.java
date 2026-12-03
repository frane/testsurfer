package dev.testsurfer.options;

/**
 * A cookie, as Playwright reports and takes one. To add one, give a
 * {@code url}, or a {@code domain} and {@code path}.
 */
public class Cookie {
  public String name;
  public String value;
  public String url;
  public String domain;
  public String path;
  /** Unix seconds; -1 (or null when adding) for a session cookie. */
  public Double expires;
  public Boolean httpOnly;
  public Boolean secure;
  public SameSiteAttribute sameSite;

  public Cookie(String name, String value) {
    this.name = name;
    this.value = value;
  }

  public Cookie setUrl(String url) {
    this.url = url;
    return this;
  }

  public Cookie setDomain(String domain) {
    this.domain = domain;
    return this;
  }

  public Cookie setPath(String path) {
    this.path = path;
    return this;
  }

  public Cookie setExpires(double expires) {
    this.expires = expires;
    return this;
  }

  public Cookie setHttpOnly(boolean httpOnly) {
    this.httpOnly = httpOnly;
    return this;
  }

  public Cookie setSecure(boolean secure) {
    this.secure = secure;
    return this;
  }

  public Cookie setSameSite(SameSiteAttribute sameSite) {
    this.sameSite = sameSite;
    return this;
  }

  @Override
  public String toString() {
    return "Cookie(" + name + "=" + value + "; domain=" + domain + "; path=" + path + ")";
  }
}
