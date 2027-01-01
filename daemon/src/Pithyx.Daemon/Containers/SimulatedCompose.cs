using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pithyx.Daemon.Apps.Compose;

namespace Pithyx.Daemon.Containers;

/// <summary>
/// Stands in for <c>docker compose config</c> in simulation, where there is no Docker: the common short forms and plain
/// variables of a Compose file, in the shape Compose gives them. Without anchors, <c>extends</c>, <c>include</c> and
/// <c>env_file</c>.
/// </summary>
internal static partial class SimulatedCompose
{
    public static NormalizedCompose Read(string project, string compose, string environment, string folder)
    {
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var variables = Variables(environment);
        var (root, issues) = ComposeYaml.Read(Encoding.UTF8.GetBytes(compose), ComposeConfig.MaxCharacters * 4, 64);
        if (root is not ComposeMap)
        {
            throw ComposeConfig.Invalid(issues.Count > 0 ? "The file is not valid YAML." : "The file is empty.");
        }
        var config = (JsonObject)Json(root, text => Interpolate(text, variables, missing))!;
        config["name"] = project;
        foreach (var (name, node) in (config["services"] as JsonObject ?? []).ToList())
        {
            Service(node as JsonObject ?? throw ComposeConfig.Invalid($"services.{name} must be a mapping"), folder);
        }
        foreach (var kind in new[] { "networks", "volumes" })
        {
            foreach (var (name, node) in (config[kind] as JsonObject ?? []).ToList())
            {
                if (node is null)
                {
                    config[kind]![name] = new JsonObject { ["name"] = $"{project}_{name}" };
                }
            }
        }
        return new NormalizedCompose(config, [.. missing]);
    }

    private static void Service(JsonObject service, string folder)
    {
        foreach (var key in new[] { "environment", "labels" })
        {
            if (service[key] is JsonArray list)
            {
                var map = new JsonObject();
                foreach (var entry in list.Select(item => item?.ToString() ?? ""))
                {
                    var equals = entry.IndexOf('=', StringComparison.Ordinal);
                    map[equals < 0 ? entry : entry[..equals]] = equals < 0 ? null : entry[(equals + 1)..];
                }
                service[key] = map;
            }
            else if (service[key] is JsonObject map)
            {
                foreach (var (name, value) in map.Where(entry => entry.Value is not null).ToList())
                {
                    map[name] = value!.ToString();
                }
            }
        }
        if (service["networks"] is JsonArray networks)
        {
            service["networks"] = new JsonObject(networks.Select(name => KeyValuePair.Create(name!.ToString(), (JsonNode?)null)));
        }
        else if (service["networks"] is null && service["network_mode"] is null)
        {
            service["networks"] = new JsonObject { ["default"] = null };
        }
        if (service["ports"] is JsonArray ports)
        {
            service["ports"] = new JsonArray([.. ports.Select(port => port is JsonObject long_ ? long_.DeepClone() : Port(port!.ToString()))]);
        }
        if (service["volumes"] is JsonArray volumes)
        {
            service["volumes"] = new JsonArray([.. volumes.Select(volume => volume is JsonObject long_ ? long_.DeepClone() : Volume(volume!.ToString(), folder))]);
        }
        if (service["devices"] is JsonArray devices)
        {
            service["devices"] = new JsonArray([.. devices.Select(device => device is JsonObject long_ ? long_.DeepClone() : Device(device!.ToString()))]);
        }
    }

    private static JsonObject Port(string text)
    {
        var match = PortText().Match(text);
        if (!match.Success)
        {
            throw ComposeConfig.Invalid($"invalid port: {text}");
        }
        var port = new JsonObject
        {
            ["mode"] = "ingress",
            ["target"] = int.Parse(match.Groups["target"].Value, CultureInfo.InvariantCulture),
            ["protocol"] = match.Groups["protocol"].Success ? match.Groups["protocol"].Value : "tcp",
        };
        foreach (var (group, key) in new[] { ("published", "published"), ("ip", "host_ip") })
        {
            if (match.Groups[group].Success)
            {
                port[key] = match.Groups[group].Value;
            }
        }
        return port;
    }

    private static JsonObject Volume(string text, string folder)
    {
        var parts = text.Split(':');
        if (parts.Length == 1)
        {
            return new JsonObject { ["type"] = "volume", ["target"] = text };
        }
        var bind = parts[0].StartsWith('/') || parts[0].StartsWith('.');
        var volume = new JsonObject
        {
            ["type"] = bind ? "bind" : "volume",
            ["source"] = bind ? Path.GetFullPath(parts[0], folder) : parts[0],
            ["target"] = parts[1],
        };
        if (parts.Length > 2 && parts[2].Split(',').Contains("ro"))
        {
            volume["read_only"] = true;
        }
        return volume;
    }

    private static JsonObject Device(string text)
    {
        var parts = text.Split(':');
        return new JsonObject { ["source"] = parts[0], ["target"] = parts.Length > 1 ? parts[1] : parts[0], ["permissions"] = parts.Length > 2 ? parts[2] : "rwm" };
    }

    private static Dictionary<string, string> Variables(string environment)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in environment.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (!line.StartsWith('#') && equals > 0)
            {
                variables[line[..equals]] = line[(equals + 1)..].Trim('"', '\'');
            }
        }
        return variables;
    }

    // "$$" stays as it is, as Compose writes it.
    private static string Interpolate(string text, Dictionary<string, string> variables, SortedSet<string> missing) =>
        VariableText().Replace(text, match =>
        {
            if (match.Value == "$$")
            {
                return match.Value;
            }
            var name = match.Groups["name"].Value;
            if (variables.TryGetValue(name, out var value))
            {
                return value;
            }
            if (match.Groups["default"].Success)
            {
                return match.Groups["default"].Value;
            }
            missing.Add(name);
            return "";
        });

    private static JsonNode? Json(ComposeNode node, Func<string, string> text) => node switch
    {
        ComposeMap map => new JsonObject(map.Entries.Select(entry => KeyValuePair.Create(entry.Key, Json(entry.Value, text)))),
        ComposeSequence sequence => new JsonArray([.. sequence.Items.Select(item => Json(item, text))]),
        ComposeScalar { Kind: ComposeScalarKind.Null } => null,
        ComposeScalar { Kind: ComposeScalarKind.Bool } scalar => JsonValue.Create(bool.Parse(scalar.Value)),
        ComposeScalar { Kind: ComposeScalarKind.WholeNumber } scalar => JsonValue.Create(long.Parse(scalar.Value, CultureInfo.InvariantCulture)),
        ComposeScalar scalar => JsonValue.Create(text(scalar.Value)),
        _ => null,
    };

    [GeneratedRegex(@"\$\$|\$\{(?<name>[A-Za-z_][A-Za-z0-9_]*)(?::?-(?<default>[^}]*))?\}|\$(?<name>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    private static partial Regex VariableText();

    [GeneratedRegex(@"^(?:(?:(?<ip>[0-9.]+|\[[0-9a-fA-F:]+\]):)?(?<published>[0-9]+(?:-[0-9]+)?)?:)?(?<target>[0-9]+)(?:/(?<protocol>tcp|udp))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PortText();
}
