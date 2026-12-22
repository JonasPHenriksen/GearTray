using System.Collections;
using System.Globalization;
using System.Reflection;

namespace GearTray.Util;

/// <summary>The smallest and largest value of a number in the settings.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class BetweenAttribute(double min, double max) : Attribute
{
    public double Min => min;
    public double Max => max;
}

/// <summary>A colour in the settings ("#FF8000"), or a list of them.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class HexColorAttribute : Attribute;

/// <summary>One thing put right: which setting ("Keyboard.Color"), what's wrong with its value, and what was done about it.</summary>
public sealed record SettingFix(string Setting, string Wrong, string Done)
{
    public override string ToString() => $"{Setting} {Wrong}: {Done}";
}

/// <summary>
/// Makes settings read from a file usable. JSON lets a file say null where a list or a group of settings belongs, an
/// impossible number, a choice that doesn't exist or a colour that isn't one (a slip while editing the file by hand, a
/// script, a file from another version). One of those used to stop GearTray at every start. Each is put right here
/// instead, on its own: what's missing or unknown gets its default, a number its nearest allowed value, and an empty
/// list entry goes. Everything else in the file stays as it is.
/// </summary>
public static class SettingsRepair
{
    /// <summary>Repairs these settings in place; what was put right (empty: nothing was wrong).</summary>
    public static List<SettingFix> Run(object settings)
    {
        var fixes = new List<SettingFix>();
        Repair(settings, "", fixes);
        return fixes;
    }

    private const string ToDefault = "back to its default", LeftOut = "left out", Null = "can't be null";

    private static void Repair(object group, string path, List<SettingFix> fixes)
    {
        object? defaults = null; // a new group with its defaults, made when one is needed (list entries like a key remap have none)
        object? Default(PropertyInfo p) => (defaults ??= Activator.CreateInstance(group.GetType())) is { } d ? p.GetValue(d) : null;

        foreach (var p in group.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.SetMethod is not { IsPublic: true } || p.GetIndexParameters().Length > 0) continue; // worked out from the others
            string name = path.Length == 0 ? p.Name : $"{path}.{p.Name}";
            object? value = p.GetValue(group);
            if (value is null)
            {
                if (new NullabilityInfoContext().Create(p).WriteState != NullabilityState.NotNull) continue; // may be null
                p.SetValue(group, Default(p));
                fixes.Add(new(name, Null, ToDefault));
                continue;
            }
            bool color = p.IsDefined(typeof(HexColorAttribute));
            switch (value)
            {
                case Enum choice when !Enum.IsDefined(choice.GetType(), choice):
                    p.SetValue(group, Default(p));
                    fixes.Add(new(name, $"can't be {choice}, which isn't one of its choices ({string.Join(", ", Enum.GetNames(choice.GetType()))})", ToDefault));
                    break;
                case int or double when p.GetCustomAttribute<BetweenAttribute>() is { } range:
                    double number = Convert.ToDouble(value, CultureInfo.InvariantCulture), allowed = Math.Clamp(number, range.Min, range.Max);
                    if (allowed == number) break;
                    p.SetValue(group, value is int ? (object)(int)allowed : allowed);
                    fixes.Add(new(name, FormattableString.Invariant($"can't be {number} (it goes from {range.Min} to {range.Max})"), FormattableString.Invariant($"now {allowed}")));
                    break;
                case string text when color && !IsColor(text):
                    p.SetValue(group, Default(p));
                    fixes.Add(new(name, $"can't be \"{text}\", which isn't a colour (like #FF8000)", ToDefault));
                    break;
                case List<string> colors when color:
                    // Their places in the list are the keys', so a bad one goes dark instead of out.
                    for (int i = 0; i < colors.Count; i++)
                        if (colors[i] is null || !IsColor("#" + colors[i].TrimStart('#')))
                        {
                            fixes.Add(new($"{name}.{i}", $"can't be \"{colors[i]}\", which isn't a colour (like FF8000)", "black"));
                            colors[i] = "000000";
                        }
                    break;
                case IDictionary map:
                    foreach (object key in map.Keys.Cast<object>().ToList())
                        if (map[key] is { } entry) { if (IsGroup(entry)) Repair(entry, $"{name}.{key}", fixes); }
                        else { map.Remove(key); fixes.Add(new($"{name}.{key}", Null, LeftOut)); }
                    break;
                case IList list:
                    for (int i = list.Count - 1; i >= 0; i--)
                        if (list[i] is { } entry) { if (IsGroup(entry)) Repair(entry, $"{name}.{i}", fixes); }
                        else { list.RemoveAt(i); fixes.Add(new($"{name}.{i}", Null, LeftOut)); }
                    break;
                default:
                    if (IsGroup(value)) Repair(value, name, fixes);
                    break;
            }
        }
    }

    /// <summary>One of GearTray's own groups of settings (or a list entry like a macro), not a plain value.</summary>
    private static bool IsGroup(object value) => value.GetType() is { IsClass: true } t && t.Assembly == typeof(SettingsRepair).Assembly;

    private static bool IsColor(string text)
    {
        if (text.Trim().Length == 0) return false; // reads as "no colour", which isn't one of the keyboard's
        try { ColorUtil.Parse(text); return true; }
        catch (Exception) { return false; } // the kind of exception depends on what's wrong with it
    }
}
