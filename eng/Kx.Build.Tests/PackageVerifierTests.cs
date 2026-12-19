using System.IO.Compression;

namespace Kx.Build.Tests;

[TestClass]
public sealed class PackageVerifierTests
{
    private const string Manifest = """
        <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
          <metadata>
            <id>Kx.Example</id>
            <version>1.2.3</version>
            <license type="expression">MIT</license>
            <readme>README.md</readme>
            <repository url="https://github.com/NeuSharp/Kx.git" commit="abc" />
          </metadata>
        </package>
        """;

    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
    private readonly PackageVerifier verifier = new("Kx.Example", "1.2.3", "abc");
    private string Candidate => Path.Combine(directory.FullName, "Kx.Example.1.2.3.nupkg");
    private string Symbols => Path.Combine(directory.FullName, "Kx.Example.1.2.3.snupkg");
    private string Published => Path.Combine(directory.FullName, "public.nupkg");

    [TestInitialize]
    public void CreatePackagePair()
    {
        using (var package = ZipFile.Open(Candidate, ZipArchiveMode.Create))
        {
            Write(package, "Kx.Example.nuspec", Manifest);
            Write(package, "README.md", "Example");
            Write(package, "LICENSE", "MIT");
            Write(package, "lib/net11.0/Kx.Example.dll", "library");
            Write(package, "lib/net11.0/Kx.Example.xml", "<doc/>");
        }

        using var symbols = ZipFile.Open(Symbols, ZipArchiveMode.Create);
        Write(symbols, "Kx.Example.nuspec", Manifest);
        Write(symbols, "lib/net11.0/Kx.Example.pdb", "symbols");
    }

    [TestCleanup]
    public void CleanUp() => directory.Delete(recursive: true);

    [TestMethod]
    public void ReadbackAllowsOnlyTheAddedRepositorySignature()
    {
        File.Copy(Candidate, Published);
        using (var archive = ZipFile.Open(Published, ZipArchiveMode.Update))
        {
            Write(archive, ".signature.p7s", "repository signature");
        }

        verifier.VerifyPublished(Published);
        verifier.VerifyPair(directory.FullName, Published);
    }

    [TestMethod]
    [DataRow("README.md", null)]
    [DataRow("lib/net11.0/Kx.Example.dll", "modified")]
    [DataRow("extra", "unexpected")]
    public void RejectsChangedPublishedFiles(string name, string? content)
    {
        File.Copy(Candidate, Published);
        using (var archive = ZipFile.Open(Published, ZipArchiveMode.Update))
        {
            archive.GetEntry(name)?.Delete();
            if (content is not null)
            {
                Write(archive, name, content);
            }
        }

        Assert.ThrowsExactly<InvalidDataException>(() => verifier.VerifyPair(directory.FullName, Published));
    }

    [TestMethod]
    public void RejectsPublishedPackageAndSymbolsFromAnotherCommit()
    {
        var mismatch = Manifest.Replace("abc", "def", StringComparison.Ordinal);
        using (var archive = ZipFile.Open(Symbols, ZipArchiveMode.Update))
        {
            archive.GetEntry("Kx.Example.nuspec")!.Delete();
            Write(archive, "Kx.Example.nuspec", mismatch);
        }

        Assert.ThrowsExactly<InvalidDataException>(() => verifier.VerifyPair(directory.FullName));
        Assert.ThrowsExactly<InvalidDataException>(() => verifier.VerifyPublished(Symbols));
    }

    [TestMethod]
    [DataRow("lib/net11.0/Kx.Example.xml")]
    [DataRow("LICENSE")]
    public void RejectsEmptyRequiredFiles(string entry)
    {
        using (var archive = ZipFile.Open(Candidate, ZipArchiveMode.Update))
        {
            archive.GetEntry(entry)!.Delete();
            Write(archive, entry, "");
        }

        Assert.ThrowsExactly<InvalidDataException>(() => verifier.VerifyPair(directory.FullName));
    }

    private static void Write(ZipArchive archive, string name, string content)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(content);
    }
}
