using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using LibmpvIptvClient.Architecture.Application.Settings;
using LibmpvIptvClient.Diagnostics;

namespace LibmpvIptvClient.Architecture.Application.Updates;

/// <summary>
/// Metadata written next to a downloaded installer. It is self-describing: the release metadata is
/// stored inside, so a completed package can be offered again (even offline) without a network check.
/// </summary>
public sealed class UpdatePackageMetadata
{
    public string Channel { get; set; } = UpdateChannelOptions.StableTag;
    public string Version { get; set; } = "";
    public string FileName { get; set; } = "";
    /// <summary>"downloading" while a partial file exists, "completed" after verification and rename.</summary>
    public string State { get; set; } = "downloading";
    public long TotalBytes { get; set; }
    public string ETag { get; set; } = "";
    public string LastModified { get; set; } = "";
    public ReleaseInfo? Release { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class CompletedUpdatePackage
{
    public UpdatePackageMetadata Metadata { get; init; } = new();
    public string FilePath { get; init; } = "";
    public long SizeBytes { get; init; }

    /// <summary>The stored release info, or a minimal record built from the metadata when absent.</summary>
    public ReleaseInfo Release => Metadata.Release ?? new ReleaseInfo
    {
        Version = Metadata.Version,
        FileName = Metadata.FileName,
        Channel = Metadata.Channel,
        IsPrerelease = UpdateChannelOptions.IsPreview(Metadata.Channel),
    };
}

public sealed class PartialUpdatePackage
{
    public UpdatePackageMetadata Metadata { get; init; } = new();
    public string PartPath { get; init; } = "";
    public long BytesDownloaded { get; init; }
    public long TotalBytes { get; init; }
}

/// <summary>
/// Stores downloaded update installers per channel and version below
/// <c>%LOCALAPPDATA%\SrcBox\Updates\{stable|preview}\{version}\</c>. Stable and preview packages never
/// share a directory, so they cannot overwrite each other. A completed package stays on disk until it is
/// replaced by a newer one on the same channel or until the running build has caught up with it.
/// </summary>
public sealed class UpdatePackageStore
{
    public const string MetadataFileName = "package.json";
    public const string PartSuffix = ".part";
    private const string CompletedState = "completed";
    private const string DownloadingState = "downloading";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly object _gate = new();

    public static UpdatePackageStore Default { get; } = new(ResolveDefaultRoot());

    public string RootDirectory { get; }

    public UpdatePackageStore(string rootDirectory)
    {
        RootDirectory = rootDirectory ?? throw new ArgumentNullException(nameof(rootDirectory));
    }

    public static string ResolveDefaultRoot()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SrcBox", "Updates");

    public string GetPackageDirectory(UpdateChannel channel, string version)
        => Path.Combine(RootDirectory, UpdateChannelOptions.ToTag(channel), SanitizeSegment(version));

    public static string ResolveFileName(ReleaseInfo release)
    {
        var name = "";
        try { name = Path.GetFileName((release?.FileName ?? "").Trim()); } catch { }
        if (string.IsNullOrWhiteSpace(name)) name = "SrcBox_Update.exe";
        foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
        if (name.StartsWith(".")) name = "SrcBox_Update" + name;
        return name;
    }

    public string GetFinalPath(UpdateChannel channel, string version, string fileName)
        => Path.Combine(GetPackageDirectory(channel, version), ResolveFileName(new ReleaseInfo { FileName = fileName }));

    public string GetPartPath(UpdateChannel channel, string version, string fileName)
        => GetFinalPath(channel, version, fileName) + PartSuffix;

    public string GetMetadataPath(UpdateChannel channel, string version)
        => Path.Combine(GetPackageDirectory(channel, version), MetadataFileName);

    public UpdatePackageMetadata? TryReadMetadata(UpdateChannel channel, string version)
    {
        try
        {
            var path = GetMetadataPath(channel, version);
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path);
            var meta = JsonSerializer.Deserialize<UpdatePackageMetadata>(json, JsonOptions);
            if (meta == null) return null;
            if (!string.Equals(UpdateChannelOptions.Normalize(meta.Channel), UpdateChannelOptions.ToTag(channel), StringComparison.Ordinal))
                return null;
            if (!string.Equals((meta.Version ?? "").Trim(), (version ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                return null;
            return meta;
        }
        catch
        {
            return null;
        }
    }

    public void SaveMetadata(UpdateChannel channel, UpdatePackageMetadata metadata)
    {
        lock (_gate)
        {
            try
            {
                var dir = GetPackageDirectory(channel, metadata.Version);
                Directory.CreateDirectory(dir);
                metadata.UpdatedAt = DateTimeOffset.UtcNow;
                var path = Path.Combine(dir, MetadataFileName);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(metadata, JsonOptions));
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception ex)
            {
                Logger.Debug("[Update] 保存安装包元数据失败: " + ex.Message);
            }
        }
    }

    /// <summary>Creates and persists metadata for a package that is about to be downloaded.</summary>
    public UpdatePackageMetadata CreateMetadata(UpdateChannel channel, ReleaseInfo release, string fileName)
    {
        var meta = new UpdatePackageMetadata
        {
            Channel = UpdateChannelOptions.ToTag(channel),
            Version = release.Version ?? "",
            FileName = ResolveFileName(new ReleaseInfo { FileName = fileName }),
            State = DownloadingState,
            TotalBytes = 0,
            Release = CopyRelease(release, channel),
        };
        SaveMetadata(channel, meta);
        return meta;
    }

    public static ReleaseInfo CopyRelease(ReleaseInfo source, UpdateChannel channel)
    {
        return new ReleaseInfo
        {
            Version = source.Version ?? "",
            Notes = source.Notes ?? "",
            DownloadUrl = source.DownloadUrl ?? "",
            FileName = source.FileName ?? "",
            PublishedAt = source.PublishedAt,
            HtmlUrl = source.HtmlUrl ?? "",
            IsPrerelease = source.IsPrerelease || channel == UpdateChannel.Preview,
            Sha256 = source.Sha256 ?? "",
            Channel = UpdateChannelOptions.ToTag(channel),
        };
    }

    /// <summary>Returns the verified completed package for the offered release, or null.</summary>
    public CompletedUpdatePackage? TryGetCompleted(UpdateChannel channel, ReleaseInfo release)
    {
        try
        {
            var meta = TryReadMetadata(channel, release.Version);
            if (meta == null) return null;
            if (!string.Equals(meta.State, CompletedState, StringComparison.OrdinalIgnoreCase))
                return null;
            return ValidateCompleted(channel, meta);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Returns the resumable partial download for the offered release, or null.</summary>
    public PartialUpdatePackage? TryGetPartial(UpdateChannel channel, ReleaseInfo release)
    {
        try
        {
            var meta = TryReadMetadata(channel, release.Version);
            if (meta == null || !string.Equals(meta.State, DownloadingState, StringComparison.OrdinalIgnoreCase))
                return null;
            var fileName = ResolveFileName(meta.Release ?? release);
            var part = GetPartPath(channel, release.Version, fileName);
            if (!File.Exists(part)) return null;
            var length = new FileInfo(part).Length;
            if (length <= 0) return null;
            if (meta.TotalBytes > 0 && length > meta.TotalBytes) return null;
            return new PartialUpdatePackage
            {
                Metadata = meta,
                PartPath = part,
                BytesDownloaded = length,
                TotalBytes = meta.TotalBytes,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Validates a completed metadata record: file exists, size matches, SHA-256 matches when known.</summary>
    public CompletedUpdatePackage? ValidateCompleted(UpdateChannel channel, UpdatePackageMetadata meta)
    {
        try
        {
            if (!string.Equals(meta.State, CompletedState, StringComparison.OrdinalIgnoreCase)) return null;
            var fileName = ResolveFileName(meta.Release ?? new ReleaseInfo { FileName = meta.FileName });
            var path = GetFinalPath(channel, meta.Version, fileName);
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            if (meta.TotalBytes > 0 && info.Length != meta.TotalBytes)
            {
                // A truncated/overwritten installer must not be offered; drop it so it downloads again.
                Discard(channel, meta.Version);
                return null;
            }
            var sha = meta.Release?.Sha256 ?? "";
            if (!string.IsNullOrWhiteSpace(sha) && !HashMatches(path, sha))
            {
                // A corrupted package must never be offered for installation; drop it so it is downloaded again.
                Discard(channel, meta.Version);
                return null;
            }
            return new CompletedUpdatePackage { Metadata = meta, FilePath = path, SizeBytes = info.Length };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Renames the verified part file to its final name and marks the metadata completed.</summary>
    public CompletedUpdatePackage? MarkCompleted(UpdateChannel channel, string version, string fileName, UpdatePackageMetadata meta)
    {
        lock (_gate)
        {
            try
            {
                var finalPath = GetFinalPath(channel, version, fileName);
                var partPath = finalPath + PartSuffix;
                if (!File.Exists(partPath)) return null;
                if (File.Exists(finalPath)) File.Delete(finalPath);
                File.Move(partPath, finalPath);
                meta.FileName = ResolveFileName(new ReleaseInfo { FileName = fileName });
                meta.Version = version;
                meta.Channel = UpdateChannelOptions.ToTag(channel);
                meta.State = CompletedState;
                meta.TotalBytes = new FileInfo(finalPath).Length;
                SaveMetadata(channel, meta);
                return ValidateCompleted(channel, meta);
            }
            catch (Exception ex)
            {
                Logger.Debug("[Update] 完成安装包落盘失败: " + ex.Message);
                return null;
            }
        }
    }

    public void Discard(UpdateChannel channel, string version)
    {
        lock (_gate)
        {
            try
            {
                var dir = GetPackageDirectory(channel, version);
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex)
            {
                Logger.Debug("[Update] 清理安装包目录失败: " + ex.Message);
            }
        }
    }

    public void Discard(UpdateChannel channel, UpdatePackageMetadata meta)
    {
        if (meta != null) Discard(channel, meta.Version ?? "");
    }

    /// <summary>Deletes packages (completed or partial) on this channel older than <paramref name="keepVersion"/>.</summary>
    public void CleanupOlderInChannel(UpdateChannel channel, string keepVersion)
    {
        foreach (var (ver, meta) in EnumerateChannel(channel))
        {
            if (ver.Length == 0) continue;
            if (SemanticVersion.Compare(ver, keepVersion) < 0)
            {
                Discard(channel, ver);
                Logger.Info($"[Update] 已自动清理旧安装包 {UpdateChannelOptions.ToTag(channel)}/{ver}");
            }
        }
    }

    /// <summary>Deletes only partial downloads on this channel older than <paramref name="keepVersion"/>.</summary>
    public void CleanupOlderPartials(UpdateChannel channel, string keepVersion)
    {
        foreach (var (ver, meta) in EnumerateChannel(channel))
        {
            if (ver.Length == 0) continue;
            if (!string.Equals(meta.State, DownloadingState, StringComparison.OrdinalIgnoreCase)) continue;
            if (SemanticVersion.Compare(ver, keepVersion) < 0) Discard(channel, ver);
        }
    }

    /// <summary>
    /// Removes every package whose version is not newer than the running build (already installed or
    /// obsolete). Runs at startup; a package still locked by a finishing installer is retried next launch.
    /// </summary>
    public void CleanupObsolete(string? currentVersion)
    {
        if (!SemanticVersion.TryParse(currentVersion, out _)) return;
        foreach (var channel in new[] { UpdateChannel.Stable, UpdateChannel.Preview })
        {
            foreach (var (ver, meta) in EnumerateChannel(channel))
            {
                if (ver.Length == 0) continue;
                if (SemanticVersion.TryParse(ver, out _) && SemanticVersion.Compare(ver, currentVersion) <= 0)
                {
                    Discard(channel, ver);
                    Logger.Info($"[Update] 已清理过期安装包 {UpdateChannelOptions.ToTag(channel)}/{ver}");
                }
            }
        }
    }

    /// <summary>The newest verified completed package on the channel, optionally only newer than a version.</summary>
    public CompletedUpdatePackage? FindLatestCompleted(UpdateChannel channel, string? newerThanVersion = null)
    {
        CompletedUpdatePackage? best = null;
        string bestVersion = "";
        foreach (var (ver, meta) in EnumerateChannel(channel))
        {
            if (ver.Length == 0 || !string.Equals(meta.State, CompletedState, StringComparison.OrdinalIgnoreCase)) continue;
            if (newerThanVersion != null && !SemanticVersion.IsNewer(ver, newerThanVersion)) continue;
            var pkg = ValidateCompleted(channel, meta);
            if (pkg == null) continue;
            if (best == null || SemanticVersion.Compare(ver, bestVersion) > 0)
            {
                best = pkg;
                bestVersion = ver;
            }
        }
        return best;
    }

    private IEnumerable<(string Version, UpdatePackageMetadata Metadata)> EnumerateChannel(UpdateChannel channel)
    {
        var channelDir = Path.Combine(RootDirectory, UpdateChannelOptions.ToTag(channel));
        if (!Directory.Exists(channelDir)) yield break;
        string[] dirs;
        try { dirs = Directory.GetDirectories(channelDir); }
        catch { yield break; }
        foreach (var dir in dirs)
        {
            var ver = Path.GetFileName(dir);
            var meta = TryReadMetadata(channel, ver);
            if (meta != null) yield return (ver, meta);
        }
    }

    private static bool HashMatches(string path, string expectedHex)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var hash = SHA256.HashData(stream);
            var actual = Convert.ToHexString(hash);
            return string.Equals(actual, expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string SanitizeSegment(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase)) text = text.Substring(1);
        var chars = text.Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' ? c : '_').ToArray();
        var result = new string(chars).Trim('.');
        if (result.Length == 0) result = "_";
        if (result.Length > 64) result = result.Substring(0, 64);
        return result;
    }
}
