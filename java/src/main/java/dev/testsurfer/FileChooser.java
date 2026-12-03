package dev.testsurfer;

import dev.testsurfer.options.FilePayload;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Base64;
import java.util.List;

/** A file input the page tried to open (Playwright's {@code FileChooser}). */
public final class FileChooser {
  private final Page page;
  private final long id;
  private final boolean multiple;

  FileChooser(Page page, long id, boolean multiple) {
    this.page = page;
    this.id = id;
    this.multiple = multiple;
  }

  public Page page() {
    return page;
  }

  public boolean isMultiple() {
    return multiple;
  }

  public void setFiles(Path file) {
    setFiles(new Path[] {file});
  }

  public void setFiles(Path[] files) {
    FilePayload[] list = new FilePayload[files.length];
    for (int i = 0; i < files.length; i++) {
      list[i] = Locator.payloadOf(files[i], "fileChooser.setFiles", false);
    }
    setFiles(list);
  }

  public void setFiles(FilePayload file) {
    setFiles(new FilePayload[] {file});
  }

  /** Put {@code files} in the input, as a user picking them would. */
  public void setFiles(FilePayload[] files) {
    List<Object> list = new ArrayList<>();
    for (FilePayload f : files) {
      list.add(Json.obj("name", f.name, "type", f.mimeType, "b64", Base64.getEncoder().encodeToString(f.buffer)));
    }
    page.evaluate(
        "([id, files]) => {\n"
            + "  const input = window.__ts.fcEls[id];\n"
            + "  const dt = new DataTransfer();\n"
            + "  for (const f of files) {\n"
            + "    const bin = atob(f.b64), u = new Uint8Array(bin.length);\n"
            + "    for (let i = 0; i < bin.length; i++) u[i] = bin.charCodeAt(i);\n"
            + "    dt.items.add(new File([u], f.name, { type: f.type }));\n"
            + "  }\n"
            + "  input.files = dt.files;\n"
            + "  input.dispatchEvent(new Event('input', { bubbles: true, composed: true }));\n"
            + "  input.dispatchEvent(new Event('change', { bubbles: true }));\n"
            + "  return null;\n"
            + "}",
        List.of(id, list));
  }
}
