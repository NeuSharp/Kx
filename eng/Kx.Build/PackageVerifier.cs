using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;

namespace Kx.Build;

internal sealed class PackageVerifier(string id, string version, string commit)
{
    internal void VerifyPublished(string path)
    {
        using var package = ZipFile.OpenRead(path);
        VerifyManifest(package);
    }

    internal void VerifyPair(string directory, string? publishedPath = null)
    {
        var prefix = Path.Combine(directory, $"{id}.{version}");
        var library = $"lib/net11.0/{id}";
        using var package = ZipFile.OpenRead($"{prefix}.nupkg");
        using var symbols = ZipFile.OpenRead($"{prefix}.snupkg");
        var metadata = VerifyManifest(package);
        VerifyManifest(symbols);
        var ns = metadata.Name.Namespace;
        var license = metadata.Element(ns + "license");
        Require((string?)license == "MIT" && (string?)license.Attribute("type") == "expression", "Expected MIT license");
        Require((string?)metadata.Element(ns + "readme") == "README.md", "Missing README.md metadata");
        RequiredEntry(package, "README.md");
        RequiredEntry(package, "LICENSE");
        RequiredEntry(package, $"{library}.dll");
        RequiredEntry(package, $"{library}.xml");
        RequiredEntry(symbols, $"{library}.pdb");
        if (publishedPath is not null)
        {
            CompareFiles(package, publishedPath);
        }

        Console.WriteLine($"Verified {id} {version} at {commit}.");
    }

    private XElement VerifyManifest(ZipArchive archive)
    {
        using var stream = RequiredEntry(archive, $"{id}.nuspec").Open();
        var root = XElement.Load(stream);
        var ns = root.Name.Namespace;
        var metadata = root.Element(ns + "metadata") ?? throw new InvalidDataException("Missing package metadata");
        Require((string?)metadata.Element(ns + "id") == id, $"Expected package ID {id}");
        Require((string?)metadata.Element(ns + "version") == version, $"Expected package version {version}");
        var repository = metadata.Element(ns + "repository") ?? throw new InvalidDataException("Missing repository");
        Require((string?)repository.Attribute("url") is "https://github.com/NeuSharp/Kx" or "https://github.com/NeuSharp/Kx.git",
            "Expected the NeuSharp/Kx repository");
        Require((string?)repository.Attribute("commit") == commit, $"Expected commit {commit}");
        return metadata;
    }

    private static void CompareFiles(ZipArchive package, string path)
    {
        // NuGet.org adds a repository signature. Compare the uncompressed bytes of every other file.
        using var published = ZipFile.OpenRead(path);
        var expected = package.Entries.ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
        foreach (var entry in published.Entries.Where(entry => entry.FullName != ".signature.p7s"))
        {
            if (!expected.Remove(entry.FullName, out var local))
            {
                throw new InvalidDataException($"Unexpected or duplicate public file {entry.FullName}");
            }

            using var source = local.Open();
            using var actual = entry.Open();
            Require(SHA256.HashData(source).SequenceEqual(SHA256.HashData(actual)), $"Public file changed: {entry.FullName}");
        }

        Require(expected.Count == 0, $"Missing public files: {string.Join(", ", expected.Keys)}");
    }

    private static ZipArchiveEntry RequiredEntry(ZipArchive archive, string path) =>
        archive.GetEntry(path) is { Length: > 0 } entry ? entry : throw new InvalidDataException($"Missing or empty {path}");

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }
}
