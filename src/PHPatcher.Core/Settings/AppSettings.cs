using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PHPatcher.Core.Composer;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Core.Settings;

/// <summary>
/// Settings\settings.json next to the program: created with the defaults the first time; an invalid value is
/// ignored (the default is used) and reported in the Settings section.
/// </summary>
public sealed class AppSettings
{
    public string Language { get; set; } = "en";
    public string DataFolder { get; set; } = string.Empty;

    /// <summary>RNF-01: only "none" or "patch" are accepted as the default level.</summary>
    public UpdateLevel DefaultLevel { get; set; } = UpdateLevels.SafeDefault;
    public string PhpPath { get; set; } = string.Empty;
    public string ComposerPath { get; set; } = string.Empty;
    public AuditFailOn AuditFailOn { get; set; } = AuditFailOn.High;
    public int ResolveTimeoutMinutes { get; set; } = 15;
    public int TestTimeoutMinutes { get; set; } = 30;
    public bool CleanComposerCache { get; set; } = true;
    public string DockerImage { get; set; } = "composer:2";
    public IReadOnlyList<string> ExcludedFolders { get; set; } = ["vendor", ".git", "node_modules"];
    public IReadOnlyList<string> PhpSearchFolders { get; set; } = [];
    public string PhpReleasesUrl { get; set; } = "https://windows.php.net/downloads/releases/releases.json";
    public string ComposerDownloadUrl { get; set; } = "https://getcomposer.org/download/latest-2.x/composer.phar";
    public bool KeepWorkspace { get; set; }

    /// <summary>Problems found when reading, as (English template, arguments): translated when shown.</summary>
    public List<(string Template, object[] Args)> Warnings { get; } = [];

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string PathFor(string baseFolder) => Path.Combine(baseFolder, "Settings", "settings.json");

