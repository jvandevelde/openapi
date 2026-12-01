package openapi.upgrade;

import com.fasterxml.jackson.core.type.TypeReference;
import com.fasterxml.jackson.databind.DeserializationFeature;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.fasterxml.jackson.databind.SerializationFeature;
import com.fasterxml.jackson.dataformat.yaml.YAMLFactory;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * {@code openapi-upgrade [-o out.json] [--report report.json] [--quiet] <input.json|input.yaml|->}
 * <br>{@code openapi-upgrade --version}
 *
 * <p>Reads a 3.0 document as JSON or YAML, writes the 3.1 document as JSON. Notes go to stderr, and together
 * with how often each rule fired, to {@code --report} as {@code {rules, notes}}. A document that is not 3.0.x is
 * written back unchanged, with a note on stderr.
 */
public final class Cli {
  private Cli() {}

  public static void main(String[] args) throws IOException {
    String input = null;
    String output = null;
    String report = null;
    boolean quiet = false;
    for (int i = 0; i < args.length; i++) {
      switch (args[i]) {
        case "-o", "--output" -> output = args[++i];
        case "--report" -> report = args[++i];
        case "-q", "--quiet" -> quiet = true;
        case "-h", "--help" -> {
          usage();
          return;
        }
        case "--version" -> {
          // Implementation-Version in the jar's manifest, from pom.xml.
          System.out.println(Cli.class.getPackage().getImplementationVersion());
          return;
        }
        default -> {
          if (input != null) exit();
          input = args[i];
        }
      }
    }
    if (input == null) exit();

    var json = new ObjectMapper()
        .enable(DeserializationFeature.USE_BIG_DECIMAL_FOR_FLOATS)
        .enable(SerializationFeature.INDENT_OUTPUT);
    // YAML is a superset of JSON for everything an OpenAPI document contains, so stdin goes through YAML.
    var reader = input.endsWith(".json")
        ? json
        : new ObjectMapper(new YAMLFactory()).enable(DeserializationFeature.USE_BIG_DECIMAL_FOR_FLOATS);

    Map<String, Object> document;
    try (InputStream in = input.equals("-") ? System.in : new FileInputStream(input)) {
      document = reader.readValue(in, new TypeReference<LinkedHashMap<String, Object>>() {});
    }

    var notes = new ArrayList<OpenApi31Upgrader.Note>();
    // Seeded, so the report lists the rules that never fired too: those are the ones a house format can drop.
    var rules = new LinkedHashMap<String, Integer>();
    OpenApi31Upgrader.Rule.ALL.forEach(rule -> rules.put(rule, 0));
    var upgraded = OpenApi31Upgrader.upgrade(document, notes, rules);
    if (upgraded == document && !quiet) {
      System.err.println("not an OpenAPI 3.0.x document (openapi: " + document.get("openapi") + "); written unchanged");
    }

    if (output == null) {
      json.writeValue(System.out, upgraded);
      System.out.println();
    } else {
      json.writeValue(Path.of(output).toFile(), upgraded);
    }
    if (report != null) {
      // Ordered as the C# CLI writes it: path, kind, message.
      List<Map<String, String>> rows = notes.stream().map(note -> {
        Map<String, String> row = new LinkedHashMap<>();
        row.put("path", note.path());
        row.put("kind", note.kind());
        row.put("message", note.message());
        return row;
      }).toList();
      Map<String, Object> written = new LinkedHashMap<>();
      written.put("rules", rules);
      written.put("notes", rows);
      json.writeValue(Path.of(report).toFile(), written);
    }
    if (!quiet) {
      notes.forEach(System.err::println);
      System.err.println("rules fired: " + fired(rules));
    }
  }

  private static String fired(Map<String, Integer> rules) {
    var fired = rules.entrySet().stream()
        .filter(rule -> rule.getValue() > 0)
        .map(rule -> rule.getKey() + " " + rule.getValue())
        .toList();
    return fired.isEmpty() ? "none" : String.join(", ", fired);
  }

  private static void exit() {
    usage();
    System.exit(2);
  }

  private static void usage() {
    System.err.println("usage: openapi-upgrade [-o out.json] [--report report.json] [--quiet] <input.json|input.yaml|->\n"
        + "       openapi-upgrade --version");
  }
}
