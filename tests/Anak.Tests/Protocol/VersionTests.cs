using System.Reflection;
using System.Xml.Linq;
using Anak.Protocol;
using Xunit;

namespace Anak.Tests.Protocol;

public class VersionTests
{
    [Fact]
    public void ProgramVersion_MatchesDirectoryBuildPropsAndAssemblyMetadata()
    {
        string propsPath = FindDirectoryBuildProps();
        XDocument doc = XDocument.Load(propsPath);
        string? expectedVersion = doc.Descendants("Version").FirstOrDefault()?.Value.Trim();

        Assert.False(string.IsNullOrWhiteSpace(expectedVersion), $"<Version> missing in {propsPath}");

        Assembly protocolAssembly = typeof(Program).Assembly;

        string? informationalVersion = protocolAssembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0];
        string? assemblyVersion = protocolAssembly.GetName().Version?.ToString(3);
        string? fileVersion = protocolAssembly
            .GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;

        Assert.Equal(expectedVersion, Program.Version);
        Assert.Equal($"Anak {expectedVersion}", Program.EngineName);
        Assert.Equal(expectedVersion, informationalVersion);
        Assert.Equal(expectedVersion, assemblyVersion);
        Assert.Equal($"{expectedVersion}.0", fileVersion);
    }

    private static string FindDirectoryBuildProps()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "Directory.Build.props");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException($"Could not locate Directory.Build.props above {AppContext.BaseDirectory}");
    }
}
