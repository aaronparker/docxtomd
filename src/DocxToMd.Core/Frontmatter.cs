using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace DocxToMd.Core;

public sealed class DocumentProperties
{
    public Dictionary<string, string?> BuiltIn { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, TypedCustomProperty> Custom { get; } = new(StringComparer.Ordinal);
}

public sealed record TypedCustomProperty(string Type, object Value);

public sealed record FrontmatterParseResult(
    string Body,
    DocumentProperties Properties,
    IReadOnlyList<string> DuplicateKeys,
    string? FrontmatterText,
    bool HasFrontmatter);

public static class Frontmatter
{
    public static readonly IReadOnlyDictionary<string, string> BuiltInKeys =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["title"] = "Title",
            ["author"] = "Author",
            ["subject"] = "Subject",
            ["manager"] = "Manager",
            ["company"] = "Company",
            ["category"] = "Category",
            ["keywords"] = "Keywords",
            ["comments"] = "Comments",
            ["link_base"] = "Link base",
            ["template"] = "Template"
        };

    public static FrontmatterParseResult Parse(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        var firstEnd = text.IndexOf('\n');
        var firstLine = firstEnd >= 0 ? text[..firstEnd].TrimEnd('\r') : text.TrimEnd('\r');
        if (!string.Equals(firstLine, "---", StringComparison.Ordinal))
            return new FrontmatterParseResult(text, new DocumentProperties(), Array.Empty<string>(), null, false);

        var contentStart = firstEnd >= 0 ? firstEnd + 1 : text.Length;
        var closing = FindClosingDelimiter(text, contentStart);
        if (closing is null)
            return new FrontmatterParseResult(text, new DocumentProperties(), Array.Empty<string>(), null, false);

        var yaml = text.Substring(contentStart, closing.Value.Start - contentStart);
        YamlMappingNode mapping;
        var stream = new YamlStream();
        var deduplicatedKeys = Array.Empty<string>();
        try
        {
            yaml = DeduplicateYamlText(yaml, out var dedupKeys);
            deduplicatedKeys = dedupKeys;
            using var reader = new StringReader(yaml);
            stream.Load(reader);
            if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode found)
                return new FrontmatterParseResult(text, new DocumentProperties(), Array.Empty<string>(), null, false);
            mapping = found;
        }
        catch (YamlDotNet.Core.YamlException ex)
        {
            throw new InvalidDataException($"Malformed frontmatter YAML: {ex.Message}", ex);
        }

        var duplicates = FindDuplicates(mapping).Concat(deduplicatedKeys)
            .Distinct(StringComparer.Ordinal).ToArray();
        var properties = new DocumentProperties();
        foreach (var key in BuiltInKeys.Keys)
            if (TryScalar(mapping, key, out var value))
                properties.BuiltIn[key] = value;

        if (TryMapping(mapping, "custom_properties", out var custom))
        {
            foreach (var pair in custom.Children)
            {
                if (pair.Key is not YamlScalarNode name || string.IsNullOrEmpty(name.Value))
                    throw new InvalidDataException("Each custom_properties name must be a non-empty YAML string.");
                if (pair.Value is not YamlMappingNode definition)
                    throw new InvalidDataException($"Custom property '{name.Value}' must be a mapping with type and value.");
                if (!TryScalar(definition, "type", out var type) || string.IsNullOrWhiteSpace(type))
                    throw new InvalidDataException($"Custom property '{name.Value}' is missing a type.");
                if (!TryNode(definition, "value", out var valueNode))
                    throw new InvalidDataException($"Custom property '{name.Value}' is missing a value.");
                properties.Custom[name.Value] = ParseCustom(name.Value, type, valueNode);
            }
        }

