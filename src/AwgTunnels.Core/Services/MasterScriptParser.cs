using System.Text.Json;
using AwgTunnels.Core.Models;

namespace AwgTunnels.Core.Services;

public static class MasterScriptParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static ServerInfoResult ParseInfo(string output)
    {
        var json = ExtractJsonObject(output);
        return JsonSerializer.Deserialize<ServerInfoResult>(json, JsonOptions)
               ?? throw new InvalidDataException("Empty server info JSON payload.");
    }

    public static WgKeyEnsureResult ParseWgKeyEnsure(string output)
    {
        var json = ExtractJsonObject(output);
        return JsonSerializer.Deserialize<WgKeyEnsureResult>(json, JsonOptions)
               ?? throw new InvalidDataException("Empty wg key-ensure JSON payload.");
    }

    public static string ExtractJsonObject(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            throw new InvalidDataException("Master script produced empty output.");

        // Prefer the last line starting with '{' in case warnings or motd precede JSON.
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
                return trimmed;
        }

        var firstBrace = output.IndexOf('{');
        var lastBrace = output.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
            return output[firstBrace..(lastBrace + 1)];

        throw new InvalidDataException($"No JSON object found in master script output: {output.Trim()}");
    }
}
