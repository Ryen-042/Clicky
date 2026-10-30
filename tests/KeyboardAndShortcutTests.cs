using System.IO;
using System.Windows;
using System.Windows.Input;
using Clicky.Models;
using Clicky.Services;
using Xunit;

namespace Clicky.Tests;

public class ShortcutParserTests
{
    [Theory]
    [InlineData("Ctrl+Alt+1", "Ctrl+Alt+1")]
    [InlineData("shift+ctrl+k", "Ctrl+Shift+K")]
    [InlineData("F5", "F5")]
    [InlineData("Ctrl+Enter", "Ctrl+Enter")]
    [InlineData(" Win + Alt + Space ", "Alt+Win+Space")]
    public void TryParse_AcceptsAndNormalizes(string input, string expected)
    {
        Assert.True(ShortcutParser.TryParse(input, out _, out uint vk, out string normalized, out _));
        Assert.Equal(expected, normalized);
        Assert.NotEqual(0u, vk);
        // Normalized text parses back to itself.
        Assert.True(ShortcutParser.TryParse(normalized, out _, out _, out string again, out _));
        Assert.Equal(normalized, again);
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("5")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+Nope")]
    [InlineData("Ctrl+999")]
    public void TryParse_RejectsInvalid(string input)
    {
        Assert.False(ShortcutParser.TryParse(input, out _, out _, out _, out string error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void Format_MatchesParse_ForAllModifiers()
    {
        string text = ShortcutParser.Format(
            HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win, Key.D7);
        Assert.Equal("Ctrl+Alt+Shift+Win+7", text);
        Assert.True(ShortcutParser.TryParse(text, out var mods, out uint vk, out _, out _));
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win, mods);
        Assert.Equal((uint)KeyNames.ToVirtualKey(Key.D7), vk);
    }
}

public class KeyNamesTests
{
    [Fact]
    public void DisplayThenParse_RoundTripsCommonKeys()
    {
        Key[] keys =
        [
            Key.A, Key.Z, Key.D0, Key.D9, Key.F1, Key.F24, Key.Space, Key.Return, Key.Escape, Key.Tab,
            Key.LeftCtrl, Key.RightShift, Key.Left, Key.Prior, Key.Next, Key.OemComma, Key.NumPad5,
        ];
        foreach (var key in keys)
        {
            Assert.True(KeyNames.TryParse(KeyNames.Display(key), out var parsed), key.ToString());
            Assert.Equal(key, parsed);
        }
    }

    [Fact]
    public void TryParse_RejectsNumericEnumValues() => Assert.False(KeyNames.TryParse("42", out _));
}

public sealed class KeyRowProfileTests : IDisposable
{
    private sealed class Desktop : IVirtualDesktopMetrics
    {
        public Rect PhysicalBounds => new(0, 0, 1920, 1080);
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "clicky-key-tests-" + Guid.NewGuid().ToString("N"));
    private readonly LogService _log = new();
    private readonly ProfileStore _store;

    public KeyRowProfileTests() => _store = new ProfileStore(_log, new Desktop(), _dir);

    public void Dispose()
    {
        _log.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Profile Sample(string name, string? shortcut = null) => new()
    {
        Name = name,
        Shortcut = shortcut,
        Rows =
        [
            new KeyRow
            {
                DelayMs = 25,
                Keys = { Key.LeftCtrl, Key.C },
                Mode = KeyMode.Chord,
                HoldMs = 90,
                GapMs = 10,
            },
            new KeyRow { Keys = { Key.H, Key.I, Key.Return }, HoldMs = 30, GapMs = 200 },
            new ClickRow { X = 10, Y = 10 },
        ],
    };

    [Fact]
    public void KeyRows_SurviveSaveAndLoad()
    {
        Assert.True(_store.TrySave(Sample("keys"), out string error), error);
        var result = _store.Read("keys");

        Assert.True(result.Success, result.Error);
        var first = Assert.IsType<KeyRow>(result.Profile!.Rows[0]);
        Assert.Equal(new[] { Key.LeftCtrl, Key.C }, first.Keys);
        Assert.Equal(KeyMode.Chord, first.Mode);
        Assert.Equal(90, first.HoldMs);
        Assert.Equal(10, first.GapMs);
        Assert.Equal(25, first.DelayMs);
        var second = Assert.IsType<KeyRow>(result.Profile.Rows[1]);
        Assert.Equal(new[] { Key.H, Key.I, Key.Return }, second.Keys);
        Assert.Equal(200, second.GapMs);
    }

    [Fact]
    public void Shortcut_IsSavedLoadedAndListed()
    {
        Assert.True(_store.TrySave(Sample("with-shortcut", "shift+ctrl+1"), out _));
        Assert.True(_store.TrySave(Sample("without"), out _));

        Assert.Equal("Ctrl+Shift+1", _store.Read("with-shortcut").Profile!.Shortcut);
        var summaries = _store.LoadOrScan();
        Assert.Equal("Ctrl+Shift+1", summaries.Single(s => s.Name == "with-shortcut").Shortcut);
        Assert.Null(summaries.Single(s => s.Name == "without").Shortcut);
    }

    [Fact]
    public void InvalidShortcut_IsDropped_ButProfileStillLoads()
    {
        Assert.True(_store.TrySave(Sample("bad"), out _));
        string path = Path.Combine(_dir, "bad.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 1,\n  \"shortcut\": \"Ctrl+Nonsense\","));

        var result = _store.Read("bad");

        Assert.True(result.Success, result.Error);
        Assert.Null(result.Profile!.Shortcut);
    }

    [Fact]
    public void UnknownKeyName_MakesProfileInvalid()
    {
        Assert.True(_store.TrySave(Sample("typo"), out _));
        string path = Path.Combine(_dir, "typo.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Enter\"", "\"Bogus\""));

        var result = _store.Read("typo");

        Assert.False(result.Success);
        Assert.Contains("Bogus", result.Error);
    }

    [Fact]
    public void KeyRowValidation_RejectsEmptyKeysAndOutOfRangeTimings()
    {
        var bounds = new Rect(0, 0, 1920, 1080);
        Assert.Empty(new KeyRow { Keys = { Key.A } }.Validate(bounds));
        Assert.NotEmpty(new KeyRow().Validate(bounds));
        Assert.NotEmpty(new KeyRow { Keys = { Key.A }, HoldMs = -1 }.Validate(bounds));
        Assert.NotEmpty(new KeyRow { Keys = { Key.A }, GapMs = KeyRow.MaxGapMs + 1 }.Validate(bounds));
    }

    [Fact]
    public void DeepCopy_ClonesKeyList()
    {
        var original = new KeyRow { Keys = { Key.A, Key.B }, Mode = KeyMode.Chord, HoldMs = 7, GapMs = 9 };
        var copy = (KeyRow)ActionRow.DeepCopy(original);

        copy.Keys.Add(Key.C);

        Assert.Equal(2, original.Keys.Count);
        Assert.Equal(KeyMode.Chord, copy.Mode);
        Assert.Equal(7, copy.HoldMs);
        Assert.Equal(9, copy.GapMs);
    }
}

public class KeyHoldAndShortcutDefaultsTests
{
    [Theory]
    [InlineData(KeyMode.Sequence, "A → B")]
    [InlineData(KeyMode.Chord, "A + B")]
    [InlineData(KeyMode.Down, "↓ A + B")]
    [InlineData(KeyMode.Up, "↑ A + B")]
    public void Summarize_MarksDownAndUpRows(KeyMode mode, string expected)
        => Assert.Equal(expected, KeyNames.Summarize(new[] { Key.A, Key.B }, mode));

    [Fact]
    public void DefaultShortcuts_AreUniqueAndParseable()
    {
        var bindings = AppSettings.BuildBindings();
        Assert.Equal(Enum.GetValues<HotkeyId>().Length, bindings.Count);
        Assert.Equal(bindings.Count, bindings.Select(b => (b.Mods, b.VirtualKey)).Distinct().Count());
        Assert.All(bindings, b => Assert.NotEqual(0u, b.VirtualKey));
    }

    [Fact]
    public void DefaultShortcuts_PositionsStartStop_AreF9F10F11()
    {
        Assert.Equal("F9", HotkeyMap.DefaultText(HotkeyId.ShowPositions));
        Assert.Equal("F10", HotkeyMap.DefaultText(HotkeyId.StartRun));
        Assert.Equal("F11", HotkeyMap.DefaultText(HotkeyId.StopRun));
    }
}
