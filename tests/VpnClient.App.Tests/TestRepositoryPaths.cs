using System.IO;

namespace VpnClient.App.Tests;

/// <summary>Finds the checkout root from the test output path, independent of SourceLink/path mapping.</summary>
internal static class TestRepositoryPaths
{
    private static readonly Lazy<string> Root = new(FindRepositoryRoot);

    public static string RepositoryRoot => Root.Value;

    public static string AppDirectory => Path.Combine(RepositoryRoot, "src", "VpnClient.App");

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "VpnClient.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate VpnClient.slnx above test output directory '{AppContext.BaseDirectory}'.");
    }
}
