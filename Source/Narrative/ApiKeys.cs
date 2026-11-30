using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace WaylithMinds.Narrative;

internal enum ApiKeySource
{
    None,
    Environment,
    CredentialManager,
}

internal static class ApiKeys
{
    private const int GenericCredential = 1;

    internal static string Service => string.IsNullOrWhiteSpace(MindsMod.Settings?.llmKeyService) ? MindsSettings.DefaultKeyService : MindsMod.Settings.llmKeyService.Trim();

    private static readonly ConcurrentDictionary<string, (string key, ApiKeySource source)> cache = new();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    private static extern void CredFree(IntPtr buffer);

    internal static string Resolve(string name) => Lookup(name).key;

    internal static ApiKeySource SourceOf(string name) => Lookup(name).source;

    internal static void Forget()
    {
        cache.Clear();
    }

    private static (string key, ApiKeySource source) Lookup(string name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return (null, ApiKeySource.None);
        }
        return cache.GetOrAdd(name, Find);
    }

    private static (string key, ApiKeySource source) Find(string reference)
    {
        int colon = reference.IndexOf(':');
        string scheme = colon < 0 ? null : reference.Substring(0, colon);
        string rest = colon < 0 ? reference : reference.Substring(colon + 1);
        string value = scheme is null or "env" ? Environment.GetEnvironmentVariable(rest) : null;
        if (!string.IsNullOrEmpty(value))
        {
            return (value, ApiKeySource.Environment);
        }
        if (scheme == null)
        {
            value = Keyring(Service, rest);
        }
        else if (scheme == "keyring" && rest.IndexOf('/') is int slash and > 0)
        {
            value = Keyring(rest.Substring(0, slash), rest.Substring(slash + 1));
        }
        return string.IsNullOrEmpty(value) ? (null, ApiKeySource.None) : (value, ApiKeySource.CredentialManager);
    }

    private static string Keyring(string service, string user)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        try
        {
            return Read(service, user) ?? Read($"{user}@{service}", user);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static string Read(string target, string user)
    {
        if (!CredRead(target, GenericCredential, 0, out IntPtr pointer))
        {
            return null;
        }
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            string owner = credential.UserName == IntPtr.Zero ? null : Marshal.PtrToStringUni(credential.UserName);
            if (owner != user || credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize <= 0)
            {
                return null;
            }
            return Marshal.PtrToStringUni(credential.CredentialBlob, credential.CredentialBlobSize / 2);
        }
        finally
        {
            CredFree(pointer);
        }
    }
}
