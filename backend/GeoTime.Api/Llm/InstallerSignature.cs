using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;

namespace GeoTime.Api.Llm;

/// <summary>Checks who signed a downloaded installer. Replaced by a fake in tests.</summary>
public interface IInstallerVerifier
{
    /// <summary>Throws unless the file carries a valid signature from the expected publisher.</summary>
    void EnsureTrusted(string path);
}

/// <summary>
/// Verifies the Authenticode signature of the Ollama Windows installer: the file must be intact,
/// chain to a trusted root, and be signed by Ollama.
/// </summary>
public sealed class OllamaInstallerVerifier : IInstallerVerifier
{
    private const string OrganizationOid = "2.5.4.10";

    public void EnsureTrusted(string path)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Authenticode signatures can only be verified on Windows.");

        var result = VerifyAuthenticode(path);
        if (result != 0)
            throw new InvalidOperationException(
                $"The Ollama installer does not have a valid signature (0x{result:X8}); it was not run.");

        // X509CertificateLoader has no replacement for reading the signer of a PE file.
#pragma warning disable SYSLIB0057
        using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
        if (!IsOllama(signer.SubjectName))
            throw new InvalidOperationException(
                $"The Ollama installer is signed by an unexpected publisher ({signer.Subject}); it was not run.");
    }

    /// <summary>True when the certificate subject's organization is Ollama, e.g. "Ollama Inc.".</summary>
    internal static bool IsOllama(X500DistinguishedName subject)
    {
        var organizations = subject.EnumerateRelativeDistinguishedNames()
            .Where(rdn => !rdn.HasMultipleElements && rdn.GetSingleElementType().Value == OrganizationOid)
            .Select(rdn => rdn.GetSingleElementValue())
            .ToList();
        return organizations is [{ } name]
            && name.Replace(",", "").TrimEnd('.').ToLowerInvariant() is "ollama" or "ollama inc";
    }

    [SupportedOSPlatform("windows")]
    private static int VerifyAuthenticode(string path)
    {
        var filePath = Marshal.StringToCoTaskMemUni(path);
        var fileInfo = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(new WinTrustFileInfo
            {
                Size     = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePath = filePath,
            }, fileInfo, false);

            var data = new WinTrustData
            {
                Size             = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice         = 2, // WTD_UI_NONE
                RevocationChecks = 0, // WTD_REVOKE_NONE: must also work where revocation servers are blocked
                UnionChoice      = 1, // WTD_CHOICE_FILE
                FileInfo         = fileInfo,
                StateAction      = 0, // WTD_STATEACTION_IGNORE
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            return WinVerifyTrust(new IntPtr(-1), ref action, ref data);
        }
        finally
        {
            Marshal.FreeCoTaskMem(fileInfo);
            Marshal.FreeCoTaskMem(filePath);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref WinTrustData data);

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint   Size;
        public IntPtr FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint   Size;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint   UiChoice;
        public uint   RevocationChecks;
        public uint   UnionChoice;
        public IntPtr FileInfo;
        public uint   StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint   ProvFlags;
        public uint   UiContext;
        public IntPtr SignatureSettings;
    }
}
