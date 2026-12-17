using System.Text.Json;

namespace PHPatcher.Core.Composer;

/// <summary>What PHPatcher reads from composer.json (the definition file).</summary>
public sealed class ComposerJson
{
    public string Name { get; private init; } = string.Empty;

    /// <summary>require: package -> constraint (platform packages included).</summary>
    public IReadOnlyDictionary<string, string> Require { get; private init; } = new Dictionary<string, string>();

    /// <summary>require-dev: package -> constraint.</summary>
    public IReadOnlyDictionary<string, string> RequireDev { get; private init; } = new Dictionary<string, string>();

    /// <summary>Names of the scripts (scripts.*).</summary>
    public IReadOnlySet<string> Scripts { get; private init; } = new HashSet<string>();

    /// <summary>Repositories as (type, url); url is empty when there is none (e.g. "packagist.org": false).</summary>
    public IReadOnlyList<(string Type, string Url)> Repositories { get; private init; } = [];

    public static ComposerJson Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("composer.json is not a JSON object.");
        }
        var repos = new List<(string, string)>();
        if (root.TryGetProperty("repositories", out var r))
        {
            IEnumerable<JsonElement> items = r.ValueKind switch
            {
                JsonValueKind.Array => r.EnumerateArray(),
                JsonValueKind.Object => r.EnumerateObject().Select(p => p.Value),
                _ => [],
            };
            foreach (var item in items.Where(i => i.ValueKind == JsonValueKind.Object))
            {
                repos.Add((Str(item, "type"), Str(item, "url")));
            }
        }
        return new ComposerJson
        {
            Name = Str(root, "name"),
            Require = Map(root, "require"),
            RequireDev = Map(root, "require-dev"),
            Scripts = root.TryGetProperty("scripts", out var s) && s.ValueKind == JsonValueKind.Object
                ? s.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal),
            Repositories = repos,
        };
    }

    public static ComposerJson Read(string path) => Parse(File.ReadAllText(path));

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    private static Dictionary<string, string> Map(JsonElement root, string name)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty(name, out var o) && o.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in o.EnumerateObject())
            {
                d[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? string.Empty : p.Value.ToString();
            }
        }
        return d;
    }

    /// <summary>The constraint declared for a package and whether it is in require-dev; null if it is not declared.</summary>
    public (string Constraint, bool Dev)? Declared(string package) =>
        Require.TryGetValue(package, out var c) ? (c, false)
        : RequireDev.TryGetValue(package, out var d) ? (d, true)
        : null;

    public bool IsDirect(string package) => Require.ContainsKey(package) || RequireDev.ContainsKey(package);

    /// <summary>php, ext-*, lib-*, composer-*-api...: provided by the platform, never by a repository.</summary>
    public static bool IsPlatform(string name) =>
        name is "php" or "php-64bit" or "php-ipv6" or "php-zts" or "php-debug" or "hhvm" or "composer" or "composer-plugin-api" or "composer-runtime-api"
        || name.StartsWith("ext-", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("lib-", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A path/artifact repository outside the project ("../packages"): the copy that is resolved must then sit at
    /// the same depth as the project so the relative path still points to the same place.
    /// </summary>
    public bool HasRepositoryAboveProject => Repositories.Any(r =>
        r.Url.StartsWith("../", StringComparison.Ordinal) || r.Url.StartsWith("..\\", StringComparison.Ordinal) || r.Url == "..");
}
