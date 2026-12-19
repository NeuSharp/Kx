namespace Kx.Build.Tests;

[TestClass]
public sealed class GitHooksTests
{
    [TestMethod]
    public void PushChecksEachOutgoingObjectAndSkipsRefDeletion()
    {
        var missing = new string('0', 40);
        var first = new string('a', 40);
        var second = new string('b', 40);
        using var stream = new StringReader($"""
            refs/heads/first {first} refs/heads/first {missing}
            (delete) {missing} refs/heads/deleted {second}
            refs/heads/second {second} refs/heads/second {first}
            """);
        CollectionAssert.AreEqual(new[] { (first, missing), (second, first) }, GitHooks.Updates(stream).ToArray());
    }

    [TestMethod]
    [DataRow("refs/heads/one a refs/heads/one b")]
    [DataRow("incomplete")]
    public void MalformedUpdatesStopPush(string update)
    {
        using var stream = new StringReader(update);
        Assert.Throws<InvalidDataException>(() => GitHooks.Updates(stream).ToList());
    }

    [TestMethod]
    public void ToolingRunsOnSharedInputsAndFullChecksOnly()
    {
        Assert.IsTrue(Pipeline.NeedsTooling([]));
        Assert.IsTrue(Pipeline.NeedsTooling(["README.md", "eng/Kx.Build/Build.cs"]));
        Assert.IsTrue(Pipeline.NeedsTooling(["Directory.Build.props"]));
        Assert.IsFalse(Pipeline.NeedsTooling(["README.md", "src/One/File.cs", "tests/One.Tests/Test.cs"]));
    }
}
