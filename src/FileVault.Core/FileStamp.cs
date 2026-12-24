namespace FileVault.Core;

/// <summary>Size and modified time: a cheap check made before reading a whole file (P5).</summary>
public readonly record struct FileStamp(long Size, DateTime ModifiedUtc)
{
    public static FileStamp? Read(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc) : null;
    }
}
