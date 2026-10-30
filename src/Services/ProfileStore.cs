using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using Clicky.Models;

namespace Clicky.Services;

public sealed record ProfileSummary(string Name, DateTimeOffset SavedAtUtc, int RowCount, string? Shortcut = null);

public sealed record ProfileLoadResult(bool Success, Profile? Profile, string? Error);

public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly LogService _log;
    private readonly IVirtualDesktopMetrics _desktop;
    private readonly object _ioGate = new();

    public event Action<IReadOnlyList<string>>? WarningsSeen;

    public string ProfilesDirectory { get; }

    public ProfileStore(LogService log, IVirtualDesktopMetrics desktop,
        string? profilesDirectoryOverride = null)
    {
        _log = log;
        _desktop = desktop;
        ProfilesDirectory = string.IsNullOrWhiteSpace(profilesDirectoryOverride)
            ? Infrastructure.AppPaths.ProfilesDirectory
            : profilesDirectoryOverride!;
    }

    public IReadOnlyList<ProfileSummary> LoadOrScan()
    {
        var summaries = new List<ProfileSummary>();
        var warnings = new List<string>();
        try
        {
            Directory.CreateDirectory(ProfilesDirectory);
            foreach (string path in Directory.GetFiles(ProfilesDirectory, "*.json")
                         .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                var result = TryReadFile(path, expectedName: name);
                if (result.Success && result.Profile is not null)
                {
                    summaries.Add(new ProfileSummary(
                        name, result.Profile.SavedAtUtc, result.Profile.Rows.Count, result.Profile.Shortcut));
                }
                else
                {
                    warnings.Add(name);
                    _log.Warn($"Skipping malformed profile '{Path.GetFileName(path)}': {result.Error}");
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error("Profile folder scan failed.", ex);
        }

        if (warnings.Count > 0)
        {
            try { WarningsSeen?.Invoke(warnings); } catch { }
        }
        return summaries;
    }

    public ProfileLoadResult Read(string name)
    {
        string path;
        try
        {
            path = Path.Combine(ProfilesDirectory, name + ".json");
        }
        catch (Exception ex)
        {
            return new ProfileLoadResult(false, null, $"Invalid profile name: {ex.Message}");
        }

        var result = TryReadFile(path, expectedName: name);
        return result.Success
            ? result
            : new ProfileLoadResult(false, null, result.Error);
    }

    private ProfileLoadResult TryReadFile(string path, string? expectedName = null)
    {
        lock (_ioGate)
        {
            try
            {
                if (!File.Exists(path))
                    return new ProfileLoadResult(false, null, "File not found.");

                using var stream = File.OpenRead(path);
                var dto = JsonSerializer.Deserialize<ProfileFileDto>(stream, SerializerOptions);
                if (dto is null)
                    return new ProfileLoadResult(false, null, "Empty file.");

                var result = ValidateAndMap(dto);
                if (result.Success && result.Profile is not null
                    && expectedName is not null
                    && !string.Equals(result.Profile.Name, expectedName, StringComparison.OrdinalIgnoreCase))
                {
                    _log.Warn(
                        $"Profile '{expectedName}' declares name '{result.Profile.Name}' inside the file; "
                        + "the filename wins as the identity anchor.");
                    result.Profile.Name = expectedName;
                }
                return result;
            }
            catch (JsonException ex)
            {
                return new ProfileLoadResult(false, null, $"Invalid JSON: {ex.Message}");
            }
            catch (Exception ex)
            {
                return new ProfileLoadResult(false, null, ex.Message);
            }
        }
    }

    private ProfileLoadResult ValidateAndMap(ProfileFileDto dto)
    {
        if (dto.SchemaVersion != Profile.CurrentSchemaVersion)
            return new ProfileLoadResult(false, null,
                $"Unsupported schemaVersion {dto.SchemaVersion} (expected {Profile.CurrentSchemaVersion}).");
        if (dto.RunSettings is null || dto.Humanization is null || dto.Rows is null)
            return new ProfileLoadResult(false, null, "Missing required sections.");

        var bounds = _desktop.PhysicalBounds;
        var problems = new List<string>();

        var runSettings = new RunSettings
        {
            Mode = dto.RunSettings.Mode,
            CycleCount = dto.RunSettings.CycleCount,
            DurationSeconds = dto.RunSettings.DurationSeconds,
            AbortOnManualMove = dto.RunSettings.AbortOnManualMove,
            StartDelaySeconds = dto.RunSettings.StartDelaySeconds,
            InputMethod = dto.RunSettings.InputMethod,
        };
        problems.AddRange(runSettings.Validate());

        var movement = new MovementDefaults
        {
            SpeedMode = dto.Movement?.SpeedMode ?? SpeedMode.RealTime,
            FixedSpeedPxPerSec = dto.Movement?.FixedSpeedPxPerSec ?? 500,
            RealTimeScale = dto.Movement?.RealTimeScale ?? 1.0,
        };
        problems.AddRange(movement.Validate());

        var humanization = new HumanizationSettings
        {
            DelayJitterEnabled = dto.Humanization.DelayJitterEnabled,
            JitterPercent = dto.Humanization.JitterPercent,
            PositionOffsetEnabled = dto.Humanization.PositionOffsetEnabled,
            OffsetRadiusPx = dto.Humanization.OffsetRadiusPx,
        };
        problems.AddRange(humanization.Validate());

        var rows = new List<ActionRow>();
        var seenIds = new HashSet<Guid>();
        foreach (var rowDto in dto.Rows)
        {
            ActionRow? row = rowDto switch
            {
                ClickRowDto click => MapRow(click),
                MoveRowDto move => MapRow(move),
                KeyRowDto key => MapRow(key, problems),
                _ => null,
            };
            if (row is null)
            {
                problems.Add("Unknown or missing rowType.");
                continue;
            }
            if (!seenIds.Add(row.Id))
                problems.Add($"Duplicate row id {row.Id}.");
            row.Enabled = rowDto.Enabled;
            row.Group = string.IsNullOrWhiteSpace(rowDto.Group)
                ? null
                : rowDto.Group.Trim()[..Math.Min(rowDto.Group.Trim().Length, ActionRow.MaxGroupNameLength)];
            problems.AddRange(row.Validate(bounds));
            rows.Add(row);
        }

        if (problems.Count > 0)
            return new ProfileLoadResult(false, null, string.Join(" ", problems));

        // A bad hand-edited shortcut must not make the whole profile unloadable: drop it.
        string? shortcut = null;
        if (!string.IsNullOrWhiteSpace(dto.Shortcut))
        {
            if (ShortcutParser.TryParse(dto.Shortcut, out _, out _, out string normalizedShortcut, out string shortcutError))
                shortcut = normalizedShortcut;
            else
                _log.Warn($"Ignoring invalid shortcut '{dto.Shortcut}' in profile '{dto.Name}': {shortcutError}");
        }

        return new ProfileLoadResult(true, new Profile
        {
            Shortcut = shortcut,
            Name = dto.Name ?? string.Empty,
            SchemaVersion = dto.SchemaVersion,
            Rows = rows,
            RunSettings = runSettings,
            Humanization = humanization,
            Movement = movement,
            SavedAtUtc = dto.SavedAtUtc,
        }, null);
    }

    private static ClickRow MapRow(ClickRowDto dto)
        => new()
        {
            Id = dto.Id,
            X = dto.X,
            Y = dto.Y,
            DelayMs = dto.DelayMs,
            Origin = dto.Origin,
            Button = dto.Button,
        };

    private static KeyRow MapRow(KeyRowDto dto, List<string> problems)
    {
        var keys = new List<System.Windows.Input.Key>();
        foreach (string name in dto.Keys ?? new List<string>())
        {
            if (KeyNames.TryParse(name, out var key))
                keys.Add(key);
            else
                problems.Add($"Unknown key name '{name}'.");
        }
        return new KeyRow
        {
            Id = dto.Id,
            X = dto.X,
            Y = dto.Y,
            DelayMs = dto.DelayMs,
            Origin = dto.Origin,
            Keys = keys,
            Mode = dto.Mode,
            HoldMs = dto.HoldMs,
            GapMs = dto.GapMs,
        };
    }

    private static MoveRow MapRow(MoveRowDto dto)
        => new()
        {
            Id = dto.Id,
            X = dto.X,
            Y = dto.Y,
            DelayMs = dto.DelayMs,
            Origin = dto.Origin,
            SpeedMode = dto.SpeedMode,
            FixedSpeedPxPerSec = dto.FixedSpeedPxPerSec,
            RealTimeScale = dto.RealTimeScale,
            EndClickButton = dto.EndClickButton,
            StartClickButton = dto.StartClickButton,
            Points = dto.Points?
                .Select(p => new PointSample(p.X, p.Y, p.TOffsetMs))
                .ToList() ?? new List<PointSample>(),
        };

    public bool TrySave(Profile profile, out string error)
    {
        error = string.Empty;
        if (!Profile.TryValidateName(profile.Name, out var nameError))
        {
            error = nameError;
            return false;
        }

        var dto = ToDto(profile);
        string target;
        string tmp;
        try
        {
            Directory.CreateDirectory(ProfilesDirectory);
            target = Path.Combine(ProfilesDirectory, profile.Name + ".json");
            tmp = target + ".tmp";
        }
        catch (Exception ex)
        {
            error = $"Cannot access profiles folder '{ProfilesDirectory}': {ex.Message}";
            return false;
        }

        try
        {
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(dto, SerializerOptions);
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(payload);
                stream.Flush(true);
            }

            lock (_ioGate)
            {
                if (File.Exists(target))
                    File.Replace(tmp, target, destinationBackupFileName: null);
                else
                    File.Move(tmp, target);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = $"Saving profile '{profile.Name}' to '{ProfilesDirectory}' failed: {ex.Message}";
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return false;
        }
    }

    internal static ProfileFileDto ToDto(Profile profile)
        => new()
        {
            SchemaVersion = profile.SchemaVersion,
            Name = profile.Name,
            SavedAtUtc = profile.SavedAtUtc,
            Shortcut = profile.Shortcut,
            RunSettings = new RunSettingsFileDto
            {
                Mode = profile.RunSettings.Mode,
                CycleCount = profile.RunSettings.CycleCount,
                DurationSeconds = profile.RunSettings.DurationSeconds,
                AbortOnManualMove = profile.RunSettings.AbortOnManualMove,
                StartDelaySeconds = profile.RunSettings.StartDelaySeconds,
                InputMethod = profile.RunSettings.InputMethod,
            },
            Movement = new MovementFileDto
            {
                SpeedMode = profile.Movement.SpeedMode,
                FixedSpeedPxPerSec = profile.Movement.FixedSpeedPxPerSec,
                RealTimeScale = profile.Movement.RealTimeScale,
            },
            Humanization = new HumanizationFileDto
            {
                DelayJitterEnabled = profile.Humanization.DelayJitterEnabled,
                JitterPercent = profile.Humanization.JitterPercent,
                PositionOffsetEnabled = profile.Humanization.PositionOffsetEnabled,
                OffsetRadiusPx = profile.Humanization.OffsetRadiusPx,
            },
            Rows = profile.Rows.Select(r =>
            {
                switch (r)
                {
                    case KeyRow k:
                        return (RowFileDto)new KeyRowDto
                        {
                            Id = k.Id,
                            X = k.X,
                            Y = k.Y,
                            DelayMs = k.DelayMs,
                            Origin = k.Origin,
                            Keys = k.Keys.Select(KeyNames.Display).ToList(),
                            Mode = k.Mode,
                            HoldMs = k.HoldMs,
                            GapMs = k.GapMs,
                        };
                    case MoveRow m:
                        return (RowFileDto)new MoveRowDto
                        {
                            Id = m.Id,
                            X = m.X,
                            Y = m.Y,
                            DelayMs = m.DelayMs,
                            Origin = m.Origin,
                            SpeedMode = m.SpeedMode,
                            FixedSpeedPxPerSec = m.FixedSpeedPxPerSec,
                            RealTimeScale = m.RealTimeScale,
                            EndClickButton = m.EndClickButton,
                            StartClickButton = m.StartClickButton,
                            Points = m.Points.Select(p => new PointSampleFileDto
                            {
                                X = p.X,
                                Y = p.Y,
                                TOffsetMs = p.TOffsetMs,
                            }).ToList(),
                        };
                    default:
                        var c = (ClickRow)r;
                        return (RowFileDto)new ClickRowDto
                        {
                            Id = c.Id,
                            X = c.X,
                            Y = c.Y,
                            DelayMs = c.DelayMs,
                            Origin = c.Origin,
                            Button = c.Button,
                        };
                }
            }).Zip(profile.Rows, (dto, r) =>
            {
                dto.Enabled = r.Enabled;
                dto.Group = r.Group;
                return dto;
            }).ToList(),
        };
}

public sealed class ProfileFileDto
{
    public int SchemaVersion { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset SavedAtUtc { get; set; }
    public string? Shortcut { get; set; }
    public RunSettingsFileDto RunSettings { get; set; } = new();
    public HumanizationFileDto Humanization { get; set; } = new();
    public MovementFileDto? Movement { get; set; }
    public List<RowFileDto>? Rows { get; set; }
}

public sealed class RunSettingsFileDto
{
    public RunMode Mode { get; set; } = RunMode.Infinite;
    public uint CycleCount { get; set; } = 1;
    public double DurationSeconds { get; set; } = 60;
    public bool AbortOnManualMove { get; set; }
    public int StartDelaySeconds { get; set; } = 5;
    public InputInjectionMethod InputMethod { get; set; } = InputInjectionMethod.SendInput;
}

public sealed class MovementFileDto
{
    public SpeedMode SpeedMode { get; set; } = SpeedMode.RealTime;
    public double FixedSpeedPxPerSec { get; set; } = 500;
    public double RealTimeScale { get; set; } = 1.0;
}

public sealed class HumanizationFileDto
{
    public bool DelayJitterEnabled { get; set; }
    public int JitterPercent { get; set; } = 20;
    public bool PositionOffsetEnabled { get; set; }
    public double OffsetRadiusPx { get; set; } = 10;
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "rowType")]
[JsonDerivedType(typeof(ClickRowDto), "Click")]
[JsonDerivedType(typeof(MoveRowDto), "Move")]
[JsonDerivedType(typeof(KeyRowDto), "Key")]
public abstract class RowFileDto
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int X { get; set; }
    public int Y { get; set; }
    public int DelayMs { get; set; }
    public RowOrigin Origin { get; set; } = RowOrigin.Manual;
    public bool Enabled { get; set; } = true;
    public string? Group { get; set; }
}

public sealed class ClickRowDto : RowFileDto
{
    public MouseButton Button { get; set; } = MouseButton.Left;
}

public sealed class KeyRowDto : RowFileDto
{
    public List<string>? Keys { get; set; }
    public KeyMode Mode { get; set; } = KeyMode.Sequence;
    public int HoldMs { get; set; } = KeyRow.DefaultHoldMs;
    public int GapMs { get; set; } = KeyRow.DefaultGapMs;
}

public sealed class MoveRowDto : RowFileDto
{
    public SpeedMode SpeedMode { get; set; } = SpeedMode.Fixed;
    public double FixedSpeedPxPerSec { get; set; } = 500;
    public double RealTimeScale { get; set; } = 1.0;
    public MouseButton? EndClickButton { get; set; }
    public MouseButton? StartClickButton { get; set; }
    public List<PointSampleFileDto>? Points { get; set; }
}

public sealed class PointSampleFileDto
{
    public int X { get; set; }
    public int Y { get; set; }
    public int TOffsetMs { get; set; }
}
