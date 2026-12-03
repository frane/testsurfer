package dev.testsurfer.junit;

import dev.testsurfer.Browser;
import dev.testsurfer.BrowserContext;
import dev.testsurfer.Page;
import java.lang.reflect.InvocationTargetException;
import org.junit.jupiter.api.extension.ExtensionContext;
import org.junit.jupiter.api.extension.ParameterContext;
import org.junit.jupiter.api.extension.ParameterResolutionException;
import org.junit.jupiter.api.extension.ParameterResolver;

/**
 * Resolves {@link Browser}, {@link BrowserContext} and {@link Page} parameters:
 * one browser per test class, a new context and page per test, closed after it.
 */
public final class TestsurferExtension implements ParameterResolver {
  private static final ExtensionContext.Namespace NS = ExtensionContext.Namespace.create(TestsurferExtension.class);

  /** Closes what it holds when JUnit drops the store it lives in. */
  private static final class Held<T extends AutoCloseable> implements ExtensionContext.Store.CloseableResource {
    final T value;

    Held(T value) {
      this.value = value;
    }

    @Override
    public void close() throws Exception {
      value.close();
    }
  }

  @Override
  public boolean supportsParameter(ParameterContext p, ExtensionContext ctx) {
    Class<?> t = p.getParameter().getType();
    return t == Browser.class || t == BrowserContext.class || t == Page.class;
  }

  @Override
  public Object resolveParameter(ParameterContext p, ExtensionContext ctx) {
    Class<?> t = p.getParameter().getType();
    if (t == Browser.class) {
      return browser(ctx);
    }
    if (t == BrowserContext.class) {
      return context(ctx);
    }
    return page(ctx);
  }

  private static TestsurferOptions options(ExtensionContext ctx) {
    Class<?> c = ctx.getRequiredTestClass();
    while (c != null) {
      UseTestsurfer a = c.getAnnotation(UseTestsurfer.class);
      if (a != null) {
        try {
          return a.value().getDeclaredConstructor().newInstance();
        } catch (NoSuchMethodException | InstantiationException | IllegalAccessException | InvocationTargetException e) {
          throw new ParameterResolutionException("@UseTestsurfer: cannot create " + a.value().getName() + ": " + e, e);
        }
      }
      c = c.getEnclosingClass();
    }
    return new TestsurferOptions();
  }

  /** The class-level context, where the browser lives. */
  private static ExtensionContext classContext(ExtensionContext ctx) {
    ExtensionContext c = ctx;
    while (c.getTestMethod().isPresent() && c.getParent().isPresent()) {
      c = c.getParent().get();
    }
    return c;
  }

  @SuppressWarnings("unchecked")
  private static Browser browser(ExtensionContext ctx) {
    ExtensionContext.Store store = classContext(ctx).getStore(NS);
    Held<Browser> held = (Held<Browser>) store.getOrComputeIfAbsent("browser", k -> new Held<>(Browser.launch(options(ctx).launchOptions())));
    return held.value;
  }

  @SuppressWarnings("unchecked")
  private static BrowserContext context(ExtensionContext ctx) {
    Browser b = browser(ctx);
    ExtensionContext.Store store = ctx.getStore(NS);
    Held<BrowserContext> held = (Held<BrowserContext>) store.getOrComputeIfAbsent("context", k -> new Held<>(b.newContext(options(ctx).contextOptions())));
    return held.value;
  }

  @SuppressWarnings("unchecked")
  private static Page page(ExtensionContext ctx) {
    BrowserContext c = context(ctx);
    ExtensionContext.Store store = ctx.getStore(NS);
    Held<Page> held = (Held<Page>) store.getOrComputeIfAbsent("page", k -> new Held<>(c.newPage()));
    return held.value;
  }
}
