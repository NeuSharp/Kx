namespace Kx.Build.Tests;

[TestClass]
public sealed class SelectionTests
{
    private const string Api = "src/Kx.Api/Api.cs";
    private const string Base = "src/Kx.Base/Kx.Base.csproj";
    private static readonly Dictionary<string, Projects.Module> Modules = new(StringComparer.Ordinal)
    {
        ["base"] = new("Kx.Base", true, [], []),
        ["api"] = new("Kx.Api", true, ["base"], []),
        ["api-client"] = new("Kx.Api.Client", true, ["api", "base"], []),
        ["other"] = new("Kx.Other", true, [], ["api"]),
        ["unrelated"] = new("Kx.Unrelated", true, [], []),
    };

    private static string[] Names(string[] paths, string? title = null) =>
        Projects.Select(Modules, paths, title).Select(plan => plan.Package).ToArray();

    [TestMethod]
    public void ProductionChangesSelectTransitiveDependentsAndTheirTestsOnce()
    {
        string[] affected = ["Kx.Base", "Kx.Api", "Kx.Api.Client", "Kx.Other"];
        CollectionAssert.AreEqual(affected, Names([Base], "[base] Change contract"));
        CollectionAssert.AreEqual(affected, Names([Api, Base], "[api][base][api] Change both"));
        CollectionAssert.AreEqual(affected, Names([Base]));
        CollectionAssert.AreEqual(affected[1..], Names([Api], "[api] Update"));
        CollectionAssert.AreEqual((string[])[.. affected[1..], "Kx.Unrelated"], Names([Api], "[api][unrelated] Check both"));
    }

    [TestMethod]
    public void RehearsalIncludesEachTransitivePackageOnce()
    {
        var plan = Projects.Select(Modules, ["src/Kx.Api.Client/A.cs"], "[api-client] Update");
        Assert.AreEqual(new ProjectPlan("Kx.Api.Client", true, "Kx.Api Kx.Base"), plan.Single());
    }

    [TestMethod]
    public void RehearsalFollowsNonPackableDependenciesButExcludesTestReferences()
    {
        var modules = new Dictionary<string, Projects.Module>(Modules, StringComparer.Ordinal)
        {
            ["api"] = new("Kx.Api", false, ["base"], []),
            ["api-client"] = new("Kx.Api.Client", true, ["api"], ["unrelated"]),
        };
        var plan = Projects.Select(modules, ["src/Kx.Api.Client/A.cs"], "[api-client] Update");
        Assert.AreEqual(new ProjectPlan("Kx.Api.Client", true, "Kx.Base"), plan.Single());
    }

    [TestMethod]
    [DataRow("tests/Kx.Base.Tests/Example.cs")]
    [DataRow("tests/consumers/Kx.Base.cs")]
    public void TestAndConsumerChangesDoNotPropagate(string path)
    {
        Assert.AreEqual("Kx.Base", Names([path, "README.md"], "[base] Update example").Single());
    }

    [TestMethod]
    public void OnlyNonemptyMarkdownOnlyChangesBypassTitleChecks()
    {
        string[] docs = ["README.md", "AGENTS.md", "src/Kx.Api/README.MD"];
        Assert.IsEmpty(Names(docs, "Update docs"));
        Assert.HasCount(Modules.Count, Names([]));
        Assert.ThrowsExactly<InvalidOperationException>(() => Names([.. docs, Api], "Update docs"));
    }

    [TestMethod]
    public void TitleEditsCannotHideChangedProjects()
    {
        string[] paths = [Api, "tests/Kx.Other.Tests/T.cs"];
        var failure = Assert.ThrowsExactly<InvalidOperationException>(() => Names(paths, "[api] Change"));
        Assert.Contains("[other]", failure.Message);
        CollectionAssert.AreEqual((string[])["Kx.Api", "Kx.Api.Client", "Kx.Other"], Names(paths, "[api][other] Change"));
    }

    [TestMethod]
    [DataRow("[all][oops] Bad")]
    [DataRow("[api-tests] Bad")]
    [DataRow("[doc] Bad")]
    [DataRow("[api]")]
    [DataRow("[api] [other] Bad")]
    [DataRow("[API] Bad")]
    [DataRow("[api] Bad\n[all] More")]
    [DataRow("unscoped")]
    public void RejectsInvalidTitlesAndUnknownScopes(string title)
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => Names([Api], title));
    }

    [TestMethod]
    [DataRow("global.json")]
    [DataRow("Directory.Build.targets")]
    [DataRow(".github/workflows/ci.yml")]
    [DataRow("eng/Kx.Build/Build.cs")]
    [DataRow("src/Kx.Old/Old.cs")]
    public void SharedChangesAndRemovedProjectsRequireFullValidation(string path)
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => Names([path], "[api] Change"));
        Assert.HasCount(Modules.Count, Names([path], "[all] Change"));
        Assert.HasCount(Modules.Count, Names([path]));
    }
}
