package dev.testsurfer.junit;

import java.lang.annotation.ElementType;
import java.lang.annotation.Inherited;
import java.lang.annotation.Retention;
import java.lang.annotation.RetentionPolicy;
import java.lang.annotation.Target;
import org.junit.jupiter.api.extension.ExtendWith;

/**
 * Gives each test method of the class a fresh {@code BrowserContext} and
 * {@code Page} as parameters, as Playwright's {@code @UsePlaywright} does. The
 * {@code Browser} is shared by the class. Options come from {@link #value()}.
 *
 * <pre>{@code
 * @UseTestsurfer(MyOptions.class)
 * class SignInTest {
 *   @Test
 *   void signsIn(Page page) {
 *     page.navigate("/login");
 *   }
 * }
 * }</pre>
 */
@Target(ElementType.TYPE)
@Retention(RetentionPolicy.RUNTIME)
@Inherited
@ExtendWith(TestsurferExtension.class)
public @interface UseTestsurfer {
  /** Where the launch and context options come from. */
  Class<? extends TestsurferOptions> value() default TestsurferOptions.class;
}
