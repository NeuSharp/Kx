namespace Kx.Build.Tests;

[TestClass]
public sealed class ProjectsTests : IDisposable
{
    private readonly LocalGitEnvironment environment = new();
    private string Root => environment.Root;

    [TestInitialize]
    public void CreateFixture()
    {
        var checkout = Command.Capture("git", "rev-parse", "--show-toplevel");
        foreach (var file in new[] { "global.json", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "LICENSE" })
        {
            File.Copy(Path.Join(checkout, file), Path.Join(Root, file));
        }
        Git("init", "-q");
        Git("config", "user.name", "Test");
        Git("config", "user.email", "test@example.org");
        Git("config", "commit.gpgSign", "false");
        Git("config", "tag.gpgSign", "false");
    }

    public void Dispose() => environment.Dispose();

    private string Git(params string[] args) => Command.Capture("git", ["-C", Root, .. args]);

    private void Write(string file, string text)
    {
        var path = Path.Join(Root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void Source(string name, string body = "") =>
        Write($"src/{name}/{name}.csproj", $"""<Project Sdk="Microsoft.NET.Sdk">{body}</Project>""");

    private string Version(string name, string version, params string[] options) =>
        Command.Capture("dotnet", ["msbuild", Path.Join(Root, $"src/{name}/{name}.csproj"), "-nologo",
            "-getProperty:PackageVersion", "-p:KxReleasePackage=Kx.Api", $"-p:KxReleaseVersion={version}", .. options]);

    [TestMethod]
    public void ReleaseScopesFollowTrackedAdditionsRenamesAndDeletions()
    {
        Source("Kx.Base");
        Source("Kx.Old");
        Git("add", "src");
        Assert.AreEqual("Kx.Old", Projects.Resolve("old", Root));
        Git("mv", "src/Kx.Old", "src/Kx.New.Name");
        Git("mv", "src/Kx.New.Name/Kx.Old.csproj", "src/Kx.New.Name/Kx.New.Name.csproj");
        Assert.ThrowsExactly<InvalidOperationException>(() => Projects.Resolve("old", Root));
        Assert.AreEqual("Kx.New.Name", Projects.Resolve("new-name", Root));
        Git("rm", "-qrf", "--cached", "src/Kx.New.Name");
        Assert.ThrowsExactly<InvalidOperationException>(() => Projects.Resolve("new-name", Root));
        Source("Kx.All");
        Git("add", "src");
        Assert.ThrowsExactly<InvalidOperationException>(() => Projects.Resolve("all", Root));
    }

    [TestMethod]
    public void EvaluatesReleaseImportsAndTestReferencesForLocalAndCiSelection()
    {
        Write("library.props", """
            <Project>
              <PropertyGroup><Base>Kx.Core</Base></PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../$(Base)/$(Base).csproj" Condition="'$(Configuration)' == 'Release'" />
                <ProjectReference Include="../Missing.csproj" Condition="'$(Configuration)' == 'Debug'" />
              </ItemGroup>
            </Project>
            """);
        Source("Kx.Api", """<Import Project="../../library.props" />""");
        Source("Kx.Core", "<PropertyGroup><IsPackable>false</IsPackable></PropertyGroup>");
        foreach (var name in new[] { "Kx.Api", "Kx.Core" })
        {
            Write($"tests/{name}.Tests/{name}.Tests.csproj", $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <ProjectReference Include="../../src/{name}/{name}.csproj" />
                    <ProjectReference Include="../../src/Kx.Api/Kx.Api.csproj" Condition="'$(MSBuildProjectName)' == 'Kx.Core.Tests'" />
                  </ItemGroup>
                </Project>
                """);
        }
        Write("tests/consumers/Kx.Api.cs", "");
        Git("add", ".");
        Git("commit", "-qm", "Projects");
        var revision = Git("rev-parse", "HEAD");
        Write("src/Kx.Core/Core.cs", "");
        Git("add", "src");
        Git("commit", "-qm", "Change library");

        ProjectPlan[] expected = [new("Kx.Api", true, ""), new("Kx.Core", false, "")];
        CollectionAssert.AreEqual(expected, Projects.Plan(revision, "[core] Change library", Root).ToArray());
        CollectionAssert.AreEqual(expected, Projects.Select(["api"], Root).ToArray());
        Assert.ThrowsExactly<InvalidOperationException>(() => Projects.Resolve("core", Root));
    }

    [TestMethod]
    public void ReleaseVersionAppliesOnlyToTheSelectedLibrary()
    {
        Source("Kx.Api");
        Source("Kx.Core");
        Assert.AreEqual("3.2.1", Version("Kx.Api", "3.2.1"));
        Assert.EndsWith("-dev", Version("Kx.Core", "3.2.1"));
    }

    [TestMethod]
    public void ResumedReleasesIgnoreLaterAndLightweightTags()
    {
        Source("Kx.Core");
        Source("Kx.Api", """<ItemGroup><ProjectReference Include="../Kx.Core/Kx.Core.csproj" /></ItemGroup>""");
        Git("add", ".");
        Git("commit", "-qm", "Projects");
        void Annotate(string name, string date) => Command.Execute("git", Root,
            new Dictionary<string, string?> { ["GIT_COMMITTER_DATE"] = date + "T12:00:00Z" },
            "tag", "-a", name, "-m", "Test version");

        Annotate("api/v2.4.0", "2026-05-02");
        Annotate("core/v9.0.0", "2026-05-03");
        Git("tag", "core/v10.0.0");
        Assert.ThrowsExactly<InvalidOperationException>(() => Projects.DependencyVersions("Kx.Api", "2.4.0", Root));
        Annotate("core/v1.3.0", "2026-05-01");
        Annotate("core/v1.10.0", "2026-05-01");
        Write("versions.props", Projects.DependencyVersions("Kx.Api", "2.4.0", Root));
        Assert.AreEqual("1.10.0", Version("Kx.Core", "2.4.0", "-p:KxDependencyVersions=versions.props"));
        Assert.AreEqual("2.4.0", Version("Kx.Api", "2.4.0", "-p:KxDependencyVersions=versions.props"));
    }

    [TestMethod]
    public void GitDiffPreservesSpacesAndBothSidesOfRenames()
    {
        Write("Old File.cs", "sample");
        Git("add", ".");
        Git("commit", "-qm", "Add");
        var revision = Git("rev-parse", "HEAD");
        Git("mv", "Old File.cs", "README.md");
        Git("commit", "-qm", "Rename");
        CollectionAssert.AreEqual((string[])["Old File.cs", "README.md"], Projects.Changes(revision, Root));
        Assert.ThrowsExactly<InvalidOperationException>(() => Projects.Changes("HEAD", Root));

        Write("README.md", "docs");
        revision = Git("rev-parse", "HEAD");
        Git("commit", "-qam", "Docs");
        Assert.IsEmpty(Projects.Plan(revision, "Update docs", Root));
    }

    [TestMethod]
    public void SolutionIncludesBuildToolsWithoutMakingThemProducts()
    {
        Source("Kx.Core");
        Write("eng/Kx.Build/Kx.Build.csproj", """<Project Sdk="Microsoft.NET.Sdk" />""");
        Git("add", ".");
        Write("Kx.slnx", """<Solution><Project Path="src/Kx.Core/Kx.Core.csproj" /></Solution>""");
        Assert.ThrowsExactly<InvalidOperationException>(() => Projects.CheckSolution(Root));
        Write("Kx.slnx", """
            <Solution>
              <Project Path="eng/Kx.Build/Kx.Build.csproj" />
              <Project Path="src/Kx.Core/Kx.Core.csproj" />
            </Solution>
            """);
        Projects.CheckSolution(Root);
        Assert.ThrowsExactly<InvalidOperationException>(() => Projects.Resolve("build", Root));
    }
}
