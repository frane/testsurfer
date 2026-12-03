package dev.testsurfer;

/** Assertions on an API response. */
public final class APIResponseAssertions {
  private final APIResponse response;
  private final boolean negated;

  APIResponseAssertions(APIResponse response, boolean negated) {
    this.response = response;
    this.negated = negated;
  }

  public APIResponseAssertions not() {
    return new APIResponseAssertions(response, !negated);
  }

  /** The status is in the 2xx range. */
  public void isOK() {
    if (response.ok() == negated) {
      throw new AssertionFailedError(
          "expect(response)." + (negated ? "not." : "") + "toBeOK() failed\n\nResponse status: " + response.status() + " " + response.statusText() + "\n");
    }
  }
}
