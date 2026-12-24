namespace GearTray.Util;

/// <summary>One device in --status: a GearDevice, or an Xbox controller.</summary>
public sealed record StatusDevice(
    string Name,
    string Kind,
    bool Connected,
    string? Detail,
    /// <summary>Why it's present but not usable (e.g. needs admin rights), or null.</summary>
    string? Problem,
    /// <summary>The last reading GearTray has, or null when none is known.</summary>
    int? BatteryPercent,
    bool? Charging,
    string? Note);

/// <summary>
/// What the running GearTray knows right now, for --status (and scripts or agents reading status.json). Built from what
/// it already has (the last battery readings, the device list, the last PC sample): asking for it reads no device.
/// </summary>
public sealed record StatusReport(
    string Version,
    int Process,
    bool Admin,
    DateTime Started,
    /// <summary>When this report was written; --status only shows a fresh one.</summary>
    DateTime Written,
    string SettingsFile,
    List<StatusDevice> Devices,
    /// <summary>°C from the last PC sample, or null (no PawnIO, or nothing has sampled the PC lately).</summary>
    int? CpuTemperature,
    /// <summary>"ready", or why the CPU temperature can't be read.</summary>
    string CpuTemperatureStatus,
    bool GameMode,
    string? Game,
    string? ProgramProfile,
    /// <summary>GearTray's own tablet driver moves the cursor (on, and Wacom's driver isn't installed).</summary>
    bool PenDrivesCursor,
    /// <summary>What HDR is on for, in words; null from a GearTray before 0.30.</summary>
    string? Hdr = null);
