using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using FileVault.Core;

namespace FileVault.Windows;

/// <summary>Keeps the refresh token in Windows Credential Manager, where only this Windows user can read it.</summary>
public sealed unsafe partial class CredentialTokenStore(string prefix = "FileVault") : ITokenStore
{
    private const uint Generic = 1;
    private const uint LocalMachine = 2; // Kept on this PC, not copied to others with a roaming profile.
    private const int NotFound = 1168;

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public char* TargetName;
        public char* Comment;
        public long LastWritten;
        public uint BlobSize;
        public byte* Blob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public char* TargetAlias;
        public char* UserName;
    }

    public string? Read(string server)
    {
        if (!CredRead(Target(server), Generic, 0, out var credential))
            return Marshal.GetLastPInvokeError() == NotFound ? null : throw new Win32Exception();
        try { return Encoding.UTF8.GetString(credential->Blob, (int)credential->BlobSize); }
        finally { CredFree(credential); }
    }

    public void Write(string server, string token)
    {
        var bytes = Encoding.UTF8.GetBytes(token);
        fixed (char* target = Target(server))
        fixed (char* user = "FileVault")
        fixed (byte* blob = bytes)
        {
            var credential = new Credential
            {
                Type = Generic, TargetName = target, UserName = user, Blob = blob, BlobSize = (uint)bytes.Length, Persist = LocalMachine,
            };
            if (!CredWrite(&credential, 0)) throw new Win32Exception();
        }
    }

    public void Clear(string server)
    {
        if (!CredDelete(Target(server), Generic, 0) && Marshal.GetLastPInvokeError() != NotFound) throw new Win32Exception();
    }

    private string Target(string server) => $"{prefix}:{server}";

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, uint type, uint flags, out Credential* credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWrite(Credential* credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(Credential* credential);
}
