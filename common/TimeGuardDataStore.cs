using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TimeGuard.Common;

public sealed class TimeGuardDataStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public TimeGuardDataStore(string? baseDirectory = null)
    {
        BaseDirectory = TimeGuardPaths.ResolveBaseDirectory(baseDirectory);
        RulesFilePath = Path.Combine(BaseDirectory, "rules.json");
        StateFilePath = Path.Combine(BaseDirectory, "state.json");
    }

    public string BaseDirectory { get; }

    public string RulesFilePath { get; }

    public string StateFilePath { get; }

    public void EnsureDataDirectory()
    {
        Directory.CreateDirectory(BaseDirectory);
    }

    public RulesDocument LoadRules()
    {
        var document = ReadJsonFile<RulesDocument>(RulesFilePath);
        document.Rules ??= new List<ProcessRule>();
        return document;
    }

    public void SaveRules(RulesDocument document)
    {
        EnsureDataDirectory();
        WriteJsonAtomically(RulesFilePath, document);
    }

    public UsageState LoadState()
    {
        var state = ReadJsonFile<UsageState>(StateFilePath);
        state.LocalDate = LocalDateKey.IsValid(state.LocalDate)
            ? state.LocalDate
            : LocalDateKey.FromDateTime(DateTime.Now);

        state.UsedMinutesByRule = state.UsedMinutesByRule is null
            ? new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, double>(state.UsedMinutesByRule, StringComparer.OrdinalIgnoreCase);

        state.ActiveProcesses ??= new List<ActiveProcessState>();
        return state;
    }

    public void SaveState(UsageState state)
    {
        EnsureDataDirectory();
        WriteJsonAtomically(StateFilePath, state);
    }

    private static T ReadJsonFile<T>(string path)
        where T : new()
    {
        if (!File.Exists(path))
        {
            return new T();
        }

        var content = File.ReadAllText(path, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(content))
        {
            return new T();
        }

        try
        {
            return JsonSerializer.Deserialize<T>(content, JsonOptions) ?? new T();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid JSON file '{path}': {ex.Message}", ex);
        }
    }

    private static void WriteJsonAtomically<T>(string path, T document)
    {
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(document, JsonOptions);

        File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, path, overwrite: true);
    }
}
