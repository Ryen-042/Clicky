using System.IO;
using System.Windows;
using Clicky.Models;
using Clicky.Services;
using Xunit;

namespace Clicky.Tests;

public sealed class ProfileSerializationTests : IDisposable
{
    private static readonly Rect DesktopBounds = new(-1920, -1080, 5760, 2160);

    private readonly string _dir;
    private readonly LogService _log;
    private readonly ProfileStore _store;

    public ProfileSerializationTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "clicky-tests-" + Guid.NewGuid().ToString("N"));
        _log = new LogService();
        _store = new ProfileStore(_log, new FixedDesktop(DesktopBounds), profilesDirectoryOverride: _dir);
    }

    public void Dispose()
    {
        _log.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void SaveThenRead_PreservesRowsAndSettings()
    {
        var moveRow = new MoveRow
        {
            X = 800,
            Y = 600,
            DelayMs = 120,
            Origin = RowOrigin.Recorded,
            SpeedMode = SpeedMode.Fixed,
            FixedSpeedPxPerSec = 1500,
            EndClickButton = MouseButton.Right,
            StartClickButton = MouseButton.Left,
            Points =
            [
                new PointSample(500, 300, 0),
                new PointSample(650, 450, 90),
                new PointSample(800, 600, 180),
            ],
        };
        var clickRow = new ClickRow
        {
            X = -1,
            Y = -1,
            DelayMs = 40,
            Origin = RowOrigin.Manual,
            Button = MouseButton.X2,
        };

        var original = new Profile
        {
            Name = "Round Trip",
            Rows = [moveRow, clickRow],
            RunSettings = new RunSettings
            {
                Mode = RunMode.Cycles,
                CycleCount = 3,
                DurationSeconds = 12,
                AbortOnManualMove = true,
                InputMethod = InputInjectionMethod.NativeSyscall,
            },
            Humanization = new HumanizationSettings
            {
                DelayJitterEnabled = true,
                JitterPercent = 35,
                PositionOffsetEnabled = true,
                OffsetRadiusPx = 7.5,
            },
        };

        Assert.True(_store.TrySave(original, out string saveError), saveError);

        var result = _store.Read("Round Trip");
        Assert.True(result.Success);
        Assert.NotNull(result.Profile);

        var loaded = result.Profile;
        Assert.Equal(original.Name, loaded.Name);
        Assert.Equal(Profile.CurrentSchemaVersion, loaded.SchemaVersion);

        Assert.Equal(2, loaded.Rows.Count);

        var loadedMove = Assert.IsType<MoveRow>(loaded.Rows[0]);
        Assert.Equal(moveRow.Id, loadedMove.Id);
        Assert.Equal(800, loadedMove.X);
        Assert.Equal(600, loadedMove.Y);
        Assert.Equal(120, loadedMove.DelayMs);
        Assert.Equal(RowOrigin.Recorded, loadedMove.Origin);
        Assert.Equal(SpeedMode.Fixed, loadedMove.SpeedMode);
        Assert.Equal(1500, loadedMove.FixedSpeedPxPerSec);
        Assert.Equal(MouseButton.Right, loadedMove.EndClickButton);
        Assert.Equal(MouseButton.Left, loadedMove.StartClickButton);
        Assert.Equal(3, loadedMove.Points.Count);
        Assert.Equal(new PointSample(650, 450, 90), loadedMove.Points[1]);

        var loadedClick = Assert.IsType<ClickRow>(loaded.Rows[1]);
        Assert.Equal(clickRow.Id, loadedClick.Id);
        Assert.Equal(-1, loadedClick.X);
        Assert.Equal(-1, loadedClick.Y);
        Assert.Equal(MouseButton.X2, loadedClick.Button);

        Assert.Equal(RunMode.Cycles, loaded.RunSettings.Mode);
        Assert.Equal(3u, loaded.RunSettings.CycleCount);
        Assert.Equal(12, loaded.RunSettings.DurationSeconds);
        Assert.True(loaded.RunSettings.AbortOnManualMove);
        Assert.Equal(InputInjectionMethod.NativeSyscall, loaded.RunSettings.InputMethod);

        Assert.True(loaded.Humanization.DelayJitterEnabled);
        Assert.Equal(35, loaded.Humanization.JitterPercent);
        Assert.True(loaded.Humanization.PositionOffsetEnabled);
        Assert.Equal(7.5, loaded.Humanization.OffsetRadiusPx);
    }

    [Fact]
    public void LoadOrScan_SkipsMalformedFiles_AndReportsThem()
    {
        Assert.True(_store.TrySave(MakeProfile("Good"), out string error));
        File.WriteAllText(Path.Combine(_dir, "Broken.json"), "{ this is not json ");
        File.WriteAllText(
            Path.Combine(_dir, "Truncated.json"),
            """{ "schemaVersion": 1, "name": "Truncated", "rows": [ """);

        bool warned = false;
        _store.WarningsSeen += warnings => warned = warnings.Count == 2;

        var summaries = _store.LoadOrScan();

        Assert.Single(summaries);
        Assert.Equal("Good", summaries[0].Name);
        Assert.True(warned, "Malformed files were not reported through WarningsSeen.");
    }

    [Fact]
    public void Read_RejectsWrongSchemaVersion()
    {
        Assert.True(_store.TrySave(MakeProfile("Future"), out _));

        string path = Path.Combine(_dir, "Future.json");
        string json = File.ReadAllText(path).Replace("\"schemaVersion\": 1", "\"schemaVersion\": 999");
        Assert.NotEqual(File.ReadAllText(path), json);
        File.WriteAllText(path, json);

        var result = _store.Read("Future");

        Assert.False(result.Success);
        Assert.Contains("Unsupported schemaVersion 999", result.Error);
    }

    [Fact]
    public void MoveRowWithoutDragFields_LoadsAsPlainMove()
    {
        Assert.True(_store.TrySave(MakeProfile("Legacy"), out string saveError), saveError);

        string path = Path.Combine(_dir, "Legacy.json");
        string json = File.ReadAllText(path)
            .Replace("\"endClickButton\": null", "")
            .Replace("\"startClickButton\": null", "");
        File.WriteAllText(path, json);

        var result = _store.Read("Legacy");
        Assert.True(result.Success);
        Assert.NotNull(result.Profile);
        var move = Assert.IsType<MoveRow>(result.Profile.Rows[1]);
        Assert.Null(move.EndClickButton);
        Assert.Null(move.StartClickButton);
    }

    [Fact]
    public void FilenameWinsOverEmbeddedName()
    {
        Assert.True(_store.TrySave(MakeProfile("InnerName"), out string saveError), saveError);

        string path = Path.Combine(_dir, "InnerName.json");
        string renamedPath = Path.Combine(_dir, "FileNameWins.json");
        File.Move(path, renamedPath);

        var summaries = _store.LoadOrScan();

        Assert.Single(summaries);
        Assert.Equal("FileNameWins", summaries[0].Name);

        var result = _store.Read("FileNameWins");
        Assert.True(result.Success);
        Assert.NotNull(result.Profile);
        Assert.Equal("FileNameWins", result.Profile.Name);
    }

    [Fact]
    public void RoundTrip_KeepsEnabledGroupScaleMovementDefaultsAndStartDelay()
    {
        var profile = MakeProfile("Extras");
        profile.Rows[0].Enabled = false;
        profile.Rows[0].Group = "Login";
        profile.Rows.Add(new MoveRow
        {
            X = 20, Y = 20, SpeedMode = SpeedMode.RealTime, RealTimeScale = 2.5,
            Points = [new PointSample(10, 10, 0), new PointSample(20, 20, 50)],
        });
        profile.RunSettings.StartDelaySeconds = 0;
        profile.Movement = new MovementDefaults { SpeedMode = SpeedMode.Fixed, FixedSpeedPxPerSec = 900, RealTimeScale = 0.5 };

        Assert.True(_store.TrySave(profile, out string saveError), saveError);
        var loaded = _store.Read("Extras").Profile!;

        Assert.False(loaded.Rows[0].Enabled);
        Assert.Equal("Login", loaded.Rows[0].Group);
        Assert.Equal(2.5, Assert.IsType<MoveRow>(loaded.Rows[^1]).RealTimeScale);
        Assert.Equal(0, loaded.RunSettings.StartDelaySeconds);
        Assert.Equal(SpeedMode.Fixed, loaded.Movement.SpeedMode);
        Assert.Equal(900, loaded.Movement.FixedSpeedPxPerSec);
        Assert.Equal(0.5, loaded.Movement.RealTimeScale);
    }

    [Fact]
    public void DeepCopy_WithNewId_KeepsContentButNotIdentity()
    {
        var row = new ClickRow { X = 5, Y = 6, Enabled = false, Group = "G" };
        var copy = ActionRow.DeepCopy(row, newId: true);
        Assert.NotEqual(row.Id, copy.Id);
        Assert.False(copy.Enabled);
        Assert.Equal("G", copy.Group);
        Assert.Equal(row.Id, ActionRow.DeepCopy(row).Id);
    }

    [Fact]
    public void TrySave_RejectsInvalidNames()
    {
        Assert.False(_store.TrySave(MakeProfile("bad:name"), out string error));
        Assert.Contains("invalid characters", error);

        Assert.False(_store.TrySave(MakeProfile(""), out error));
        Assert.Contains("empty", error);
    }

    private static Profile MakeProfile(string name) => new()
    {
        Name = name,
        Rows =
        [
            new ClickRow { X = 100, Y = 200, DelayMs = 10 },
            new MoveRow
            {
                X = 300,
                Y = 400,
                DelayMs = 0,
                Points = [new PointSample(100, 200, 0), new PointSample(300, 400, 50)],
            },
        ],
    };

    private sealed class FixedDesktop(Rect bounds) : IVirtualDesktopMetrics
    {
        public Rect PhysicalBounds { get; } = bounds;
    }
}