    /// <summary>The effective settings: the file's, validated, on top of the defaults. Creates the file if it does not exist.</summary>
    public static AppSettings Read(string path)
    {
        var s = new AppSettings();
        if (!File.Exists(path))
        {
            try
            {
                s.Save(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                s.Warnings.Add(("Could not create {0}: {1}", [path, ex.Message]));
            }
            return s;
        }
        JsonObject j;
        try
        {
            j = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
                ?? throw new JsonException("not an object");
        }
        catch (JsonException ex)
        {
            s.Warnings.Add(("{0} is not valid JSON ({1}). Default values are used: fix it or delete it so it is created again.", [path, ex.Message]));
            return s;
        }
        s.Apply(j);
        return s;
    }

    private static JsonNode? Get(JsonObject o, string name) => o.FirstOrDefault(p => Inv.Eq(p.Key, name)).Value;

    private static string? Str(JsonNode? n) => n is JsonValue v ? (v.TryGetValue<string>(out var x) ? x : v.ToJsonString().Trim('"')) : null;

    private void Apply(JsonObject j)
    {
        if (Str(Get(j, "Language")) is { } lang)
        {
            if (lang is "en" or "es" or "EN" or "ES") { Language = lang.ToLowerInvariant(); }
            else { Warnings.Add(("Language \"{0}\" not recognized (en / es): \"en\" is used.", [lang])); }
        }
        if (Str(Get(j, "DataFolder")) is { } df)
        {
            DataFolder = df.Trim();
        }
        if (Str(Get(j, "DefaultLevel")) is { } lv)
        {
            if (UpdateLevels.TryParse(lv, out var level) && level <= UpdateLevel.Patch) { DefaultLevel = level; }
            else { Warnings.Add(("DefaultLevel = \"{0}\": only \"none\" or \"patch\" are allowed as the default (safe by default). \"patch\" is used.", [lv])); }
        }
        PhpPath = Str(Get(j, "PhpPath"))?.Trim() ?? PhpPath;
        ComposerPath = Str(Get(j, "ComposerPath"))?.Trim() ?? ComposerPath;
        if (Str(Get(j, "AuditFailOn")) is { } af)
        {
            if (AuditThresholds.TryParse(af, out var a)) { AuditFailOn = a; }
            else { Warnings.Add(("AuditFailOn = \"{0}\" not recognized (critical / high / medium / low / none): \"high\" is used.", [af])); }
        }
        ResolveTimeoutMinutes = Minutes(j, "ResolveTimeoutMinutes", ResolveTimeoutMinutes, 1, 240);
        TestTimeoutMinutes = Minutes(j, "TestTimeoutMinutes", TestTimeoutMinutes, 1, 720);
        CleanComposerCache = Bool(j, "CleanComposerCache", CleanComposerCache);
        KeepWorkspace = Bool(j, "KeepWorkspace", KeepWorkspace);
        if (Str(Get(j, "DockerImage")) is { Length: > 0 } img)
        {
            DockerImage = img.Trim();
        }
        if (Get(j, "ExcludedFolders") is JsonArray ex)
        {
            var list = ex.Select(Str).OfType<string>().Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            foreach (var bad in list.Where(x => x.IndexOfAny(['/', '\\']) >= 0 || x is "." or ".."))
            {
                Warnings.Add(("ExcludedFolders: \"{0}\" must be a folder name of the project root and is ignored.", [bad]));
            }
            ExcludedFolders = [.. list.Where(x => x.IndexOfAny(['/', '\\']) < 0 && x is not ("." or ".."))];
        }
        if (Get(j, "PhpSearchFolders") is JsonArray sf)
        {
            PhpSearchFolders = [.. sf.Select(Str).OfType<string>().Select(x => x.Trim()).Where(x => x.Length > 0)];
        }
        PhpReleasesUrl = Url(j, "PhpReleasesUrl", PhpReleasesUrl);
        ComposerDownloadUrl = Url(j, "ComposerDownloadUrl", ComposerDownloadUrl);
    }

    private int Minutes(JsonObject j, string name, int fallback, int min, int max)
    {
        var n = Get(j, name);
        if (n is null)
        {
            return fallback;
        }
        if (n is JsonValue v && (v.TryGetValue<int>(out var x) || int.TryParse(Str(n), System.Globalization.NumberStyles.None, Inv.Culture, out x)) && x >= min && x <= max)
        {
            return x;
        }
        Warnings.Add(("{0} = {1} must be a number of minutes from {2} to {3}: {4} is used.", [name, n.ToJsonString(), min, max, fallback]));
        return fallback;
    }

    private bool Bool(JsonObject j, string name, bool fallback)
    {
        var n = Get(j, name);
        if (n is null)
        {
            return fallback;
        }
        if (n is JsonValue v && v.TryGetValue<bool>(out var b))
        {
            return b;
        }
        Warnings.Add(("{0} must be true or false: {1} is used.", [name, fallback ? "true" : "false"]));
        return fallback;
    }

    private string Url(JsonObject j, string name, string fallback)
    {
        if (Str(Get(j, name)) is not { } u)
        {
            return fallback;
        }
        if (Uri.TryCreate(u.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            return uri.ToString();
        }
        Warnings.Add(("{0} = \"{1}\" must be an https:// address: the default is used.", [name, u]));
        return fallback;
    }

    private JsonObject ToJson() => new()
    {
        ["Language"] = Language,
        ["DataFolder"] = DataFolder,
        ["DefaultLevel"] = DefaultLevel.Code(),
        ["PhpPath"] = PhpPath,
        ["ComposerPath"] = ComposerPath,
        ["AuditFailOn"] = AuditFailOn.Code(),
        ["ResolveTimeoutMinutes"] = ResolveTimeoutMinutes,
        ["TestTimeoutMinutes"] = TestTimeoutMinutes,
        ["CleanComposerCache"] = CleanComposerCache,
        ["DockerImage"] = DockerImage,
        ["ExcludedFolders"] = new JsonArray([.. ExcludedFolders.Select(x => (JsonNode?)JsonValue.Create(x))]),
        ["PhpSearchFolders"] = new JsonArray([.. PhpSearchFolders.Select(x => (JsonNode?)JsonValue.Create(x))]),
        ["PhpReleasesUrl"] = PhpReleasesUrl,
        ["ComposerDownloadUrl"] = ComposerDownloadUrl,
        ["KeepWorkspace"] = KeepWorkspace,
    };

    /// <summary>Writes the whole file (UTF-8 without BOM).</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, ToJson().ToJsonString(Indented), new UTF8Encoding(false));
    }

    /// <summary>Changes only one key of settings.json and keeps the rest as it is in the file.</summary>
    public static void SaveValue(string path, string key, JsonNode? value)
    {
        JsonObject obj;
        if (File.Exists(path))
        {
            try
            {
                obj = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject ?? throw new JsonException("not an object");
            }
            catch (JsonException ex)
            {
                throw new FormatException(path, ex);
            }
            var existing = obj.FirstOrDefault(p => Inv.Eq(p.Key, key)).Key ?? key;
            obj[existing] = value;
        }
        else
        {
            obj = new AppSettings().ToJson();
            obj[key] = value;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, obj.ToJsonString(Indented), new UTF8Encoding(false));
    }
}

/// <summary>Where every kind of data lives, next to the program or under DataFolder.</summary>
public sealed record DataPaths(string Base, string Data, string Runs, string PhpUpdates, string PhpBackups, string Downloads, string Workspaces, string Tools)
{
    public static DataPaths From(string baseFolder, AppSettings s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var data = s.DataFolder.Length == 0 ? baseFolder : Path.IsPathRooted(s.DataFolder) ? s.DataFolder : Path.Combine(baseFolder, s.DataFolder);
        return ForData(baseFolder, data);
    }

    public static DataPaths ForData(string baseFolder, string data) => new(baseFolder, data,
        Path.Combine(data, "Runs"), Path.Combine(data, "PhpUpdates"), Path.Combine(data, "PhpBackups"),
        Path.Combine(data, "Downloads"), Path.Combine(data, "Workspaces"), Path.Combine(data, "Tools"));
}
