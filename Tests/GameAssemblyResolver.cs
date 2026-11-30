using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace WaylithMinds.Tests;

internal static class GameAssemblyResolver
{
    private static readonly HashSet<string> GameAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "Assembly-CSharp", "UnityStubs", "Waylith", "0Harmony", "RimWorld",
    };

    private static readonly string[] Roots = Directories();

    [ModuleInitializer]
    internal static void Install()
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
    }

    private static Assembly Resolve(object sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name;
        if (!GameAssemblies.Contains(name))
        {
            return null;
        }
        foreach (string root in Roots)
        {
            string path = Path.Combine(root, name + ".dll");
            if (File.Exists(path))
            {
                return Assembly.LoadFrom(path);
            }
        }
        return null;
    }

    private static string[] Directories()
    {
        var roots = new List<string>();
        foreach (AssemblyMetadataAttribute metadata in typeof(GameAssemblyResolver).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            if (metadata.Key is "RimWorldDir" or "HarmonyDir" && Directory.Exists(metadata.Value))
            {
                roots.Add(metadata.Value);
            }
        }
        return roots.ToArray();
    }
}
