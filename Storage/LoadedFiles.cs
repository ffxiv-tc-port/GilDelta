using System;
using System.Collections.Generic;
using System.IO;

namespace GilDelta.Storage;

/// <summary>
/// Which history files memory covers completely. A whole-file rewrite renders from memory,
/// so a file that exists but was never read to its end must be left alone: replacing it
/// would delete everything the failed read did not deliver.
/// </summary>
/// <remarks>Framework thread only once the plugin is loaded.</remarks>
public sealed class LoadedFiles
{
    private readonly HashSet<string> _loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Call only after the whole file was read and handed over.</summary>
    public void MarkLoaded(string path) => _loaded.Add(path);

    /// <summary>true when the file was read completely, or there was nothing to read yet.</summary>
    public bool MayReplace(string path)
    {
        if (_loaded.Contains(path)) return true;
        if (File.Exists(path)) return false;
        _loaded.Add(path);
        return true;
    }
}
