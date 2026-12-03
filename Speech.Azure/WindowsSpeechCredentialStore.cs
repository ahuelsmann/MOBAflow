// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Speech.Azure;

using Base;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

/// <summary>Stores cloud speech provider secrets in Windows Credential Manager without writing them to disk settings.</summary>
public sealed partial class WindowsSpeechCredentialStore(string targetPrefix = "MOBAflow:Speech:") : ISpeechCredentialStore
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private const int MaximumSecretBytes = 2048;
    private readonly string _targetPrefix = string.IsNullOrWhiteSpace(targetPrefix)
        ? throw new ArgumentException("Target prefix cannot be empty.", nameof(targetPrefix))
        : targetPrefix;

    /// <inheritdoc />
    public string GetSecret(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        var target = BuildTargetName(providerId);
        if (!CredReadW(target, CredTypeGeneric, 0, out var credentialPtr))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound) return string.Empty;
            throw new Win32Exception(error, "Unable to read speech credential from Windows Credential Manager.");
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(credentialPtr);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0) return string.Empty;
            if (credential.CredentialBlobSize > MaximumSecretBytes)
            {
                throw new InvalidOperationException("Stored speech credential exceeds the supported size.");
            }

            var bytes = new byte[credential.CredentialBlobSize];
            try
            {
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                return Encoding.Unicode.GetString(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally
        {
            CredFree(credentialPtr);
        }
    }

    /// <inheritdoc />
    public void SetSecret(string providerId, string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        if (string.IsNullOrWhiteSpace(secret))
        {
            DeleteSecret(providerId);
            return;
        }

        var trimmed = secret.Trim();
        var bytes = Encoding.Unicode.GetBytes(trimmed);
        if (bytes.Length > MaximumSecretBytes)
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw new ArgumentException("Speech credential exceeds the supported size.", nameof(secret));
        }

        var targetPtr = IntPtr.Zero;
        var userPtr = IntPtr.Zero;
        var blobPtr = IntPtr.Zero;
        try
        {
            targetPtr = Marshal.StringToCoTaskMemUni(BuildTargetName(providerId));
            userPtr = Marshal.StringToCoTaskMemUni(providerId);
            blobPtr = Marshal.AllocCoTaskMem(bytes.Length);
            Marshal.Copy(bytes, 0, blobPtr, bytes.Length);
            var credential = new NativeCredential
            {
                Type = CredTypeGeneric,
                TargetName = targetPtr,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine,
                UserName = userPtr
            };
            if (!CredWriteW(in credential, 0))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to store speech credential in Windows Credential Manager.");
            }
        }
        finally
        {
            if (blobPtr != IntPtr.Zero)
            {
                for (var index = 0; index < bytes.Length; index++) Marshal.WriteByte(blobPtr, index, 0);
                Marshal.FreeCoTaskMem(blobPtr);
            }
            if (userPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(userPtr);
            if (targetPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(targetPtr);
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <inheritdoc />
    public void DeleteSecret(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        if (!CredDeleteW(BuildTargetName(providerId), CredTypeGeneric, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound) return;
            throw new Win32Exception(error, "Unable to remove speech credential from Windows Credential Manager.");
        }
    }

    private string BuildTargetName(string providerId) => _targetPrefix + providerId.Trim();

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public uint LastWrittenLow;
        public uint LastWrittenHigh;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredReadW(string targetName, uint type, uint flags, out IntPtr credential);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredWriteW(in NativeCredential credential, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDeleteW(string targetName, uint type, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(IntPtr buffer);
}
