using System.Text.Json;

namespace LenovoBiosManager.Core;

public enum DifferenceKind { Changed, Missing, Extra, Ambiguous }
public sealed record SettingDifference(string Name, DifferenceKind Kind, string? Reference, string? Current);
public sealed record ComparisonReport(string ReferenceModel, string CurrentModel,
    string ReferenceBios, string CurrentBios, bool SameModel, bool SameBios,
    int MatchingSettings, SettingDifference[] Differences, string[] Warnings,
    bool Complete)
{
    public bool Compliant => Complete && SameModel && Differences.Length == 0;
}
public static class ProfileComparison
{
    private const int MaxSnapshotBytes = 8 * 1024 * 1024;
    private const int MaxSettings = 20000;
    public static Inventory LoadSnapshot(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length == 0 || stream.Length > MaxSnapshotBytes)
            throw new InvalidDataException("Snapshot is empty or exceeds 8 MiB.");
        var snapshot = JsonSerializer.Deserialize<Inventory>(stream, Codec.Json)
            ?? throw new InvalidDataException("Missing inventory object.");
        ValidateSnapshot(snapshot);
        return snapshot;
    }
    private static void ValidateSnapshot(Inventory snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.Manufacturer) || !snapshot.IsLenovo ||
            string.IsNullOrWhiteSpace(snapshot.Model) || snapshot.Model == "Unknown" ||
            string.IsNullOrWhiteSpace(snapshot.BiosVersion) ||
            snapshot.Settings is null || snapshot.Settings.Length == 0 ||
            snapshot.Settings.Length > MaxSettings || snapshot.Classes is null ||
            snapshot.Warnings is null)
            throw new InvalidDataException("Incomplete or unsupported Lenovo inventory.");
        foreach (var setting in snapshot.Settings)
        {
            if (setting is null || string.IsNullOrWhiteSpace(setting.Name) ||
                setting.Value is null || setting.Raw is null ||
                setting.Name.Any(char.IsControl))
                throw new InvalidDataException("Invalid setting record in snapshot.");
        }
    }
    public static ComparisonReport Compare(Inventory reference, Inventory current)
    {
        ValidateSnapshot(reference);
        ValidateSnapshot(current);
        var baseline = reference.Settings.GroupBy(s=>s.Name,StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var observed = current.Settings.GroupBy(s=>s.Name,StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var diffs = new List<SettingDifference>();
        var warnings = new List<string>();
        bool sameModel = reference.Model.Equals(current.Model,StringComparison.OrdinalIgnoreCase);
        bool sameBios = reference.BiosVersion.Equals(current.BiosVersion,StringComparison.OrdinalIgnoreCase) &&
            !reference.BiosVersion.Equals("Unknown",StringComparison.OrdinalIgnoreCase);
        if (!sameModel) warnings.Add("Different machine models; comparison is informational, not compliance.");
        if (!sameBios) warnings.Add("Firmware versions differ or are unknown; review compatibility.");
        if (reference.Warnings.Length > 0) warnings.Add("Reference inventory reported WMI warnings.");
        if (current.Warnings.Length > 0) warnings.Add("Current inventory reported WMI warnings.");
        int matching = 0;
        foreach (string name in baseline.Keys.Union(observed.Keys,StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal))
        {
            baseline.TryGetValue(name,out var oldRows);
            observed.TryGetValue(name,out var newRows);
            if ((oldRows?.Length ?? 0) > 1 || (newRows?.Length ?? 0) > 1)
            {
                diffs.Add(new(name,DifferenceKind.Ambiguous,null,null));
                continue;
            }
            string? before = oldRows?.Single().Value;
            string? after = newRows?.Single().Value;
            if (oldRows is null) diffs.Add(new(name,DifferenceKind.Extra,null,after));
            else if (newRows is null) diffs.Add(new(name,DifferenceKind.Missing,before,null));
            else if (!string.Equals(before,after,StringComparison.Ordinal)) diffs.Add(new(name,DifferenceKind.Changed,before,after));
            else matching++;
        }
        bool complete = reference.Warnings.Length == 0 && current.Warnings.Length == 0 &&
            sameBios && !diffs.Any(d=>d.Kind == DifferenceKind.Ambiguous);
        return new(reference.Model,current.Model,reference.BiosVersion,current.BiosVersion,
            sameModel,sameBios,matching,diffs.ToArray(),warnings.ToArray(),complete);
    }
    public static readonly JsonSerializerOptions ReportJson = new(Codec.Json)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };
}
