namespace FileVault.Core;

/// <summary>Size and modified time: a cheap check made before reading a whole file (P5).</summary>
public readonly record struct FileStamp(long Size, DateTime ModifiedUtc)
{
    /// <summary>
    /// Some drives round modified times to 2 seconds, so a second change just after the first can leave the
    /// stamp the same. A stamp this new proves nothing until the content is compared.
    /// </summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(3);

    public bool IsFreshAt(DateTime utc) => utc - ModifiedUtc < Fresh;

    public static FileStamp? Read(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc) : null;
    }
}
