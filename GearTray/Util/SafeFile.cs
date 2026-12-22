using System.Text;

namespace GearTray.Util;

/// <summary>
/// Replaces a small file in one step: the new text goes to FILE.tmp first and is then moved over the old file, so a
/// crash or power cut leaves either the old or the new file, never half of one. durable = also wait until the new
/// text is on the disk before the move (for files worth an extra millisecond: settings, the history's state).
/// shared = the folder is one other programs can write to (an export into Documents): the .tmp file then gets a random
/// name and must be new, so GearTray, with its admin rights, can't be made to write through a link put there for it.
/// </summary>
public static class SafeFile
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static void Write(string path, string text, bool durable = false, bool shared = false)
    {
        string tmp = shared ? $"{path}.{Guid.NewGuid():N}.tmp" : path + ".tmp";
        var bytes = Utf8.GetBytes(text);
        try
        {
            using (var fs = new FileStream(tmp, shared ? FileMode.CreateNew : FileMode.Create, FileAccess.Write, FileShare.None, 4096,
                       durable ? FileOptions.WriteThrough : FileOptions.None))
            {
                fs.Write(bytes);
                if (durable) fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception) when (shared)
        {
            try { File.Delete(tmp); } catch (Exception) { } // nothing is left lying in the user's folder
            throw;
        }
    }
}
