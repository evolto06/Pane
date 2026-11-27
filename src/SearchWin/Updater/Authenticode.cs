using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace SearchWin.Updater;

/// <summary>Whether a downloaded file is signed by the publisher the app expects.</summary>
public interface IUpdateVerifier
{
    bool Verify(string path, string? expectedPublisher, out string reason);
}

/// <summary>
/// Authenticode, checked two ways: WinVerifyTrust must accept the signature and its chain (no network is used:
/// no revocation lookups, no URL retrieval), and the signing certificate's name must be the expected publisher
/// exactly. An unsigned file, a file whose bytes were changed after signing, a file signed by anybody else, and
/// any file at all when no publisher is configured, are all refused.
/// </summary>
public sealed class AuthenticodeVerifier : IUpdateVerifier
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, IntPtr data);

    private const uint UiNone = 2;
    private const uint RevokeNone = 0;
    private const uint UnionFile = 1;
    private const uint StateIgnore = 0;
    private const uint CacheOnlyUrl = 0x1000;
    private const uint RevocationCheckNone = 0x10;

    public bool Verify(string path, string? expectedPublisher, out string reason)
    {
        if (string.IsNullOrWhiteSpace(expectedPublisher))
        {
            reason = "No publisher is set, so no update can be trusted.";
            return false;
        }
        if (!File.Exists(path))
        {
            reason = "The update file is missing.";
            return false;
        }

        var trust = Trust(path);
        if (trust != 0)
        {
            // TRUST_E_NOSIGNATURE, TRUST_E_SUBJECT_FORM_UNKNOWN, TRUST_E_PROVIDER_UNKNOWN: nothing signed there.
            reason = trust is unchecked((int)0x800B0100) or unchecked((int)0x800B0003) or unchecked((int)0x800B0001)
                ? "The update is not signed."
                : "The update's signature is not valid.";
            return false;
        }

        string?[] signers;
        try
        {
#pragma warning disable SYSLIB0057 // CreateFromSignedFile reads the embedded signature, which WinVerifyTrust has just accepted.
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            // The name the certificate was issued to, as its common name or its organization.
            signers =
            [
                certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false),
                certificate.SubjectName.EnumerateRelativeDistinguishedNames()
                    .FirstOrDefault(r => r.GetSingleElementType().FriendlyName == "O")?.GetSingleElementValue()
            ];
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException)
        {
            reason = "The update's signer could not be read.";
            return false;
        }

        if (!signers.Any(n => string.Equals(n, expectedPublisher, StringComparison.Ordinal)))
        {
            reason = "The update is signed by someone other than the expected publisher.";
            return false;
        }
        reason = "";
        return true;
    }

    private static int Trust(string path)
    {
        var file = new WintrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WintrustFileInfo>(), pcwszFilePath = Marshal.StringToCoTaskMemUni(path) };
        var filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
        var dataPtr = IntPtr.Zero;
        try
        {
            Marshal.StructureToPtr(file, filePtr, false);
            var data = new WintrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WintrustData>(),
                dwUIChoice = UiNone,
                fdwRevocationChecks = RevokeNone,
                dwUnionChoice = UnionFile,
                pFile = filePtr,
                dwStateAction = StateIgnore,
                dwProvFlags = CacheOnlyUrl | RevocationCheckNone
            };
            dataPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustData>());
            Marshal.StructureToPtr(data, dataPtr, false);
            return WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, dataPtr);
        }
        finally
        {
            Marshal.FreeCoTaskMem(file.pcwszFilePath);
            Marshal.FreeHGlobal(filePtr);
            if (dataPtr != IntPtr.Zero) Marshal.FreeHGlobal(dataPtr);
        }
    }
}
