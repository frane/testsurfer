package dev.testsurfer;

import java.util.LinkedHashMap;
import java.util.Map;

/** {@code request.newContext}: API requests with a cookie jar of their own. */
public final class APIRequest {
  private APIRequest() {}

  /** Options of {@code newContext}. */
  public static class NewContextOptions {
    public String baseURL;
    public Map<String, String> extraHTTPHeaders = new LinkedHashMap<>();
    public String storageState;
    public java.nio.file.Path storageStatePath;

    public NewContextOptions setBaseURL(String baseURL) {
      this.baseURL = baseURL;
      return this;
    }

    public NewContextOptions setExtraHTTPHeaders(Map<String, String> headers) {
      this.extraHTTPHeaders = new LinkedHashMap<>(headers);
      return this;
    }

    /** Cookies to start with, from a storage state's JSON. */
    public NewContextOptions setStorageState(String json) {
      this.storageState = json;
      return this;
    }

    public NewContextOptions setStorageStatePath(java.nio.file.Path path) {
      this.storageStatePath = path;
      return this;
    }
  }

  public static APIRequestContext newContext() {
    return newContext(new NewContextOptions());
  }

  /** A request context with its own jar (it launches a browser session for it; {@code dispose} ends both). */
  public static APIRequestContext newContext(NewContextOptions options) {
    return APIRequestContext.standalone(options);
  }
}
