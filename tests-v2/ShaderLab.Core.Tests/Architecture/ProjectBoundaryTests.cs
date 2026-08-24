using System.Xml.Linq;
using Xunit;

namespace ShaderLab.Core.Tests.Architecture;

public sealed class ProjectBoundaryTests
{
    private static readonly IReadOnlyDictionary<string, string[]> AllowedProductionReferences =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["ShaderLab.Core"] = Array.Empty<string>(),
            ["ShaderLab.Workspace"] = new[] { "ShaderLab.Core" },
            ["ShaderLab.Features"] = new[] { "ShaderLab.Workspace" },
            ["ShaderLab.Protocol"] = Array.Empty<string>(),
            ["ShaderLab.Server"] = new[] { "ShaderLab.Features", "ShaderLab.Protocol" },
        };

    [Fact]
    public void ProductionProjectReferencesMatchTheApprovedDependencyGraph()
    {
        string repositoryRoot = FindRepositoryRoot();

        foreach ((string projectName, string[] expectedReferences) in AllowedProductionReferences)
        {
            string projectPath = Path.Combine(repositoryRoot, "src", projectName, projectName + ".csproj");
            string[] actualReferences = ReadProductionReferenceNames(projectPath);

            Assert.True(
                expectedReferences.Order(StringComparer.Ordinal).SequenceEqual(actualReferences),
                $"{projectName} references [{string.Join(", ", actualReferences)}], " +
                $"but the approved references are [{string.Join(", ", expectedReferences)}].");
        }
    }

    [Fact]
    public void CoreAndProtocolAreIndependentBoundaryProjects()
    {
        string repositoryRoot = FindRepositoryRoot();

        Assert.Empty(ReadProductionReferenceNames(
            Path.Combine(repositoryRoot, "src", "ShaderLab.Core", "ShaderLab.Core.csproj")));
        Assert.Empty(ReadProductionReferenceNames(
            Path.Combine(repositoryRoot, "src", "ShaderLab.Protocol", "ShaderLab.Protocol.csproj")));
    }

    [Fact]
    public void ProductionProjectsTargetNet8AndDeclareAotCompatibility()
    {
        string repositoryRoot = FindRepositoryRoot();

        foreach (string projectName in AllowedProductionReferences.Keys)
        {
            string projectPath = Path.Combine(repositoryRoot, "src", projectName, projectName + ".csproj");
            XDocument project = XDocument.Load(projectPath);

            Assert.Equal("net8.0", ReadProperty(project, "TargetFramework"));
            Assert.Equal("true", ReadProperty(project, "IsAotCompatible"));
        }

        XDocument serverProject = XDocument.Load(Path.Combine(
            repositoryRoot,
            "src",
            "ShaderLab.Server",
            "ShaderLab.Server.csproj"));
        Assert.Equal("true", ReadProperty(serverProject, "PublishAot"));
    }

    [Fact]
    public void V2SolutionContainsAllProductionAndTestProjects()
    {
        string repositoryRoot = FindRepositoryRoot();
        string solutionText = File.ReadAllText(Path.Combine(repositoryRoot, "ShaderLab.V2.sln"));
        string[] expectedProjects =
        {
            "ShaderLab.Core",
            "ShaderLab.Workspace",
            "ShaderLab.Features",
            "ShaderLab.Protocol",
            "ShaderLab.Server",
            "ShaderLab.Core.Tests",
            "ShaderLab.Workspace.Tests",
            "ShaderLab.Features.Tests",
            "ShaderLab.Protocol.Tests",
            "ShaderLab.Server.E2E",
        };

        foreach (string projectName in expectedProjects)
        {
            Assert.Contains($"= \"{projectName}\"", solutionText, StringComparison.Ordinal);
        }
    }

    private static string[] ReadProductionReferenceNames(string projectPath)
    {
        XDocument project = XDocument.Load(projectPath);
        string projectDirectory = Path.GetDirectoryName(projectPath)!;

        return project
            .Descendants("ProjectReference")
            .Select(reference => reference.Attribute("Include")?.Value)
            .OfType<string>()
            .Where(include => !string.IsNullOrWhiteSpace(include))
            .Select(include => Path.GetFullPath(Path.Combine(projectDirectory, include)))
            .Where(path => path.Contains(
                Path.DirectorySeparatorChar + "src" + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static string ReadProperty(XDocument project, string propertyName)
    {
        return project.Descendants(propertyName).FirstOrDefault()?.Value
            ?? throw new InvalidOperationException($"Missing MSBuild property '{propertyName}'.");
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ShaderLab.V2.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
