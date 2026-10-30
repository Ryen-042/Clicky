namespace Clicky.Services;

public enum HotkeyId
{
    PickPosition = 0,
    RecordToggle = 1,
    MovementToggle = 2,
    StartRun = 3,
    StopRun = 4,
    Kill = 5,
    ShowPositions = 6,
}

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 0x1,
    Control = 0x2,
    Shift = 0x4,
    Win = 0x8,
}

public sealed record VKBinding(HotkeyId Id, string KeyName, uint VirtualKey, HotkeyModifiers Mods);

/// <summary>A global shortcut that plays a saved profile directly.</summary>
public sealed record ProfileBinding(int Id, string ProfileName, string Display, uint VirtualKey, HotkeyModifiers Mods);

public static class HotkeyMap
{
    public const uint FirstFunctionKeyVk = 0x70;
    public const uint LastFunctionKeyVk = 0x87;

    public static IReadOnlyList<VKBinding> Defaults { get; } = new[]
    {
        new VKBinding(HotkeyId.PickPosition, "F6", 0x75, HotkeyModifiers.None),
        new VKBinding(HotkeyId.RecordToggle, "F7", 0x76, HotkeyModifiers.None),
        new VKBinding(HotkeyId.MovementToggle, "F8", 0x77, HotkeyModifiers.None),
        new VKBinding(HotkeyId.ShowPositions, "F9", 0x78, HotkeyModifiers.None),
        new VKBinding(HotkeyId.StartRun, "F10", 0x79, HotkeyModifiers.None),
        new VKBinding(HotkeyId.StopRun, "F11", 0x7A, HotkeyModifiers.None),
        new VKBinding(HotkeyId.Kill, "F12", 0x7B, HotkeyModifiers.None),
    };

    public static string DefaultText(HotkeyId id) => Defaults.First(d => d.Id == id).KeyName;

    public static bool TryParse(string? name, out uint virtualKey)
    {
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(name))
            return false;
        string trimmed = name.Trim();
        if (trimmed[0] != 'F')
            return false;
        if (!int.TryParse(trimmed[1..], out int number) || number is < 1 or > 24)
            return false;
        virtualKey = FirstFunctionKeyVk + (uint)(number - 1);
        return true;
    }

    public static bool TryFormat(uint virtualKey, out string keyName)
    {
        keyName = string.Empty;
        if (virtualKey is < FirstFunctionKeyVk or > LastFunctionKeyVk)
            return false;
        keyName = $"F{virtualKey - FirstFunctionKeyVk + 1}";
        return true;
    }
}
