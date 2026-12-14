using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DynamicIsland.Services;

/// <summary>Declarative extensions only. A manifest never loads an assembly or starts a process.</summary>
public static class CommandPlugins
{
    public sealed class Manifest
    {
        public int SchemaVersion { get; set; }
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public List<WebAction> Actions { get; set; } = [];
    }

    public sealed class WebAction
    {
        public string Title { get; set; } = "";
        public string Url { get; set; } = "";
        public List<string> Keywords { get; set; } = [];
    }

    public sealed record Loaded(string Path, Manifest? Plugin, string? Error);

    public static string Folder => Path.Combine(Path.GetDirectoryName(Settings.FilePath)!, "plugins");

    public static IReadOnlyList<Loaded> Discover(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var result = new List<Loaded>();
        string[] paths;
        try { paths = Directory.GetFiles(folder, "*.json", SearchOption.TopDirectoryOnly).Take(101).ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return [new Loaded(folder, null, ex.Message)]; }
        foreach (var path in paths)
        {
            if (result.Count == 100) break;
            try
            {
                var info = new FileInfo(path);
                if (info.Length > 64 * 1024) throw new InvalidDataException("Manifest exceeds 64 KB.");
                var json = File.ReadAllText(path);
                result.Add(new Loaded(path, Parse(json), null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                result.Add(new Loaded(path, null, ex.Message));
            }
        }
        return result;
    }

    public static Manifest Parse(string json)
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            MaxDepth = 8,
        }) ?? throw new InvalidDataException("Empty manifest.");
        if (manifest.SchemaVersion != 1 || !Regex.IsMatch(manifest.Id ?? "", "^[a-z0-9][a-z0-9.-]{2,63}$") ||
            !Plain(manifest.Name, 64) || manifest.Actions is not { Count: > 0 and <= 16 })
            throw new InvalidDataException("Invalid plugin id, name, version, or action count.");
        foreach (var action in manifest.Actions)
        {
            if (action is null || !Plain(action.Title, 80) || action.Keywords is null || action.Keywords.Count > 12 ||
                action.Keywords.Any(word => !Plain(word, 40)) ||
                !Uri.TryCreate(action.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
                !string.IsNullOrEmpty(url.UserInfo) || string.IsNullOrEmpty(url.Host))
                throw new InvalidDataException("Only named HTTPS web actions with short search terms are supported.");
        }
        return manifest;
    }

    private static bool Plain(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);
}
