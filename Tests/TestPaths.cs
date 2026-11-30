using System;
using System.IO;

namespace WaylithMinds.Tests;

internal static class TestPaths
{
    internal static string ModRoot { get; } = FindModRoot();

    internal static string RepoRoot { get; } = Path.GetDirectoryName(ModRoot);

    internal static string CopyMinds()
    {
        string source = Path.Combine(ModRoot, "Minds");
        string root = Path.Combine(Path.GetTempPath(), "waylithminds-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Minds"));
        foreach (string file in Directory.GetFiles(source, "*.json"))
        {
            File.Copy(file, Path.Combine(root, "Minds", Path.GetFileName(file)));
        }
        return root;
    }

    private static string FindModRoot()
    {
        for (DirectoryInfo dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Mod", "Minds", "posture_contract.json")))
            {
                return Path.Combine(dir.FullName, "Mod");
            }
        }
        throw new DirectoryNotFoundException($"no Mod/Minds/posture_contract.json above {AppContext.BaseDirectory}");
    }
}
