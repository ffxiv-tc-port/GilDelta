using System;
using System.IO;
using System.Text;

namespace GilDelta.Storage;

/// <summary>
/// Small-file writes that cannot leave a half-written file behind.
/// </summary>
public static class AtomicFile
{
    /// <summary>
    /// Writes <paramref name="contents"/> to <paramref name="path"/> through a
    /// uniquely-named temp file plus a rename.
    /// The temp name carries a GUID on purpose: two writers racing on the same
    /// target must not collide on the same scratch file. The extension chain ends
    /// in <c>.tmp</c> so directory scans that look for <c>*.jsonl</c> / <c>*.json</c>
    /// never pick a temp file up.
    /// </summary>
    public static void WriteAllText(string path, string contents)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        var existed = File.Exists(path);
        var written = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
                writer.Write(contents);
                writer.Flush();
                // On disk before the rename: a power cut after it could otherwise leave the
                // new name pointing at a file full of zeros.
                stream.Flush(flushToDisk: true);
            }
            written = true;

            if (existed)
                File.Replace(temp, path, destinationBackupFileName: null);
            else
                File.Move(temp, path);
        }
        finally
        {
            // File.Replace / File.Move consume the temp on success; after a failure it is
            // still there. A replace that failed half-way has already removed the old file
            // (ERROR_UNABLE_TO_MOVE_REPLACEMENT), and then the temp is the only copy left.
            try
            {
                if (File.Exists(temp))
                {
                    if (written && existed && !File.Exists(path)) File.Move(temp, path);
                    else File.Delete(temp);
                }
            }
            catch
            {
                // Best effort — a leftover temp is not worth masking the real error.
            }
        }
    }
}
