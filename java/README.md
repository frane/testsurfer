# testsurfer for Java

**Playwright-style end-to-end tests in Java, with no browser to download.**

Your tests drive the web view the OS already ships (Safari's engine on macOS, WebKitGTK on Linux, WebView2 on Windows) with real native input. Java 17 or newer; no runtime dependencies.

```xml
<dependency>
  <groupId>io.github.frane</groupId>
  <artifactId>testsurfer</artifactId>
  <version>0.4.3</version>
  <scope>test</scope>
</dependency>
```

```kotlin
testImplementation("io.github.frane:testsurfer:0.4.3")
```

```java
import static dev.testsurfer.PlaywrightAssertions.assertThat;

import dev.testsurfer.Page;
import dev.testsurfer.junit.UseTestsurfer;
import dev.testsurfer.options.AriaRole;
import org.junit.jupiter.api.Test;

@UseTestsurfer
class SignInTest {
  @Test
  void signsIn(Page page) {
    page.navigate("https://example.com/login");
    page.getByLabel("Email").fill("ada@example.com");
    page.getByRole(AriaRole.BUTTON, new Page.GetByRoleOptions().setName("Sign in")).click();
    assertThat(page.getByRole(AriaRole.HEADING, new Page.GetByRoleOptions().setName("Dashboard"))).isVisible();
  }
}
```

Locators wait and assertions retry, as in Playwright. A test behaves the same here as in testsurfer for Node and Rust.

[How it works and what it covers](https://github.com/frane/testsurfer/blob/main/docs/java.md) · Apache-2.0