        var bodyStart = closing.Value.End;
        var body = text[bodyStart..];
        return new FrontmatterParseResult(body, properties, duplicates,
            text[..bodyStart], true);
    }

    public static string Merge(string text, DocumentProperties properties)
    {
        var parsed = Parse(text);
        var hasSupported = properties.BuiltIn.Values.Any(value => value is not null) ||
                           properties.Custom.Count > 0;
        if (!hasSupported && !parsed.HasFrontmatter)
            return text;
        var mapping = new YamlMappingNode();

        YamlMappingNode? existing = null;
        if (parsed.HasFrontmatter)
        {
            var stream = new YamlStream();
            var firstEnd = text.IndexOf('\n');
            var contentStart = firstEnd >= 0 ? firstEnd + 1 : text.Length;
            var closing = FindClosingDelimiter(text, contentStart);
            if (closing is not null)
            {
                stream.Load(new StringReader(DeduplicateYamlText(
                    text.Substring(contentStart, closing.Value.Start - contentStart), out _)));
                existing = stream.Documents.Count == 1 ? stream.Documents[0].RootNode as YamlMappingNode : null;
            }
        }
        if (existing is not null)
        {
            foreach (var pair in existing.Children)
            {
                if (pair.Key is YamlScalarNode key &&
                    (BuiltInKeys.ContainsKey(key.Value ?? "") || key.Value == "custom_properties"))
                    continue;
                mapping.Add(pair.Key, pair.Value);
            }
        }

        foreach (var key in BuiltInKeys.Keys)
        {
            if (properties.BuiltIn.TryGetValue(key, out var value) && value is not null)
                mapping.Add(key, ScalarForString(value));
        }
        if (properties.Custom.Count > 0)
        {
            var custom = new YamlMappingNode();
            foreach (var pair in properties.Custom)
            {
                var definition = new YamlMappingNode
                {
                    { "type", pair.Value.Type },
                };
                var value = SerializeCustom(pair.Value);
                definition.Add("value", value);
                custom.Add(pair.Key, definition);
            }
            mapping.Add("custom_properties", custom);
        }
        if (mapping.Children.Count == 0)
            return parsed.Body;

        var emitter = new System.IO.StringWriter(CultureInfo.InvariantCulture);
        var output = new YamlStream(new YamlDocument(mapping));
        output.Save(emitter, false);
        var yaml = emitter.ToString()
            .Replace("\r\n", "\n")
            .Replace("\n...\n", "\n")
            .Trim();
        if (yaml.EndsWith("\n...", StringComparison.Ordinal))
            yaml = yaml[..^4].TrimEnd();
        var body = parsed.Body;
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return "---" + newline + yaml.Replace("\n", newline) + newline + "---" + newline + body;
    }

    private readonly record struct ClosingDelimiter(int Start, int End);

    private static string DeduplicateYamlText(string yaml, out string[] duplicates)
    {
        var duplicateKeys = new List<string>();
        var parser = new YamlDotNet.Core.Parser(new StringReader(yaml));
        var events = new List<ParsingEvent>();
        while (parser.MoveNext())
            events.Add(parser.Current ?? throw new InvalidDataException("YAML parser returned an empty event."));

        var filteredEvents = new List<ParsingEvent>();
        var eventIndex = 0;
        while (eventIndex < events.Count)
        {
            SkipComments(events, ref eventIndex);
            if (eventIndex >= events.Count)
                break;
            if (IsYamlNodeStart(events[eventIndex]))
            {
                var node = ReadYamlNode(events, ref eventIndex, duplicateKeys);
                filteredEvents.AddRange(node.Events);
                continue;
            }
            filteredEvents.Add(events[eventIndex++]);
        }

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var emitter = new YamlDotNet.Core.Emitter(writer);
        foreach (var yamlEvent in filteredEvents)
            emitter.Emit(yamlEvent);
        duplicates = duplicateKeys.Distinct(StringComparer.Ordinal).ToArray();
        return writer.ToString();
    }

    private sealed record ParsedYamlNode(IReadOnlyList<ParsingEvent> Events, string? ScalarValue);

    private static ParsedYamlNode ReadYamlNode(
        IReadOnlyList<ParsingEvent> events,
        ref int index,
        ICollection<string> duplicateKeys)
    {
        SkipComments(events, ref index);
        var current = events[index++];
        if (current is Scalar scalar)
            return new ParsedYamlNode(new[] { current }, scalar.Value);
        if (current is AnchorAlias)
            return new ParsedYamlNode(new[] { current }, null);
        if (current is SequenceStart)
        {
            var nodeEvents = new List<ParsingEvent> { current };
            while (true)
            {
                SkipComments(events, ref index);
                if (events[index] is SequenceEnd)
                {
                    nodeEvents.Add(events[index++]);
                    break;
                }
                nodeEvents.AddRange(ReadYamlNode(events, ref index, duplicateKeys).Events);
            }
            return new ParsedYamlNode(nodeEvents, null);
        }
        if (current is MappingStart)
        {
            var nodeEvents = new List<ParsingEvent> { current };
            var entries = new List<(ParsedYamlNode Key, ParsedYamlNode Value)>();
            while (true)
            {
                SkipComments(events, ref index);
                if (events[index] is MappingEnd)
                {
                    var end = events[index++];
                    var lastOccurrence = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (var entryIndex = 0; entryIndex < entries.Count; entryIndex++)
                    {
                        if (entries[entryIndex].Key.ScalarValue is not { } key)
                            continue;
                        if (lastOccurrence.ContainsKey(key))
                            duplicateKeys.Add(key);
                        lastOccurrence[key] = entryIndex;
                    }
                    for (var entryIndex = 0; entryIndex < entries.Count; entryIndex++)
                    {
                        var entry = entries[entryIndex];
                        if (entry.Key.ScalarValue is { } key &&
                            lastOccurrence[key] != entryIndex)
                            continue;
                        nodeEvents.AddRange(entry.Key.Events);
                        nodeEvents.AddRange(entry.Value.Events);
                    }
                    nodeEvents.Add(end);
                    break;
                }
                var keyNode = ReadYamlNode(events, ref index, duplicateKeys);
                var valueNode = ReadYamlNode(events, ref index, duplicateKeys);
                entries.Add((keyNode, valueNode));
            }
            return new ParsedYamlNode(nodeEvents, null);
        }

        throw new InvalidDataException("Unexpected YAML event while deduplicating frontmatter.");
    }

    private static bool IsYamlNodeStart(ParsingEvent yamlEvent) =>
        yamlEvent is Scalar or AnchorAlias or SequenceStart or MappingStart;

    private static void SkipComments(IReadOnlyList<ParsingEvent> events, ref int index)
    {
        while (index < events.Count && events[index] is Comment)
            index++;
    }

    private static ClosingDelimiter? FindClosingDelimiter(string text, int start)
    {
        var position = start;
        while (position <= text.Length)
        {
            var end = text.IndexOf('\n', position);
            if (end < 0) end = text.Length;
            var line = text.Substring(position, end - position).TrimEnd('\r');
            if (string.Equals(line, "---", StringComparison.Ordinal))
                return new ClosingDelimiter(position, end < text.Length ? end + 1 : end);
            if (end >= text.Length) break;
            position = end + 1;
        }
        return null;
    }

    private static bool TryScalar(YamlMappingNode mapping, string key, out string? value)
    {
        if (TryNode(mapping, key, out var node))
        {
            if (node is YamlScalarNode scalar)
            {
                value = scalar.Value;
                return true;
            }
            throw new InvalidDataException($"Frontmatter key '{key}' must be a scalar string.");
        }
        value = null;
        return false;
    }

    private static bool TryMapping(YamlMappingNode mapping, string key, out YamlMappingNode node)
    {
        if (TryNode(mapping, key, out var found) && found is YamlMappingNode mappingNode)
        {
            node = mappingNode;
            return true;
        }
        if (found is not null)
            throw new InvalidDataException($"Frontmatter key '{key}' must be a YAML mapping.");
        node = null!;
        return false;
    }

    private static bool TryNode(YamlMappingNode mapping, string key, out YamlNode node)
    {
        YamlNode? found = null;
        foreach (var pair in mapping.Children)
            if (pair.Key is YamlScalarNode scalar && scalar.Value == key)
                found = pair.Value;
        node = found!;
        return found is not null;
    }

    private static IReadOnlyList<string> FindDuplicates(YamlMappingNode mapping)
    {
        var duplicates = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in mapping.Children)
        {
            if (pair.Key is YamlScalarNode scalar &&
                !seen.Add(scalar.Value ?? "") &&
                scalar.Value is not null)
                duplicates.Add(scalar.Value);
        }
        return duplicates.Distinct(StringComparer.Ordinal).ToArray();
    }

    public static TypedCustomProperty ParseCustom(string name, string type, YamlNode node)
    {
        if (node is not YamlScalarNode scalar)
            throw new InvalidDataException($"Custom property '{name}' value must be a scalar.");
        var text = scalar.Value ?? "";
        try
        {
            return type.ToLowerInvariant() switch
            {
                "text" or "string" or "lpwstr" => new TypedCustomProperty("text", text),
                "boolean" or "bool" => scalar.Value is "true" or "True" or "TRUE"
                    ? new TypedCustomProperty("boolean", true)
                    : scalar.Value is "false" or "False" or "FALSE"
                        ? new TypedCustomProperty("boolean", false)
                        : throw new InvalidDataException($"Custom property '{name}' has an incompatible boolean value."),
                "i1" => new TypedCustomProperty("i1", sbyte.Parse(text, CultureInfo.InvariantCulture)),
                "i2" or "short" => new TypedCustomProperty("i2", short.Parse(text, CultureInfo.InvariantCulture)),
                "i4" or "integer" or "int" => new TypedCustomProperty("i4", int.Parse(text, CultureInfo.InvariantCulture)),
                "i8" or "long" => new TypedCustomProperty("i8", long.Parse(text, CultureInfo.InvariantCulture)),
                "r4" or "single" => new TypedCustomProperty("r4", float.Parse(text, CultureInfo.InvariantCulture)),
                "r8" or "double" or "float" => new TypedCustomProperty("r8", double.Parse(text, CultureInfo.InvariantCulture)),
                "decimal" or "cy" => new TypedCustomProperty(type.ToLowerInvariant(), decimal.Parse(text, CultureInfo.InvariantCulture)),
                "date" or "datetime" or "filetime" =>
                    new TypedCustomProperty("datetime", DateTimeOffset.Parse(text, CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind)),
                _ => throw new InvalidDataException(
                    $"Custom property '{name}' uses unsupported type '{type}'.")
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new InvalidDataException(
                $"Custom property '{name}' value '{text}' is incompatible with type '{type}'.", ex);
        }
    }

    private static YamlNode SerializeCustom(TypedCustomProperty property)
    {
        return new YamlScalarNode(property.Type switch
        {
            "text" => (string)property.Value,
            "boolean" => (bool)property.Value ? "true" : "false",
            "i1" => ((sbyte)property.Value).ToString(CultureInfo.InvariantCulture),
            "i2" => ((short)property.Value).ToString(CultureInfo.InvariantCulture),
            "i4" => ((int)property.Value).ToString(CultureInfo.InvariantCulture),
            "i8" => ((long)property.Value).ToString(CultureInfo.InvariantCulture),
            "r4" => ((float)property.Value).ToString("R", CultureInfo.InvariantCulture),
            "r8" => ((double)property.Value).ToString("R", CultureInfo.InvariantCulture),
            "decimal" or "cy" => ((decimal)property.Value).ToString(CultureInfo.InvariantCulture),
            "datetime" => ((DateTimeOffset)property.Value).ToString("O", CultureInfo.InvariantCulture),
            _ => throw new InvalidDataException($"Unsupported custom property type '{property.Type}'.")
        });
    }

    private static YamlScalarNode ScalarForString(string value) => new(value);
}
