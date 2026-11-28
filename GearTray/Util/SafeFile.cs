using System.Text;

namespace GearTray.Util;

/// <summary>
/// Replaces a small file in one step: the new text goes to FILE.tmp first and is then moved over the old file, so a
/// crash or power cut leaves either the old or the new file, never half of one. durable = also wait until the new
/// text is on the disk before the move (for files worth an extra millisecond: settings, the history's state).
/// </summary>
public static class SafeFile
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static void Write(string path, string text, bool durable = false)
    {
        string tmp = path + ".tmp";
        var bytes = Utf8.GetBytes(text);
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096,
                   durable ? FileOptions.WriteThrough : FileOptions.None))
        {
            fs.Write(bytes);
            if (durable) fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}
