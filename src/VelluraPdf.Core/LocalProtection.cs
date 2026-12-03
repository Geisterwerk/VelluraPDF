using System.Runtime.InteropServices;

namespace VelluraPdf.Core;

/// <summary>
/// Schützt Daten für den angemeldeten Benutzer: unter Windows mit DPAPI (nur dieser Benutzer auf diesem Rechner kann
/// sie entschlüsseln), sonst unverändert – dort schützen Dateirechte (nur der Eigentümer darf lesen).
/// </summary>
public static class LocalProtection
{
    public static bool IsAvailable => OperatingSystem.IsWindows();

    public static byte[] Protect(byte[] data) => IsAvailable ? Run(data, protect: true) : data;

    /// <summary>Entschlüsseln; wirft <see cref="IOException"/>, wenn die Daten nicht (mehr) lesbar sind.</summary>
    public static byte[] Unprotect(byte[] data) => IsAvailable ? Run(data, protect: false) : data;

    /// <summary>Datei nur für den Eigentümer lesbar machen (Linux/macOS; unter Windows ohne Wirkung).</summary>
    public static void RestrictToOwner(string path)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static byte[] Run(byte[] data, bool protect)
    {
        var input = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var inBlob = new DataBlob { Size = data.Length, Data = input.AddrOfPinnedObject() };
            bool ok = protect
                ? CryptProtectData(ref inBlob, null, 0, 0, 0, UiForbidden, out var outBlob)
                : CryptUnprotectData(ref inBlob, 0, 0, 0, 0, UiForbidden, out outBlob);
            if (!ok) throw new IOException($"Daten konnten nicht {(protect ? "verschlüsselt" : "entschlüsselt")} werden (Fehler {Marshal.GetLastPInvokeError()}).");
            try
            {
                var result = new byte[outBlob.Size];
                Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
                return result;
            }
            finally
            {
                LocalFree(outBlob.Data);
            }
        }
        finally
        {
            input.Free();
        }
    }

    private const int UiForbidden = 0x1; // CRYPTPROTECT_UI_FORBIDDEN

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public nint Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? description, nint entropy, nint reserved, nint prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, nint description, nint entropy, nint reserved, nint prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint handle);
}
